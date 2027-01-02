pub mod bridge;
pub mod coordinator;
pub mod engine;
pub mod launcher;
pub mod notifier;
pub mod store;

use self::{
    coordinator::GhostPushCoordinator,
    engine::{PollTransport, ReqwestPollTransport, DEFAULT_MOD_API_BASE_URL},
    launcher::{GameFocusLauncher, SystemGameFocusLauncher},
    notifier::{
        build_platform_notifier, GhostNotificationClick, GhostNotifier, NotificationClickCallback,
    },
    store::{build_platform_cipher, generate_secret_token, BridgeEndpoint, GhostPushStore},
};
use crate::services::{detect::is_valid_game_path, paths::ghost_push_dir};
use std::{
    path::Path,
    sync::{Arc, Mutex, OnceLock, Weak},
    time::{Duration, SystemTime, UNIX_EPOCH},
};
use tokio::{
    net::TcpListener,
    sync::{oneshot, Mutex as AsyncMutex},
    time::Instant,
};

#[derive(Clone, Default)]
pub struct GhostPushRuntime {
    lifecycle: Arc<AsyncMutex<()>>,
    inner: Arc<Mutex<GhostPushRuntimeInner>>,
}

#[derive(Default)]
struct GhostPushRuntimeInner {
    store: Option<Arc<GhostPushStore>>,
    notifier: Option<Arc<dyn GhostNotifier>>,
    http_shutdown: Option<oneshot::Sender<()>>,
    http_join: Option<tauri::async_runtime::JoinHandle<()>>,
    worker_shutdown: Option<oneshot::Sender<()>>,
    worker_join: Option<tauri::async_runtime::JoinHandle<()>>,
}

impl GhostPushRuntime {
    pub async fn ensure(&self) -> anyhow::Result<()> {
        let dir = ghost_push_dir();
        let store = tokio::task::spawn_blocking(move || -> anyhow::Result<Arc<GhostPushStore>> {
            let cipher = build_platform_cipher(&dir)?;
            Ok(Arc::new(GhostPushStore::new(dir, cipher)))
        })
        .await??;

        let api_base = std::env::var("BPP_GHOST_API_BASE_URL")
            .ok()
            .filter(|val| !val.trim().is_empty())
            .unwrap_or_else(|| DEFAULT_MOD_API_BASE_URL.to_owned());
        let transport: Arc<dyn PollTransport> = Arc::new(ReqwestPollTransport::new(api_base)?);

        self.ensure_with(
            store,
            transport,
            Arc::new(SystemGameFocusLauncher),
            Arc::new(is_valid_game_path),
            Arc::new(system_unix_ms),
            build_platform_notifier,
        )
        .await
    }

    async fn ensure_with<FNotifier>(
        &self,
        store: Arc<GhostPushStore>,
        transport: Arc<dyn PollTransport>,
        launcher: Arc<dyn GameFocusLauncher>,
        game_path_validator: Arc<dyn Fn(&Path) -> bool + Send + Sync>,
        clock_ms: Arc<dyn Fn() -> i64 + Send + Sync>,
        build_notifier: FNotifier,
    ) -> anyhow::Result<()>
    where
        FNotifier: FnOnce(NotificationClickCallback) -> Arc<dyn GhostNotifier>,
    {
        let _lifecycle = self.lifecycle.lock().await;
        if self
            .inner
            .lock()
            .expect("ghost push runtime poisoned")
            .http_join
            .is_some()
        {
            return Ok(());
        }

        let coord_slot: Arc<OnceLock<Weak<GhostPushCoordinator>>> = Arc::new(OnceLock::new());
        let click_slot = Arc::clone(&coord_slot);
        let notifier = build_notifier(Arc::new(move |click: GhostNotificationClick| {
            if let Some(coord) = click_slot.get().and_then(Weak::upgrade) {
                coord.handle_notification_click(click);
            }
        }));

        let store_for_coord = Arc::clone(&store);
        let notifier_for_coord = Arc::clone(&notifier);
        let coordinator =
            tokio::task::spawn_blocking(move || -> anyhow::Result<Arc<GhostPushCoordinator>> {
                GhostPushCoordinator::new(
                    store_for_coord,
                    transport,
                    notifier_for_coord,
                    launcher,
                    game_path_validator,
                    clock_ms,
                )
            })
            .await??;

        let listener = TcpListener::bind(("127.0.0.1", 0)).await?;
        let port = listener.local_addr()?.port();
        let bridge_token = generate_secret_token()?;
        let pid = std::process::id();

        let store_for_bridge = Arc::clone(&store);
        let token_for_file = bridge_token.clone();
        tokio::task::spawn_blocking(move || {
            store_for_bridge.write_bridge_endpoint(&BridgeEndpoint {
                port,
                token: token_for_file,
                pid,
            })
        })
        .await??;

        let app_router = bridge::router(Arc::clone(&coordinator), bridge_token);
        let (http_shutdown_tx, http_shutdown_rx) = oneshot::channel();
        let http_join = tauri::async_runtime::spawn(async move {
            let server = axum::serve(listener, app_router).with_graceful_shutdown(async move {
                let _ = http_shutdown_rx.await;
            });
            if let Err(err) = server.await {
                eprintln!("ghost push loopback bridge stopped with error: {err}");
            }
        });

        // Publish the Weak coordinator handle and activate OS click listeners (such as Windows
        // COM LocalServer32 registration) only after store, coordinator, and loopback bridge are
        // live so cold-launch activations are never acknowledged before readiness.
        let _ = coord_slot.set(Arc::downgrade(&coordinator));
        let notifier_for_listen = Arc::clone(&notifier);
        match tokio::task::spawn_blocking(move || notifier_for_listen.activate_click_listener())
            .await
        {
            Ok(Ok(())) => {}
            Ok(Err(err)) => {
                eprintln!("failed to activate desktop ghost notification click listener: {err:#}");
            }
            Err(err) => {
                eprintln!("desktop ghost notification click listener task failed: {err:#}");
            }
        }

        let (worker_shutdown_tx, worker_shutdown_rx) = oneshot::channel();
        let worker_coord = Arc::clone(&coordinator);
        let worker_join =
            tauri::async_runtime::spawn(run_poll_worker_loop(worker_coord, worker_shutdown_rx));

        let mut guard = self.inner.lock().expect("ghost push runtime poisoned");
        guard.store = Some(store);
        guard.notifier = Some(notifier);
        guard.http_shutdown = Some(http_shutdown_tx);
        guard.http_join = Some(http_join);
        guard.worker_shutdown = Some(worker_shutdown_tx);
        guard.worker_join = Some(worker_join);
        Ok(())
    }

    pub async fn stop(&self) {
        let _lifecycle = self.lifecycle.lock().await;
        let (store, notifier, http_tx, http_join, worker_tx, worker_join) = {
            let mut guard = self.inner.lock().expect("ghost push runtime poisoned");
            (
                guard.store.take(),
                guard.notifier.take(),
                guard.http_shutdown.take(),
                guard.http_join.take(),
                guard.worker_shutdown.take(),
                guard.worker_join.take(),
            )
        };
        if let Some(notifier) = notifier {
            let _ = tokio::task::spawn_blocking(move || notifier.deactivate_click_listener()).await;
        }
        if let Some(store) = store {
            let _ = tokio::task::spawn_blocking(move || store.clear_bridge_endpoint()).await;
        }
        if let Some(tx) = worker_tx {
            let _ = tx.send(());
        }
        if let Some(tx) = http_tx {
            let _ = tx.send(());
        }
        if let Some(join) = worker_join {
            let _ = join.await;
        }
        if let Some(mut join) = http_join {
            // A client may leave an authenticated POST body unfinished indefinitely.
            if tokio::time::timeout(Duration::from_secs(3), &mut join)
                .await
                .is_err()
            {
                join.abort();
            }
        }
    }
}

pub(crate) async fn run_poll_worker_loop(
    worker_coord: Arc<GhostPushCoordinator>,
    mut worker_shutdown_rx: oneshot::Receiver<()>,
) {
    worker_coord.reconcile().await;
    worker_coord.poll_once().await;
    let mut next_poll_at =
        Instant::now() + Duration::from_secs(worker_coord.poll_interval_seconds());
    loop {
        let max_deadline =
            Instant::now() + Duration::from_secs(worker_coord.poll_interval_seconds());
        if next_poll_at > max_deadline {
            next_poll_at = max_deadline;
        }
        tokio::select! {
            _ = &mut worker_shutdown_rx => break,
            () = worker_coord.work_notifier().notified() => {
                worker_coord.reconcile().await;
            }
            () = tokio::time::sleep_until(next_poll_at) => {
                worker_coord.reconcile().await;
                worker_coord.poll_once().await;
                next_poll_at =
                    Instant::now() + Duration::from_secs(worker_coord.poll_interval_seconds());
            }
        }
    }
}

fn system_unix_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .ok()
        .and_then(|d| i64::try_from(d.as_millis()).ok())
        .unwrap_or(0)
}

pub fn clear_bridge_file_best_effort() {
    let _ = std::fs::remove_file(ghost_push_dir().join("bridge.json"));
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn stop_aborts_bridge_that_never_finishes_graceful_shutdown() {
        let runtime = GhostPushRuntime::default();
        let (shutdown, stopping) = oneshot::channel();
        let (mut disconnected, client) = oneshot::channel::<()>();
        let server = tauri::async_runtime::spawn(async move {
            stopping.await.unwrap();
            let _ = client.await;
        });
        {
            let mut inner = runtime.inner.lock().unwrap();
            inner.http_shutdown = Some(shutdown);
            inner.http_join = Some(server);
        }

        tokio::time::timeout(Duration::from_secs(5), async {
            runtime.stop().await;
            disconnected.closed().await;
        })
        .await
        .expect("Quit must abort a stuck bridge task");
    }

    #[tokio::test]
    async fn ensure_never_activates_click_listener_when_bridge_setup_fails() {
        use self::{
            engine::{
                BoxFuture, PollInboxOutcome, PollInboxSuccess, RegisterPollGrantInput,
                RegisterPollGrantOutcome, RevokePollGrantOutcome,
            },
            notifier::{GhostNotificationPayload, GhostPermissionState},
            store::AesGcmCipher,
        };
        use std::sync::atomic::{AtomicUsize, Ordering};

        struct StubTransport;
        impl PollTransport for StubTransport {
            fn register<'a>(
                &'a self,
                _input: RegisterPollGrantInput,
                _expected_cancel_seq: u64,
                _cancel_rx: tokio::sync::watch::Receiver<u64>,
            ) -> BoxFuture<'a, RegisterPollGrantOutcome> {
                Box::pin(async { RegisterPollGrantOutcome::TransientError("stub".to_owned()) })
            }

            fn revoke<'a>(
                &'a self,
                _installation_id: &'a str,
                _revoke_secret: &'a str,
                _generation: Option<&'a str>,
            ) -> BoxFuture<'a, RevokePollGrantOutcome> {
                Box::pin(async { RevokePollGrantOutcome::Revoked })
            }

            fn poll<'a>(
                &'a self,
                _poll_token: &'a str,
                _cursor: &'a str,
            ) -> BoxFuture<'a, PollInboxOutcome> {
                Box::pin(async {
                    PollInboxOutcome::Ok(PollInboxSuccess {
                        latest: None,
                        next_cursor: "0".to_owned(),
                        has_more: false,
                    })
                })
            }
        }

        struct NoopLauncher;
        impl GameFocusLauncher for NoopLauncher {
            fn focus_or_launch(&self, _game_path: &Path) -> anyhow::Result<()> {
                Ok(())
            }
        }

        struct CountingNotifier {
            activate_calls: Arc<AtomicUsize>,
        }
        impl GhostNotifier for CountingNotifier {
            fn permission_state(&self) -> GhostPermissionState {
                GhostPermissionState::Authorized
            }
            fn request_permission(&self) -> GhostPermissionState {
                GhostPermissionState::Authorized
            }
            fn post_notification(
                &self,
                _payload: &GhostNotificationPayload,
                _on_click: NotificationClickCallback,
            ) -> anyhow::Result<()> {
                Ok(())
            }
            fn activate_click_listener(&self) -> anyhow::Result<()> {
                self.activate_calls.fetch_add(1, Ordering::SeqCst);
                Ok(())
            }
        }

        let dir = tempfile::tempdir().unwrap();
        // Force `write_bridge_endpoint` to fail deterministically by occupying `bridge.json`
        // with a directory while `GhostPushCoordinator::new` still succeeds.
        std::fs::create_dir(dir.path().join("bridge.json")).unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::from_key([7u8; 32])),
        ));
        let activate_calls = Arc::new(AtomicUsize::new(0));
        let activate_calls_for_notifier = Arc::clone(&activate_calls);

        let runtime = GhostPushRuntime::default();
        let result = runtime
            .ensure_with(
                store,
                Arc::new(StubTransport),
                Arc::new(NoopLauncher),
                Arc::new(|_| false),
                Arc::new(|| 1_800_000_000_000),
                move |_on_click| {
                    Arc::new(CountingNotifier {
                        activate_calls: activate_calls_for_notifier,
                    })
                },
            )
            .await;

        assert!(result.is_err());
        assert_eq!(activate_calls.load(Ordering::SeqCst), 0);
    }

    #[tokio::test]
    async fn clicks_after_activation_preserve_order_and_stop_deactivates_listener() {
        use self::{
            engine::{
                BoxFuture, PollInboxOutcome, PollInboxSuccess, RegisterPollGrantInput,
                RegisterPollGrantOutcome, RevokePollGrantOutcome,
            },
            notifier::{GhostNotificationPayload, GhostPermissionState},
            store::{AesGcmCipher, StoredGhostPushState, StoredGrantStatus},
        };
        use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};

        struct StubTransport;
        impl PollTransport for StubTransport {
            fn register<'a>(
                &'a self,
                _input: RegisterPollGrantInput,
                _expected_cancel_seq: u64,
                _cancel_rx: tokio::sync::watch::Receiver<u64>,
            ) -> BoxFuture<'a, RegisterPollGrantOutcome> {
                Box::pin(async { RegisterPollGrantOutcome::TransientError("stub".to_owned()) })
            }

            fn revoke<'a>(
                &'a self,
                _installation_id: &'a str,
                _revoke_secret: &'a str,
                _generation: Option<&'a str>,
            ) -> BoxFuture<'a, RevokePollGrantOutcome> {
                Box::pin(async { RevokePollGrantOutcome::Revoked })
            }

            fn poll<'a>(
                &'a self,
                _poll_token: &'a str,
                _cursor: &'a str,
            ) -> BoxFuture<'a, PollInboxOutcome> {
                Box::pin(async {
                    PollInboxOutcome::Ok(PollInboxSuccess {
                        latest: None,
                        next_cursor: "0".to_owned(),
                        has_more: false,
                    })
                })
            }
        }

        struct NoopLauncher;
        impl GameFocusLauncher for NoopLauncher {
            fn focus_or_launch(&self, _game_path: &Path) -> anyhow::Result<()> {
                Ok(())
            }
        }

        struct OrderCheckNotifier {
            bridge_path: std::path::PathBuf,
            on_click: NotificationClickCallback,
            bridge_ready_at_activate: Arc<AtomicBool>,
            activate_calls: Arc<AtomicUsize>,
            deactivate_calls: Arc<AtomicUsize>,
            captured_callback: Arc<Mutex<Option<NotificationClickCallback>>>,
        }
        impl GhostNotifier for OrderCheckNotifier {
            fn permission_state(&self) -> GhostPermissionState {
                GhostPermissionState::Authorized
            }
            fn request_permission(&self) -> GhostPermissionState {
                GhostPermissionState::Authorized
            }
            fn post_notification(
                &self,
                _payload: &GhostNotificationPayload,
                _on_click: NotificationClickCallback,
            ) -> anyhow::Result<()> {
                Ok(())
            }
            fn activate_click_listener(&self) -> anyhow::Result<()> {
                self.bridge_ready_at_activate
                    .store(self.bridge_path.is_file(), Ordering::SeqCst);
                self.activate_calls.fetch_add(1, Ordering::SeqCst);
                *self.captured_callback.lock().unwrap() = Some(Arc::clone(&self.on_click));
                Ok(())
            }
            fn deactivate_click_listener(&self) {
                self.deactivate_calls.fetch_add(1, Ordering::SeqCst);
            }
        }

        let dir = tempfile::tempdir().unwrap();
        let store = Arc::new(GhostPushStore::new(
            dir.path().to_path_buf(),
            Box::new(AesGcmCipher::from_key([9u8; 32])),
        ));
        store
            .save_state(&StoredGhostPushState {
                status: StoredGrantStatus::Active,
                account_id: Some("acct-order".to_owned()),
                poll_token: Some("poll-token".to_owned()),
                generation: Some("gen-1".to_owned()),
                expires_at_ms: 1_900_000_000_000,
                poll_interval_seconds: 900,
                ..StoredGhostPushState::default()
            })
            .unwrap();

        let bridge_ready_at_activate = Arc::new(AtomicBool::new(false));
        let activate_calls = Arc::new(AtomicUsize::new(0));
        let deactivate_calls = Arc::new(AtomicUsize::new(0));
        let captured_callback = Arc::new(Mutex::new(None));

        let bridge_path = dir.path().join("bridge.json");
        let bridge_ready_clone = Arc::clone(&bridge_ready_at_activate);
        let activate_clone = Arc::clone(&activate_calls);
        let deactivate_clone = Arc::clone(&deactivate_calls);
        let captured_clone = Arc::clone(&captured_callback);

        let runtime = GhostPushRuntime::default();
        runtime
            .ensure_with(
                Arc::clone(&store),
                Arc::new(StubTransport),
                Arc::new(NoopLauncher),
                Arc::new(|_| false),
                Arc::new(|| 1_800_000_000_000),
                move |on_click| {
                    Arc::new(OrderCheckNotifier {
                        bridge_path,
                        on_click,
                        bridge_ready_at_activate: bridge_ready_clone,
                        activate_calls: activate_clone,
                        deactivate_calls: deactivate_clone,
                        captured_callback: captured_clone,
                    })
                },
            )
            .await
            .unwrap();

        assert!(bridge_ready_at_activate.load(Ordering::SeqCst));
        assert_eq!(activate_calls.load(Ordering::SeqCst), 1);

        let cb = captured_callback
            .lock()
            .unwrap()
            .clone()
            .expect("click callback activated");
        cb(GhostNotificationClick {
            locator: "CLICK_A_LOCATOR0000001".to_owned(),
            account_id: "acct-order".to_owned(),
            expires_at_ms: 1_900_000_000_000,
        });
        cb(GhostNotificationClick {
            locator: "CLICK_B_LOCATOR0000002".to_owned(),
            account_id: "acct-order".to_owned(),
            expires_at_ms: 1_900_000_000_000,
        });

        let saved_tap = store.load_tap().unwrap().expect("tap persisted");
        assert_eq!(saved_tap.locator, "CLICK_B_LOCATOR0000002");

        runtime.stop().await;
        assert_eq!(deactivate_calls.load(Ordering::SeqCst), 1);
    }
}

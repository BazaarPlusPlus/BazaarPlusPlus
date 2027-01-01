pub mod bridge;
pub mod coordinator;
pub mod engine;
pub mod launcher;
pub mod notifier;
pub mod store;

use self::{
    coordinator::GhostPushCoordinator,
    engine::{ReqwestPollTransport, DEFAULT_MOD_API_BASE_URL},
    launcher::SystemGameFocusLauncher,
    notifier::{build_platform_notifier, GhostNotificationClick},
    store::{build_platform_cipher, generate_secret_token, BridgeEndpoint, GhostPushStore},
};
use crate::services::{detect::is_valid_game_path, paths::ghost_push_dir};
use std::{
    sync::{Arc, Mutex, OnceLock},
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
    http_shutdown: Option<oneshot::Sender<()>>,
    http_join: Option<tauri::async_runtime::JoinHandle<()>>,
    worker_shutdown: Option<oneshot::Sender<()>>,
    worker_join: Option<tauri::async_runtime::JoinHandle<()>>,
}

impl GhostPushRuntime {
    pub async fn ensure(&self) -> anyhow::Result<()> {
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
        let transport = Arc::new(ReqwestPollTransport::new(api_base)?);

        let coord_slot: Arc<OnceLock<Arc<GhostPushCoordinator>>> = Arc::new(OnceLock::new());
        let click_slot = Arc::clone(&coord_slot);
        let notifier = build_platform_notifier(Arc::new(move |click: GhostNotificationClick| {
            if let Some(coord) = click_slot.get() {
                coord.handle_notification_click(click);
            }
        }));

        let store_for_coord = Arc::clone(&store);
        let coordinator =
            tokio::task::spawn_blocking(move || -> anyhow::Result<Arc<GhostPushCoordinator>> {
                GhostPushCoordinator::new(
                    store_for_coord,
                    transport,
                    notifier,
                    Arc::new(SystemGameFocusLauncher),
                    Arc::new(is_valid_game_path),
                    Arc::new(system_unix_ms),
                )
            })
            .await??;
        let _ = coord_slot.set(Arc::clone(&coordinator));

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

        let (worker_shutdown_tx, worker_shutdown_rx) = oneshot::channel();
        let worker_coord = Arc::clone(&coordinator);
        let worker_join =
            tauri::async_runtime::spawn(run_poll_worker_loop(worker_coord, worker_shutdown_rx));

        let mut guard = self.inner.lock().expect("ghost push runtime poisoned");
        guard.store = Some(store);
        guard.http_shutdown = Some(http_shutdown_tx);
        guard.http_join = Some(http_join);
        guard.worker_shutdown = Some(worker_shutdown_tx);
        guard.worker_join = Some(worker_join);
        Ok(())
    }

    pub async fn stop(&self) {
        let _lifecycle = self.lifecycle.lock().await;
        let (store, http_tx, http_join, worker_tx, worker_join) = {
            let mut guard = self.inner.lock().expect("ghost push runtime poisoned");
            (
                guard.store.take(),
                guard.http_shutdown.take(),
                guard.http_join.take(),
                guard.worker_shutdown.take(),
                guard.worker_join.take(),
            )
        };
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
}

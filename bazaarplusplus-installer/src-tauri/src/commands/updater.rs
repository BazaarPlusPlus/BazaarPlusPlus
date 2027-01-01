use serde::Serialize;
use std::future::Future;
use std::sync::Mutex;
use tauri::Emitter;
#[cfg(not(any(target_os = "android", target_os = "ios")))]
use tauri_plugin_updater::{Update, UpdaterExt};

use crate::main_window::{
    MainWindowState, UpdaterInstallSnapshot, UpdaterInstallStart, MAIN_WINDOW_LABEL,
};
use crate::services::data_maintenance::DataMaintenanceLock;

pub(crate) const UPDATER_PROGRESS_EVENT: &str = "app-updater-progress";

#[derive(Clone, Debug, Serialize, specta::Type)]
#[serde(rename_all = "camelCase")]
pub struct AvailableAppUpdate {
    pub handle_id: u64,
    pub version: String,
    pub body: Option<String>,
    pub raw_json: String,
    pub already_installed: bool,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, specta::Type)]
#[serde(tag = "outcome", rename_all = "snake_case")]
pub enum InstallAppUpdateResult {
    Installed {
        #[serde(rename = "installId")]
        install_id: u64,
    },
    AlreadyInstalled,
    Failed {
        #[serde(rename = "installId")]
        install_id: u64,
        diagnostic: String,
    },
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct AppUpdateProgressPayload {
    pub(crate) handle_id: u64,
    pub(crate) event: AppUpdateProgressEvent,
}

#[derive(Clone, Debug, Serialize)]
#[serde(tag = "event", content = "data")]
pub(crate) enum AppUpdateProgressEvent {
    Started {
        #[serde(rename = "contentLength")]
        content_length: Option<u64>,
    },
    Progress {
        #[serde(rename = "chunkLength")]
        chunk_length: usize,
    },
    Finished,
    Completed {
        #[serde(rename = "installId")]
        install_id: u64,
        version: String,
    },
    Failed {
        #[serde(rename = "installId")]
        install_id: u64,
        version: String,
        diagnostic: String,
    },
}

struct PendingEntry<T> {
    handle_id: u64,
    generation: u64,
    document_id: u64,
    version: String,
    value: T,
}

/// Holds at most ONE pending update handle for the single main window, bound to
/// `(generation, document_id)` so tray destroy/recreate cycles and reloads never leak handles.
struct PendingSlot<T> {
    next_id: u64,
    current: Option<PendingEntry<T>>,
}

impl<T> Default for PendingSlot<T> {
    fn default() -> Self {
        Self {
            next_id: 0,
            current: None,
        }
    }
}

impl<T> PendingSlot<T> {
    fn store_if_active(
        &mut self,
        window_state: &MainWindowState,
        generation: u64,
        document_id: u64,
        version: String,
        value: T,
    ) -> Option<u64> {
        // Stale checks are dropped without touching a newer document's slot.
        if !window_state.is_active_document(generation, document_id) {
            return None;
        }
        self.next_id += 1;
        let handle_id = self.next_id;
        self.current = Some(PendingEntry {
            handle_id,
            generation,
            document_id,
            version,
            value,
        });
        Some(handle_id)
    }

    fn peek_version(&self, handle_id: u64, generation: u64, document_id: u64) -> Option<String> {
        let entry = self.current.as_ref()?;
        (entry.handle_id == handle_id
            && entry.generation == generation
            && entry.document_id == document_id)
            .then(|| entry.version.clone())
    }

    fn take(&mut self, handle_id: u64, generation: u64, document_id: u64) -> Option<(String, T)> {
        let matches = self.current.as_ref().is_some_and(|entry| {
            entry.handle_id == handle_id
                && entry.generation == generation
                && entry.document_id == document_id
        });
        if !matches {
            return None;
        }
        self.current
            .take()
            .map(|entry| (entry.version, entry.value))
    }

    fn dismiss(&mut self, handle_id: u64) {
        if self
            .current
            .as_ref()
            .is_some_and(|entry| entry.handle_id == handle_id)
        {
            self.current = None;
        }
    }

    fn clear_if_owner(&mut self, generation: u64, document_id: u64) {
        if self
            .current
            .as_ref()
            .is_some_and(|entry| entry.generation == generation && entry.document_id == document_id)
        {
            self.current = None;
        }
    }

    fn clear(&mut self) {
        self.current = None;
    }

    #[cfg(test)]
    fn len(&self) -> usize {
        usize::from(self.current.is_some())
    }
}

#[derive(Default)]
pub struct AppUpdaterState {
    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    pending: Mutex<PendingSlot<Update>>,
}

impl AppUpdaterState {
    pub(crate) fn clear_pending(&self) {
        #[cfg(not(any(target_os = "android", target_os = "ios")))]
        {
            self.pending
                .lock()
                .expect("app updater state poisoned")
                .clear();
        }
    }

    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    fn store_if_active(
        &self,
        window_state: &MainWindowState,
        generation: u64,
        document_id: u64,
        version: String,
        update: Update,
    ) -> Option<u64> {
        self.pending
            .lock()
            .expect("app updater state poisoned")
            .store_if_active(window_state, generation, document_id, version, update)
    }

    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    fn clear_if_owner(&self, generation: u64, document_id: u64) {
        self.pending
            .lock()
            .expect("app updater state poisoned")
            .clear_if_owner(generation, document_id);
    }

    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    fn peek_version(&self, handle_id: u64, generation: u64, document_id: u64) -> Option<String> {
        self.pending
            .lock()
            .expect("app updater state poisoned")
            .peek_version(handle_id, generation, document_id)
    }

    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    fn take(&self, handle_id: u64, generation: u64, document_id: u64) -> Option<(String, Update)> {
        self.pending
            .lock()
            .expect("app updater state poisoned")
            .take(handle_id, generation, document_id)
    }

    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    fn dismiss(&self, handle_id: u64) {
        self.pending
            .lock()
            .expect("app updater state poisoned")
            .dismiss(handle_id);
    }
}

pub(crate) enum GuardedInstallResult {
    AlreadyInstalled,
    Installed { install_id: u64 },
    Failed { install_id: u64, diagnostic: String },
    Rejected(String),
}

pub(crate) async fn run_guarded_update_install<F, Fut>(
    window_state: &MainWindowState,
    generation: u64,
    document_id: u64,
    version: &str,
    maintenance_busy: bool,
    install: F,
) -> GuardedInstallResult
where
    F: FnOnce() -> Fut,
    Fut: Future<Output = Result<(), String>>,
{
    let guard = match window_state.try_start_updater_install(
        generation,
        document_id,
        version,
        maintenance_busy,
    ) {
        Ok(UpdaterInstallStart::AlreadyInstalled) => {
            return GuardedInstallResult::AlreadyInstalled;
        }
        Ok(UpdaterInstallStart::Started(guard)) => guard,
        Err(reason) => return GuardedInstallResult::Rejected(reason),
    };
    let install_id = guard.install_id();
    match install().await {
        Ok(()) => {
            // Atomically commit terminal status and clear busy BEFORE returning so any
            // caller emitting completion events does so after snapshots already show Succeeded.
            guard.finish_succeeded();
            GuardedInstallResult::Installed { install_id }
        }
        Err(diagnostic) => {
            guard.finish_failed(diagnostic.clone());
            GuardedInstallResult::Failed {
                install_id,
                diagnostic,
            }
        }
    }
}

#[tauri::command]
#[specta::specta]
pub async fn get_updater_install_status(
    window_state: tauri::State<'_, MainWindowState>,
) -> Result<UpdaterInstallSnapshot, String> {
    Ok(window_state.updater_install_snapshot())
}

#[tauri::command]
#[specta::specta]
pub async fn acknowledge_updater_install(
    window_state: tauri::State<'_, MainWindowState>,
    install_id: u64,
) -> Result<(), String> {
    let _ = window_state.acknowledge_updater_install(install_id);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub async fn check_app_update(
    app: tauri::AppHandle,
    window_state: tauri::State<'_, MainWindowState>,
    updater_state: tauri::State<'_, AppUpdaterState>,
    generation: u64,
    document_id: u64,
) -> Result<Option<AvailableAppUpdate>, String> {
    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    {
        if !window_state.is_active_document(generation, document_id) {
            return Err("main window is closing or stale".to_string());
        }
        let updater = app
            .updater()
            .map_err(|error| format!("failed to initialize updater: {error}"))?;
        let Some(update) = updater.check().await.map_err(|error| error.to_string())? else {
            if !window_state.is_active_document(generation, document_id) {
                return Err("main window is closing or stale".to_string());
            }
            return Ok(None);
        };
        if !window_state.is_active_document(generation, document_id) {
            return Err("main window is closing or stale".to_string());
        }
        let version = update.version.clone();
        let body = update.body.clone();
        let raw_json = serde_json::to_string(&update.raw_json).unwrap_or_else(|_| "{}".to_string());
        let already_installed =
            window_state.installed_update_version().as_deref() == Some(version.as_str());
        let handle_id = if already_installed {
            updater_state.clear_if_owner(generation, document_id);
            0
        } else {
            let Some(id) = updater_state.store_if_active(
                window_state.inner(),
                generation,
                document_id,
                version.clone(),
                update,
            ) else {
                return Err("main window is closing or stale".to_string());
            };
            id
        };
        Ok(Some(AvailableAppUpdate {
            handle_id,
            version,
            body,
            raw_json,
            already_installed,
        }))
    }
    #[cfg(any(target_os = "android", target_os = "ios"))]
    {
        let _ = (app, window_state, updater_state, generation, document_id);
        Ok(None)
    }
}

#[tauri::command]
#[specta::specta]
pub async fn dismiss_app_update(
    updater_state: tauri::State<'_, AppUpdaterState>,
    handle_id: u64,
) -> Result<(), String> {
    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    updater_state.dismiss(handle_id);
    #[cfg(any(target_os = "android", target_os = "ios"))]
    let _ = (updater_state, handle_id);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub async fn install_app_update(
    app: tauri::AppHandle,
    window_state: tauri::State<'_, MainWindowState>,
    updater_state: tauri::State<'_, AppUpdaterState>,
    maintenance: tauri::State<'_, DataMaintenanceLock>,
    generation: u64,
    document_id: u64,
    handle_id: u64,
) -> Result<InstallAppUpdateResult, String> {
    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    {
        let Some(version) = updater_state.peek_version(handle_id, generation, document_id) else {
            return Err("update handle is unavailable or already consumed".to_string());
        };
        let app_for_download = app.clone();
        let updater_ref = updater_state.inner();
        let outcome = run_guarded_update_install(
            window_state.inner(),
            generation,
            document_id,
            &version,
            maintenance.is_busy(),
            move || async move {
                let Some((_taken_version, update)) =
                    updater_ref.take(handle_id, generation, document_id)
                else {
                    return Err("update handle is unavailable or already consumed".to_string());
                };
                let mut first_chunk = true;
                update
                    .download_and_install(
                        |chunk_length, content_length| {
                            if first_chunk {
                                first_chunk = false;
                                let _ = app_for_download.emit_to(
                                    MAIN_WINDOW_LABEL,
                                    UPDATER_PROGRESS_EVENT,
                                    AppUpdateProgressPayload {
                                        handle_id,
                                        event: AppUpdateProgressEvent::Started { content_length },
                                    },
                                );
                            }
                            let _ = app_for_download.emit_to(
                                MAIN_WINDOW_LABEL,
                                UPDATER_PROGRESS_EVENT,
                                AppUpdateProgressPayload {
                                    handle_id,
                                    event: AppUpdateProgressEvent::Progress { chunk_length },
                                },
                            );
                        },
                        || {
                            let _ = app_for_download.emit_to(
                                MAIN_WINDOW_LABEL,
                                UPDATER_PROGRESS_EVENT,
                                AppUpdateProgressPayload {
                                    handle_id,
                                    event: AppUpdateProgressEvent::Finished,
                                },
                            );
                        },
                    )
                    .await
                    .map_err(|error| error.to_string())
            },
        )
        .await;

        match outcome {
            GuardedInstallResult::AlreadyInstalled => {
                updater_state.dismiss(handle_id);
                Ok(InstallAppUpdateResult::AlreadyInstalled)
            }
            GuardedInstallResult::Installed { install_id } => {
                let _ = app.emit_to(
                    MAIN_WINDOW_LABEL,
                    UPDATER_PROGRESS_EVENT,
                    AppUpdateProgressPayload {
                        handle_id,
                        event: AppUpdateProgressEvent::Completed {
                            install_id,
                            version,
                        },
                    },
                );
                Ok(InstallAppUpdateResult::Installed { install_id })
            }
            GuardedInstallResult::Failed {
                install_id,
                diagnostic,
            } => {
                let _ = app.emit_to(
                    MAIN_WINDOW_LABEL,
                    UPDATER_PROGRESS_EVENT,
                    AppUpdateProgressPayload {
                        handle_id,
                        event: AppUpdateProgressEvent::Failed {
                            install_id,
                            version,
                            diagnostic: diagnostic.clone(),
                        },
                    },
                );
                Ok(InstallAppUpdateResult::Failed {
                    install_id,
                    diagnostic,
                })
            }
            GuardedInstallResult::Rejected(reason) => Err(reason),
        }
    }
    #[cfg(any(target_os = "android", target_os = "ios"))]
    {
        let _ = (
            app,
            window_state,
            updater_state,
            maintenance,
            generation,
            document_id,
            handle_id,
        );
        Err("updater is unsupported on this platform".to_string())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::main_window::CloseAction;
    use std::sync::atomic::{AtomicUsize, Ordering};
    use std::sync::Arc;
    use tokio::sync::oneshot;

    #[tokio::test]
    async fn reload_during_update_blocks_maintenance_and_second_install_and_deduplicates_version() {
        let state = MainWindowState::default();
        let boot_a = state.begin_document(1).expect("doc A registered");
        let install_count = Arc::new(AtomicUsize::new(0));

        let (entered_tx, entered_rx) = oneshot::channel::<()>();
        let (finish_tx, finish_rx) = oneshot::channel::<Result<(), String>>();
        let state_for_task = state.clone();
        let count_for_task = Arc::clone(&install_count);

        let install_task = tokio::spawn(async move {
            run_guarded_update_install(
                &state_for_task,
                1,
                boot_a.document_id,
                "7.2.0",
                false,
                || async move {
                    count_for_task.fetch_add(1, Ordering::SeqCst);
                    let _ = entered_tx.send(());
                    finish_rx.await.unwrap()
                },
            )
            .await
        });

        entered_rx.await.expect("download started");

        // Reload advances to doc B (evicting doc A UI leases).
        state.on_top_level_page_load_started();
        let boot_b = state.begin_document(1).expect("doc B registered");
        assert_ne!(boot_b.document_id, boot_a.document_id);
        let UpdaterInstallSnapshot::Running {
            install_id: first_id,
            version: ref running_version,
        } = boot_b.updater_install
        else {
            panic!("expected Running updater install snapshot");
        };
        assert_eq!(running_version, "7.2.0");

        // Bidirectional exclusion: doc B cannot start maintenance or acquire keep-mounted leases
        // while the Windows/macOS updater is installing in the background.
        assert!(state.try_acquire_native_operation().is_err());
        assert!(state.acquire_frontend_lease(1, boot_b.document_id).is_err());

        // Even with stream stopped and zero UI leases, closing MUST hide instead of ExitApp.
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::HideToTray
        );

        // A second install attempt from doc B is rejected while the first install is in flight.
        let duplicate =
            run_guarded_update_install(&state, 1, boot_b.document_id, "7.2.0", false, || async {
                install_count.fetch_add(1, Ordering::SeqCst);
                Ok(())
            })
            .await;
        assert!(matches!(duplicate, GuardedInstallResult::Rejected(_)));

        // Finishing the download atomically commits Succeeded + 7.2.0 before returning.
        finish_tx.send(Ok(())).unwrap();
        assert!(matches!(
            install_task.await.unwrap(),
            GuardedInstallResult::Installed { install_id } if install_id == first_id
        ));

        let post = state.begin_document(1).expect("post-install boot state");
        assert_eq!(
            post.updater_install,
            UpdaterInstallSnapshot::Succeeded {
                install_id: first_id,
                version: "7.2.0".to_string(),
            }
        );
        assert!(post.skip_startup_update_check);
        assert_eq!(post.installed_update_version.as_deref(), Some("7.2.0"));

        // Admission deduplicates under lock and returns AlreadyInstalled without re-installing.
        let second =
            run_guarded_update_install(&state, 1, boot_b.document_id, "7.2.0", false, || async {
                install_count.fetch_add(1, Ordering::SeqCst);
                Ok(())
            })
            .await;
        assert!(matches!(second, GuardedInstallResult::AlreadyInstalled));
        assert_eq!(install_count.load(Ordering::SeqCst), 1);

        // Subsequent newer version 7.3.0 failing records Failed with its own install_id
        // without mistaking previously installed 7.2.0 as success.
        let failed_newer =
            run_guarded_update_install(&state, 1, boot_b.document_id, "7.3.0", false, || async {
                Err("signature mismatch".to_string())
            })
            .await;
        let GuardedInstallResult::Failed {
            install_id: second_id,
            diagnostic,
        } = failed_newer
        else {
            panic!("expected Failed for 7.3.0");
        };
        assert_ne!(second_id, first_id);
        assert_eq!(diagnostic, "signature mismatch");
        assert_eq!(
            serde_json::to_value(InstallAppUpdateResult::Failed {
                install_id: second_id,
                diagnostic: diagnostic.clone(),
            })
            .unwrap(),
            serde_json::json!({
                "outcome": "failed",
                "installId": second_id,
                "diagnostic": "signature mismatch",
            })
        );
        assert_eq!(
            state.updater_install_snapshot(),
            UpdaterInstallSnapshot::Failed {
                install_id: second_id,
                version: "7.3.0".to_string(),
                diagnostic: "signature mismatch".to_string(),
            }
        );
        assert_eq!(state.installed_update_version().as_deref(), Some("7.2.0"));

        // Acknowledging the terminal install_id transitions future boot reads back to Idle,
        // while acknowledging a wrong/stale ID is ignored.
        assert!(!state.acknowledge_updater_install(first_id));
        assert!(state.acknowledge_updater_install(second_id));
        assert_eq!(
            state.updater_install_snapshot(),
            UpdaterInstallSnapshot::Idle
        );
        assert_eq!(
            state.begin_document(1).unwrap().updater_install,
            UpdaterInstallSnapshot::Idle
        );

        // Maintenance is allowed again once updater finishes, and close with stream stopped exits.
        drop(
            state
                .try_acquire_native_operation()
                .expect("maintenance allowed"),
        );
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::ExitApp
        );
    }

    #[tokio::test]
    async fn maintenance_in_flight_blocks_starting_an_update_install() {
        let state = MainWindowState::default();
        let boot = state.begin_document(1).unwrap();

        let guard = state.try_acquire_native_operation().unwrap();
        assert!(state
            .try_start_updater_install(1, boot.document_id, "7.2.0", false)
            .is_err());
        drop(guard);

        assert!(state
            .try_start_updater_install(1, boot.document_id, "7.2.0", true)
            .is_err());

        assert!(matches!(
            state.try_start_updater_install(1, boot.document_id, "7.2.0", false),
            Ok(UpdaterInstallStart::Started(_))
        ));
    }

    #[test]
    fn stale_check_returning_after_doc_b_stores_handle_never_clears_doc_b() {
        let state = MainWindowState::default();
        let mut slot = PendingSlot::<&'static str>::default();

        let boot_a = state.begin_document(1).unwrap();
        // Reload switches to doc B, and doc B stores its valid pending handle.
        state.on_top_level_page_load_started();
        let boot_b = state.begin_document(1).unwrap();
        let id_b = slot
            .store_if_active(&state, 1, boot_b.document_id, "7.3.0".to_string(), "pkg_b")
            .expect("doc B handle stored");
        assert_eq!(slot.len(), 1);

        // Late check from stale doc A returns and calls store_if_active + clear_if_owner:
        // it must be dropped WITHOUT disturbing doc B's valid handle!
        assert!(slot
            .store_if_active(&state, 1, boot_a.document_id, "7.2.0".to_string(), "pkg_a")
            .is_none());
        slot.clear_if_owner(1, boot_a.document_id);
        assert_eq!(slot.len(), 1);
        assert_eq!(
            slot.take(id_b, 1, boot_b.document_id),
            Some(("7.3.0".to_string(), "pkg_b"))
        );

        // Repeated checks on active doc stay bounded at 1, and destroy rejects stale docs.
        let id1 = slot
            .store_if_active(&state, 1, boot_b.document_id, "7.3.0".to_string(), "pkg1")
            .unwrap();
        let id2 = slot
            .store_if_active(&state, 1, boot_b.document_id, "7.3.0".to_string(), "pkg2")
            .unwrap();
        assert_ne!(id1, id2);
        assert_eq!(slot.len(), 1);
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        let _ = state.on_destroyed();
        slot.clear();
        assert_eq!(slot.len(), 0);
        assert!(slot
            .store_if_active(&state, 1, boot_b.document_id, "7.3.0".to_string(), "late")
            .is_none());
    }
}

use serde::Serialize;
use std::future::Future;
use std::sync::Mutex;
use tauri::Emitter;
#[cfg(not(any(target_os = "android", target_os = "ios")))]
use tauri_plugin_updater::{Update, UpdaterExt};

use crate::main_window::{MainWindowState, UpdaterInstallStart, MAIN_WINDOW_LABEL};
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

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, specta::Type)]
#[serde(rename_all = "snake_case")]
pub enum InstallAppUpdateOutcome {
    Installed,
    AlreadyInstalled,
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
        version: String,
    },
    Failed {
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
    fn store(&mut self, generation: u64, document_id: u64, version: String, value: T) -> u64 {
        self.next_id += 1;
        let handle_id = self.next_id;
        self.current = Some(PendingEntry {
            handle_id,
            generation,
            document_id,
            version,
            value,
        });
        handle_id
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
        let mut slot = self.pending.lock().expect("app updater state poisoned");
        if !window_state.is_active_document(generation, document_id) {
            slot.clear();
            return None;
        }
        Some(slot.store(generation, document_id, version, update))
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

pub(crate) async fn run_guarded_update_install<F, Fut>(
    window_state: &MainWindowState,
    generation: u64,
    document_id: u64,
    version: &str,
    maintenance_busy: bool,
    install: F,
) -> Result<InstallAppUpdateOutcome, String>
where
    F: FnOnce() -> Fut,
    Fut: Future<Output = Result<(), String>>,
{
    let _guard = match window_state.try_start_updater_install(
        generation,
        document_id,
        version,
        maintenance_busy,
    )? {
        UpdaterInstallStart::AlreadyInstalled => {
            return Ok(InstallAppUpdateOutcome::AlreadyInstalled);
        }
        UpdaterInstallStart::Started(guard) => guard,
    };
    install().await?;
    window_state.record_installed_update(version);
    Ok(InstallAppUpdateOutcome::Installed)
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
            return Ok(None);
        }
        let updater = app
            .updater()
            .map_err(|error| format!("failed to initialize updater: {error}"))?;
        let Some(update) = updater.check().await.map_err(|error| error.to_string())? else {
            return Ok(None);
        };
        if !window_state.is_active_document(generation, document_id) {
            return Ok(None);
        }
        let version = update.version.clone();
        let body = update.body.clone();
        let raw_json = serde_json::to_string(&update.raw_json).unwrap_or_else(|_| "{}".to_string());
        let already_installed =
            window_state.installed_update_version().as_deref() == Some(version.as_str());
        let handle_id = if already_installed {
            updater_state.clear_pending();
            0
        } else {
            let Some(id) = updater_state.store_if_active(
                window_state.inner(),
                generation,
                document_id,
                version.clone(),
                update,
            ) else {
                return Ok(None);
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
) -> Result<InstallAppUpdateOutcome, String> {
    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    {
        let Some(version) = updater_state.peek_version(handle_id, generation, document_id) else {
            return Err("update handle is unavailable or already consumed".to_string());
        };
        let app_for_download = app.clone();
        let updater_ref = updater_state.inner();
        let version_for_failure = version.clone();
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
                let result = update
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
                    .map_err(|error| error.to_string());
                if let Err(diagnostic) = &result {
                    let _ = app_for_download.emit_to(
                        MAIN_WINDOW_LABEL,
                        UPDATER_PROGRESS_EVENT,
                        AppUpdateProgressPayload {
                            handle_id,
                            event: AppUpdateProgressEvent::Failed {
                                version: version_for_failure,
                                diagnostic: diagnostic.clone(),
                            },
                        },
                    );
                }
                result
            },
        )
        .await?;

        match outcome {
            InstallAppUpdateOutcome::AlreadyInstalled => {
                updater_state.dismiss(handle_id);
                Ok(InstallAppUpdateOutcome::AlreadyInstalled)
            }
            InstallAppUpdateOutcome::Installed => {
                let _ = app.emit_to(
                    MAIN_WINDOW_LABEL,
                    UPDATER_PROGRESS_EVENT,
                    AppUpdateProgressPayload {
                        handle_id,
                        event: AppUpdateProgressEvent::Completed { version },
                    },
                );
                Ok(InstallAppUpdateOutcome::Installed)
            }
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
        assert!(boot_b.updater_in_progress);
        assert_eq!(boot_b.updater_installing_version.as_deref(), Some("7.2.0"));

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
        assert!(duplicate.is_err());

        // Finishing the download records 7.2.0 in Rust even though doc A is gone.
        finish_tx.send(Ok(())).unwrap();
        assert_eq!(
            install_task.await.unwrap().expect("install completed"),
            InstallAppUpdateOutcome::Installed
        );

        let post = state.begin_document(1).expect("post-install boot state");
        assert!(!post.updater_in_progress);
        assert!(post.updater_installing_version.is_none());
        assert!(post.skip_startup_update_check);
        assert_eq!(post.installed_update_version.as_deref(), Some("7.2.0"));

        // Even if doc B had a stale handle for 7.2.0 checked earlier, admission deduplicates
        // under lock and returns AlreadyInstalled without downloading/installing a second time.
        let second =
            run_guarded_update_install(&state, 1, boot_b.document_id, "7.2.0", false, || async {
                install_count.fetch_add(1, Ordering::SeqCst);
                Ok(())
            })
            .await
            .expect("already-installed deduplication");
        assert_eq!(second, InstallAppUpdateOutcome::AlreadyInstalled);
        assert_eq!(install_count.load(Ordering::SeqCst), 1);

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

        // Native operation guard blocks updater start.
        let guard = state.try_acquire_native_operation().unwrap();
        assert!(state
            .try_start_updater_install(1, boot.document_id, "7.2.0", false)
            .is_err());
        drop(guard);

        // External DataMaintenanceLock busy flag also blocks updater start.
        assert!(state
            .try_start_updater_install(1, boot.document_id, "7.2.0", true)
            .is_err());

        // Once maintenance is clear, updater start succeeds.
        assert!(matches!(
            state.try_start_updater_install(1, boot.document_id, "7.2.0", false),
            Ok(UpdaterInstallStart::Started(_))
        ));
    }

    #[test]
    fn pending_slot_is_bounded_across_tray_cycles_and_drops_late_checks() {
        let state = MainWindowState::default();
        let mut slot = PendingSlot::<&'static str>::default();

        let boot1 = state.begin_document(1).unwrap();
        let id1 = slot.store(1, boot1.document_id, "7.2.0".to_string(), "pkg1");
        assert_eq!(slot.len(), 1);
        // Repeated check replaces previous handle rather than growing unboundedly.
        let id2 = slot.store(1, boot1.document_id, "7.2.0".to_string(), "pkg2");
        assert_ne!(id1, id2);
        assert_eq!(slot.len(), 1);
        assert!(slot.peek_version(id1, 1, boot1.document_id).is_none());
        assert_eq!(
            slot.peek_version(id2, 1, boot1.document_id).as_deref(),
            Some("7.2.0")
        );

        // Reload or tray destroy clears pending handle and rejects late check from old doc.
        state.on_top_level_page_load_started();
        slot.clear();
        assert_eq!(slot.len(), 0);
        assert!(!state.is_active_document(1, boot1.document_id));

        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        let _ = state.on_destroyed();
        slot.clear();
        assert_eq!(slot.len(), 0);
        assert!(!state.is_active_document(1, boot1.document_id));
    }
}

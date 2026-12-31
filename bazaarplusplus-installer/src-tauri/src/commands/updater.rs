use serde::Serialize;
use std::collections::HashMap;
use std::future::Future;
use std::sync::Mutex;
use tauri::Emitter;
#[cfg(not(any(target_os = "android", target_os = "ios")))]
use tauri_plugin_updater::{Update, UpdaterExt};

use crate::main_window::{MainWindowState, MAIN_WINDOW_LABEL};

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
}

#[derive(Default)]
pub struct AppUpdaterState {
    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    pending: Mutex<PendingUpdates>,
}

#[cfg(not(any(target_os = "android", target_os = "ios")))]
#[derive(Default)]
struct PendingUpdates {
    next_id: u64,
    handles: HashMap<u64, Update>,
}

#[cfg(not(any(target_os = "android", target_os = "ios")))]
impl AppUpdaterState {
    fn store(&self, update: Update) -> u64 {
        let mut pending = self.pending.lock().expect("app updater state poisoned");
        pending.next_id += 1;
        let id = pending.next_id;
        pending.handles.insert(id, update);
        id
    }

    fn take(&self, handle_id: u64) -> Option<Update> {
        let mut pending = self.pending.lock().expect("app updater state poisoned");
        pending.handles.remove(&handle_id)
    }

    fn dismiss(&self, handle_id: u64) {
        let mut pending = self.pending.lock().expect("app updater state poisoned");
        pending.handles.remove(&handle_id);
    }
}

pub(crate) async fn run_guarded_update_install<F, Fut>(
    window_state: &MainWindowState,
    generation: u64,
    document_id: u64,
    version: &str,
    install: F,
) -> Result<(), String>
where
    F: FnOnce() -> Fut,
    Fut: Future<Output = Result<(), String>>,
{
    // Atomically checks window/document admission + single-flight and keeps a
    // native operation guard alive for the entire download+install, even if the
    // WebView reloads mid-flight.
    let _guard = window_state.try_start_updater_install(generation, document_id)?;
    install().await?;
    window_state.record_installed_update(version);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub async fn check_app_update(
    app: tauri::AppHandle,
    window_state: tauri::State<'_, MainWindowState>,
    updater_state: tauri::State<'_, AppUpdaterState>,
) -> Result<Option<AvailableAppUpdate>, String> {
    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    {
        let updater = app
            .updater()
            .map_err(|error| format!("failed to initialize updater: {error}"))?;
        let Some(update) = updater.check().await.map_err(|error| error.to_string())? else {
            return Ok(None);
        };
        let version = update.version.clone();
        let body = update.body.clone();
        let raw_json = serde_json::to_string(&update.raw_json).unwrap_or_else(|_| "{}".to_string());
        let already_installed =
            window_state.installed_update_version().as_deref() == Some(version.as_str());
        let handle_id = if already_installed {
            0
        } else {
            updater_state.store(update)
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
        let _ = (app, window_state, updater_state);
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
    generation: u64,
    document_id: u64,
    handle_id: u64,
) -> Result<(), String> {
    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    {
        let Some(update) = updater_state.take(handle_id) else {
            return Err("update handle is unavailable or already consumed".to_string());
        };
        let version = update.version.clone();
        run_guarded_update_install(
            window_state.inner(),
            generation,
            document_id,
            &version,
            move || async move {
                let mut first_chunk = true;
                update
                    .download_and_install(
                        |chunk_length, content_length| {
                            if first_chunk {
                                first_chunk = false;
                                let _ = app.emit_to(
                                    MAIN_WINDOW_LABEL,
                                    UPDATER_PROGRESS_EVENT,
                                    AppUpdateProgressPayload {
                                        handle_id,
                                        event: AppUpdateProgressEvent::Started { content_length },
                                    },
                                );
                            }
                            let _ = app.emit_to(
                                MAIN_WINDOW_LABEL,
                                UPDATER_PROGRESS_EVENT,
                                AppUpdateProgressPayload {
                                    handle_id,
                                    event: AppUpdateProgressEvent::Progress { chunk_length },
                                },
                            );
                        },
                        || {
                            let _ = app.emit_to(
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
        .await
    }
    #[cfg(any(target_os = "android", target_os = "ios"))]
    {
        let _ = (
            app,
            window_state,
            updater_state,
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
    use tokio::sync::oneshot;

    #[tokio::test]
    async fn reload_during_update_keeps_native_guard_blocks_second_install_and_records_version() {
        let state = MainWindowState::default();
        let boot_a = state.begin_document(1).expect("doc A registered");

        let (entered_tx, entered_rx) = oneshot::channel::<()>();
        let (finish_tx, finish_rx) = oneshot::channel::<Result<(), String>>();
        let state_for_task = state.clone();

        let install_task = tokio::spawn(async move {
            run_guarded_update_install(&state_for_task, 1, boot_a.document_id, "7.2.0", || async {
                let _ = entered_tx.send(());
                finish_rx.await.unwrap()
            })
            .await
        });

        entered_rx.await.expect("download started");

        // Reload advances to doc B (evicting all doc A UI leases).
        state.on_top_level_page_load_started();
        let boot_b = state.begin_document(1).expect("doc B registered");
        assert_ne!(boot_b.document_id, boot_a.document_id);
        assert!(boot_b.updater_in_progress);

        // Even with stream stopped and zero UI leases, closing MUST hide instead of ExitApp.
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::HideToTray
        );

        // A second install attempt from doc B is rejected while the first install is in flight.
        let duplicate =
            run_guarded_update_install(&state, 1, boot_b.document_id, "7.2.0", || async { Ok(()) })
                .await;
        assert!(duplicate.is_err());

        // Finishing the download records 7.2.0 in Rust even though doc A is gone.
        finish_tx.send(Ok(())).unwrap();
        install_task.await.unwrap().expect("install completed");

        let post = state.begin_document(1).expect("post-install boot state");
        assert!(!post.updater_in_progress);
        assert!(post.skip_startup_update_check);
        assert_eq!(post.installed_update_version.as_deref(), Some("7.2.0"));

        // After install completes with no active UI lease and stream stopped, close exits cleanly.
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::ExitApp
        );
    }
}

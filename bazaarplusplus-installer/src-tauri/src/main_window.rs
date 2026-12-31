use std::sync::{
    atomic::{AtomicBool, Ordering},
    Arc, Mutex,
};
use std::time::Duration;
use tauri::{Emitter, Manager};
#[cfg(target_os = "windows")]
use tauri::{LogicalSize, PhysicalSize};

pub(crate) const MAIN_WINDOW_LABEL: &str = "main";

/// A WebView hidden to the tray may not emit `visibilitychange`, so polling needs the native event.
pub(crate) const HIDDEN_EVENT: &str = "main-window-hidden";

const MAX_RESTORE_ROUTE_LEN: usize = 512;

/// Bounded retry backoff when WebView2 is still releasing its data-directory lock after a rapid close.
const RECREATE_RETRY_DELAYS_MS: [u64; 3] = [150, 300, 600];

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum CloseDisposition {
    ExitApp,
    HideToTray,
    DestroyToTray,
}

pub(crate) fn close_disposition(stream_running: bool, keep_mounted: bool) -> CloseDisposition {
    if !stream_running {
        CloseDisposition::ExitApp
    } else if keep_mounted {
        CloseDisposition::HideToTray
    } else {
        CloseDisposition::DestroyToTray
    }
}

pub(crate) fn sanitize_restore_route(route: &str) -> String {
    if !route.starts_with('/')
        || route.starts_with("//")
        || route.len() > MAX_RESTORE_ROUTE_LEN
        || route.chars().any(char::is_control)
    {
        return "/".to_string();
    }
    route.to_string()
}

pub(crate) fn recreation_init_script(route: &str) -> String {
    let sanitized = sanitize_restore_route(route);
    let encoded_route = serde_json::to_string(&sanitized).unwrap_or_else(|_| "\"/\"".to_string());
    let safe_route = encoded_route.replace("</", "<\\/");
    format!(
        "if (window === window.top) {{ window.__BPP_SKIP_STARTUP_UPDATE_CHECK__ = true; window.__BPP_RESTORE_ROUTE__ = {safe_route}; }}"
    )
}

#[derive(Clone)]
pub(crate) struct MainWindowState {
    suppress_next_implicit_exit: Arc<AtomicBool>,
    quitting: Arc<AtomicBool>,
    creating: Arc<AtomicBool>,
    frontend_keep_mounted: Arc<AtomicBool>,
    last_route: Arc<Mutex<String>>,
}

impl Default for MainWindowState {
    fn default() -> Self {
        Self {
            suppress_next_implicit_exit: Arc::new(AtomicBool::new(false)),
            quitting: Arc::new(AtomicBool::new(false)),
            creating: Arc::new(AtomicBool::new(false)),
            frontend_keep_mounted: Arc::new(AtomicBool::new(false)),
            last_route: Arc::new(Mutex::new("/".to_string())),
        }
    }
}

pub(crate) struct CreationGuard {
    creating: Arc<AtomicBool>,
}

impl Drop for CreationGuard {
    fn drop(&mut self) {
        self.creating.store(false, Ordering::Release);
    }
}

impl MainWindowState {
    pub(crate) fn sync_frontend_state(&self, route: &str, keep_mounted: bool) {
        self.frontend_keep_mounted
            .store(keep_mounted, Ordering::Release);
        *self.last_route.lock().expect("main window route poisoned") =
            sanitize_restore_route(route);
    }

    pub(crate) fn last_route(&self) -> String {
        self.last_route
            .lock()
            .expect("main window route poisoned")
            .clone()
    }

    pub(crate) fn keep_mounted(&self, maintenance_busy: bool) -> bool {
        maintenance_busy || self.frontend_keep_mounted.load(Ordering::Acquire)
    }

    pub(crate) fn on_destroyed(&self) {
        self.frontend_keep_mounted.store(false, Ordering::Release);
    }

    pub(crate) fn arm_tray_exit_suppression(&self) {
        self.suppress_next_implicit_exit
            .store(true, Ordering::Release);
    }

    pub(crate) fn clear_tray_exit_suppression(&self) {
        self.suppress_next_implicit_exit
            .store(false, Ordering::Release);
    }

    pub(crate) fn mark_quitting(&self) {
        self.quitting.store(true, Ordering::Release);
        self.suppress_next_implicit_exit
            .store(false, Ordering::Release);
    }

    pub(crate) fn is_quitting(&self) -> bool {
        self.quitting.load(Ordering::Acquire)
    }

    /// Prevent only the implicit `ExitRequested { code: None }` raised right after
    /// destroying the main window to enter the tray; explicit quits and macOS Cmd+Q still exit.
    pub(crate) fn should_prevent_exit(&self, code: Option<i32>) -> bool {
        if code.is_some() || self.is_quitting() {
            self.suppress_next_implicit_exit
                .store(false, Ordering::Release);
            return false;
        }
        self.suppress_next_implicit_exit
            .swap(false, Ordering::AcqRel)
    }

    pub(crate) fn try_begin_create(&self) -> Option<CreationGuard> {
        if self.is_quitting() {
            return None;
        }
        self.creating
            .compare_exchange(false, true, Ordering::AcqRel, Ordering::Acquire)
            .ok()
            .map(|_| CreationGuard {
                creating: Arc::clone(&self.creating),
            })
    }
}

#[tauri::command]
#[specta::specta]
pub async fn sync_main_window_state(
    state: tauri::State<'_, MainWindowState>,
    route: String,
    keep_mounted: bool,
) -> Result<(), String> {
    state.sync_frontend_state(&route, keep_mounted);
    Ok(())
}

pub(crate) fn hide_to_tray(window: &tauri::Window) {
    if let Err(error) = window.hide() {
        eprintln!("failed to hide the main window: {error}");
        return;
    }
    if let Err(error) = window.emit(HIDDEN_EVENT, ()) {
        eprintln!("failed to announce the hidden main window: {error}");
    }
}

pub(crate) fn handle_close_requested(window: &tauri::Window, api: &tauri::CloseRequestApi) {
    let stream_running = window
        .state::<crate::stream::runtime::StreamRuntime>()
        .snapshot()
        .running;
    let maintenance_busy = window
        .state::<crate::services::data_maintenance::DataMaintenanceLock>()
        .is_busy();
    let window_state = window.state::<MainWindowState>();
    let keep_mounted = window_state.keep_mounted(maintenance_busy);

    match close_disposition(stream_running, keep_mounted) {
        CloseDisposition::ExitApp => {}
        CloseDisposition::HideToTray => {
            api.prevent_close();
            hide_to_tray(window);
        }
        CloseDisposition::DestroyToTray => {
            window_state.arm_tray_exit_suppression();
        }
    }
}

#[cfg(target_os = "windows")]
const MAIN_WINDOW_MIN_WIDTH: f64 = 900.0;
#[cfg(target_os = "windows")]
const MAIN_WINDOW_MIN_HEIGHT: f64 = 600.0;

#[cfg(target_os = "windows")]
fn should_enforce_minimum_size(is_minimized: bool, is_maximized: bool) -> bool {
    // Reapplying a Windows size constraint mutates the inner size and restores
    // a maximized window. Only correct ordinary, restored windows here.
    !is_minimized && !is_maximized
}

#[cfg(target_os = "windows")]
fn corrected_main_window_size(
    current: PhysicalSize<u32>,
    scale_factor: f64,
) -> Option<LogicalSize<f64>> {
    let logical = current.to_logical::<f64>(scale_factor);
    let corrected = LogicalSize::new(
        logical.width.max(MAIN_WINDOW_MIN_WIDTH),
        logical.height.max(MAIN_WINDOW_MIN_HEIGHT),
    );

    (corrected != logical).then_some(corrected)
}

#[cfg(target_os = "windows")]
pub(crate) fn enforce_minimum_size(window: &tauri::WebviewWindow) -> tauri::Result<()> {
    if !should_enforce_minimum_size(window.is_minimized()?, window.is_maximized()?) {
        return Ok(());
    }

    window.set_min_size(Some(LogicalSize::new(
        MAIN_WINDOW_MIN_WIDTH,
        MAIN_WINDOW_MIN_HEIGHT,
    )))?;

    if let Some(corrected) =
        corrected_main_window_size(window.inner_size()?, window.scale_factor()?)
    {
        window.set_size(corrected)?;
    }

    Ok(())
}

pub(crate) fn configure_main_window(window: &tauri::WebviewWindow) -> tauri::Result<()> {
    #[cfg(target_os = "windows")]
    {
        window.set_decorations(false)?;
        enforce_minimum_size(window)?;

        // Native Windows resize and restore events can bypass the WebView's configured minimum.
        let size_window = window.clone();
        window.on_window_event(move |event| {
            if matches!(event, tauri::WindowEvent::Resized(_)) {
                if let Err(error) = enforce_minimum_size(&size_window) {
                    eprintln!("failed to enforce the Windows window minimum: {error}");
                }
            }
        });
    }
    #[cfg(not(target_os = "windows"))]
    let _ = window;

    Ok(())
}

fn present_existing_window(window: &tauri::WebviewWindow) {
    if let Err(error) = window.show() {
        eprintln!("failed to show the main window: {error}");
    }
    if window.is_minimized().unwrap_or(false) {
        if let Err(error) = window.unminimize() {
            eprintln!("failed to unminimize the main window: {error}");
        }
    }
    if let Err(error) = window.set_focus() {
        eprintln!("failed to focus the main window: {error}");
    }
}

fn recreate_main_window(app: &tauri::AppHandle, state: &MainWindowState) {
    let Some(config) = app
        .config()
        .app
        .windows
        .iter()
        .find(|window| window.label == MAIN_WINDOW_LABEL)
        .or_else(|| app.config().app.windows.first())
        .cloned()
    else {
        eprintln!("failed to recreate the main window: window config is unavailable");
        return;
    };

    let init_script = recreation_init_script(&state.last_route());
    for attempt in 0..=RECREATE_RETRY_DELAYS_MS.len() {
        if state.is_quitting() {
            return;
        }
        if let Some(existing) = app.get_webview_window(MAIN_WINDOW_LABEL) {
            present_existing_window(&existing);
            return;
        }

        let built = tauri::WebviewWindowBuilder::from_config(app, &config)
            .and_then(|builder| builder.initialization_script(&init_script).build());
        match built {
            Ok(window) => {
                state.clear_tray_exit_suppression();
                if let Err(error) = configure_main_window(&window) {
                    eprintln!("failed to configure the recreated main window: {error}");
                }
                present_existing_window(&window);
                return;
            }
            Err(error) => {
                if let Some(&delay_ms) = RECREATE_RETRY_DELAYS_MS.get(attempt) {
                    std::thread::sleep(Duration::from_millis(delay_ms));
                } else {
                    eprintln!("failed to recreate the main window: {error}");
                }
            }
        }
    }
}

pub(crate) fn restore(app: &tauri::AppHandle) {
    if let Some(window) = app.get_webview_window(MAIN_WINDOW_LABEL) {
        present_existing_window(&window);
        return;
    }

    let state = app.state::<MainWindowState>().inner().clone();
    let Some(guard) = state.try_begin_create() else {
        return;
    };

    let app_handle = app.clone();
    // Creating a WebView2 window synchronously inside a Windows event or tray
    // callback deadlocks the event loop (wry#583).
    tauri::async_runtime::spawn_blocking(move || {
        let _guard = guard;
        recreate_main_window(&app_handle, &state);
    });
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn close_disposition_destroys_to_tray_only_when_streaming_and_unblocked() {
        assert_eq!(close_disposition(false, false), CloseDisposition::ExitApp);
        assert_eq!(close_disposition(false, true), CloseDisposition::ExitApp);
        assert_eq!(close_disposition(true, true), CloseDisposition::HideToTray);
        assert_eq!(
            close_disposition(true, false),
            CloseDisposition::DestroyToTray
        );
    }

    #[test]
    fn exit_suppression_is_one_shot_and_never_blocks_explicit_or_quitting_exits() {
        let state = MainWindowState::default();
        assert!(!state.should_prevent_exit(None));

        state.arm_tray_exit_suppression();
        assert!(state.should_prevent_exit(None));
        // A later implicit exit (for example macOS Cmd+Q while in tray) must proceed.
        assert!(!state.should_prevent_exit(None));

        state.arm_tray_exit_suppression();
        assert!(!state.should_prevent_exit(Some(0)));
        assert!(!state.should_prevent_exit(None));

        state.arm_tray_exit_suppression();
        state.mark_quitting();
        assert!(!state.should_prevent_exit(None));
    }

    #[test]
    fn creation_guard_enforces_single_flight_and_blocks_during_quit() {
        let state = MainWindowState::default();
        let first = state.try_begin_create();
        assert!(first.is_some());
        assert!(state.try_begin_create().is_none());

        drop(first);
        let second = state.try_begin_create();
        assert!(second.is_some());
        drop(second);

        state.mark_quitting();
        assert!(state.try_begin_create().is_none());
    }

    #[test]
    fn destroy_clears_keep_mounted_but_retains_last_route() {
        let state = MainWindowState::default();
        state.sync_frontend_state("/history/run-42?tab=battles", true);
        assert!(state.keep_mounted(false));
        assert_eq!(state.last_route(), "/history/run-42?tab=battles");

        state.on_destroyed();
        assert!(!state.keep_mounted(false));
        assert!(state.keep_mounted(true));
        assert_eq!(state.last_route(), "/history/run-42?tab=battles");
    }

    #[test]
    fn sanitize_restore_route_accepts_relative_routes_and_rejects_unsafe_values() {
        assert_eq!(sanitize_restore_route("/"), "/");
        assert_eq!(sanitize_restore_route("/stream"), "/stream");
        assert_eq!(
            sanitize_restore_route("/history?hero=Mak&result=win#top"),
            "/history?hero=Mak&result=win#top"
        );
        assert_eq!(sanitize_restore_route(""), "/");
        assert_eq!(sanitize_restore_route("stream"), "/");
        assert_eq!(sanitize_restore_route("//evil.example/x"), "/");
        assert_eq!(sanitize_restore_route("https://evil.example/x"), "/");
        assert_eq!(sanitize_restore_route("/stream\nwindow.x=1"), "/");
        let overlong = format!("/{}", "a".repeat(MAX_RESTORE_ROUTE_LEN));
        assert_eq!(sanitize_restore_route(&overlong), "/");
    }

    #[test]
    fn recreation_init_script_safely_encodes_route_and_guards_top_frame() {
        let script = recreation_init_script("/history/\"a\"</script>");
        assert!(script.starts_with("if (window === window.top) {"));
        assert!(script.contains("window.__BPP_SKIP_STARTUP_UPDATE_CHECK__ = true;"));
        assert!(!script.contains("</script>"));
        assert!(script.contains("<\\/script>"));
    }
}

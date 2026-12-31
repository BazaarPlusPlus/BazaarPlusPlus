use serde::Serialize;
use std::collections::HashMap;
use std::sync::{Arc, Mutex};
use std::time::Duration;
use tauri::{Emitter, Manager};
#[cfg(target_os = "windows")]
use tauri::{LogicalSize, PhysicalSize};

pub(crate) const MAIN_WINDOW_LABEL: &str = "main";

/// A WebView hidden to the tray may not emit `visibilitychange`, so polling needs the native event.
pub(crate) const HIDDEN_EVENT: &str = "main-window-hidden";

const MAX_RESTORE_ROUTE_LEN: usize = 512;
const MAX_HISTORY_SEARCH_LEN: usize = 512;

/// Bounded retry backoff when WebView2 is still releasing its data-directory lock after a rapid close.
const RECREATE_RETRY_DELAYS_MS: [u64; 3] = [150, 300, 600];

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum CloseDisposition {
    ExitApp,
    HideToTray,
    DestroyToTray,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct CloseContext {
    pub(crate) stream_running: bool,
    pub(crate) keep_mounted: bool,
    pub(crate) preserve_window_state: bool,
}

pub(crate) fn close_disposition(context: CloseContext) -> CloseDisposition {
    // Uninterruptible operations (updates, install/reset/cleanup) must not be
    // killed by a normal window close even when maintenance temporarily stopped
    // the overlay HTTP server.
    if context.keep_mounted {
        CloseDisposition::HideToTray
    } else if !context.stream_running {
        CloseDisposition::ExitApp
    } else if context.preserve_window_state {
        // Fullscreen and minimized-from-taskbar states are outside
        // `tauri-plugin-window-state`'s persisted flags; keep the native window.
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

pub(crate) fn sanitize_history_search(search: Option<&str>) -> Option<String> {
    let raw = search?;
    if raw.is_empty() || raw.len() > MAX_HISTORY_SEARCH_LEN || raw.chars().any(char::is_control) {
        return None;
    }
    Some(raw.to_string())
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct RecreateLaunchState {
    pub(crate) route: String,
    pub(crate) history_search: Option<String>,
    pub(crate) skip_startup_update_check: bool,
    pub(crate) stream_read_only_on_mount: bool,
}

pub(crate) fn recreation_init_script(generation: u64, launch: &RecreateLaunchState) -> String {
    let sanitized = RecreateLaunchState {
        route: sanitize_restore_route(&launch.route),
        history_search: sanitize_history_search(launch.history_search.as_deref()),
        skip_startup_update_check: launch.skip_startup_update_check,
        stream_read_only_on_mount: launch.stream_read_only_on_mount,
    };
    let encoded_state = serde_json::to_string(&sanitized).unwrap_or_else(|_| {
        "{\"route\":\"/\",\"historySearch\":null,\"skipStartupUpdateCheck\":false,\"streamReadOnlyOnMount\":false}"
            .to_string()
    });
    let safe_state = encoded_state.replace("</", "<\\/");
    let consumed_key = format!("__bpp_tray_restore_consumed_{generation}");
    format!(
        "if (window === window.top) {{ \
         window.__BPP_WINDOW_GENERATION__ = {generation}; \
         try {{ \
           if (!window.sessionStorage.getItem(\"{consumed_key}\")) {{ \
             window.sessionStorage.setItem(\"{consumed_key}\", \"1\"); \
             window.__BPP_RESTORE_STATE__ = {safe_state}; \
           }} \
         }} catch (_e) {{ \
           window.__BPP_RESTORE_STATE__ = {safe_state}; \
         }} \
         }}"
    )
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum WindowPhase {
    Ready {
        generation: u64,
    },
    Closing {
        generation: u64,
        restore_pending: bool,
    },
    Closed,
    Creating {
        generation: u64,
    },
}

#[derive(Clone, Debug, PartialEq, Eq)]
enum RestorePlan {
    None,
    FocusExisting,
    Create {
        generation: u64,
        launch: RecreateLaunchState,
    },
}

struct MainWindowInner {
    phase: WindowPhase,
    next_generation: u64,
    suppress_exit_for_generation: Option<u64>,
    quitting: bool,
    active_native_ops: usize,
    next_lease_id: u64,
    frontend_leases: HashMap<u64, u64>,
    last_route: String,
    last_history_search: Option<String>,
    last_route_seq_by_gen: HashMap<u64, u64>,
    startup_update_check_settled: bool,
}

impl Default for MainWindowInner {
    fn default() -> Self {
        Self {
            phase: WindowPhase::Ready { generation: 1 },
            next_generation: 2,
            suppress_exit_for_generation: None,
            quitting: false,
            active_native_ops: 0,
            next_lease_id: 1,
            frontend_leases: HashMap::new(),
            last_route: "/".to_string(),
            last_history_search: None,
            last_route_seq_by_gen: HashMap::new(),
            startup_update_check_settled: false,
        }
    }
}

fn is_stream_route(route: &str) -> bool {
    route == "/stream"
        || route.starts_with("/stream/")
        || route.starts_with("/stream?")
        || route.starts_with("/stream#")
}

impl MainWindowInner {
    fn current_ready_generation(&self) -> Option<u64> {
        match self.phase {
            WindowPhase::Ready { generation } => Some(generation),
            WindowPhase::Closing { .. } | WindowPhase::Closed | WindowPhase::Creating { .. } => {
                None
            }
        }
    }

    fn has_keep_mounted(&self, maintenance_busy: bool) -> bool {
        maintenance_busy || self.active_native_ops > 0 || !self.frontend_leases.is_empty()
    }

    fn build_recreate_launch_state(&self) -> RecreateLaunchState {
        let route = sanitize_restore_route(&self.last_route);
        let stream_read_only_on_mount = is_stream_route(&route);
        RecreateLaunchState {
            route,
            history_search: self.last_history_search.clone(),
            skip_startup_update_check: self.startup_update_check_settled,
            stream_read_only_on_mount,
        }
    }

    fn begin_create(&mut self) -> (u64, RecreateLaunchState) {
        let generation = self.next_generation;
        self.next_generation += 1;
        self.phase = WindowPhase::Creating { generation };
        (generation, self.build_recreate_launch_state())
    }
}

#[derive(Clone, Default)]
pub(crate) struct MainWindowState {
    inner: Arc<Mutex<MainWindowInner>>,
}

pub(crate) struct NativeOperationGuard {
    inner: Arc<Mutex<MainWindowInner>>,
}

impl Drop for NativeOperationGuard {
    fn drop(&mut self) {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        inner.active_native_ops = inner.active_native_ops.saturating_sub(1);
    }
}

impl MainWindowState {
    pub(crate) fn acquire_native_operation(&self) -> NativeOperationGuard {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        inner.active_native_ops += 1;
        NativeOperationGuard {
            inner: Arc::clone(&self.inner),
        }
    }

    pub(crate) fn acquire_frontend_lease(&self, generation: u64) -> Result<u64, String> {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.quitting || inner.current_ready_generation() != Some(generation) {
            return Err("main window is closing or stale".to_string());
        }
        let lease_id = inner.next_lease_id;
        inner.next_lease_id += 1;
        inner.frontend_leases.insert(lease_id, generation);
        Ok(lease_id)
    }

    pub(crate) fn release_frontend_lease(&self, lease_id: u64) {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        inner.frontend_leases.remove(&lease_id);
    }

    pub(crate) fn sync_route(
        &self,
        generation: u64,
        seq: u64,
        route: &str,
        history_search: Option<&str>,
    ) -> bool {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.current_ready_generation() != Some(generation) {
            return false;
        }
        if inner
            .last_route_seq_by_gen
            .get(&generation)
            .is_some_and(|&last_seq| seq <= last_seq)
        {
            return false;
        }
        inner.last_route_seq_by_gen.insert(generation, seq);
        inner.last_route = sanitize_restore_route(route);
        inner.last_history_search = sanitize_history_search(history_search);
        true
    }

    pub(crate) fn mark_startup_update_check_settled(&self, generation: u64) -> bool {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.current_ready_generation() != Some(generation) {
            return false;
        }
        inner.startup_update_check_settled = true;
        true
    }

    pub(crate) fn decide_close(
        &self,
        stream_running: bool,
        maintenance_busy: bool,
        preserve_window_state: bool,
    ) -> CloseDisposition {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        let keep_mounted = inner.has_keep_mounted(maintenance_busy);
        let disposition = close_disposition(CloseContext {
            stream_running,
            keep_mounted,
            preserve_window_state,
        });

        if disposition == CloseDisposition::DestroyToTray {
            match inner.phase {
                WindowPhase::Ready { generation } => {
                    inner.phase = WindowPhase::Closing {
                        generation,
                        restore_pending: false,
                    };
                    inner.suppress_exit_for_generation = Some(generation);
                }
                WindowPhase::Closing { generation, .. } => {
                    inner.suppress_exit_for_generation = Some(generation);
                }
                WindowPhase::Closed | WindowPhase::Creating { .. } => {}
            }
        }

        disposition
    }

    fn on_destroyed(&self) -> Option<(u64, RecreateLaunchState)> {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        match inner.phase {
            WindowPhase::Closing {
                generation,
                restore_pending,
            } => {
                inner
                    .frontend_leases
                    .retain(|_, &mut lease_gen| lease_gen != generation);
                inner.last_route_seq_by_gen.remove(&generation);
                if restore_pending && !inner.quitting {
                    Some(inner.begin_create())
                } else {
                    inner.phase = WindowPhase::Closed;
                    None
                }
            }
            WindowPhase::Ready { generation } => {
                inner
                    .frontend_leases
                    .retain(|_, &mut lease_gen| lease_gen != generation);
                inner.last_route_seq_by_gen.remove(&generation);
                inner.phase = WindowPhase::Closed;
                None
            }
            WindowPhase::Closed | WindowPhase::Creating { .. } => None,
        }
    }

    fn plan_restore(&self) -> RestorePlan {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.quitting {
            return RestorePlan::None;
        }
        match &mut inner.phase {
            WindowPhase::Ready { .. } => RestorePlan::FocusExisting,
            WindowPhase::Closing {
                restore_pending, ..
            } => {
                *restore_pending = true;
                RestorePlan::None
            }
            WindowPhase::Creating { .. } => RestorePlan::None,
            WindowPhase::Closed => {
                let (generation, launch) = inner.begin_create();
                RestorePlan::Create { generation, launch }
            }
        }
    }

    fn finish_create(&self, generation: u64, succeeded: bool) -> bool {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.phase != (WindowPhase::Creating { generation }) {
            return false;
        }
        if succeeded && !inner.quitting {
            inner.phase = WindowPhase::Ready { generation };
            true
        } else {
            inner.phase = WindowPhase::Closed;
            false
        }
    }

    pub(crate) fn mark_quitting(&self) {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        inner.quitting = true;
        inner.suppress_exit_for_generation = None;
        if let WindowPhase::Closing {
            restore_pending, ..
        } = &mut inner.phase
        {
            *restore_pending = false;
        }
    }

    pub(crate) fn is_quitting(&self) -> bool {
        self.inner
            .lock()
            .expect("main window state poisoned")
            .quitting
    }

    /// Prevent only the implicit `ExitRequested { code: None }` raised right after
    /// destroying the main window to enter the tray; explicit quits and macOS Cmd+Q still exit.
    pub(crate) fn should_prevent_exit(&self, code: Option<i32>) -> bool {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if code.is_some() || inner.quitting {
            inner.suppress_exit_for_generation = None;
            return false;
        }
        inner.suppress_exit_for_generation.take().is_some()
    }

    #[cfg(test)]
    fn active_lease_ids(&self) -> std::collections::HashSet<u64> {
        self.inner
            .lock()
            .expect("main window state poisoned")
            .frontend_leases
            .keys()
            .copied()
            .collect()
    }
}

#[tauri::command]
#[specta::specta]
pub async fn sync_main_window_route(
    state: tauri::State<'_, MainWindowState>,
    generation: u64,
    seq: u64,
    route: String,
    history_search: Option<String>,
) -> Result<(), String> {
    let _ = state.sync_route(generation, seq, &route, history_search.as_deref());
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub async fn acquire_main_window_keep_mounted(
    state: tauri::State<'_, MainWindowState>,
    generation: u64,
) -> Result<u64, String> {
    state.acquire_frontend_lease(generation)
}

#[tauri::command]
#[specta::specta]
pub async fn release_main_window_keep_mounted(
    state: tauri::State<'_, MainWindowState>,
    lease_id: u64,
) -> Result<(), String> {
    state.release_frontend_lease(lease_id);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub async fn mark_startup_update_check_settled(
    state: tauri::State<'_, MainWindowState>,
    generation: u64,
) -> Result<(), String> {
    let _ = state.mark_startup_update_check_settled(generation);
    Ok(())
}

pub(crate) fn hide_to_tray(window: &tauri::Window) {
    if let Err(error) = window.hide() {
        crate::services::debug_log!("failed to hide the main window: {error}");
        return;
    }
    if let Err(error) = window.emit(HIDDEN_EVENT, ()) {
        crate::services::debug_log!("failed to announce the hidden main window: {error}");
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
    let preserve_window_state =
        window.is_fullscreen().unwrap_or(false) || window.is_minimized().unwrap_or(false);
    let window_state = window.state::<MainWindowState>();

    match window_state.decide_close(stream_running, maintenance_busy, preserve_window_state) {
        CloseDisposition::ExitApp | CloseDisposition::DestroyToTray => {}
        CloseDisposition::HideToTray => {
            api.prevent_close();
            hide_to_tray(window);
        }
    }
}

pub(crate) fn handle_destroyed(window: &tauri::Window) {
    let state = window.state::<MainWindowState>().inner().clone();
    if let Some((generation, launch)) = state.on_destroyed() {
        spawn_recreate_main_window(window.app_handle().clone(), state, generation, launch);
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
                    crate::services::debug_log!(
                        "failed to enforce the Windows window minimum: {error}"
                    );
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
        crate::services::debug_log!("failed to show the main window: {error}");
    }
    if window.is_minimized().unwrap_or(false) {
        if let Err(error) = window.unminimize() {
            crate::services::debug_log!("failed to unminimize the main window: {error}");
        }
    }
    if let Err(error) = window.set_focus() {
        crate::services::debug_log!("failed to focus the main window: {error}");
    }
}

fn spawn_recreate_main_window(
    app: tauri::AppHandle,
    state: MainWindowState,
    generation: u64,
    launch: RecreateLaunchState,
) {
    // Creating a WebView2 window synchronously inside a Windows event or tray
    // callback deadlocks the event loop (wry#583).
    tauri::async_runtime::spawn_blocking(move || {
        recreate_main_window(&app, &state, generation, &launch);
    });
}

fn recreate_main_window(
    app: &tauri::AppHandle,
    state: &MainWindowState,
    generation: u64,
    launch: &RecreateLaunchState,
) {
    let Some(mut config) = app
        .config()
        .app
        .windows
        .iter()
        .find(|window| window.label == MAIN_WINDOW_LABEL)
        .or_else(|| app.config().app.windows.first())
        .cloned()
    else {
        crate::services::debug_log!(
            "failed to recreate the main window: window config is unavailable"
        );
        state.finish_create(generation, false);
        return;
    };

    // Always build hidden first so decorations and geometry settle before display on every OS.
    config.visible = false;
    let init_script = recreation_init_script(generation, launch);

    for attempt in 0..=RECREATE_RETRY_DELAYS_MS.len() {
        if state.is_quitting() {
            state.finish_create(generation, false);
            return;
        }

        let built = tauri::WebviewWindowBuilder::from_config(app, &config)
            .and_then(|builder| builder.initialization_script(&init_script).build());
        match built {
            Ok(window) => {
                if let Err(error) = configure_main_window(&window) {
                    crate::services::debug_log!(
                        "failed to configure the recreated main window (gen {generation}): {error}"
                    );
                }
                if state.finish_create(generation, true) {
                    present_existing_window(&window);
                } else {
                    let _ = window.destroy();
                }
                return;
            }
            Err(error) => {
                if let Some(&delay_ms) = RECREATE_RETRY_DELAYS_MS.get(attempt) {
                    crate::services::debug_log!(
                        "recreating main window (gen {generation}, attempt {attempt}) failed: {error}; retrying in {delay_ms}ms"
                    );
                    std::thread::sleep(Duration::from_millis(delay_ms));
                } else {
                    crate::services::debug_log!(
                        "failed to recreate the main window (gen {generation}) after retries: {error}"
                    );
                    state.finish_create(generation, false);
                }
            }
        }
    }
}

pub(crate) fn restore(app: &tauri::AppHandle) {
    let state = app.state::<MainWindowState>().inner().clone();
    match state.plan_restore() {
        RestorePlan::None => {}
        RestorePlan::FocusExisting => {
            if let Some(window) = app.get_webview_window(MAIN_WINDOW_LABEL) {
                present_existing_window(&window);
            }
        }
        RestorePlan::Create { generation, launch } => {
            spawn_recreate_main_window(app.clone(), state, generation, launch);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn close_disposition_protects_active_work_and_special_states() {
        assert_eq!(
            close_disposition(CloseContext {
                stream_running: false,
                keep_mounted: false,
                preserve_window_state: false,
            }),
            CloseDisposition::ExitApp
        );
        // Even if maintenance stopped the stream server (Reset / Tempo migration),
        // closing the window must hide rather than killing the process mid-operation.
        assert_eq!(
            close_disposition(CloseContext {
                stream_running: false,
                keep_mounted: true,
                preserve_window_state: false,
            }),
            CloseDisposition::HideToTray
        );
        assert_eq!(
            close_disposition(CloseContext {
                stream_running: true,
                keep_mounted: true,
                preserve_window_state: false,
            }),
            CloseDisposition::HideToTray
        );
        assert_eq!(
            close_disposition(CloseContext {
                stream_running: true,
                keep_mounted: false,
                preserve_window_state: true,
            }),
            CloseDisposition::HideToTray
        );
        assert_eq!(
            close_disposition(CloseContext {
                stream_running: true,
                keep_mounted: false,
                preserve_window_state: false,
            }),
            CloseDisposition::DestroyToTray
        );
    }

    #[test]
    fn restore_during_closing_is_coalesced_and_triggered_on_destroyed() {
        let state = MainWindowState::default();
        assert!(state.sync_route(1, 1, "/stream", None));

        assert_eq!(
            state.decide_close(true, false, false),
            CloseDisposition::DestroyToTray
        );
        // Restore arriving before Destroyed must NOT focus the dying window or drop the wakeup.
        assert_eq!(state.plan_restore(), RestorePlan::None);

        // Destroyed transitions straight into Creating generation 2 with read-only stream flag.
        let recreated = state
            .on_destroyed()
            .expect("pending restore triggers recreate");
        assert_eq!(recreated.0, 2);
        assert_eq!(recreated.1.route, "/stream");
        assert!(recreated.1.stream_read_only_on_mount);
        // Implicit exit suppression remains armed for the ExitRequested right after Destroyed.
        assert!(state.should_prevent_exit(None));
        assert!(!state.should_prevent_exit(None));

        // Additional restores while Creating are coalesced.
        assert_eq!(state.plan_restore(), RestorePlan::None);
        assert!(state.finish_create(2, true));
        assert_eq!(state.plan_restore(), RestorePlan::FocusExisting);
    }

    #[test]
    fn exit_suppression_is_one_shot_and_never_blocks_explicit_or_quitting_exits() {
        let state = MainWindowState::default();
        assert!(!state.should_prevent_exit(None));

        assert_eq!(
            state.decide_close(true, false, false),
            CloseDisposition::DestroyToTray
        );
        assert!(state.on_destroyed().is_none());
        assert!(state.should_prevent_exit(None));
        assert!(!state.should_prevent_exit(None));

        // Reopen generation 2, then close and mark quitting before ExitRequested.
        let RestorePlan::Create { generation, .. } = state.plan_restore() else {
            panic!("expected recreate plan from Closed state");
        };
        assert_eq!(generation, 2);
        assert!(state.finish_create(2, true));
        assert_eq!(
            state.decide_close(true, false, false),
            CloseDisposition::DestroyToTray
        );
        assert!(!state.should_prevent_exit(Some(0)));
        assert!(!state.should_prevent_exit(None));

        state.mark_quitting();
        assert!(state.on_destroyed().is_none());
        assert_eq!(state.plan_restore(), RestorePlan::None);
    }

    #[test]
    fn finish_create_does_not_clear_subsequent_close_exit_suppression() {
        let state = MainWindowState::default();
        assert_eq!(
            state.decide_close(true, false, false),
            CloseDisposition::DestroyToTray
        );
        assert!(state.on_destroyed().is_none());
        assert!(state.should_prevent_exit(None));

        let RestorePlan::Create { generation, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert!(state.finish_create(generation, true));
        assert_eq!(
            state.decide_close(true, false, false),
            CloseDisposition::DestroyToTray
        );
        // Late/redundant finish_create must not erase the armed exit suppression.
        assert!(!state.finish_create(generation, true));
        assert!(state.should_prevent_exit(None));
    }

    #[test]
    fn leases_and_native_ops_prevent_close_and_ignore_stale_generations() {
        let state = MainWindowState::default();
        assert!(state.acquire_frontend_lease(99).is_err());

        let lease_a = state.acquire_frontend_lease(1).unwrap();
        let lease_b = state.acquire_frontend_lease(1).unwrap();
        assert_ne!(lease_a, lease_b);
        assert_eq!(
            state.decide_close(true, false, false),
            CloseDisposition::HideToTray
        );

        // Releasing lease_a out-of-order keeps lease_b intact.
        state.release_frontend_lease(lease_a);
        assert_eq!(
            state.active_lease_ids(),
            std::collections::HashSet::from([lease_b])
        );
        assert_eq!(
            state.decide_close(false, false, false),
            CloseDisposition::HideToTray
        );

        state.release_frontend_lease(lease_b);
        let native_guard = state.acquire_native_operation();
        assert_eq!(
            state.decide_close(false, false, false),
            CloseDisposition::HideToTray
        );
        drop(native_guard);

        assert_eq!(
            state.decide_close(true, false, false),
            CloseDisposition::DestroyToTray
        );
        // Acquiring a lease after close started must fail so the caller aborts.
        assert!(state.acquire_frontend_lease(1).is_err());
    }

    #[test]
    fn route_sync_rejects_stale_generations_and_out_of_order_sequences() {
        let state = MainWindowState::default();
        assert!(state.sync_route(1, 2, "/history/run-7", Some("?hero=Mak&page=3")));
        // Out-of-order seq 1 must be ignored.
        assert!(!state.sync_route(1, 1, "/about", None));
        // Wrong generation must be ignored.
        assert!(!state.sync_route(2, 10, "/about", None));

        assert_eq!(
            state.decide_close(true, false, false),
            CloseDisposition::DestroyToTray
        );
        assert!(state.on_destroyed().is_none());
        let RestorePlan::Create { launch, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert_eq!(launch.route, "/history/run-7");
        assert_eq!(launch.history_search.as_deref(), Some("?hero=Mak&page=3"));
        assert!(!launch.skip_startup_update_check);
        assert!(!launch.stream_read_only_on_mount);
    }

    #[test]
    fn startup_update_check_skip_tracks_only_settled_checks() {
        let state = MainWindowState::default();
        assert!(!state.mark_startup_update_check_settled(99));
        assert!(state.mark_startup_update_check_settled(1));

        assert_eq!(
            state.decide_close(true, false, false),
            CloseDisposition::DestroyToTray
        );
        assert!(state.on_destroyed().is_none());
        let RestorePlan::Create { launch, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert!(launch.skip_startup_update_check);
    }

    #[test]
    fn sanitize_helpers_reject_unsafe_values() {
        assert_eq!(sanitize_restore_route("/stream"), "/stream");
        assert_eq!(sanitize_restore_route("//evil.example/x"), "/");
        assert_eq!(sanitize_restore_route("https://evil.example/x"), "/");
        assert_eq!(sanitize_restore_route("/stream\nx"), "/");
        assert_eq!(
            sanitize_history_search(Some("?hero=Mak&page=2")).as_deref(),
            Some("?hero=Mak&page=2")
        );
        assert_eq!(sanitize_history_search(Some("")), None);
        assert_eq!(sanitize_history_search(Some("?a=1\n2")), None);
    }

    #[test]
    fn recreation_init_script_is_valid_js_with_escaped_closing_tags() {
        let launch = RecreateLaunchState {
            route: "/history/\"run\"</script>".to_string(),
            history_search: Some("?hero=Mak&page=3".to_string()),
            skip_startup_update_check: true,
            stream_read_only_on_mount: false,
        };
        let script = recreation_init_script(3, &launch);
        assert!(!script.contains("</script>"));
        assert!(script.contains("__bpp_tray_restore_consumed_3"));
    }
}

use serde::Serialize;
use std::collections::{HashMap, HashSet};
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
const MAX_DOCUMENT_ID_LEN: usize = 128;
const MAX_VERSION_LEN: usize = 64;

/// Bounded retry backoff when WebView2 is still releasing its data-directory lock after a rapid close.
const RECREATE_RETRY_DELAYS_MS: [u64; 3] = [150, 300, 600];

const RECREATION_INIT_SCRIPT_TEMPLATE: &str = include_str!("main_window_init.js");
const INIT_SCRIPT_GEN_SENTINEL: &str = "/*__BPP_GEN__*/ 0";
const INIT_SCRIPT_STATE_SENTINEL: &str = "/*__BPP_STATE__*/ null";

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum CloseDisposition {
    ExitApp,
    HideToTray,
    DestroyToTray,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum CloseAction {
    ExitApp,
    HideToTray,
    DestroyToTray { generation: u64 },
    IgnoreAlreadyClosing,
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

fn sanitize_document_id(document_id: &str) -> Option<String> {
    if document_id.is_empty()
        || document_id.len() > MAX_DOCUMENT_ID_LEN
        || document_id.chars().any(char::is_control)
    {
        return None;
    }
    Some(document_id.to_string())
}

fn sanitize_version(version: Option<&str>) -> Option<String> {
    let raw = version?;
    if raw.is_empty() || raw.len() > MAX_VERSION_LEN || raw.chars().any(char::is_control) {
        return None;
    }
    Some(raw.to_string())
}

fn is_stream_route(route: &str) -> bool {
    route == "/stream"
        || route.starts_with("/stream/")
        || route.starts_with("/stream?")
        || route.starts_with("/stream#")
}

fn route_from_url(url: &tauri::Url) -> String {
    let mut route = url.path().to_string();
    if let Some(query) = url.query() {
        route.push('?');
        route.push_str(query);
    }
    if let Some(fragment) = url.fragment() {
        route.push('#');
        route.push_str(fragment);
    }
    sanitize_restore_route(&route)
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct RecreateLaunchState {
    pub(crate) route: String,
    pub(crate) history_search: Option<String>,
    pub(crate) skip_startup_update_check: bool,
    pub(crate) installed_update_version: Option<String>,
    pub(crate) stream_read_only_on_mount: bool,
}

pub(crate) fn recreation_init_script(generation: u64, launch: &RecreateLaunchState) -> String {
    let sanitized = RecreateLaunchState {
        route: sanitize_restore_route(&launch.route),
        history_search: sanitize_history_search(launch.history_search.as_deref()),
        skip_startup_update_check: launch.skip_startup_update_check,
        installed_update_version: sanitize_version(launch.installed_update_version.as_deref()),
        stream_read_only_on_mount: launch.stream_read_only_on_mount,
    };
    let encoded_state = serde_json::to_string(&sanitized).unwrap_or_else(|_| {
        "{\"route\":\"/\",\"historySearch\":null,\"skipStartupUpdateCheck\":false,\"installedUpdateVersion\":null,\"streamReadOnlyOnMount\":false}"
            .to_string()
    });
    let safe_state = encoded_state.replace("</", "<\\/");
    RECREATION_INIT_SCRIPT_TEMPLATE
        .replace(INIT_SCRIPT_GEN_SENTINEL, &generation.to_string())
        .replace(INIT_SCRIPT_STATE_SENTINEL, &safe_state)
}

#[derive(Clone, Debug, PartialEq, Eq)]
enum WindowPhase {
    Ready {
        generation: u64,
    },
    Closing {
        generation: u64,
        restore_pending: bool,
        authoritative_route: Option<String>,
    },
    Exiting,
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

#[derive(Clone, Debug, PartialEq, Eq)]
struct LeaseOwner {
    generation: u64,
    document_id: String,
}

struct MainWindowInner {
    phase: WindowPhase,
    next_generation: u64,
    suppress_exit_for_generation: Option<u64>,
    quitting: bool,
    active_native_ops: usize,
    next_lease_id: u64,
    frontend_leases: HashMap<u64, LeaseOwner>,
    active_document_by_gen: HashMap<u64, String>,
    retired_documents: HashSet<(u64, String)>,
    last_route: String,
    last_history_search: Option<String>,
    last_route_seq_by_doc: HashMap<(u64, String), u64>,
    startup_update_check_settled: bool,
    installed_update_version: Option<String>,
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
            active_document_by_gen: HashMap::new(),
            retired_documents: HashSet::new(),
            last_route: "/".to_string(),
            last_history_search: None,
            last_route_seq_by_doc: HashMap::new(),
            startup_update_check_settled: false,
            installed_update_version: None,
        }
    }
}

impl MainWindowInner {
    fn current_ready_generation(&self) -> Option<u64> {
        match self.phase {
            WindowPhase::Ready { generation } => Some(generation),
            WindowPhase::Closing { .. }
            | WindowPhase::Exiting
            | WindowPhase::Closed
            | WindowPhase::Creating { .. } => None,
        }
    }

    fn has_keep_mounted(&self, maintenance_busy: bool) -> bool {
        maintenance_busy || self.active_native_ops > 0 || !self.frontend_leases.is_empty()
    }

    fn adopt_document(&mut self, generation: u64, document_id: &str) {
        if self
            .active_document_by_gen
            .get(&generation)
            .is_some_and(|current| current == document_id)
        {
            return;
        }
        if let Some(previous) = self
            .active_document_by_gen
            .insert(generation, document_id.to_string())
        {
            self.retired_documents.insert((generation, previous));
        }
        // Evict orphaned UI leases from an earlier document in the same WebView
        // (e.g. after recovery reload or WebContent crash); native ops stay guarded separately.
        self.frontend_leases
            .retain(|_, owner| owner.generation != generation || owner.document_id == document_id);
        self.last_route_seq_by_doc
            .retain(|(gen, doc), _| *gen != generation || doc == document_id);
    }

    fn purge_generation(&mut self, generation: u64) {
        self.frontend_leases
            .retain(|_, owner| owner.generation != generation);
        self.active_document_by_gen.remove(&generation);
        self.retired_documents.retain(|(gen, _)| *gen != generation);
        self.last_route_seq_by_doc
            .retain(|(gen, _), _| *gen != generation);
    }

    fn build_recreate_launch_state(&self) -> RecreateLaunchState {
        let route = sanitize_restore_route(&self.last_route);
        let stream_read_only_on_mount = is_stream_route(&route);
        RecreateLaunchState {
            route,
            history_search: self.last_history_search.clone(),
            skip_startup_update_check: self.startup_update_check_settled
                || self.installed_update_version.is_some(),
            installed_update_version: self.installed_update_version.clone(),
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

    pub(crate) fn begin_document(&self, generation: u64, document_id: &str) -> bool {
        let Some(document_id) = sanitize_document_id(document_id) else {
            return false;
        };
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.quitting || inner.current_ready_generation() != Some(generation) {
            return false;
        }
        if inner
            .retired_documents
            .contains(&(generation, document_id.clone()))
        {
            return false;
        }
        inner.adopt_document(generation, &document_id);
        true
    }

    pub(crate) fn acquire_frontend_lease(
        &self,
        generation: u64,
        document_id: &str,
    ) -> Result<u64, String> {
        let Some(document_id) = sanitize_document_id(document_id) else {
            return Err("invalid main window document id".to_string());
        };
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.quitting || inner.current_ready_generation() != Some(generation) {
            return Err("main window is closing or stale".to_string());
        }
        if inner
            .retired_documents
            .contains(&(generation, document_id.clone()))
        {
            return Err("main window document is stale".to_string());
        }
        inner.adopt_document(generation, &document_id);
        let lease_id = inner.next_lease_id;
        inner.next_lease_id += 1;
        inner.frontend_leases.insert(
            lease_id,
            LeaseOwner {
                generation,
                document_id,
            },
        );
        Ok(lease_id)
    }

    pub(crate) fn release_frontend_lease(&self, lease_id: u64) {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        inner.frontend_leases.remove(&lease_id);
    }

    pub(crate) fn sync_route(
        &self,
        generation: u64,
        document_id: &str,
        seq: u64,
        route: &str,
        history_search: Option<&str>,
    ) -> bool {
        let Some(document_id) = sanitize_document_id(document_id) else {
            return false;
        };
        let mut inner = self.inner.lock().expect("main window state poisoned");
        let closing_authoritative = match &inner.phase {
            WindowPhase::Ready { generation: g } if *g == generation => None,
            WindowPhase::Closing {
                generation: g,
                authoritative_route,
                ..
            } if *g == generation => Some(authoritative_route.clone()),
            _ => return false,
        };
        if inner
            .retired_documents
            .contains(&(generation, document_id.clone()))
        {
            return false;
        }
        match closing_authoritative {
            None => inner.adopt_document(generation, &document_id),
            Some(_) => {
                if inner
                    .active_document_by_gen
                    .get(&generation)
                    .is_some_and(|active| active != &document_id)
                {
                    return false;
                }
            }
        }
        let doc_key = (generation, document_id);
        if inner
            .last_route_seq_by_doc
            .get(&doc_key)
            .is_some_and(|&last_seq| seq <= last_seq)
        {
            return false;
        }
        let sanitized_route = sanitize_restore_route(route);
        if let Some(Some(authoritative)) = closing_authoritative {
            if sanitized_route != authoritative {
                return false;
            }
        }
        inner.last_route_seq_by_doc.insert(doc_key, seq);
        inner.last_route = sanitized_route;
        inner.last_history_search = sanitize_history_search(history_search);
        true
    }

    pub(crate) fn record_closing_url(&self, generation: u64, raw_route: &str) -> bool {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        let sanitized = sanitize_restore_route(raw_route);
        match &mut inner.phase {
            WindowPhase::Closing {
                generation: g,
                authoritative_route,
                ..
            } if *g == generation => {
                *authoritative_route = Some(sanitized.clone());
                if inner.last_route != sanitized {
                    inner.last_route = sanitized;
                    inner.last_history_search = None;
                }
                true
            }
            _ => false,
        }
    }

    pub(crate) fn mark_startup_update_check_settled(
        &self,
        generation: u64,
        installed_version: Option<&str>,
    ) -> bool {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        let valid_generation = matches!(
            inner.phase,
            WindowPhase::Ready { generation: g } | WindowPhase::Closing { generation: g, .. }
                if g == generation
        );
        if !valid_generation {
            return false;
        }
        inner.startup_update_check_settled = true;
        if let Some(version) = sanitize_version(installed_version) {
            inner.installed_update_version = Some(version);
        }
        true
    }

    pub(crate) fn decide_close(
        &self,
        stream_running: bool,
        maintenance_busy: bool,
        preserve_window_state: bool,
    ) -> CloseAction {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        match inner.phase {
            WindowPhase::Closing { .. } | WindowPhase::Closed | WindowPhase::Creating { .. } => {
                CloseAction::IgnoreAlreadyClosing
            }
            WindowPhase::Exiting => CloseAction::ExitApp,
            WindowPhase::Ready { generation } => {
                let keep_mounted = inner.has_keep_mounted(maintenance_busy);
                match close_disposition(CloseContext {
                    stream_running,
                    keep_mounted,
                    preserve_window_state,
                }) {
                    CloseDisposition::HideToTray => CloseAction::HideToTray,
                    CloseDisposition::ExitApp => {
                        // Close admission atomically so queued frontend leases cannot start
                        // mutations while the app is tearing down to exit.
                        inner.phase = WindowPhase::Exiting;
                        CloseAction::ExitApp
                    }
                    CloseDisposition::DestroyToTray => {
                        inner.phase = WindowPhase::Closing {
                            generation,
                            restore_pending: false,
                            authoritative_route: None,
                        };
                        inner.suppress_exit_for_generation = Some(generation);
                        CloseAction::DestroyToTray { generation }
                    }
                }
            }
        }
    }

    fn on_destroyed(&self) -> Option<(u64, RecreateLaunchState)> {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        match inner.phase.clone() {
            WindowPhase::Closing {
                generation,
                restore_pending,
                ..
            } => {
                inner.purge_generation(generation);
                if restore_pending && !inner.quitting {
                    Some(inner.begin_create())
                } else {
                    inner.phase = WindowPhase::Closed;
                    None
                }
            }
            WindowPhase::Ready { generation } => {
                inner.purge_generation(generation);
                inner.phase = WindowPhase::Closed;
                None
            }
            WindowPhase::Exiting | WindowPhase::Closed | WindowPhase::Creating { .. } => None,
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
            WindowPhase::Exiting | WindowPhase::Creating { .. } => RestorePlan::None,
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
    fn active_lease_ids(&self) -> HashSet<u64> {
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
pub async fn begin_main_window_document(
    state: tauri::State<'_, MainWindowState>,
    generation: u64,
    document_id: String,
) -> Result<(), String> {
    let _ = state.begin_document(generation, &document_id);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub async fn sync_main_window_route(
    state: tauri::State<'_, MainWindowState>,
    generation: u64,
    document_id: String,
    seq: u64,
    route: String,
    history_search: Option<String>,
) -> Result<(), String> {
    let _ = state.sync_route(
        generation,
        &document_id,
        seq,
        &route,
        history_search.as_deref(),
    );
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub async fn acquire_main_window_keep_mounted(
    state: tauri::State<'_, MainWindowState>,
    generation: u64,
    document_id: String,
) -> Result<u64, String> {
    state.acquire_frontend_lease(generation, &document_id)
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
    installed_version: Option<String>,
) -> Result<(), String> {
    let _ = state.mark_startup_update_check_settled(generation, installed_version.as_deref());
    Ok(())
}

pub(crate) fn hide_to_tray(window: &tauri::Window) {
    if let Err(_error) = window.hide() {
        crate::services::debug_log!("failed to hide the main window: {_error}");
        return;
    }
    if let Err(_error) = window.emit(HIDDEN_EVENT, ()) {
        crate::services::debug_log!("failed to announce the hidden main window: {_error}");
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
    let window_state = window.state::<MainWindowState>().inner().clone();

    match window_state.decide_close(stream_running, maintenance_busy, preserve_window_state) {
        CloseAction::ExitApp => {}
        CloseAction::IgnoreAlreadyClosing => {
            api.prevent_close();
        }
        CloseAction::HideToTray => {
            api.prevent_close();
            hide_to_tray(window);
        }
        CloseAction::DestroyToTray { generation } => {
            // Hide immediately, capture the live WebView URL off the main thread so a rapid
            // navigation right before close is never lost, then destroy the WebView.
            api.prevent_close();
            if let Err(_error) = window.hide() {
                crate::services::debug_log!("failed to hide closing main window: {_error}");
            }
            let app = window.app_handle().clone();
            let closing_window = window.clone();
            tauri::async_runtime::spawn_blocking(move || {
                if let Some(webview) = app.get_webview_window(MAIN_WINDOW_LABEL) {
                    if let Ok(url) = webview.url() {
                        let _ = window_state.record_closing_url(generation, &route_from_url(&url));
                    }
                }
                if let Err(_error) = closing_window.destroy() {
                    crate::services::debug_log!("failed to destroy closing main window: {_error}");
                }
            });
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
                if let Err(_error) = enforce_minimum_size(&size_window) {
                    crate::services::debug_log!(
                        "failed to enforce the Windows window minimum: {_error}"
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
    if let Err(_error) = window.show() {
        crate::services::debug_log!("failed to show the main window: {_error}");
    }
    if window.is_minimized().unwrap_or(false) {
        if let Err(_error) = window.unminimize() {
            crate::services::debug_log!("failed to unminimize the main window: {_error}");
        }
    }
    if let Err(_error) = window.set_focus() {
        crate::services::debug_log!("failed to focus the main window: {_error}");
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
        eprintln!("failed to recreate the main window: window config is unavailable");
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
                if let Err(_error) = configure_main_window(&window) {
                    crate::services::debug_log!(
                        "failed to configure the recreated main window (gen {generation}): {_error}"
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
                    let _ = &error;
                    crate::services::debug_log!(
                        "recreating main window (gen {generation}, attempt {attempt}) failed: {error}; retrying in {delay_ms}ms"
                    );
                    std::thread::sleep(Duration::from_millis(delay_ms));
                } else {
                    eprintln!(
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
    fn exit_app_closes_lease_admission_without_preventing_exit() {
        let state = MainWindowState::default();
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::ExitApp
        );
        // Once ExitApp won, queued frontend leases must be rejected and exit must not be blocked.
        assert!(state.acquire_frontend_lease(1, "doc-1").is_err());
        assert!(!state.should_prevent_exit(None));
        assert_eq!(state.plan_restore(), RestorePlan::None);
    }

    #[test]
    fn restore_during_closing_is_coalesced_and_triggered_on_destroyed() {
        let state = MainWindowState::default();
        assert!(state.sync_route(1, "doc-1", 1, "/stream", None));

        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        // Duplicate CloseRequested while already closing must not start a second teardown.
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::IgnoreAlreadyClosing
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
            CloseAction::DestroyToTray { generation: 1 }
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
            CloseAction::DestroyToTray { generation: 2 }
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
            CloseAction::DestroyToTray { generation: 1 }
        );
        assert!(state.on_destroyed().is_none());
        assert!(state.should_prevent_exit(None));

        let RestorePlan::Create { generation, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert!(state.finish_create(generation, true));
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 2 }
        );
        // Late/redundant finish_create must not erase the armed exit suppression.
        assert!(!state.finish_create(generation, true));
        assert!(state.should_prevent_exit(None));
    }

    #[test]
    fn same_webview_reload_evicts_orphaned_ui_leases_while_keeping_native_ops() {
        let state = MainWindowState::default();
        assert!(state.begin_document(1, "doc-a"));
        let lease_a = state.acquire_frontend_lease(1, "doc-a").unwrap();
        let native_guard = state.acquire_native_operation();
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::HideToTray
        );

        // Reload boots doc-b in the same generation: doc-a's orphaned lease is evicted and
        // stale IPC from doc-a is rejected, while native_guard continues to protect Rust work.
        assert!(state.begin_document(1, "doc-b"));
        assert!(!state.active_lease_ids().contains(&lease_a));
        assert!(state.acquire_frontend_lease(1, "doc-a").is_err());
        assert!(!state.sync_route(1, "doc-a", 99, "/about", None));
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::HideToTray
        );

        // Once native_guard finishes, normal close exits cleanly (not stuck hiding forever).
        drop(native_guard);
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
    }

    #[test]
    fn leases_and_native_ops_prevent_close_and_ignore_stale_generations() {
        let state = MainWindowState::default();
        assert!(state.acquire_frontend_lease(99, "doc-1").is_err());

        let lease_a = state.acquire_frontend_lease(1, "doc-1").unwrap();
        let lease_b = state.acquire_frontend_lease(1, "doc-1").unwrap();
        assert_ne!(lease_a, lease_b);
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::HideToTray
        );

        // Releasing lease_a out-of-order keeps lease_b intact.
        state.release_frontend_lease(lease_a);
        assert_eq!(state.active_lease_ids(), HashSet::from([lease_b]));
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::HideToTray
        );

        state.release_frontend_lease(lease_b);
        let native_guard = state.acquire_native_operation();
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::HideToTray
        );
        drop(native_guard);

        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        // Acquiring a lease after close started must fail so the caller aborts.
        assert!(state.acquire_frontend_lease(1, "doc-1").is_err());
    }

    #[test]
    fn closing_accepts_late_matching_sync_and_authoritative_url_overrides_stale_route() {
        let state = MainWindowState::default();
        assert!(state.sync_route(1, "doc-1", 1, "/history", None));

        // User clicks /stream and closes immediately before async route sync arrives.
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        // Authoritative live URL captured during Closing updates route to /stream.
        assert!(state.record_closing_url(1, "/stream"));
        // A delayed older route sync for /history cannot overwrite the authoritative /stream URL.
        assert!(!state.sync_route(1, "doc-1", 2, "/history", Some("?hero=Mak")));
        // A matching sync for /stream is accepted.
        assert!(state.sync_route(1, "doc-1", 3, "/stream", None));

        assert!(state.on_destroyed().is_none());
        let RestorePlan::Create { launch, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert_eq!(launch.route, "/stream");
        assert!(launch.stream_read_only_on_mount);
        assert_eq!(launch.history_search, None);
    }

    #[test]
    fn closing_retains_late_history_search_for_matching_detail_url() {
        let state = MainWindowState::default();
        assert!(state.sync_route(1, "doc-1", 1, "/history", None));
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        assert!(state.record_closing_url(1, "/history/run-7"));
        assert!(state.sync_route(1, "doc-1", 2, "/history/run-7", Some("?hero=Mak&page=3")));

        assert!(state.on_destroyed().is_none());
        let RestorePlan::Create { launch, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert_eq!(launch.route, "/history/run-7");
        assert_eq!(launch.history_search.as_deref(), Some("?hero=Mak&page=3"));
    }

    #[test]
    fn startup_update_check_skip_and_installed_version_persist_across_recreate() {
        let state = MainWindowState::default();
        assert!(!state.mark_startup_update_check_settled(99, Some("7.0.0")));
        assert!(state.mark_startup_update_check_settled(1, Some("7.0.0")));

        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        assert!(state.on_destroyed().is_none());
        let RestorePlan::Create { launch, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert!(launch.skip_startup_update_check);
        assert_eq!(launch.installed_update_version.as_deref(), Some("7.0.0"));
    }

    #[test]
    fn sanitize_and_url_helpers_reject_unsafe_values() {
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
        let url = tauri::Url::parse("http://tauri.localhost/history/run-9?tab=1#top").unwrap();
        assert_eq!(route_from_url(&url), "/history/run-9?tab=1#top");
    }

    #[test]
    fn recreation_init_script_embeds_source_and_escapes_closing_tags() {
        let launch = RecreateLaunchState {
            route: "/history/\"run\"</script>".to_string(),
            history_search: Some("?hero=Mak&page=3".to_string()),
            skip_startup_update_check: true,
            installed_update_version: Some("7.0.0".to_string()),
            stream_read_only_on_mount: false,
        };
        let script = recreation_init_script(3, &launch);
        assert!(!script.contains("</script>"));
        assert!(!script.contains(INIT_SCRIPT_GEN_SENTINEL));
        assert!(!script.contains(INIT_SCRIPT_STATE_SENTINEL));
        assert!(script.contains(")(3, {"));
    }
}

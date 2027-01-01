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

fn is_history_list_route(route: &str) -> bool {
    route == "/history" || route.starts_with("/history?") || route.starts_with("/history#")
}

fn is_history_detail_route(route: &str) -> bool {
    route.starts_with("/history/") && route.len() > "/history/".len()
}

fn history_list_search_from_route(route: &str) -> Option<String> {
    if !is_history_list_route(route) {
        return None;
    }
    let without_hash = route.split('#').next().unwrap_or(route);
    let query_start = without_hash.find('?')?;
    sanitize_history_search(Some(&without_hash[query_start..]))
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

/// One-shot URL/history seed injected at document start so frame 1 mounts at the right route.
/// Live process flags (updater state, stream read-only mode) are queried from Rust via
/// `begin_main_window_document` so same-generation reloads never lose or replay stale flags.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct RecreateRouteSeed {
    pub(crate) route: String,
    pub(crate) history_search: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, specta::Type)]
#[serde(tag = "kind", rename_all = "snake_case")]
pub enum UpdaterInstallSnapshot {
    Idle,
    Running {
        #[serde(rename = "installId")]
        install_id: u64,
        version: String,
    },
    Succeeded {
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

#[derive(Clone, Debug, PartialEq, Eq, Serialize, specta::Type)]
#[serde(rename_all = "camelCase")]
pub struct MainWindowBootState {
    pub document_id: u64,
    pub skip_startup_update_check: bool,
    pub installed_update_version: Option<String>,
    pub stream_read_only_on_mount: bool,
    pub updater_install: UpdaterInstallSnapshot,
}

pub(crate) fn recreation_init_script(generation: u64, seed: &RecreateRouteSeed) -> String {
    let sanitized = RecreateRouteSeed {
        route: sanitize_restore_route(&seed.route),
        history_search: sanitize_history_search(seed.history_search.as_deref()),
    };
    let encoded_state = serde_json::to_string(&sanitized)
        .unwrap_or_else(|_| "{\"route\":\"/\",\"historySearch\":null}".to_string());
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
        seed: RecreateRouteSeed,
    },
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct LeaseOwner {
    generation: u64,
    document_id: u64,
}

struct MainWindowInner {
    phase: WindowPhase,
    next_generation: u64,
    /// False for a recreated generation until JS confirms it applied the restored route.
    route_applied: bool,
    next_document_id: u64,
    /// Ordered `(generation, document_id)` advanced strictly by top-level page load commits.
    active_document: Option<(u64, u64)>,
    suppress_exit_for_generation: Option<u64>,
    quitting: bool,
    active_native_ops: usize,
    next_updater_install_id: u64,
    acknowledged_updater_install_id: u64,
    updater_install: UpdaterInstallSnapshot,
    next_lease_id: u64,
    frontend_leases: HashMap<u64, LeaseOwner>,
    last_route: String,
    last_history_search: Option<String>,
    last_history_list_search: Option<String>,
    last_route_seq: u64,
    startup_update_check_settled: bool,
    installed_update_version: Option<String>,
    stream_read_only_on_mount: bool,
}

impl Default for MainWindowInner {
    fn default() -> Self {
        Self {
            phase: WindowPhase::Ready { generation: 1 },
            next_generation: 2,
            route_applied: true,
            next_document_id: 2,
            active_document: Some((1, 1)),
            suppress_exit_for_generation: None,
            quitting: false,
            active_native_ops: 0,
            next_updater_install_id: 0,
            acknowledged_updater_install_id: 0,
            updater_install: UpdaterInstallSnapshot::Idle,
            next_lease_id: 1,
            frontend_leases: HashMap::new(),
            last_route: "/".to_string(),
            last_history_search: None,
            last_history_list_search: None,
            last_route_seq: 0,
            startup_update_check_settled: false,
            installed_update_version: None,
            stream_read_only_on_mount: false,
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

    fn current_live_generation(&self) -> Option<u64> {
        match self.phase {
            WindowPhase::Ready { generation } | WindowPhase::Creating { generation } => {
                Some(generation)
            }
            WindowPhase::Closing { .. } | WindowPhase::Exiting | WindowPhase::Closed => None,
        }
    }

    fn has_keep_mounted(&self, maintenance_busy: bool) -> bool {
        maintenance_busy || self.active_native_ops > 0 || !self.frontend_leases.is_empty()
    }

    fn advance_document(&mut self, generation: u64) -> u64 {
        let document_id = self.next_document_id;
        self.next_document_id += 1;
        self.active_document = Some((generation, document_id));
        // Evict orphaned UI leases from an earlier document in the same WebView
        // (e.g. after recovery reload or WebContent crash); native ops stay guarded separately.
        self.frontend_leases
            .retain(|_, owner| owner.generation == generation && owner.document_id == document_id);
        self.last_route_seq = 0;
        document_id
    }

    fn purge_generation(&mut self, generation: u64) {
        self.frontend_leases
            .retain(|_, owner| owner.generation != generation);
        if self
            .active_document
            .is_some_and(|(active_gen, _)| active_gen == generation)
        {
            self.active_document = None;
        }
        self.last_route_seq = 0;
    }

    fn begin_create(&mut self) -> (u64, RecreateRouteSeed) {
        let generation = self.next_generation;
        self.next_generation += 1;
        let route = sanitize_restore_route(&self.last_route);
        self.stream_read_only_on_mount = is_stream_route(&route);
        self.route_applied = false;
        self.phase = WindowPhase::Creating { generation };
        self.advance_document(generation);
        let seed = RecreateRouteSeed {
            route,
            history_search: self.last_history_search.clone(),
        };
        (generation, seed)
    }

    fn is_updater_running(&self) -> bool {
        matches!(self.updater_install, UpdaterInstallSnapshot::Running { .. })
    }

    fn visible_updater_install(&self) -> UpdaterInstallSnapshot {
        match &self.updater_install {
            UpdaterInstallSnapshot::Succeeded { install_id, .. }
            | UpdaterInstallSnapshot::Failed { install_id, .. }
                if *install_id <= self.acknowledged_updater_install_id =>
            {
                UpdaterInstallSnapshot::Idle
            }
            other => other.clone(),
        }
    }

    fn boot_state(&self, document_id: u64) -> MainWindowBootState {
        MainWindowBootState {
            document_id,
            skip_startup_update_check: self.startup_update_check_settled
                || self.installed_update_version.is_some(),
            installed_update_version: self.installed_update_version.clone(),
            stream_read_only_on_mount: self.stream_read_only_on_mount,
            updater_install: self.visible_updater_install(),
        }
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

pub(crate) struct UpdaterInstallGuard {
    inner: Arc<Mutex<MainWindowInner>>,
    install_id: u64,
    version: String,
    finalized: bool,
}

impl UpdaterInstallGuard {
    pub(crate) fn install_id(&self) -> u64 {
        self.install_id
    }

    /// Atomically commits success (recording installed version + clearing busy) BEFORE any
    /// completion event is emitted, so a post-subscribe snapshot read can never see stale busy.
    pub(crate) fn finish_succeeded(mut self) {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        inner.startup_update_check_settled = true;
        if let Some(sanitized) = sanitize_version(Some(&self.version)) {
            inner.installed_update_version = Some(sanitized);
        }
        inner.updater_install = UpdaterInstallSnapshot::Succeeded {
            install_id: self.install_id,
            version: self.version.clone(),
        };
        inner.active_native_ops = inner.active_native_ops.saturating_sub(1);
        self.finalized = true;
    }

    /// Atomically commits failure (clearing busy while leaving any earlier installed version
    /// untouched) BEFORE emitting the failure event.
    pub(crate) fn finish_failed(mut self, diagnostic: String) {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        inner.updater_install = UpdaterInstallSnapshot::Failed {
            install_id: self.install_id,
            version: self.version.clone(),
            diagnostic,
        };
        inner.active_native_ops = inner.active_native_ops.saturating_sub(1);
        self.finalized = true;
    }
}

impl Drop for UpdaterInstallGuard {
    fn drop(&mut self) {
        if self.finalized {
            return;
        }
        let mut inner = self.inner.lock().expect("main window state poisoned");
        inner.updater_install = UpdaterInstallSnapshot::Failed {
            install_id: self.install_id,
            version: self.version.clone(),
            diagnostic: "Update installation ended unexpectedly.".to_string(),
        };
        inner.active_native_ops = inner.active_native_ops.saturating_sub(1);
        self.finalized = true;
    }
}

pub(crate) enum UpdaterInstallStart {
    Started(UpdaterInstallGuard),
    AlreadyInstalled,
}

impl MainWindowState {
    /// Bidirectional guard: blocks native maintenance/install mutations while an app update is
    /// actively downloading or installing (on Windows, updater completion exits the process).
    pub(crate) fn try_acquire_native_operation(&self) -> Result<NativeOperationGuard, String> {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.is_updater_running() {
            return Err("An application update is currently installing.".to_string());
        }
        inner.active_native_ops += 1;
        Ok(NativeOperationGuard {
            inner: Arc::clone(&self.inner),
        })
    }

    pub(crate) fn is_active_document(&self, generation: u64, document_id: u64) -> bool {
        let inner = self.inner.lock().expect("main window state poisoned");
        !inner.quitting
            && inner.current_live_generation() == Some(generation)
            && inner.active_document == Some((generation, document_id))
    }

    pub(crate) fn updater_install_snapshot(&self) -> UpdaterInstallSnapshot {
        self.inner
            .lock()
            .expect("main window state poisoned")
            .visible_updater_install()
    }

    /// Marks a terminal updater install result as seen/handled by the user so future tray
    /// recreations do not re-display the dismissed prompt; never acknowledges running/newer IDs.
    pub(crate) fn acknowledge_updater_install(&self, install_id: u64) -> bool {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        let matches_terminal = matches!(
            inner.updater_install,
            UpdaterInstallSnapshot::Succeeded { install_id: cur, .. }
            | UpdaterInstallSnapshot::Failed { install_id: cur, .. }
                if cur == install_id
        );
        if !matches_terminal {
            return false;
        }
        inner.acknowledged_updater_install_id =
            inner.acknowledged_updater_install_id.max(install_id);
        true
    }

    pub(crate) fn try_start_updater_install(
        &self,
        generation: u64,
        document_id: u64,
        version: &str,
        maintenance_busy: bool,
    ) -> Result<UpdaterInstallStart, String> {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.quitting || inner.current_ready_generation() != Some(generation) {
            return Err("main window is closing or stale".to_string());
        }
        if inner.active_document != Some((generation, document_id)) {
            return Err("main window document is stale".to_string());
        }
        if inner.installed_update_version.as_deref() == Some(version) {
            return Ok(UpdaterInstallStart::AlreadyInstalled);
        }
        if inner.is_updater_running() {
            return Err("An update installation is already in progress.".to_string());
        }
        if inner.active_native_ops > 0 || maintenance_busy {
            return Err(
                "Wait for the current maintenance operation to finish before installing an update."
                    .to_string(),
            );
        }
        inner.next_updater_install_id += 1;
        let install_id = inner.next_updater_install_id;
        let version_owned = sanitize_version(Some(version)).unwrap_or_else(|| version.to_string());
        inner.updater_install = UpdaterInstallSnapshot::Running {
            install_id,
            version: version_owned.clone(),
        };
        inner.active_native_ops += 1;
        Ok(UpdaterInstallStart::Started(UpdaterInstallGuard {
            inner: Arc::clone(&self.inner),
            install_id,
            version: version_owned,
            finalized: false,
        }))
    }

    pub(crate) fn installed_update_version(&self) -> Option<String> {
        self.inner
            .lock()
            .expect("main window state poisoned")
            .installed_update_version
            .clone()
    }

    /// Invoked from WebView2 `ContentLoading` / WKWebView `did_commit_navigation` in strict
    /// browser top-level navigation order so reloads immediately evict orphaned UI leases.
    pub(crate) fn on_top_level_page_load_started(&self) {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if let Some(generation) = inner.current_live_generation() {
            inner.advance_document(generation);
        }
    }

    pub(crate) fn begin_document(&self, generation: u64) -> Result<MainWindowBootState, String> {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.quitting || inner.current_live_generation() != Some(generation) {
            return Err("main window is closing or stale".to_string());
        }
        let Some((active_gen, document_id)) = inner.active_document else {
            return Err("main window has no active document".to_string());
        };
        if active_gen != generation {
            return Err("main window generation mismatch".to_string());
        }
        // `main.tsx` applies `restoreTrayRoute()` synchronously before calling this command.
        inner.route_applied = true;
        Ok(inner.boot_state(document_id))
    }

    pub(crate) fn acquire_frontend_lease(
        &self,
        generation: u64,
        document_id: u64,
    ) -> Result<u64, String> {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if inner.quitting || inner.current_ready_generation() != Some(generation) {
            return Err("main window is closing or stale".to_string());
        }
        if inner.active_document != Some((generation, document_id)) {
            return Err("main window document is stale".to_string());
        }
        if inner.is_updater_running() {
            return Err("An application update is currently installing.".to_string());
        }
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
        document_id: u64,
        seq: u64,
        route: &str,
        history_search: Option<&str>,
    ) -> bool {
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
        if inner.active_document != Some((generation, document_id)) {
            return false;
        }
        if seq <= inner.last_route_seq {
            return false;
        }
        let sanitized_route = sanitize_restore_route(route);
        if let Some(Some(authoritative)) = closing_authoritative {
            if sanitized_route != authoritative {
                return false;
            }
        }
        inner.route_applied = true;
        inner.last_route_seq = seq;
        if is_history_list_route(&sanitized_route) {
            inner.last_history_list_search = history_list_search_from_route(&sanitized_route);
        }
        if !is_stream_route(&sanitized_route) {
            inner.stream_read_only_on_mount = false;
        }
        inner.last_route = sanitized_route;
        inner.last_history_search = sanitize_history_search(history_search);
        true
    }

    pub(crate) fn record_closing_url(&self, generation: u64, raw_route: &str) -> bool {
        let mut inner = self.inner.lock().expect("main window state poisoned");
        if !inner.route_applied {
            // The recreated WebView closed before JS applied the restored route;
            // keep the previous snapshot instead of overwriting it with default `/`.
            return false;
        }
        let sanitized = sanitize_restore_route(raw_route);
        let matches_closing = matches!(
            inner.phase,
            WindowPhase::Closing { generation: g, .. } if g == generation
        );
        if !matches_closing {
            return false;
        }
        if let WindowPhase::Closing {
            authoritative_route,
            ..
        } = &mut inner.phase
        {
            *authoritative_route = Some(sanitized.clone());
        }
        if inner.last_route != sanitized {
            // If the user clicked a History run card and closed before React's async
            // route sync arrived, preserve the return filter/pagination from the list URL.
            let preserved_history_search = if is_history_detail_route(&sanitized)
                && is_history_list_route(&inner.last_route)
            {
                inner.last_history_list_search.clone()
            } else {
                None
            };
            if is_history_list_route(&sanitized) {
                inner.last_history_list_search = history_list_search_from_route(&sanitized);
            }
            if !is_stream_route(&sanitized) {
                inner.stream_read_only_on_mount = false;
            }
            inner.last_route = sanitized;
            inner.last_history_search = preserved_history_search;
        }
        true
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

    pub(crate) fn on_destroyed(&self) -> Option<(u64, RecreateRouteSeed)> {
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
                let (generation, seed) = inner.begin_create();
                RestorePlan::Create { generation, seed }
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
            inner.purge_generation(generation);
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
pub async fn begin_main_window_document(
    state: tauri::State<'_, MainWindowState>,
    generation: u64,
) -> Result<MainWindowBootState, String> {
    state.begin_document(generation)
}

#[tauri::command]
#[specta::specta]
pub async fn sync_main_window_route(
    state: tauri::State<'_, MainWindowState>,
    generation: u64,
    document_id: u64,
    seq: u64,
    route: String,
    history_search: Option<String>,
) -> Result<(), String> {
    let _ = state.sync_route(
        generation,
        document_id,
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
    document_id: u64,
) -> Result<u64, String> {
    state.acquire_frontend_lease(generation, document_id)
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

pub(crate) fn handle_page_load(
    webview: &tauri::Webview,
    payload: &tauri::webview::PageLoadPayload<'_>,
) {
    if webview.label() != MAIN_WINDOW_LABEL {
        return;
    }
    if matches!(payload.event(), tauri::webview::PageLoadEvent::Started) {
        webview
            .state::<MainWindowState>()
            .on_top_level_page_load_started();
        webview
            .state::<crate::commands::updater::AppUpdaterState>()
            .clear_pending();
    }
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
    window
        .state::<crate::commands::updater::AppUpdaterState>()
        .clear_pending();
    let state = window.state::<MainWindowState>().inner().clone();
    if let Some((generation, seed)) = state.on_destroyed() {
        spawn_recreate_main_window(window.app_handle().clone(), state, generation, seed);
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
    seed: RecreateRouteSeed,
) {
    // Creating a WebView2 window synchronously inside a Windows event or tray
    // callback deadlocks the event loop (wry#583).
    tauri::async_runtime::spawn_blocking(move || {
        recreate_main_window(&app, &state, generation, &seed);
    });
}

fn recreate_main_window(
    app: &tauri::AppHandle,
    state: &MainWindowState,
    generation: u64,
    seed: &RecreateRouteSeed,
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
    let init_script = recreation_init_script(generation, seed);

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
        RestorePlan::Create { generation, seed } => {
            spawn_recreate_main_window(app.clone(), state, generation, seed);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashSet;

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
        let boot = state.begin_document(1).unwrap();
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::ExitApp
        );
        // Once ExitApp won, queued frontend leases must be rejected and exit must not be blocked.
        assert!(state.acquire_frontend_lease(1, boot.document_id).is_err());
        assert!(!state.should_prevent_exit(None));
        assert_eq!(state.plan_restore(), RestorePlan::None);
    }

    #[test]
    fn restore_during_closing_is_coalesced_and_triggered_on_destroyed() {
        let state = MainWindowState::default();
        let boot1 = state.begin_document(1).unwrap();
        assert!(state.sync_route(1, boot1.document_id, 1, "/stream", None));

        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::IgnoreAlreadyClosing
        );
        assert_eq!(state.plan_restore(), RestorePlan::None);

        let (gen2, seed2) = state
            .on_destroyed()
            .expect("pending restore triggers recreate");
        assert_eq!(gen2, 2);
        assert_eq!(seed2.route, "/stream");
        assert!(state.should_prevent_exit(None));
        assert!(!state.should_prevent_exit(None));

        assert_eq!(state.plan_restore(), RestorePlan::None);
        assert!(state.finish_create(2, true));
        let boot2 = state.begin_document(2).unwrap();
        assert!(boot2.stream_read_only_on_mount);

        // Reloading on /stream without navigating away preserves stream_read_only_on_mount.
        state.on_top_level_page_load_started();
        let boot2_reloaded = state.begin_document(2).unwrap();
        assert_ne!(boot2_reloaded.document_id, boot2.document_id);
        assert!(boot2_reloaded.stream_read_only_on_mount);

        // Navigating away from /stream clears read-only mode in Rust.
        assert!(state.sync_route(2, boot2_reloaded.document_id, 1, "/about", None));
        let boot2_after_nav = state.begin_document(2).unwrap();
        assert!(!boot2_after_nav.stream_read_only_on_mount);
        assert_eq!(state.plan_restore(), RestorePlan::FocusExisting);
    }

    #[test]
    fn fast_second_close_before_js_applies_restored_route_preserves_saved_snapshot() {
        let state = MainWindowState::default();
        let boot1 = state.begin_document(1).unwrap();
        assert!(state.sync_route(
            1,
            boot1.document_id,
            1,
            "/history/run-42",
            Some("?hero=Mak&page=3")
        ));
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        assert!(state.on_destroyed().is_none());

        let RestorePlan::Create {
            generation: 2,
            seed,
        } = state.plan_restore()
        else {
            panic!("expected recreate plan for generation 2");
        };
        assert_eq!(seed.route, "/history/run-42");
        assert_eq!(seed.history_search.as_deref(), Some("?hero=Mak&page=3"));
        assert!(state.finish_create(2, true));

        // Close generation 2 BEFORE main.tsx runs restoreTrayRoute() / begin_document(2).
        // Native webview.url() still reports default `/` — it must NOT overwrite the snapshot.
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 2 }
        );
        assert!(!state.record_closing_url(2, "/"));
        assert!(state.on_destroyed().is_none());

        let RestorePlan::Create {
            generation: 3,
            seed: seed3,
        } = state.plan_restore()
        else {
            panic!("expected recreate plan for generation 3");
        };
        assert_eq!(seed3.route, "/history/run-42");
        assert_eq!(seed3.history_search.as_deref(), Some("?hero=Mak&page=3"));
    }

    #[test]
    fn ordered_page_load_evicts_prior_doc_leases_and_late_a_ipc_cannot_evict_doc_b() {
        let state = MainWindowState::default();
        state.on_top_level_page_load_started();
        let boot_a = state.begin_document(1).unwrap();
        let lease_a = state.acquire_frontend_lease(1, boot_a.document_id).unwrap();

        // Reload commits doc B before any delayed IPC from doc A arrives.
        state.on_top_level_page_load_started();
        let boot_b = state.begin_document(1).unwrap();
        assert_ne!(boot_b.document_id, boot_a.document_id);
        assert!(!state.active_lease_ids().contains(&lease_a));

        let lease_b = state.acquire_frontend_lease(1, boot_b.document_id).unwrap();

        // Delayed IPC from doc A cannot acquire leases, cannot sync routes, and cannot evict doc B.
        assert!(state.acquire_frontend_lease(1, boot_a.document_id).is_err());
        assert!(!state.sync_route(1, boot_a.document_id, 99, "/about", None));
        assert_eq!(state.active_lease_ids(), HashSet::from([lease_b]));
        assert_eq!(
            state.decide_close(false, false, false),
            CloseAction::HideToTray
        );
    }

    #[test]
    fn closing_detail_route_preserves_history_search_even_when_sync_never_arrives_or_arrives_late()
    {
        let state = MainWindowState::default();
        let boot1 = state.begin_document(1).unwrap();
        assert!(state.sync_route(1, boot1.document_id, 1, "/history?hero=Mak&page=3", None));

        // User clicks Run 42 and closes immediately before GlobalShell's route sync reaches Rust.
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        assert!(state.record_closing_url(1, "/history/run-42"));
        assert!(state.on_destroyed().is_none());

        // Late sync arriving AFTER Destroyed is rejected, yet the preserved list search remains intact.
        assert!(!state.sync_route(
            1,
            boot1.document_id,
            2,
            "/history/run-42",
            Some("?hero=Mak&page=3")
        ));

        let RestorePlan::Create { seed, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert_eq!(seed.route, "/history/run-42");
        assert_eq!(seed.history_search.as_deref(), Some("?hero=Mak&page=3"));
    }

    #[test]
    fn closing_authoritative_url_overrides_stale_route_and_keeps_matching_sync() {
        let state = MainWindowState::default();
        let boot1 = state.begin_document(1).unwrap();
        assert!(state.sync_route(1, boot1.document_id, 1, "/history?hero=Mak", None));

        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        assert!(state.record_closing_url(1, "/stream"));
        assert!(!state.sync_route(1, boot1.document_id, 2, "/history?hero=Mak", None));
        assert!(state.sync_route(1, boot1.document_id, 3, "/stream", None));
        assert!(state.on_destroyed().is_none());

        let RestorePlan::Create { seed, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert_eq!(seed.route, "/stream");
        assert_eq!(seed.history_search, None);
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
        assert!(!state.finish_create(generation, true));
        assert!(state.should_prevent_exit(None));
    }

    #[test]
    fn installed_version_and_settled_state_survive_both_recreate_and_same_gen_reload() {
        let state = MainWindowState::default();
        assert!(!state.mark_startup_update_check_settled(99, Some("7.2.0")));
        assert!(state.mark_startup_update_check_settled(1, Some("7.2.0")));

        // Same-generation reload reads live state from Rust (no amnesia).
        state.on_top_level_page_load_started();
        let reloaded = state.begin_document(1).unwrap();
        assert!(reloaded.skip_startup_update_check);
        assert_eq!(reloaded.installed_update_version.as_deref(), Some("7.2.0"));

        // Destroy + recreate also preserves it.
        assert_eq!(
            state.decide_close(true, false, false),
            CloseAction::DestroyToTray { generation: 1 }
        );
        assert!(state.on_destroyed().is_none());
        let RestorePlan::Create { generation: 2, .. } = state.plan_restore() else {
            panic!("expected create plan");
        };
        assert!(state.finish_create(2, true));
        let recreated = state.begin_document(2).unwrap();
        assert!(recreated.skip_startup_update_check);
        assert_eq!(recreated.installed_update_version.as_deref(), Some("7.2.0"));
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
        assert_eq!(
            history_list_search_from_route("/history?hero=Mak&page=2#top").as_deref(),
            Some("?hero=Mak&page=2")
        );
        assert_eq!(history_list_search_from_route("/history"), None);
        let url = tauri::Url::parse("http://tauri.localhost/history/run-9?tab=1#top").unwrap();
        assert_eq!(route_from_url(&url), "/history/run-9?tab=1#top");
    }

    #[test]
    fn recreation_init_script_embeds_source_and_escapes_closing_tags() {
        let seed = RecreateRouteSeed {
            route: "/history/\"run\"</script>".to_string(),
            history_search: Some("?hero=Mak&page=3".to_string()),
        };
        let script = recreation_init_script(3, &seed);
        assert!(!script.contains("</script>"));
        assert!(!script.contains(INIT_SCRIPT_GEN_SENTINEL));
        assert!(!script.contains(INIT_SCRIPT_STATE_SENTINEL));
        assert!(script.contains(")(3, {"));
    }
}

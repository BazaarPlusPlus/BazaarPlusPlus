use std::sync::Arc;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum GhostPermissionState {
    Authorized,
    NotDetermined,
    Denied,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct GhostNotificationPayload {
    pub locator: String,
    pub account_id: String,
    pub expires_at_ms: i64,
    pub locale: String,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct GhostNotificationClick {
    pub locator: String,
    pub account_id: String,
    pub expires_at_ms: i64,
}

pub type NotificationClickCallback = Arc<dyn Fn(GhostNotificationClick) + Send + Sync>;

pub trait GhostNotifier: Send + Sync {
    fn permission_state(&self) -> GhostPermissionState;
    fn request_permission(&self) -> GhostPermissionState;
    fn post_notification(
        &self,
        payload: &GhostNotificationPayload,
        on_click: NotificationClickCallback,
    ) -> anyhow::Result<()>;
    fn activate_click_listener(&self) -> anyhow::Result<()> {
        Ok(())
    }
    fn deactivate_click_listener(&self) {}
}

pub fn localized_notification_copy(locale: &str) -> (&'static str, &'static str) {
    let normalized = locale.trim().to_ascii_lowercase();
    if normalized.starts_with("zh-hant")
        || normalized.starts_with("zh_hant")
        || normalized.starts_with("zh-tw")
        || normalized.starts_with("zh-hk")
        || normalized.starts_with("zh-mo")
    {
        (
            "新的幽靈對局",
            "有玩家挑戰了你的幽靈陣容，點擊直接觀看重播。",
        )
    } else if normalized.starts_with("zh") {
        (
            "新的幽灵对局",
            "有玩家挑战了你的幽灵阵容，点击直接观看回放。",
        )
    } else {
        (
            "New Ghost Battle",
            "A player faced your ghost board. Click to watch the replay.",
        )
    }
}

pub fn build_platform_notifier(on_click: NotificationClickCallback) -> Arc<dyn GhostNotifier> {
    #[cfg(target_os = "macos")]
    {
        Arc::new(macos_impl::MacOsGhostNotifier::new(on_click))
    }
    #[cfg(target_os = "windows")]
    {
        Arc::new(windows_impl::WindowsGhostNotifier::new(on_click))
    }
    #[cfg(not(any(target_os = "macos", target_os = "windows")))]
    {
        let _ = on_click;
        Arc::new(UnsupportedGhostNotifier)
    }
}

#[cfg(not(any(target_os = "macos", target_os = "windows")))]
struct UnsupportedGhostNotifier;

#[cfg(not(any(target_os = "macos", target_os = "windows")))]
impl GhostNotifier for UnsupportedGhostNotifier {
    fn permission_state(&self) -> GhostPermissionState {
        GhostPermissionState::Denied
    }

    fn request_permission(&self) -> GhostPermissionState {
        GhostPermissionState::Denied
    }

    fn post_notification(
        &self,
        _payload: &GhostNotificationPayload,
        _on_click: NotificationClickCallback,
    ) -> anyhow::Result<()> {
        anyhow::bail!("Desktop notifications are unsupported on this OS")
    }
}

#[cfg(target_os = "windows")]
pub fn init_windows_app_identity() {
    windows_impl::init_app_identity();
}

#[cfg(any(target_os = "windows", test))]
pub(crate) fn escape_toast_xml(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    for ch in input.chars() {
        match ch {
            '&' => out.push_str("&amp;"),
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '"' => out.push_str("&quot;"),
            '\'' => out.push_str("&apos;"),
            _ => out.push(ch),
        }
    }
    out
}

#[cfg(any(target_os = "windows", test))]
const NOTIFICATION_ICON_FILE: &str = "notification-icon.png";

#[cfg(any(target_os = "windows", test))]
const APP_ICON_PNG: &[u8] = include_bytes!("../../icons/icon.png");

#[cfg(target_os = "windows")]
const MAX_RETAINED_TOASTS: usize = 16;

#[cfg(any(target_os = "windows", test))]
fn ensure_notification_icon(dir: &std::path::Path) -> anyhow::Result<std::path::PathBuf> {
    use anyhow::Context as _;
    use std::io::Write as _;

    std::fs::create_dir_all(dir).with_context(|| {
        format!(
            "Failed to create notification icon directory {}",
            dir.display()
        )
    })?;
    let path = dir.join(NOTIFICATION_ICON_FILE);
    if std::fs::read(&path).ok().as_deref() == Some(APP_ICON_PNG) {
        return Ok(path);
    }

    let mut temp = tempfile::NamedTempFile::new_in(dir)
        .with_context(|| format!("Failed to stage notification icon in {}", dir.display()))?;
    temp.write_all(APP_ICON_PNG)
        .context("Failed to write notification icon bytes")?;
    temp.persist(&path)
        .map_err(|err| err.error)
        .with_context(|| format!("Failed to persist notification icon {}", path.display()))?;
    Ok(path)
}

#[cfg(any(target_os = "windows", test))]
const HRESULT_ERROR_NOT_FOUND: u32 = 0x8007_0490;

#[cfg(any(target_os = "windows", test))]
const TOAST_LAUNCH_PREFIX: &str = "bpp-ghost-v1:";

#[cfg(any(target_os = "windows", test))]
const MAX_TOAST_LAUNCH_ARGS_LEN: usize = 1024;

#[cfg(any(target_os = "windows", test))]
const MAX_TOAST_ACCOUNT_ID_LEN: usize = 128;

#[cfg(any(target_os = "windows", test))]
const MAX_TOAST_CLICK_ID_LEN: usize = 64;

#[cfg(any(target_os = "windows", test))]
const MAX_CLAIMED_CLICK_IDS: usize = 64;

#[cfg(any(target_os = "windows", test))]
#[derive(serde::Serialize, serde::Deserialize)]
#[serde(deny_unknown_fields)]
struct ToastLaunchEnvelope {
    l: String,
    a: String,
    e: i64,
    c: String,
}

#[cfg(any(target_os = "windows", test))]
pub(crate) fn encode_toast_launch_args(
    click: &GhostNotificationClick,
    click_id: &str,
) -> anyhow::Result<String> {
    use base64::{engine::general_purpose::URL_SAFE_NO_PAD, Engine as _};

    anyhow::ensure!(
        super::engine::is_valid_locator(&click.locator),
        "Invalid ghost notification locator"
    );
    let account_id = click.account_id.trim();
    anyhow::ensure!(
        !account_id.is_empty() && account_id.len() <= MAX_TOAST_ACCOUNT_ID_LEN,
        "Invalid ghost notification account id"
    );
    anyhow::ensure!(
        click.expires_at_ms > 0,
        "Invalid ghost notification expiration"
    );
    anyhow::ensure!(
        !click_id.is_empty()
            && click_id.len() <= MAX_TOAST_CLICK_ID_LEN
            && click_id.bytes().all(|b| b.is_ascii_graphic()),
        "Invalid ghost notification click id"
    );

    let json = serde_json::to_vec(&ToastLaunchEnvelope {
        l: click.locator.clone(),
        a: account_id.to_owned(),
        e: click.expires_at_ms,
        c: click_id.to_owned(),
    })?;
    let encoded = format!("{TOAST_LAUNCH_PREFIX}{}", URL_SAFE_NO_PAD.encode(json));
    anyhow::ensure!(
        encoded.len() <= MAX_TOAST_LAUNCH_ARGS_LEN,
        "Encoded ghost toast launch args exceed limit"
    );
    Ok(encoded)
}

#[cfg(any(target_os = "windows", test))]
pub(crate) fn decode_toast_launch_args(raw: &str) -> Option<(String, GhostNotificationClick)> {
    use base64::{engine::general_purpose::URL_SAFE_NO_PAD, Engine as _};

    if raw.len() > MAX_TOAST_LAUNCH_ARGS_LEN {
        return None;
    }
    let payload_b64 = raw.strip_prefix(TOAST_LAUNCH_PREFIX)?;
    let bytes = URL_SAFE_NO_PAD.decode(payload_b64).ok()?;
    let decoded: ToastLaunchEnvelope = serde_json::from_slice(&bytes).ok()?;
    if !super::engine::is_valid_locator(&decoded.l) {
        return None;
    }
    let account_id = decoded.a.trim();
    if account_id.is_empty() || account_id.len() > MAX_TOAST_ACCOUNT_ID_LEN {
        return None;
    }
    if decoded.e <= 0 {
        return None;
    }
    if decoded.c.is_empty()
        || decoded.c.len() > MAX_TOAST_CLICK_ID_LEN
        || !decoded.c.bytes().all(|b| b.is_ascii_graphic())
    {
        return None;
    }
    Some((
        decoded.c,
        GhostNotificationClick {
            locator: decoded.l,
            account_id: account_id.to_owned(),
            expires_at_ms: decoded.e,
        },
    ))
}

#[cfg(any(target_os = "windows", test))]
pub(crate) fn validate_clsid_braced(clsid: &str) -> anyhow::Result<()> {
    let bytes = clsid.as_bytes();
    let valid = bytes.len() == 38
        && bytes[0] == b'{'
        && bytes[37] == b'}'
        && bytes[9] == b'-'
        && bytes[14] == b'-'
        && bytes[19] == b'-'
        && bytes[24] == b'-'
        && bytes[1..37]
            .iter()
            .enumerate()
            .all(|(idx, b)| matches!(idx, 8 | 13 | 18 | 23) || b.is_ascii_hexdigit());
    anyhow::ensure!(valid, "Invalid braced COM CLSID");
    Ok(())
}

#[cfg(any(target_os = "windows", test))]
pub(crate) fn format_local_server_command(exe_path: &std::path::Path) -> anyhow::Result<String> {
    let raw = exe_path
        .to_str()
        .ok_or_else(|| anyhow::anyhow!("Executable path is not valid UTF-8"))?;
    anyhow::ensure!(
        !raw.is_empty() && !raw.chars().any(|ch| ch == '"' || ch.is_control()),
        "Executable path contains invalid characters for COM LocalServer32"
    );
    Ok(format!(
        "\"{raw}\" {}",
        crate::headless::TOAST_ACTIVATED_ARG
    ))
}

#[cfg(any(target_os = "windows", test))]
pub(crate) fn parse_local_server_exe(command: &str) -> Option<&str> {
    let trimmed = command.trim();
    let rest = trimmed.strip_prefix('"')?;
    let end_quote = rest.find('"')?;
    let exe = &rest[..end_quote];
    let args = rest[end_quote + 1..].trim();
    if exe.is_empty() || args != crate::headless::TOAST_ACTIVATED_ARG {
        return None;
    }
    Some(exe)
}

#[cfg(any(target_os = "windows", test))]
pub(crate) fn is_cargo_target_exe(path: &std::path::Path) -> bool {
    let normalized = path.to_string_lossy().replace('\\', "/");
    let segments: Vec<&str> = normalized.split('/').collect();
    segments.windows(2).any(|pair| {
        pair[0].eq_ignore_ascii_case("target")
            && (pair[1].eq_ignore_ascii_case("debug")
                || pair[1].eq_ignore_ascii_case("release")
                || pair[1].eq_ignore_ascii_case("deps"))
    })
}

#[cfg(any(target_os = "windows", test))]
pub(crate) fn should_update_local_server(
    current_exe: &std::path::Path,
    existing_command: Option<&str>,
    existing_exe_exists: bool,
) -> bool {
    if !is_cargo_target_exe(current_exe) {
        return true;
    }
    let Some(existing_exe) = existing_command.and_then(parse_local_server_exe) else {
        return true;
    };
    !(existing_exe_exists && !is_cargo_target_exe(std::path::Path::new(existing_exe)))
}

#[cfg(any(target_os = "windows", test))]
#[derive(Default)]
struct ActivationGateState {
    accepting: bool,
    in_flight: usize,
}

#[cfg(any(target_os = "windows", test))]
struct ActivationGate {
    state: std::sync::Mutex<ActivationGateState>,
    drained: std::sync::Condvar,
}

#[cfg(any(target_os = "windows", test))]
struct ActivationGuard {
    gate: Arc<ActivationGate>,
}

#[cfg(any(target_os = "windows", test))]
impl Drop for ActivationGuard {
    fn drop(&mut self) {
        let mut guard = self
            .gate
            .state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        guard.in_flight = guard.in_flight.saturating_sub(1);
        if guard.in_flight == 0 {
            self.gate.drained.notify_all();
        }
    }
}

#[cfg(any(target_os = "windows", test))]
impl ActivationGate {
    fn new_open() -> Arc<Self> {
        Arc::new(Self {
            state: std::sync::Mutex::new(ActivationGateState {
                accepting: true,
                in_flight: 0,
            }),
            drained: std::sync::Condvar::new(),
        })
    }

    fn try_enter(self: &Arc<Self>) -> Option<ActivationGuard> {
        let mut guard = self
            .state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        if !guard.accepting {
            return None;
        }
        guard.in_flight += 1;
        Some(ActivationGuard {
            gate: Arc::clone(self),
        })
    }

    fn close(&self) {
        let mut guard = self
            .state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        guard.accepting = false;
    }

    fn wait_drained(&self, timeout: std::time::Duration) -> bool {
        let guard = self
            .state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let (guard, _) = self
            .drained
            .wait_timeout_while(guard, timeout, |state| state.in_flight > 0)
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        guard.in_flight == 0
    }
}

#[cfg(any(target_os = "windows", test))]
fn is_fresh_aumid_setting_hresult(hresult: u32) -> bool {
    // Windows 11 returns ERROR_NOT_FOUND (0x80070490) for a freshly registered HKCU
    // AppUserModelId until its first toast creates the per-app notification entry.
    hresult == HRESULT_ERROR_NOT_FOUND
}

#[cfg(any(target_os = "windows", test))]
struct ClickDeduper {
    items: std::collections::VecDeque<String>,
    capacity: usize,
}

#[cfg(any(target_os = "windows", test))]
impl ClickDeduper {
    fn new(capacity: usize) -> Self {
        Self {
            items: std::collections::VecDeque::with_capacity(capacity),
            capacity,
        }
    }

    fn claim(&mut self, click_id: &str) -> bool {
        if click_id.is_empty() || self.capacity == 0 {
            return false;
        }
        if self.items.iter().any(|existing| existing == click_id) {
            return false;
        }
        if self.items.len() >= self.capacity {
            self.items.pop_front();
        }
        self.items.push_back(click_id.to_owned());
        true
    }
}

#[cfg(any(target_os = "windows", test))]
struct RetainedQueue<T> {
    items: std::collections::VecDeque<(u64, T)>,
    capacity: usize,
}

#[cfg(any(target_os = "windows", test))]
impl<T> RetainedQueue<T> {
    fn new(capacity: usize) -> Self {
        Self {
            items: std::collections::VecDeque::with_capacity(capacity),
            capacity,
        }
    }

    fn insert_pending(&mut self, id: u64, value: T) {
        if self.capacity > 0 {
            self.items.push_back((id, value));
        }
    }

    fn trim_to_capacity(&mut self) -> Vec<T> {
        let mut evicted = Vec::new();
        while self.items.len() > self.capacity {
            if let Some((_, old)) = self.items.pop_front() {
                evicted.push(old);
            }
        }
        evicted
    }

    fn remove(&mut self, id: u64) -> Option<T> {
        let pos = self.items.iter().position(|(item_id, _)| *item_id == id)?;
        self.items.remove(pos).map(|(_, value)| value)
    }

    fn remove_where(&mut self, predicate: impl Fn(&T) -> bool) -> Option<T> {
        let pos = self.items.iter().position(|(_, value)| predicate(value))?;
        self.items.remove(pos).map(|(_, value)| value)
    }

    fn drain_all(&mut self) -> Vec<T> {
        self.items.drain(..).map(|(_, value)| value).collect()
    }

    #[cfg(test)]
    fn len(&self) -> usize {
        self.items.len()
    }
}

#[cfg(any(target_os = "windows", test))]
struct ClickBridgeState<T> {
    active_toasts: std::sync::Mutex<RetainedQueue<T>>,
    claimed_clicks: std::sync::Mutex<ClickDeduper>,
}

#[cfg(any(target_os = "windows", test))]
impl<T> ClickBridgeState<T> {
    fn new(retained_capacity: usize, claimed_capacity: usize) -> Self {
        Self {
            active_toasts: std::sync::Mutex::new(RetainedQueue::new(retained_capacity)),
            claimed_clicks: std::sync::Mutex::new(ClickDeduper::new(claimed_capacity)),
        }
    }
}

#[cfg(any(target_os = "windows", test))]
fn take_retained_entry<T>(bridge: &std::sync::Weak<ClickBridgeState<T>>, id: u64) -> Option<T> {
    let strong = bridge.upgrade()?;
    let mut guard = strong
        .active_toasts
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner);
    guard.remove(id)
}

#[cfg(any(target_os = "windows", test))]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum ActivationDispatch {
    Dispatched,
    Deduplicated,
    BridgeDropped,
}

#[cfg(any(target_os = "windows", test))]
fn dispatch_deduped_activation<T, FMatch, FInvoke>(
    bridge: &std::sync::Weak<ClickBridgeState<T>>,
    toast_id: Option<u64>,
    click_id: &str,
    matches_click: FMatch,
    invoke: FInvoke,
) -> ActivationDispatch
where
    FMatch: Fn(&T) -> bool,
    FInvoke: FnOnce(),
{
    let Some(strong) = bridge.upgrade() else {
        return ActivationDispatch::BridgeDropped;
    };
    let claimed = {
        let mut guard = strong
            .claimed_clicks
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        guard.claim(click_id)
    };
    if !claimed {
        return ActivationDispatch::Deduplicated;
    }
    // Keep any matching retained entry alive across `invoke` and avoid re-entrant handler removal
    // inside an OS callback; Action Center or cold-launch clicks may have no retained entry.
    let _removed = {
        let mut guard = strong
            .active_toasts
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        match toast_id {
            Some(id) => guard.remove(id),
            None => guard.remove_where(matches_click),
        }
    };
    invoke();
    ActivationDispatch::Dispatched
}

#[cfg(any(target_os = "windows", test))]
fn handle_retained_dismiss<T>(
    bridge: &std::sync::Weak<ClickBridgeState<T>>,
    id: u64,
    timed_out: bool,
) -> bool {
    // `TimedOut` moves the toast into Action Center where clicks can still fire `Activated`.
    if timed_out {
        return false;
    }
    take_retained_entry(bridge, id).is_some()
}

#[cfg(any(target_os = "windows", test))]
fn retain_and_show<T, E, FShow, FDetach>(
    queue: &std::sync::Mutex<RetainedQueue<T>>,
    id: u64,
    value: T,
    show: FShow,
    mut detach: FDetach,
) -> Result<(), E>
where
    FShow: FnOnce() -> Result<(), E>,
    FDetach: FnMut(T),
{
    // Retain before `show()` so an immediate callback sees the entry, but defer capacity
    // eviction until `show()` succeeds so a failed 17th toast never drops the 1st toast.
    {
        let mut guard = queue.lock().expect("windows active toasts lock poisoned");
        guard.insert_pending(id, value);
    }

    match show() {
        Ok(()) => {
            let evicted = {
                let mut guard = queue.lock().expect("windows active toasts lock poisoned");
                guard.trim_to_capacity()
            };
            for old in evicted {
                detach(old);
            }
            Ok(())
        }
        Err(err) => {
            let removed = {
                let mut guard = queue.lock().expect("windows active toasts lock poisoned");
                guard.remove(id)
            };
            if let Some(entry) = removed {
                detach(entry);
            }
            Err(err)
        }
    }
}

#[cfg(target_os = "windows")]
mod windows_impl {
    use super::{
        decode_toast_launch_args, dispatch_deduped_activation, encode_toast_launch_args,
        ensure_notification_icon, escape_toast_xml, format_local_server_command,
        handle_retained_dismiss, is_fresh_aumid_setting_hresult, localized_notification_copy,
        parse_local_server_exe, retain_and_show, should_update_local_server, take_retained_entry,
        validate_clsid_braced, ActivationDispatch, ActivationGate, ClickBridgeState,
        GhostNotificationClick, GhostNotificationPayload, GhostNotifier, GhostPermissionState,
        NotificationClickCallback, MAX_CLAIMED_CLICK_IDS, MAX_RETAINED_TOASTS,
        MAX_TOAST_LAUNCH_ARGS_LEN,
    };
    use anyhow::Context as _;
    use std::{
        ffi::{c_void, OsStr},
        os::windows::ffi::OsStrExt as _,
        path::Path,
        sync::{
            atomic::{AtomicBool, AtomicU64, Ordering},
            mpsc, Arc, Mutex, Weak,
        },
        thread::JoinHandle,
        time::Duration,
    };
    use windows::{
        core::{
            implement, IInspectable, IUnknown, Interface as _, Ref, BOOL, GUID, HSTRING, PCWSTR,
        },
        Data::Xml::Dom::XmlDocument,
        Foundation::TypedEventHandler,
        Win32::{
            Foundation::{CLASS_E_NOAGGREGATION, ERROR_FILE_NOT_FOUND, E_FAIL, E_POINTER},
            System::{
                Com::{
                    CoInitializeEx, CoRegisterClassObject, CoRevokeClassObject, CoUninitialize,
                    IClassFactory, IClassFactory_Impl, CLSCTX_LOCAL_SERVER, COINIT_MULTITHREADED,
                    REGCLS_MULTIPLEUSE,
                },
                Registry::{
                    RegCloseKey, RegCreateKeyExW, RegDeleteValueW, RegSetValueExW, HKEY,
                    HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_SET_VALUE,
                    REG_OPTION_NON_VOLATILE, REG_SZ,
                },
            },
            UI::{
                Notifications::{
                    INotificationActivationCallback, INotificationActivationCallback_Impl,
                    NOTIFICATION_USER_INPUT_DATA,
                },
                Shell::SetCurrentProcessExplicitAppUserModelID,
            },
        },
        UI::Notifications::{
            NotificationSetting, ToastDismissalReason, ToastDismissedEventArgs,
            ToastFailedEventArgs, ToastNotification, ToastNotificationManager,
        },
    };

    const APP_AUMID: &str = "com.bazaarplusplus.bppinstaller";
    const APP_DISPLAY_NAME: &str = "BazaarPlusPlus";
    const AUMID_REG_PREFIX: &str = r"Software\Classes\AppUserModelId\";
    const CLSID_REG_PREFIX: &str = r"Software\Classes\CLSID\";
    const MAX_COM_AUMID_UNITS: usize = 256;
    const ACTIVATION_DRAIN_TIMEOUT: Duration = Duration::from_secs(5);
    pub(super) const TOAST_ACTIVATOR_CLSID_STR: &str = "{8B6B4F7A-9C3D-4E5B-A2E1-6D4C8F1A2B90}";
    pub(super) const TOAST_ACTIVATOR_CLSID: GUID =
        GUID::from_u128(0x8b6b_4f7a_9c3d_4e5b_a2e1_6d4c_8f1a_2b90);

    static AUMID_REGISTERED: AtomicBool = AtomicBool::new(false);
    static AUMID_REG_LOCK: Mutex<()> = Mutex::new(());

    struct OwnedHkey(HKEY);

    impl Drop for OwnedHkey {
        fn drop(&mut self) {
            // SAFETY: `self.0` was opened by a successful `RegCreateKeyExW` or `RegOpenKeyExW`
            // call and has not yet been closed.
            unsafe {
                let _ = RegCloseKey(self.0);
            }
        }
    }

    /// Reads a NUL-terminated UTF-16 string from `ptr`, refusing inputs exceeding `max_units`
    /// UTF-16 code units before allocating a `String`.
    ///
    /// # Safety
    /// If non-null, `ptr` must point to a readable NUL-terminated UTF-16 string.
    pub(super) unsafe fn read_pcwstr_bounded(ptr: PCWSTR, max_units: usize) -> Option<String> {
        if ptr.is_null() {
            return None;
        }
        let raw = ptr.0;
        let mut len = 0usize;
        while len <= max_units {
            // SAFETY: Caller guarantees `raw` is a readable NUL-terminated UTF-16 buffer; we
            // stop as soon as we encounter NUL or exceed `max_units`.
            if unsafe { *raw.add(len) } == 0 {
                // SAFETY: `len` code units starting at `raw` were just verified readable.
                let slice = unsafe { std::slice::from_raw_parts(raw, len) };
                return String::from_utf16(slice).ok();
            }
            len += 1;
        }
        None
    }

    pub(super) struct RetainedToast {
        click_id: String,
        toast: ToastNotification,
        activated_token: i64,
        dismissed_token: i64,
        failed_token: i64,
    }

    impl RetainedToast {
        fn detach_handlers(self) {
            let _ = self.toast.RemoveActivated(self.activated_token);
            let _ = self.toast.RemoveDismissed(self.dismissed_token);
            let _ = self.toast.RemoveFailed(self.failed_token);
        }
    }

    #[implement(INotificationActivationCallback)]
    struct ToastActivatorCallback {
        expected_aumid: String,
        gate: Arc<ActivationGate>,
        bridge: Weak<ClickBridgeState<RetainedToast>>,
        on_click: NotificationClickCallback,
    }

    impl INotificationActivationCallback_Impl for ToastActivatorCallback_Impl {
        fn Activate(
            &self,
            app_user_model_id: &PCWSTR,
            invoked_args: &PCWSTR,
            _data: *const NOTIFICATION_USER_INPUT_DATA,
            _count: u32,
        ) -> windows::core::Result<()> {
            let Some(_in_flight) = self.gate.try_enter() else {
                return Err(E_FAIL.into());
            };
            // SAFETY: Both `PCWSTR` values are checked for null inside `read_pcwstr_bounded` and
            // are supplied as NUL-terminated UTF-16 strings by Windows Shell COM activation.
            let Some(aumid) =
                (unsafe { read_pcwstr_bounded(*app_user_model_id, MAX_COM_AUMID_UNITS) })
            else {
                return Ok(());
            };
            if !aumid.eq_ignore_ascii_case(&self.expected_aumid) {
                return Ok(());
            }
            // SAFETY: See `PCWSTR` validity proof above.
            let Some(args) =
                (unsafe { read_pcwstr_bounded(*invoked_args, MAX_TOAST_LAUNCH_ARGS_LEN) })
            else {
                return Ok(());
            };
            let Some((click_id, click)) = decode_toast_launch_args(&args) else {
                return Ok(());
            };
            let on_click = Arc::clone(&self.on_click);
            match std::panic::catch_unwind(std::panic::AssertUnwindSafe(move || {
                dispatch_deduped_activation(
                    &self.bridge,
                    None,
                    &click_id,
                    |retained| retained.click_id == click_id,
                    || on_click(click),
                )
            })) {
                Ok(ActivationDispatch::Dispatched | ActivationDispatch::Deduplicated) => Ok(()),
                Ok(ActivationDispatch::BridgeDropped) | Err(_) => Err(E_FAIL.into()),
            }
        }
    }

    #[implement(IClassFactory)]
    struct ToastActivatorClassFactory {
        expected_aumid: String,
        gate: Arc<ActivationGate>,
        bridge: Weak<ClickBridgeState<RetainedToast>>,
        on_click: NotificationClickCallback,
    }

    impl IClassFactory_Impl for ToastActivatorClassFactory_Impl {
        fn CreateInstance(
            &self,
            punkouter: Ref<'_, IUnknown>,
            riid: *const GUID,
            ppvobject: *mut *mut c_void,
        ) -> windows::core::Result<()> {
            if ppvobject.is_null() {
                return Err(E_POINTER.into());
            }
            // SAFETY: `ppvobject` was verified non-null; COM requires zeroing out-pointers first.
            unsafe {
                *ppvobject = std::ptr::null_mut();
            }
            if punkouter.is_some() {
                return Err(CLASS_E_NOAGGREGATION.into());
            }
            if riid.is_null() {
                return Err(E_POINTER.into());
            }
            let callback: INotificationActivationCallback = ToastActivatorCallback {
                expected_aumid: self.expected_aumid.clone(),
                gate: Arc::clone(&self.gate),
                bridge: Weak::clone(&self.bridge),
                on_click: Arc::clone(&self.on_click),
            }
            .into();
            // SAFETY: `riid` and `ppvobject` were verified non-null and follow COM `QueryInterface` rules.
            unsafe { callback.query(riid, ppvobject).ok() }
        }

        fn LockServer(&self, _flock: BOOL) -> windows::core::Result<()> {
            Ok(())
        }
    }

    pub(super) struct ToastActivatorServer {
        pub(super) gate: Arc<ActivationGate>,
        shutdown_tx: Option<mpsc::Sender<()>>,
        join: Option<JoinHandle<()>>,
    }

    impl ToastActivatorServer {
        pub(super) fn start(
            clsid: GUID,
            expected_aumid: String,
            bridge: Weak<ClickBridgeState<RetainedToast>>,
            on_click: NotificationClickCallback,
        ) -> anyhow::Result<Self> {
            let gate = ActivationGate::new_open();
            let gate_for_thread = Arc::clone(&gate);
            let (ready_tx, ready_rx) = mpsc::sync_channel::<anyhow::Result<()>>(1);
            let (shutdown_tx, shutdown_rx) = mpsc::channel::<()>();

            let join = std::thread::Builder::new()
                .name("bpp-win-toast-com".to_owned())
                .spawn(move || {
                    // SAFETY: Dedicated MTA worker thread with no pre-existing COM apartment.
                    let init_hr = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
                    if let Err(err) = init_hr.ok() {
                        let _ = ready_tx.send(Err(anyhow::anyhow!(
                            "CoInitializeEx(MTA) failed (HRESULT 0x{:08x}): {err}",
                            err.code().0 as u32
                        )));
                        return;
                    }

                    struct ComGuard;
                    impl Drop for ComGuard {
                        fn drop(&mut self) {
                            // SAFETY: Paired 1:1 with the successful `CoInitializeEx` on this thread.
                            unsafe {
                                CoUninitialize();
                            }
                        }
                    }
                    let _com_guard = ComGuard;

                    let factory: IClassFactory = ToastActivatorClassFactory {
                        expected_aumid,
                        gate: gate_for_thread,
                        bridge,
                        on_click,
                    }
                    .into();
                    let factory_unknown: IUnknown = factory.into();
                    // SAFETY: `clsid` points to a valid GUID and `factory_unknown` is a live COM
                    // `IClassFactory` object registered for the duration of this MTA apartment.
                    let cookie = match unsafe {
                        CoRegisterClassObject(
                            &clsid,
                            &factory_unknown,
                            CLSCTX_LOCAL_SERVER,
                            REGCLS_MULTIPLEUSE,
                        )
                    } {
                        Ok(cookie) => cookie,
                        Err(err) => {
                            let _ = ready_tx.send(Err(anyhow::anyhow!(
                                "CoRegisterClassObject failed (HRESULT 0x{:08x}): {err}",
                                err.code().0 as u32
                            )));
                            return;
                        }
                    };

                    let _ = ready_tx.send(Ok(()));
                    let _ = shutdown_rx.recv();

                    // SAFETY: `cookie` was returned by `CoRegisterClassObject` on this apartment.
                    let _ = unsafe { CoRevokeClassObject(cookie) };
                    drop(factory_unknown);
                })
                .context("Failed to spawn Windows COM toast activator thread")?;

            match ready_rx.recv() {
                Ok(Ok(())) => Ok(Self {
                    gate,
                    shutdown_tx: Some(shutdown_tx),
                    join: Some(join),
                }),
                Ok(Err(err)) => {
                    let _ = join.join();
                    Err(err)
                }
                Err(_) => {
                    let _ = join.join();
                    anyhow::bail!("Windows COM toast activator thread exited before registering")
                }
            }
        }
    }

    impl Drop for ToastActivatorServer {
        fn drop(&mut self) {
            self.gate.close();
            if let Some(tx) = self.shutdown_tx.take() {
                let _ = tx.send(());
            }
            if let Some(join) = self.join.take() {
                let _ = join.join();
            }
            let _ = self.gate.wait_drained(ACTIVATION_DRAIN_TIMEOUT);
        }
    }

    pub(super) struct WindowsGhostNotifier {
        bridge: Arc<ClickBridgeState<RetainedToast>>,
        on_click: NotificationClickCallback,
        next_toast_id: AtomicU64,
        stopped: AtomicBool,
        activator_server: Mutex<Option<ToastActivatorServer>>,
    }

    impl WindowsGhostNotifier {
        pub(super) fn new(on_click: NotificationClickCallback) -> Self {
            Self {
                bridge: Arc::new(ClickBridgeState::new(
                    MAX_RETAINED_TOASTS,
                    MAX_CLAIMED_CLICK_IDS,
                )),
                on_click,
                next_toast_id: AtomicU64::new(1),
                stopped: AtomicBool::new(false),
                activator_server: Mutex::new(None),
            }
        }
    }

    impl Drop for WindowsGhostNotifier {
        fn drop(&mut self) {
            self.deactivate_click_listener();
            let remaining = {
                let Ok(mut guard) = self.bridge.active_toasts.lock() else {
                    return;
                };
                guard.drain_all()
            };
            for retained in remaining {
                retained.detach_handlers();
            }
        }
    }

    pub(super) fn init_app_identity() {
        let aumid = HSTRING::from(APP_AUMID);
        // SAFETY: `aumid` is a valid NUL-terminated UTF-16 string passed to a process-global
        // Win32 Shell API before windows or tray icons are created.
        if let Err(err) = unsafe { SetCurrentProcessExplicitAppUserModelID(&aumid) } {
            eprintln!(
                "failed to set Windows process AppUserModelId (HRESULT 0x{:08x}): {err}",
                err.code().0 as u32
            );
        }
    }

    fn encode_wide_nul(value: &OsStr) -> Vec<u16> {
        value.encode_wide().chain(std::iter::once(0)).collect()
    }

    pub(super) fn aumid_registry_subkey(aumid: &str) -> anyhow::Result<String> {
        anyhow::ensure!(
            !aumid.is_empty() && !aumid.contains('\0') && !aumid.contains('\\'),
            "Invalid Windows AppUserModelId"
        );
        Ok(format!("{AUMID_REG_PREFIX}{aumid}"))
    }

    pub(super) fn clsid_local_server_subkey(clsid: &str) -> anyhow::Result<String> {
        validate_clsid_braced(clsid)?;
        Ok(format!(r"{CLSID_REG_PREFIX}{clsid}\LocalServer32"))
    }

    fn set_reg_sz(key: HKEY, name: &str, value: &OsStr) -> anyhow::Result<()> {
        let name_w = encode_wide_nul(OsStr::new(name));
        let value_w = encode_wide_nul(value);
        // SAFETY: `value_w` is an initialized `Vec<u16>`; reinterpreting its backing buffer as
        // `len * 2` bytes is aligned for `u8` and within bounds.
        let bytes = unsafe {
            std::slice::from_raw_parts(
                value_w.as_ptr().cast::<u8>(),
                value_w.len() * std::mem::size_of::<u16>(),
            )
        };
        // SAFETY: `key` is an open registry key with `KEY_SET_VALUE`; `name_w` and `bytes` are
        // NUL-terminated UTF-16 strings for `REG_SZ`.
        unsafe { RegSetValueExW(key, PCWSTR(name_w.as_ptr()), None, REG_SZ, Some(bytes)) }
            .ok()
            .with_context(|| format!("Failed to write HKCU registry value {name}"))?;
        Ok(())
    }

    fn delete_reg_value_if_exists(key: HKEY, name: &str) -> anyhow::Result<()> {
        let name_w = encode_wide_nul(OsStr::new(name));
        // SAFETY: `key` is an open registry key with `KEY_SET_VALUE`; `name_w` is NUL-terminated UTF-16.
        let status = unsafe { RegDeleteValueW(key, PCWSTR(name_w.as_ptr())) };
        if status.is_ok() || status == ERROR_FILE_NOT_FOUND {
            return Ok(());
        }
        status
            .ok()
            .with_context(|| format!("Failed to delete HKCU registry value {name}"))
    }

    fn create_hkcu_subkey(subkey: &str) -> anyhow::Result<OwnedHkey> {
        let subkey_w = encode_wide_nul(OsStr::new(subkey));
        let mut raw_key = HKEY::default();
        // SAFETY: `subkey_w` is NUL-terminated UTF-16 and `raw_key` is a valid out pointer.
        unsafe {
            RegCreateKeyExW(
                HKEY_CURRENT_USER,
                PCWSTR(subkey_w.as_ptr()),
                None,
                None,
                REG_OPTION_NON_VOLATILE,
                KEY_SET_VALUE,
                None,
                &mut raw_key,
                None,
            )
        }
        .ok()
        .with_context(|| format!("Failed to create HKCU\\{subkey}"))?;
        Ok(OwnedHkey(raw_key))
    }

    pub(super) fn register_toast_activator_clsid_in_hkcu(
        clsid: &str,
        exe_path: &Path,
    ) -> anyhow::Result<()> {
        let subkey = clsid_local_server_subkey(clsid)?;
        let command = format_local_server_command(exe_path)?;
        let key = create_hkcu_subkey(&subkey)?;
        set_reg_sz(key.0, "", OsStr::new(&command))?;
        Ok(())
    }

    pub(super) fn is_clsid_registered(clsid: &str) -> bool {
        let Ok(subkey) = clsid_local_server_subkey(clsid) else {
            return false;
        };
        [HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE]
            .into_iter()
            .any(|root| {
                crate::services::registry::read_string(root, &subkey, "", KEY_READ)
                    .and_then(|value| parse_local_server_exe(&value).map(str::to_owned))
                    .is_some_and(|exe| Path::new(&exe).is_file())
            })
    }

    pub(super) fn register_aumid_in_hkcu(
        aumid: &str,
        display_name: &str,
        icon_path: Option<&Path>,
        custom_activator_clsid: Option<&str>,
    ) -> anyhow::Result<()> {
        let subkey = aumid_registry_subkey(aumid)?;
        if let Some(clsid) = custom_activator_clsid {
            validate_clsid_braced(clsid)?;
        }
        let key = create_hkcu_subkey(&subkey)?;

        set_reg_sz(key.0, "DisplayName", OsStr::new(display_name))?;
        match custom_activator_clsid {
            Some(clsid) => set_reg_sz(key.0, "CustomActivator", OsStr::new(clsid))?,
            None => delete_reg_value_if_exists(key.0, "CustomActivator")?,
        }
        match icon_path {
            Some(path) => set_reg_sz(key.0, "IconUri", path.as_os_str())?,
            None => delete_reg_value_if_exists(key.0, "IconUri")?,
        }
        Ok(())
    }

    pub(super) fn is_aumid_registered(aumid: &str, expected_activator: Option<&str>) -> bool {
        let Ok(subkey) = aumid_registry_subkey(aumid) else {
            return false;
        };
        [HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE]
            .into_iter()
            .any(|root| {
                let has_display =
                    crate::services::registry::read_string(root, &subkey, "DisplayName", KEY_READ)
                        .is_some_and(|value| !value.trim().is_empty());
                if !has_display {
                    return false;
                }
                match expected_activator {
                    Some(expected) => crate::services::registry::read_string(
                        root,
                        &subkey,
                        "CustomActivator",
                        KEY_READ,
                    )
                    .is_some_and(|value| value.trim().eq_ignore_ascii_case(expected)),
                    None => true,
                }
            })
    }

    fn ensure_app_aumid_registered() -> anyhow::Result<()> {
        let _guard = AUMID_REG_LOCK
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let clsid_subkey = clsid_local_server_subkey(TOAST_ACTIVATOR_CLSID_STR)?;
        let existing_cmd =
            crate::services::registry::read_string(HKEY_CURRENT_USER, &clsid_subkey, "", KEY_READ);
        let existing_exe_exists = existing_cmd
            .as_deref()
            .and_then(parse_local_server_exe)
            .is_some_and(|exe| Path::new(exe).is_file());

        let clsid_ready = match std::env::current_exe() {
            Ok(exe)
                if should_update_local_server(
                    &exe,
                    existing_cmd.as_deref(),
                    existing_exe_exists,
                ) =>
            {
                register_toast_activator_clsid_in_hkcu(TOAST_ACTIVATOR_CLSID_STR, &exe).is_ok()
                    || is_clsid_registered(TOAST_ACTIVATOR_CLSID_STR)
            }
            Ok(_) => true,
            Err(_) => is_clsid_registered(TOAST_ACTIVATOR_CLSID_STR),
        };
        anyhow::ensure!(
            clsid_ready,
            "Failed to register Windows COM toast activator CLSID"
        );

        let icon_path =
            ensure_notification_icon(&crate::services::paths::installer_cache_dir()).ok();
        match register_aumid_in_hkcu(
            APP_AUMID,
            APP_DISPLAY_NAME,
            icon_path.as_deref(),
            Some(TOAST_ACTIVATOR_CLSID_STR),
        ) {
            Ok(()) => {
                AUMID_REGISTERED.store(true, Ordering::Release);
                Ok(())
            }
            Err(_)
                if is_aumid_registered(APP_AUMID, Some(TOAST_ACTIVATOR_CLSID_STR))
                    && is_clsid_registered(TOAST_ACTIVATOR_CLSID_STR) =>
            {
                AUMID_REGISTERED.store(true, Ordering::Release);
                Ok(())
            }
            Err(err) => Err(err),
        }
    }

    fn ensure_app_aumid_registered_once() {
        if AUMID_REGISTERED.load(Ordering::Acquire) {
            return;
        }
        if let Err(err) = ensure_app_aumid_registered() {
            eprintln!("failed to register Windows notification AUMID: {err:#}");
        }
    }

    impl GhostNotifier for WindowsGhostNotifier {
        fn activate_click_listener(&self) -> anyhow::Result<()> {
            if self.stopped.load(Ordering::Acquire) {
                anyhow::bail!("Windows ghost notifier is shutting down");
            }
            ensure_app_aumid_registered_once();
            let mut guard = self
                .activator_server
                .lock()
                .unwrap_or_else(std::sync::PoisonError::into_inner);
            if self.stopped.load(Ordering::Acquire) {
                anyhow::bail!("Windows ghost notifier is shutting down");
            }
            if guard.is_some() {
                return Ok(());
            }
            let server = ToastActivatorServer::start(
                TOAST_ACTIVATOR_CLSID,
                APP_AUMID.to_owned(),
                Arc::downgrade(&self.bridge),
                Arc::clone(&self.on_click),
            )?;
            *guard = Some(server);
            Ok(())
        }

        fn deactivate_click_listener(&self) {
            self.stopped.store(true, Ordering::Release);
            let server = {
                let mut guard = self
                    .activator_server
                    .lock()
                    .unwrap_or_else(std::sync::PoisonError::into_inner);
                guard.take()
            };
            drop(server);
        }

        fn permission_state(&self) -> GhostPermissionState {
            ensure_app_aumid_registered_once();
            if !AUMID_REGISTERED.load(Ordering::Acquire) {
                return GhostPermissionState::NotDetermined;
            }
            let aumid = HSTRING::from(APP_AUMID);
            let Ok(notifier) = ToastNotificationManager::CreateToastNotifierWithId(&aumid) else {
                return GhostPermissionState::Denied;
            };
            match notifier.Setting() {
                Ok(NotificationSetting::Enabled) => GhostPermissionState::Authorized,
                Ok(_) => GhostPermissionState::Denied,
                Err(err) if is_fresh_aumid_setting_hresult(err.code().0 as u32) => {
                    GhostPermissionState::Authorized
                }
                Err(err) => {
                    eprintln!(
                        "failed to query Windows ToastNotifier setting (HRESULT 0x{:08x}): {err}",
                        err.code().0 as u32
                    );
                    GhostPermissionState::NotDetermined
                }
            }
        }

        fn request_permission(&self) -> GhostPermissionState {
            self.permission_state()
        }

        fn post_notification(
            &self,
            payload: &GhostNotificationPayload,
            on_click: NotificationClickCallback,
        ) -> anyhow::Result<()> {
            ensure_app_aumid_registered()
                .context("Failed to register Windows AppUserModelId before showing toast")?;
            self.activate_click_listener()
                .context("Failed to start Windows COM toast activator before showing toast")?;

            let aumid = HSTRING::from(APP_AUMID);
            let notifier = ToastNotificationManager::CreateToastNotifierWithId(&aumid)
                .context("Failed to create WinRT ToastNotifier")?;
            match notifier.Setting() {
                Ok(NotificationSetting::Enabled) => {}
                Ok(setting) => {
                    anyhow::bail!("Windows notifications are disabled ({setting:?})");
                }
                Err(err) if is_fresh_aumid_setting_hresult(err.code().0 as u32) => {}
                Err(err) => {
                    let code = err.code().0 as u32;
                    return Err(err).with_context(|| {
                        format!(
                            "Failed to query WinRT ToastNotifier setting (HRESULT 0x{code:08x})"
                        )
                    });
                }
            }

            let toast_id = self.next_toast_id.fetch_add(1, Ordering::Relaxed);
            let click_id = super::super::store::generate_opaque_tap_id()
                .context("Failed to generate Windows ghost toast click id")?;
            let click = GhostNotificationClick {
                locator: payload.locator.clone(),
                account_id: payload.account_id.clone(),
                expires_at_ms: payload.expires_at_ms,
            };
            let launch_args = encode_toast_launch_args(&click, &click_id)
                .context("Failed to encode Windows ghost toast launch arguments")?;

            let (title, body) = localized_notification_copy(&payload.locale);
            let xml_str = format!(
                "<toast launch=\"{}\"><visual><binding template=\"ToastGeneric\"><text>{}</text><text>{}</text></binding></visual></toast>",
                escape_toast_xml(&launch_args),
                escape_toast_xml(title),
                escape_toast_xml(body)
            );
            let doc = XmlDocument::new().context("Failed to create WinRT XmlDocument")?;
            doc.LoadXml(&HSTRING::from(xml_str))
                .context("Failed to load Toast XML")?;
            let toast = ToastNotification::CreateToastNotification(&doc)
                .context("Failed to create WinRT ToastNotification")?;

            let weak_for_activate = Arc::downgrade(&self.bridge);
            let click_id_for_activate = click_id.clone();
            let activated_token = toast
                .Activated(&TypedEventHandler::<ToastNotification, IInspectable>::new(
                    move |_sender, _args| {
                        dispatch_deduped_activation(
                            &weak_for_activate,
                            Some(toast_id),
                            &click_id_for_activate,
                            |retained| retained.click_id == click_id_for_activate,
                            || on_click(click.clone()),
                        );
                        Ok(())
                    },
                ))
                .context("Failed to register Toast Activated handler")?;

            let weak_for_dismiss = Arc::downgrade(&self.bridge);
            let dismissed_token = toast
                .Dismissed(&TypedEventHandler::<
                    ToastNotification,
                    ToastDismissedEventArgs,
                >::new(move |_sender, args| {
                    let reason = args.as_ref().and_then(|event| event.Reason().ok());
                    handle_retained_dismiss(
                        &weak_for_dismiss,
                        toast_id,
                        reason == Some(ToastDismissalReason::TimedOut),
                    );
                    Ok(())
                }))
                .context("Failed to register Toast Dismissed handler")?;

            let weak_for_fail = Arc::downgrade(&self.bridge);
            let failed_token = toast
                .Failed(
                    &TypedEventHandler::<ToastNotification, ToastFailedEventArgs>::new(
                        move |_sender, args| {
                            if let Some(code) =
                                args.as_ref().and_then(|event| event.ErrorCode().ok())
                            {
                                eprintln!(
                                    "Windows ghost toast delivery failed (HRESULT 0x{:08x})",
                                    code.0 as u32
                                );
                            }
                            let _removed = take_retained_entry(&weak_for_fail, toast_id);
                            Ok(())
                        },
                    ),
                )
                .context("Failed to register Toast Failed handler")?;

            retain_and_show(
                &self.bridge.active_toasts,
                toast_id,
                RetainedToast {
                    click_id,
                    toast: toast.clone(),
                    activated_token,
                    dismissed_token,
                    failed_token,
                },
                || {
                    notifier
                        .Show(&toast)
                        .context("Failed to display WinRT ToastNotification")
                },
                RetainedToast::detach_handlers,
            )
        }
    }
}

#[cfg(target_os = "macos")]
mod macos_impl {
    use super::{
        localized_notification_copy, GhostNotificationClick, GhostNotificationPayload,
        GhostNotifier, GhostPermissionState, NotificationClickCallback,
    };
    use anyhow::{anyhow, bail};
    use block2::RcBlock;
    use objc2::{define_class, msg_send, rc::Retained, runtime::ProtocolObject, AnyThread as _};
    use objc2_foundation::{NSBundle, NSDictionary, NSError, NSObject, NSObjectProtocol, NSString};
    use objc2_user_notifications::{
        UNAuthorizationOptions, UNAuthorizationStatus, UNMutableNotificationContent,
        UNNotification, UNNotificationPresentationOptions, UNNotificationRequest,
        UNNotificationResponse, UNNotificationSettings, UNNotificationSound,
        UNUserNotificationCenter, UNUserNotificationCenterDelegate,
    };
    use std::{
        ptr::NonNull,
        sync::{mpsc, Mutex, OnceLock},
        time::Duration,
    };

    const CALLBACK_TIMEOUT: Duration = Duration::from_secs(5);
    const KEY_LOCATOR: &str = "bpp_ghost_locator";
    const KEY_ACCOUNT: &str = "bpp_ghost_account_id";
    const KEY_EXPIRES: &str = "bpp_ghost_expires_ms";

    static CLICK_CALLBACK: OnceLock<Mutex<Option<NotificationClickCallback>>> = OnceLock::new();
    static RETAINED_DELEGATE: OnceLock<SendableDelegate> = OnceLock::new();

    struct SendableDelegate {
        _retained: Retained<BppDesktopNotificationDelegate>,
    }

    // SAFETY: `BppDesktopNotificationDelegate` holds no thread-local mutable state and only
    // reads the `Mutex`-synchronized `CLICK_CALLBACK` when `UNUserNotificationCenter` invokes
    // its delegate methods.
    unsafe impl Send for SendableDelegate {}
    // SAFETY: See `Send` safety proof above.
    unsafe impl Sync for SendableDelegate {}

    define_class!(
        #[unsafe(super(NSObject))]
        #[name = "BPPDesktopGhostNotificationDelegate"]
        struct BppDesktopNotificationDelegate;

        unsafe impl NSObjectProtocol for BppDesktopNotificationDelegate {}

        unsafe impl UNUserNotificationCenterDelegate for BppDesktopNotificationDelegate {
            #[unsafe(method(userNotificationCenter:willPresentNotification:withCompletionHandler:))]
            fn will_present_notification(
                &self,
                _center: &UNUserNotificationCenter,
                _notification: &UNNotification,
                completion_handler: &block2::Block<dyn Fn(UNNotificationPresentationOptions)>,
            ) {
                let options = UNNotificationPresentationOptions::Banner
                    | UNNotificationPresentationOptions::List
                    | UNNotificationPresentationOptions::Sound;
                completion_handler.call((options,));
            }

            #[unsafe(method(userNotificationCenter:didReceiveNotificationResponse:withCompletionHandler:))]
            fn did_receive_response(
                &self,
                _center: &UNUserNotificationCenter,
                response: &UNNotificationResponse,
                completion_handler: &block2::Block<dyn Fn()>,
            ) {
                let action_id = response.actionIdentifier().to_string();
                if action_id == "com.apple.UNNotificationDefaultActionIdentifier" {
                    let user_info = response.notification().request().content().userInfo();
                    if let (Some(locator), Some(account_id), Some(expires_raw)) = (
                        dict_string(&user_info, KEY_LOCATOR),
                        dict_string(&user_info, KEY_ACCOUNT),
                        dict_string(&user_info, KEY_EXPIRES),
                    ) {
                        if let Ok(expires_at_ms) = expires_raw.parse::<i64>() {
                            let cb = CLICK_CALLBACK
                                .get_or_init(|| Mutex::new(None))
                                .lock()
                                .expect("macos click callback poisoned")
                                .clone();
                            if let Some(cb) = cb {
                                cb(GhostNotificationClick {
                                    locator,
                                    account_id,
                                    expires_at_ms,
                                });
                            }
                        }
                    }
                }
                completion_handler.call(());
            }
        }
    );

    impl BppDesktopNotificationDelegate {
        fn new() -> Retained<Self> {
            // SAFETY: `NSObject::init` on a freshly allocated zero-ivar subclass is sound.
            unsafe { msg_send![Self::alloc(), init] }
        }
    }

    fn dict_string(dict: &NSDictionary, key: &str) -> Option<String> {
        let ns_key = NSString::from_str(key);
        let obj = dict.objectForKey(&ns_key)?;
        let ns_str = obj.downcast::<NSString>().ok()?;
        Some(ns_str.to_string())
    }

    fn is_bundled_macos_app() -> bool {
        let Ok(exe) = std::env::current_exe() else {
            return false;
        };
        if !exe.to_string_lossy().contains(".app/Contents/MacOS/") {
            return false;
        }
        NSBundle::mainBundle().bundleIdentifier().is_some()
    }

    pub(super) struct MacOsGhostNotifier;

    impl MacOsGhostNotifier {
        pub(super) fn new(on_click: NotificationClickCallback) -> Self {
            *CLICK_CALLBACK
                .get_or_init(|| Mutex::new(None))
                .lock()
                .expect("macos click callback poisoned") = Some(on_click);
            if is_bundled_macos_app() {
                RETAINED_DELEGATE.get_or_init(|| {
                    let delegate = BppDesktopNotificationDelegate::new();
                    let center = UNUserNotificationCenter::currentNotificationCenter();
                    let proto = ProtocolObject::from_ref(&*delegate);
                    center.setDelegate(Some(proto));
                    SendableDelegate {
                        _retained: delegate,
                    }
                });
            }
            Self
        }
    }

    fn map_auth_status(status: UNAuthorizationStatus) -> GhostPermissionState {
        if status == UNAuthorizationStatus::Authorized
            || status == UNAuthorizationStatus::Provisional
        {
            GhostPermissionState::Authorized
        } else if status == UNAuthorizationStatus::NotDetermined {
            GhostPermissionState::NotDetermined
        } else {
            GhostPermissionState::Denied
        }
    }

    impl GhostNotifier for MacOsGhostNotifier {
        fn permission_state(&self) -> GhostPermissionState {
            if !is_bundled_macos_app() {
                return GhostPermissionState::Denied;
            }
            let (tx, rx) = mpsc::sync_channel(1);
            let block = RcBlock::new(move |settings: NonNull<UNNotificationSettings>| {
                // SAFETY: `UNUserNotificationCenter` passes a valid non-null `UNNotificationSettings` for the duration of the block.
                let status = unsafe { settings.as_ref().authorizationStatus() };
                let _ = tx.send(map_auth_status(status));
            });
            let center = UNUserNotificationCenter::currentNotificationCenter();
            center.getNotificationSettingsWithCompletionHandler(&block);
            rx.recv_timeout(CALLBACK_TIMEOUT)
                .unwrap_or(GhostPermissionState::NotDetermined)
        }

        fn request_permission(&self) -> GhostPermissionState {
            if !is_bundled_macos_app() {
                return GhostPermissionState::Denied;
            }
            let current = self.permission_state();
            if current != GhostPermissionState::NotDetermined {
                return current;
            }
            let (tx, rx) = mpsc::sync_channel(1);
            let block = RcBlock::new(move |granted: objc2::runtime::Bool, _err: *mut NSError| {
                let state = if granted.as_bool() {
                    GhostPermissionState::Authorized
                } else {
                    GhostPermissionState::Denied
                };
                let _ = tx.send(state);
            });
            let center = UNUserNotificationCenter::currentNotificationCenter();
            let options = UNAuthorizationOptions::Alert | UNAuthorizationOptions::Sound;
            center.requestAuthorizationWithOptions_completionHandler(options, &block);
            rx.recv_timeout(Duration::from_secs(30))
                .unwrap_or(GhostPermissionState::NotDetermined)
        }

        fn post_notification(
            &self,
            payload: &GhostNotificationPayload,
            on_click: NotificationClickCallback,
        ) -> anyhow::Result<()> {
            if !is_bundled_macos_app() {
                bail!("UNUserNotificationCenter requires a packaged macOS .app bundle");
            }
            *CLICK_CALLBACK
                .get_or_init(|| Mutex::new(None))
                .lock()
                .expect("macos click callback poisoned") = Some(on_click);

            let (title, body) = localized_notification_copy(&payload.locale);
            let content = UNMutableNotificationContent::new();
            content.setTitle(&NSString::from_str(title));
            content.setBody(&NSString::from_str(body));
            content.setSound(Some(&UNNotificationSound::defaultSound()));

            let k1 = NSString::from_str(KEY_LOCATOR);
            let k2 = NSString::from_str(KEY_ACCOUNT);
            let k3 = NSString::from_str(KEY_EXPIRES);
            let v1 = NSString::from_str(&payload.locator);
            let v2 = NSString::from_str(&payload.account_id);
            let v3 = NSString::from_str(&payload.expires_at_ms.to_string());
            let keys: [&NSString; 3] = [&k1, &k2, &k3];
            let vals: [&objc2::runtime::AnyObject; 3] = [&v1, &v2, &v3];
            let user_info = NSDictionary::from_slices(&keys, &vals);
            // SAFETY: `user_info` is an `NSDictionary<NSString, AnyObject>` matching `UNMutableNotificationContent.setUserInfo`.
            unsafe {
                content.setUserInfo(
                    &*(std::ptr::from_ref(&*user_info))
                        .cast::<NSDictionary<objc2::runtime::AnyObject, objc2::runtime::AnyObject>>(
                        ),
                );
            }

            let identifier = NSString::from_str(&format!("bpp-ghost-{}", payload.locator));
            let request = UNNotificationRequest::requestWithIdentifier_content_trigger(
                &identifier,
                &content,
                None,
            );
            let (tx, rx) = mpsc::sync_channel(1);
            let block = RcBlock::new(move |err: *mut NSError| {
                if err.is_null() {
                    let _ = tx.send(Ok(()));
                } else {
                    // SAFETY: `err` was checked non-null above and is valid for the duration of the completion block.
                    let desc = unsafe { (*err).localizedDescription().to_string() };
                    let _ = tx.send(Err(anyhow!("UNUserNotificationCenter error: {desc}")));
                }
            });
            let center = UNUserNotificationCenter::currentNotificationCenter();
            center.addNotificationRequest_withCompletionHandler(&request, Some(&block));
            rx.recv_timeout(CALLBACK_TIMEOUT)
                .map_err(|_| anyhow!("Timed out waiting for UNUserNotificationCenter enqueue"))?
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn localized_copy_resolves_trilingual_variants() {
        let (zh_t, _) = localized_notification_copy("zh-Hans");
        assert_eq!(zh_t, "新的幽灵对局");
        let (hant_t, _) = localized_notification_copy("zh-Hant-TW");
        assert_eq!(hant_t, "新的幽靈對局");
        let (en_t, _) = localized_notification_copy("en-US");
        assert_eq!(en_t, "New Ghost Battle");
    }

    #[test]
    fn escape_toast_xml_escapes_all_five_xml_entities() {
        assert_eq!(
            escape_toast_xml("A & B <C> \"D\" 'E'"),
            "A &amp; B &lt;C&gt; &quot;D&quot; &apos;E&apos;"
        );
    }

    #[test]
    fn ensure_notification_icon_writes_valid_png_is_idempotent_and_repairs_corruption() {
        let temp_dir = tempfile::tempdir().unwrap();
        let first = ensure_notification_icon(temp_dir.path()).unwrap();
        assert_eq!(first, temp_dir.path().join(NOTIFICATION_ICON_FILE));
        let written = std::fs::read(&first).unwrap();
        assert!(written.starts_with(b"\x89PNG\r\n\x1a\n"));
        assert_eq!(written.as_slice(), APP_ICON_PNG);

        let second = ensure_notification_icon(temp_dir.path()).unwrap();
        assert_eq!(second, first);

        std::fs::write(&first, b"corrupt").unwrap();
        let repaired = ensure_notification_icon(temp_dir.path()).unwrap();
        assert_eq!(repaired, first);
        assert_eq!(std::fs::read(&repaired).unwrap().as_slice(), APP_ICON_PNG);
    }

    #[test]
    fn retain_and_show_rolls_back_only_failed_entry_when_queue_is_full() {
        let queue = std::sync::Mutex::new(RetainedQueue::new(3));
        let mut detached = Vec::new();
        for id in 1..=3 {
            retain_and_show(
                &queue,
                id,
                format!("toast-{id}"),
                || Ok::<(), &str>(()),
                |old| detached.push(old),
            )
            .unwrap();
        }
        assert!(detached.is_empty());
        assert_eq!(queue.lock().unwrap().len(), 3);

        // Failing the 4th toast on a full queue must detach ONLY toast-4 and preserve toast-1..3.
        let err = retain_and_show(
            &queue,
            4,
            "toast-4".to_owned(),
            || Err("show failed"),
            |old| detached.push(old),
        );
        assert_eq!(err, Err("show failed"));
        assert_eq!(detached, vec!["toast-4"]);
        assert_eq!(queue.lock().unwrap().len(), 3);

        // A subsequent successful show evicts ONLY toast-1 after Show succeeds.
        retain_and_show(
            &queue,
            5,
            "toast-5".to_owned(),
            || Ok::<(), &str>(()),
            |old| detached.push(old),
        )
        .unwrap();
        assert_eq!(detached, vec!["toast-4", "toast-1"]);
        assert_eq!(
            queue.lock().unwrap().drain_all(),
            vec!["toast-2", "toast-3", "toast-5"]
        );
    }

    #[test]
    fn toast_launch_args_round_trip_and_reject_malformed_payloads() {
        let click = GhostNotificationClick {
            locator: "AbCdEfGhIjKlMnOpQrStUv".to_owned(),
            account_id: "acct-778899".to_owned(),
            expires_at_ms: 1_900_000_123_456,
        };
        let encoded = encode_toast_launch_args(&click, "4242-7").unwrap();
        assert!(encoded.starts_with(TOAST_LAUNCH_PREFIX));
        assert_eq!(
            decode_toast_launch_args(&encoded),
            Some(("4242-7".to_owned(), click.clone()))
        );

        assert!(decode_toast_launch_args("").is_none());
        assert!(decode_toast_launch_args("wrong-prefix:abc").is_none());
        assert!(decode_toast_launch_args(&format!(
            "{TOAST_LAUNCH_PREFIX}{}",
            "A".repeat(MAX_TOAST_LAUNCH_ARGS_LEN + 1)
        ))
        .is_none());

        use base64::{engine::general_purpose::URL_SAFE_NO_PAD, Engine as _};
        let bad_cases = [
            // Invalid locator length
            serde_json::json!({"l": "short", "a": "acct-1", "e": 1000, "c": "1-1"}),
            // Empty account
            serde_json::json!({"l": "AbCdEfGhIjKlMnOpQrStUv", "a": "   ", "e": 1000, "c": "1-1"}),
            // Non-positive expiry
            serde_json::json!({"l": "AbCdEfGhIjKlMnOpQrStUv", "a": "acct-1", "e": 0, "c": "1-1"}),
            // Empty click id
            serde_json::json!({"l": "AbCdEfGhIjKlMnOpQrStUv", "a": "acct-1", "e": 1000, "c": ""}),
            // Unknown field rejected by deny_unknown_fields
            serde_json::json!({"l": "AbCdEfGhIjKlMnOpQrStUv", "a": "acct-1", "e": 1000, "c": "1-1", "extra": true}),
        ];
        for bad in bad_cases {
            let encoded_bad = format!(
                "{TOAST_LAUNCH_PREFIX}{}",
                URL_SAFE_NO_PAD.encode(serde_json::to_vec(&bad).unwrap())
            );
            assert!(decode_toast_launch_args(&encoded_bad).is_none());
        }
    }

    #[test]
    fn clsid_and_local_server_command_validators_enforce_format() {
        assert!(validate_clsid_braced("{8B6B4F7A-9C3D-4E5B-A2E1-6D4C8F1A2B90}").is_ok());
        assert!(validate_clsid_braced("8B6B4F7A-9C3D-4E5B-A2E1-6D4C8F1A2B90").is_err());
        assert!(validate_clsid_braced("{8B6B4F7A-9C3D-4E5B-A2E1-6D4C8F1A2B9Z}").is_err());
        assert!(validate_clsid_braced("{8B6B4F7A-9C3D-4E5B-A2E1-6D4C8F1A2B90}\\bad").is_err());

        let cmd = format_local_server_command(std::path::Path::new(
            r"C:\Users\alice\AppData\Local\BazaarPlusPlus\bppinstaller.exe",
        ))
        .unwrap();
        assert_eq!(
            cmd,
            format!(
                "\"{}\" {}",
                r"C:\Users\alice\AppData\Local\BazaarPlusPlus\bppinstaller.exe",
                crate::headless::TOAST_ACTIVATED_ARG
            )
        );
        assert!(format_local_server_command(std::path::Path::new("")).is_err());
        assert!(format_local_server_command(std::path::Path::new("bad\"path.exe")).is_err());
        assert!(format_local_server_command(std::path::Path::new("bad\npath.exe")).is_err());

        assert_eq!(
            parse_local_server_exe(&cmd),
            Some(r"C:\Users\alice\AppData\Local\BazaarPlusPlus\bppinstaller.exe")
        );
        assert!(parse_local_server_exe("").is_none());
        assert!(parse_local_server_exe(r#""C:\app\bppinstaller.exe" --wrong"#).is_none());
        assert!(
            parse_local_server_exe(r"C:\app\bppinstaller.exe --ghost-toast-activated").is_none()
        );

        let prod_exe =
            std::path::Path::new(r"C:\Users\alice\AppData\Local\BazaarPlusPlus\bppinstaller.exe");
        let dev_debug_exe =
            std::path::Path::new(r"C:\repo\src-tauri\target\debug\bppinstaller.exe");
        let dev_release_exe =
            std::path::Path::new(r"C:\repo\src-tauri\target\release\bppinstaller.exe");
        let dev_cmd = format_local_server_command(dev_debug_exe).unwrap();

        assert!(!is_cargo_target_exe(prod_exe));
        assert!(is_cargo_target_exe(dev_debug_exe));
        assert!(is_cargo_target_exe(dev_release_exe));

        // Dev build preserves an existing installed production LocalServer32, but updates when
        // no valid installed executable exists.
        assert!(!should_update_local_server(dev_debug_exe, Some(&cmd), true));
        assert!(should_update_local_server(dev_debug_exe, Some(&cmd), false));
        assert!(should_update_local_server(dev_debug_exe, None, false));
        assert!(should_update_local_server(
            dev_release_exe,
            Some(&dev_cmd),
            true
        ));
        // Installed production build always refreshes LocalServer32.
        assert!(should_update_local_server(prod_exe, Some(&dev_cmd), true));
        assert!(should_update_local_server(prod_exe, Some(&cmd), true));
    }

    #[test]
    fn activation_gate_rejects_after_close_and_drains_in_flight_callbacks() {
        let gate = ActivationGate::new_open();
        let in_flight = gate.try_enter().expect("open gate admits activation");
        gate.close();
        assert!(gate.try_enter().is_none());
        assert!(!gate.wait_drained(std::time::Duration::from_millis(15)));

        let releaser = std::thread::spawn(move || {
            std::thread::sleep(std::time::Duration::from_millis(20));
            drop(in_flight);
        });
        assert!(gate.wait_drained(std::time::Duration::from_secs(2)));
        releaser.join().unwrap();
    }

    #[test]
    fn timed_out_dismissal_keeps_toast_and_dual_path_activation_dispatches_once() {
        let bridge = Arc::new(ClickBridgeState::<String>::new(4, MAX_CLAIMED_CLICK_IDS));
        {
            let mut guard = bridge.active_toasts.lock().unwrap();
            guard.insert_pending(1, "click-1".to_owned());
            guard.insert_pending(2, "click-2".to_owned());
        }
        let weak = Arc::downgrade(&bridge);

        assert!(!handle_retained_dismiss(&weak, 1, true));
        assert_eq!(bridge.active_toasts.lock().unwrap().len(), 2);

        let mut clicks = 0usize;
        // First click via Action Center COM path (`toast_id: None`) succeeds and removes retained entry.
        assert_eq!(
            dispatch_deduped_activation(&weak, None, "click-1", |c| c == "click-1", || clicks += 1),
            ActivationDispatch::Dispatched
        );
        // Duplicate arrival via in-process `ToastNotification::Activated` is deduplicated.
        assert_eq!(
            dispatch_deduped_activation(
                &weak,
                Some(1),
                "click-1",
                |c| c == "click-1",
                || clicks += 1
            ),
            ActivationDispatch::Deduplicated
        );
        assert_eq!(clicks, 1);

        // Cold-launch Action Center click (no retained entry in memory) still dispatches once.
        assert_eq!(
            dispatch_deduped_activation(
                &weak,
                None,
                "old-pid-99",
                |c| c == "old-pid-99",
                || clicks += 1
            ),
            ActivationDispatch::Dispatched
        );
        assert_eq!(
            dispatch_deduped_activation(
                &weak,
                None,
                "old-pid-99",
                |c| c == "old-pid-99",
                || clicks += 1
            ),
            ActivationDispatch::Deduplicated
        );
        assert_eq!(clicks, 2);

        assert!(handle_retained_dismiss(&weak, 2, false));
        assert_eq!(bridge.active_toasts.lock().unwrap().len(), 0);

        drop(bridge);
        assert_eq!(
            dispatch_deduped_activation(
                &weak,
                None,
                "after-drop",
                |c| c == "after-drop",
                || clicks += 1
            ),
            ActivationDispatch::BridgeDropped
        );
        assert_eq!(clicks, 2);
    }

    #[test]
    fn fresh_aumid_setting_hresult_matches_only_error_not_found() {
        assert!(is_fresh_aumid_setting_hresult(HRESULT_ERROR_NOT_FOUND));
        assert!(!is_fresh_aumid_setting_hresult(0x8000_4005));
        assert!(!is_fresh_aumid_setting_hresult(0x8007_0005));
    }

    #[cfg(target_os = "windows")]
    #[test]
    fn register_aumid_clsid_and_com_activator_round_trip() {
        use std::ffi::OsStr;
        use std::os::windows::ffi::OsStrExt as _;
        use windows::core::{IInspectable, GUID, HSTRING, PCWSTR};
        use windows::Data::Xml::Dom::XmlDocument;
        use windows::Foundation::TypedEventHandler;
        use windows::Win32::Foundation::ERROR_NOT_FOUND;
        use windows::Win32::System::Com::{
            CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_INPROC_SERVER,
            COINIT_MULTITHREADED,
        };
        use windows::Win32::System::Registry::{
            RegCloseKey, RegCreateKeyExW, RegDeleteTreeW, HKEY, HKEY_CURRENT_USER, KEY_READ,
            KEY_SET_VALUE, REG_OPTION_NON_VOLATILE,
        };
        use windows::Win32::UI::Notifications::INotificationActivationCallback;
        use windows::UI::Notifications::{
            ToastDismissedEventArgs, ToastFailedEventArgs, ToastNotification,
            ToastNotificationManager,
        };

        assert_eq!(
            ERROR_NOT_FOUND.to_hresult().0 as u32,
            HRESULT_ERROR_NOT_FOUND
        );
        assert!(validate_clsid_braced(windows_impl::TOAST_ACTIVATOR_CLSID_STR).is_ok());

        struct RegistryCleanup(Vec<String>);

        impl Drop for RegistryCleanup {
            fn drop(&mut self) {
                for subkey in &self.0 {
                    let wide: Vec<u16> = OsStr::new(subkey)
                        .encode_wide()
                        .chain(std::iter::once(0))
                        .collect();
                    // SAFETY: `wide` is NUL-terminated UTF-16 naming an ephemeral test subkey under HKCU.
                    unsafe {
                        let _ = RegDeleteTreeW(HKEY_CURRENT_USER, PCWSTR(wide.as_ptr()));
                    }
                }
            }
        }

        assert!(windows_impl::register_aumid_in_hkcu("", "Name", None, None).is_err());
        assert!(windows_impl::register_aumid_in_hkcu("bad\\id", "Name", None, None).is_err());
        assert!(windows_impl::register_aumid_in_hkcu("bad\0id", "Name", None, None).is_err());
        assert!(
            windows_impl::register_aumid_in_hkcu("valid.id", "Name", None, Some("not-a-guid"))
                .is_err()
        );

        let pid = std::process::id();
        let test_aumid = format!("com.bazaarplusplus.bppinstaller.test.{pid}");
        let test_clsid_str = format!("{{8B6B4F7A-9C3D-4E5B-A2E1-{pid:012X}}}");
        let test_clsid =
            GUID::from_u128(0x8b6b_4f7a_9c3d_4e5b_a2e1_0000_0000_0000u128 | u128::from(pid));
        let aumid_subkey = windows_impl::aumid_registry_subkey(&test_aumid).unwrap();
        let clsid_root_subkey = format!(r"Software\Classes\CLSID\{test_clsid_str}");
        let clsid_local_subkey = windows_impl::clsid_local_server_subkey(&test_clsid_str).unwrap();
        assert!(!windows_impl::is_aumid_registered(&test_aumid, None));
        assert!(!windows_impl::is_clsid_registered(&test_clsid_str));

        // Bounded UTF-16 PCWSTR reader enforces null, length limit, and valid UTF-16.
        // SAFETY: All slices below are NUL-terminated UTF-16 buffers alive for each call.
        unsafe {
            assert_eq!(windows_impl::read_pcwstr_bounded(PCWSTR::null(), 8), None);
            let ok_buf: Vec<u16> = "abcd".encode_utf16().chain(std::iter::once(0)).collect();
            assert_eq!(
                windows_impl::read_pcwstr_bounded(PCWSTR(ok_buf.as_ptr()), 4).as_deref(),
                Some("abcd")
            );
            assert_eq!(
                windows_impl::read_pcwstr_bounded(PCWSTR(ok_buf.as_ptr()), 3),
                None
            );
            let bad_utf16: [u16; 2] = [0xD800, 0];
            assert_eq!(
                windows_impl::read_pcwstr_bounded(PCWSTR(bad_utf16.as_ptr()), 4),
                None
            );
        }

        {
            let _cleanup = RegistryCleanup(vec![aumid_subkey.clone(), clsid_root_subkey.clone()]);

            // An empty key without DisplayName must NOT count as registered.
            let subkey_w: Vec<u16> = OsStr::new(&aumid_subkey)
                .encode_wide()
                .chain(std::iter::once(0))
                .collect();
            let mut empty_key = HKEY::default();
            // SAFETY: `subkey_w` is NUL-terminated UTF-16 and `empty_key` is a valid out pointer.
            unsafe {
                RegCreateKeyExW(
                    HKEY_CURRENT_USER,
                    PCWSTR(subkey_w.as_ptr()),
                    None,
                    None,
                    REG_OPTION_NON_VOLATILE,
                    KEY_SET_VALUE,
                    None,
                    &mut empty_key,
                    None,
                )
                .ok()
                .unwrap();
                let _ = RegCloseKey(empty_key);
            }
            assert!(!windows_impl::is_aumid_registered(&test_aumid, None));

            let temp_dir = tempfile::tempdir().unwrap();
            let icon_path = ensure_notification_icon(temp_dir.path()).unwrap();
            let fake_exe = temp_dir.path().join("bppinstaller.exe");
            windows_impl::register_toast_activator_clsid_in_hkcu(&test_clsid_str, &fake_exe)
                .unwrap();
            // Pointing at a nonexistent file must NOT satisfy `is_clsid_registered`.
            assert!(!windows_impl::is_clsid_registered(&test_clsid_str));
            std::fs::write(&fake_exe, b"stub").unwrap();
            assert!(windows_impl::is_clsid_registered(&test_clsid_str));
            assert_eq!(
                crate::services::registry::read_string(
                    HKEY_CURRENT_USER,
                    &clsid_local_subkey,
                    "",
                    KEY_READ
                )
                .as_deref(),
                Some(format_local_server_command(&fake_exe).unwrap().as_str())
            );

            windows_impl::register_aumid_in_hkcu(
                &test_aumid,
                "BazaarPlusPlus Test",
                Some(&icon_path),
                Some(&test_clsid_str),
            )
            .unwrap();
            assert!(windows_impl::is_aumid_registered(
                &test_aumid,
                Some(&test_clsid_str)
            ));
            assert!(!windows_impl::is_aumid_registered(
                &test_aumid,
                Some("{00000000-0000-0000-0000-000000000000}")
            ));
            assert_eq!(
                crate::services::registry::read_string(
                    HKEY_CURRENT_USER,
                    &aumid_subkey,
                    "DisplayName",
                    KEY_READ
                )
                .as_deref(),
                Some("BazaarPlusPlus Test")
            );
            assert_eq!(
                crate::services::registry::read_string(
                    HKEY_CURRENT_USER,
                    &aumid_subkey,
                    "IconUri",
                    KEY_READ
                )
                .as_deref(),
                Some(icon_path.to_string_lossy().as_ref())
            );
            assert_eq!(
                crate::services::registry::read_string(
                    HKEY_CURRENT_USER,
                    &aumid_subkey,
                    "CustomActivator",
                    KEY_READ
                )
                .as_deref(),
                Some(test_clsid_str.as_str())
            );

            // Passing `None` must clear previously written CustomActivator and IconUri values.
            windows_impl::register_aumid_in_hkcu(&test_aumid, "BazaarPlusPlus Test", None, None)
                .unwrap();
            assert!(windows_impl::is_aumid_registered(&test_aumid, None));
            assert!(!windows_impl::is_aumid_registered(
                &test_aumid,
                Some(&test_clsid_str)
            ));
            assert!(crate::services::registry::read_string(
                HKEY_CURRENT_USER,
                &aumid_subkey,
                "CustomActivator",
                KEY_READ
            )
            .is_none());
            assert!(crate::services::registry::read_string(
                HKEY_CURRENT_USER,
                &aumid_subkey,
                "IconUri",
                KEY_READ
            )
            .is_none());

            // Restore full AUMID + CustomActivator for WinRT + COM round-trip checks.
            windows_impl::register_aumid_in_hkcu(
                &test_aumid,
                "BazaarPlusPlus Test",
                Some(&icon_path),
                Some(&test_clsid_str),
            )
            .unwrap();

            // Real COM CoRegisterClassObject + CoCreateInstance + INotificationActivationCallback::Activate round-trip.
            // `REGCLS_MULTIPLEUSE` also registers the class in-process, so the client resolves it
            // with `CLSCTX_INPROC_SERVER`. `CLSCTX_LOCAL_SERVER` asks the system-wide COM SCM, which
            // on a CI runner launches the stub `LocalServer32` instead of finding this process.
            let bridge = Arc::new(ClickBridgeState::<windows_impl::RetainedToast>::new(
                4,
                MAX_CLAIMED_CLICK_IDS,
            ));
            let received = Arc::new(std::sync::Mutex::new(Vec::<GhostNotificationClick>::new()));
            let received_cb = Arc::clone(&received);
            let server = windows_impl::ToastActivatorServer::start(
                test_clsid,
                test_aumid.clone(),
                Arc::downgrade(&bridge),
                Arc::new(move |click| {
                    received_cb.lock().unwrap().push(click);
                }),
            )
            .unwrap();

            let expected_click = GhostNotificationClick {
                locator: "ComTestLocator01234567".to_owned(),
                account_id: "acct-com-roundtrip".to_owned(),
                expires_at_ms: 1_900_000_555_000,
            };
            let encoded_args = encode_toast_launch_args(&expected_click, "com-click-1").unwrap();
            let aumid_for_client = test_aumid.clone();
            let args_for_client = encoded_args.clone();
            let received_for_client = Arc::clone(&received);

            std::thread::spawn(move || {
                // SAFETY: Dedicated test client thread initializes its own MTA apartment.
                unsafe {
                    CoInitializeEx(None, COINIT_MULTITHREADED).ok().unwrap();
                }
                // SAFETY: `test_clsid` is registered in-process via `CoRegisterClassObject`.
                let activator: INotificationActivationCallback =
                    unsafe { CoCreateInstance(&test_clsid, None, CLSCTX_INPROC_SERVER) }.unwrap();
                let aumid_h = HSTRING::from(&aumid_for_client);
                let wrong_aumid_h = HSTRING::from("com.other.unrelated.app");
                let args_h = HSTRING::from(&args_for_client);
                let bad_args_h = HSTRING::from("bpp-ghost-v1:not-valid-base64!!!");

                // Wrong AUMID and malformed args must be rejected BEFORE any valid call,
                // without consuming `com-click-1` from the deduper.
                // SAFETY: `HSTRING` buffers remain alive for the duration of each `Activate` call.
                unsafe {
                    activator.Activate(&wrong_aumid_h, &args_h, &[]).unwrap();
                }
                assert!(
                    received_for_client.lock().unwrap().is_empty(),
                    "wrong AUMID activation must be rejected before valid call"
                );
                // SAFETY: See above.
                unsafe {
                    activator.Activate(&aumid_h, &bad_args_h, &[]).unwrap();
                }
                assert!(
                    received_for_client.lock().unwrap().is_empty(),
                    "malformed launch args must be rejected"
                );
                // Valid call fires once; immediate duplicate with same click_id is deduplicated.
                // SAFETY: See above.
                unsafe {
                    activator.Activate(&aumid_h, &args_h, &[]).unwrap();
                }
                assert_eq!(received_for_client.lock().unwrap().len(), 1);
                // SAFETY: See above.
                unsafe {
                    activator.Activate(&aumid_h, &args_h, &[]).unwrap();
                }
                assert_eq!(received_for_client.lock().unwrap().len(), 1);
                drop(activator);
                // SAFETY: Paired with `CoInitializeEx` on this thread.
                unsafe {
                    CoUninitialize();
                }
            })
            .join()
            .unwrap();

            assert_eq!(
                received.lock().unwrap().as_slice(),
                std::slice::from_ref(&expected_click)
            );

            // Dropping the bridge or closing the activation gate must make COM `Activate`
            // return a retryable `E_FAIL` instead of silently acknowledging the click.
            drop(bridge);
            let aumid_for_fail = test_aumid.clone();
            let args_for_fail = encode_toast_launch_args(&expected_click, "com-click-2").unwrap();
            let server_gate = Arc::clone(&server.gate);
            std::thread::spawn(move || {
                // SAFETY: Dedicated test client thread initializes its own MTA apartment.
                unsafe {
                    CoInitializeEx(None, COINIT_MULTITHREADED).ok().unwrap();
                }
                // SAFETY: `test_clsid` is still registered via `CoRegisterClassObject`.
                let activator: INotificationActivationCallback =
                    unsafe { CoCreateInstance(&test_clsid, None, CLSCTX_INPROC_SERVER) }.unwrap();
                let aumid_h = HSTRING::from(&aumid_for_fail);
                let args_h = HSTRING::from(&args_for_fail);
                // SAFETY: `HSTRING` buffers remain alive for each `Activate` call.
                let err_dropped =
                    unsafe { activator.Activate(&aumid_h, &args_h, &[]) }.unwrap_err();
                assert_eq!(err_dropped.code(), windows::Win32::Foundation::E_FAIL);

                server_gate.close();
                // SAFETY: See above.
                let err_closed = unsafe { activator.Activate(&aumid_h, &args_h, &[]) }.unwrap_err();
                assert_eq!(err_closed.code(), windows::Win32::Foundation::E_FAIL);

                drop(activator);
                // SAFETY: Paired with `CoInitializeEx` on this thread.
                unsafe {
                    CoUninitialize();
                }
            })
            .join()
            .unwrap();
            drop(server);

            let notifier =
                ToastNotificationManager::CreateToastNotifierWithId(&HSTRING::from(&test_aumid))
                    .expect("WinRT ToastNotifier creation must succeed for registered HKCU AUMID");
            match notifier.Setting() {
                Ok(_) => {}
                Err(err) => assert_eq!(err.code(), ERROR_NOT_FOUND.to_hresult()),
            }

            let (title, body) = localized_notification_copy("zh-Hans");
            let xml_str = format!(
                "<toast launch=\"{}\"><visual><binding template=\"ToastGeneric\"><text>{}</text><text>{}</text></binding></visual></toast>",
                escape_toast_xml(&encoded_args),
                escape_toast_xml(title),
                escape_toast_xml(body)
            );
            let doc = XmlDocument::new().unwrap();
            doc.LoadXml(&HSTRING::from(xml_str)).unwrap();
            let toast = ToastNotification::CreateToastNotification(&doc).unwrap();
            let act_token = toast
                .Activated(&TypedEventHandler::<ToastNotification, IInspectable>::new(
                    |_, _| Ok(()),
                ))
                .unwrap();
            let dis_token = toast
                .Dismissed(&TypedEventHandler::<
                    ToastNotification,
                    ToastDismissedEventArgs,
                >::new(|_, _| Ok(())))
                .unwrap();
            let fail_token = toast
                .Failed(
                    &TypedEventHandler::<ToastNotification, ToastFailedEventArgs>::new(|_, _| {
                        Ok(())
                    }),
                )
                .unwrap();
            toast.RemoveActivated(act_token).unwrap();
            toast.RemoveDismissed(dis_token).unwrap();
            toast.RemoveFailed(fail_token).unwrap();
        }

        assert!(!windows_impl::is_aumid_registered(&test_aumid, None));
        assert!(!windows_impl::is_clsid_registered(&test_clsid_str));
    }
}

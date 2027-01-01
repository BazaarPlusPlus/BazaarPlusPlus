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
        let _ = on_click;
        Arc::new(windows_impl::WindowsGhostNotifier)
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

#[cfg(target_os = "windows")]
mod windows_impl {
    use super::{
        escape_toast_xml, localized_notification_copy, GhostNotificationClick,
        GhostNotificationPayload, GhostNotifier, GhostPermissionState, NotificationClickCallback,
    };
    use anyhow::Context as _;
    use windows::{
        core::{IInspectable, HSTRING},
        Data::Xml::Dom::XmlDocument,
        Foundation::TypedEventHandler,
        UI::Notifications::{NotificationSetting, ToastNotification, ToastNotificationManager},
    };

    const APP_AUMID: &str = "com.bazaarplusplus.bppinstaller";
    const POWERSHELL_FALLBACK_AUMID: &str =
        "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe";

    pub(super) struct WindowsGhostNotifier;

    fn effective_aumid() -> &'static str {
        if let Ok(exe) = std::env::current_exe() {
            let path = exe.to_string_lossy();
            if path.contains("\\target\\debug\\") || path.contains("\\target\\release\\") {
                return POWERSHELL_FALLBACK_AUMID;
            }
        }
        APP_AUMID
    }

    impl GhostNotifier for WindowsGhostNotifier {
        fn permission_state(&self) -> GhostPermissionState {
            let aumid = HSTRING::from(effective_aumid());
            let Ok(notifier) = ToastNotificationManager::CreateToastNotifierWithId(&aumid) else {
                return GhostPermissionState::Authorized;
            };
            match notifier.Setting() {
                Ok(NotificationSetting::Enabled) => GhostPermissionState::Authorized,
                Ok(_) => GhostPermissionState::Denied,
                Err(_) => GhostPermissionState::Authorized,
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
            let (title, body) = localized_notification_copy(&payload.locale);
            let xml_str = format!(
                "<toast><visual><binding template=\"ToastGeneric\"><text>{}</text><text>{}</text></binding></visual></toast>",
                escape_toast_xml(title),
                escape_toast_xml(body)
            );
            let doc = XmlDocument::new().context("Failed to create WinRT XmlDocument")?;
            doc.LoadXml(&HSTRING::from(xml_str))
                .context("Failed to load Toast XML")?;
            let toast = ToastNotification::CreateToastNotification(&doc)
                .context("Failed to create WinRT ToastNotification")?;

            let click = GhostNotificationClick {
                locator: payload.locator.clone(),
                account_id: payload.account_id.clone(),
                expires_at_ms: payload.expires_at_ms,
            };
            toast
                .Activated(&TypedEventHandler::<ToastNotification, IInspectable>::new(
                    move |_sender, _args| {
                        on_click(click.clone());
                        Ok(())
                    },
                ))
                .context("Failed to register Toast Activated handler")?;

            let aumid = HSTRING::from(effective_aumid());
            let notifier = ToastNotificationManager::CreateToastNotifierWithId(&aumid)
                .context("Failed to create WinRT ToastNotifier")?;
            if let Ok(setting) = notifier.Setting() {
                if setting != NotificationSetting::Enabled {
                    anyhow::bail!("Windows notifications are disabled ({setting:?})");
                }
            }
            notifier
                .Show(&toast)
                .context("Failed to display WinRT ToastNotification")?;
            Ok(())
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
}

use anyhow::Context as _;
use std::sync::Mutex;

use tauri::{
    menu::{Menu, MenuItem, MenuItemBuilder},
    tray::{MouseButton, TrayIconBuilder, TrayIconEvent},
    Manager,
};

pub fn build_tray(app: &tauri::AppHandle) -> tauri::Result<()> {
    let labels = tray_menu_labels(TrayLocale::Zh);
    let show_window = MenuItemBuilder::with_id("show_window", labels.show_window).build(app)?;
    let copy_obs_url = MenuItemBuilder::with_id("copy_obs_url", labels.copy_obs_url).build(app)?;
    let stop_stream_service =
        MenuItemBuilder::with_id("stop_stream_service", labels.stop_stream_service).build(app)?;
    let quit = MenuItemBuilder::with_id("quit_app", labels.quit).build(app)?;
    let menu = Menu::with_items(
        app,
        &[&show_window, &copy_obs_url, &stop_stream_service, &quit],
    )?;

    app.state::<TrayMenuState>().set_items(TrayMenuItems {
        show_window: show_window.clone(),
        copy_obs_url: copy_obs_url.clone(),
        stop_stream_service: stop_stream_service.clone(),
        quit: quit.clone(),
    });

    let mut tray = TrayIconBuilder::with_id("main-tray")
        .menu(&menu)
        .tooltip("BazaarPlusPlus")
        .show_menu_on_left_click(false)
        .on_menu_event(|app, event| match event.id().as_ref() {
            "show_window" => show_main_window(app),
            "copy_obs_url" => {
                let runtime = app.state::<crate::stream::runtime::StreamRuntime>();
                // Menu events run on the event loop thread; the clipboard copy
                // starts a process and waits for it, so it runs elsewhere.
                if let Some(url) = runtime.snapshot().overlay_url {
                    tauri::async_runtime::spawn_blocking(move || {
                        if let Err(_error) = copy_text_to_clipboard(&url) {
                            crate::services::debug_log!("Cannot copy the OBS URL: {_error:#}");
                        }
                    });
                }
            }
            "stop_stream_service" => {
                let app_handle = app.clone();
                tauri::async_runtime::spawn(async move {
                    let runtime = app_handle.state::<crate::stream::runtime::StreamRuntime>();
                    let _ = runtime.stop().await;
                });
            }
            "quit_app" => quit_app(app),
            _ => {}
        })
        .on_tray_icon_event(|tray, event| {
            if should_show_main_window_for_tray_event(&event) {
                show_main_window(tray.app_handle());
            }
        });

    #[cfg(target_os = "macos")]
    {
        let icon = tauri::include_image!("./icons/tray-macos-template.png");
        tray = tray.icon_templated(icon);
    }

    #[cfg(not(target_os = "macos"))]
    if let Some(icon) = app.default_window_icon().cloned() {
        tray = tray.icon(icon);
    }

    let _ = tray.build(app)?;
    Ok(())
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum TrayLocale {
    En,
    Zh,
}

impl TrayLocale {
    fn from_code(locale: &str) -> Self {
        match locale {
            "en" => Self::En,
            _ => Self::Zh,
        }
    }
}

struct TrayMenuLabels {
    show_window: &'static str,
    copy_obs_url: &'static str,
    stop_stream_service: &'static str,
    quit: &'static str,
}

fn tray_menu_labels(locale: TrayLocale) -> TrayMenuLabels {
    match locale {
        TrayLocale::En => TrayMenuLabels {
            show_window: "Show Window",
            copy_obs_url: "Copy OBS URL",
            stop_stream_service: "Stop Stream Service",
            quit: "Quit",
        },
        TrayLocale::Zh => TrayMenuLabels {
            show_window: "显示窗口",
            copy_obs_url: "复制 OBS 地址",
            stop_stream_service: "关闭直播服务",
            quit: "退出",
        },
    }
}

struct TrayMenuItems {
    show_window: MenuItem<tauri::Wry>,
    copy_obs_url: MenuItem<tauri::Wry>,
    stop_stream_service: MenuItem<tauri::Wry>,
    quit: MenuItem<tauri::Wry>,
}

#[derive(Default)]
pub struct TrayMenuState {
    items: Mutex<Option<TrayMenuItems>>,
}

impl TrayMenuState {
    fn set_items(&self, items: TrayMenuItems) {
        *self.items.lock().expect("tray menu state poisoned") = Some(items);
    }

    fn apply_locale(&self, locale: TrayLocale) -> anyhow::Result<()> {
        let labels = tray_menu_labels(locale);
        let items = self.items.lock().expect("tray menu state poisoned");
        let items = items.as_ref().context("Tray menu is not initialized.")?;

        items
            .show_window
            .set_text(labels.show_window)
            .context("Failed to update tray menu text")?;
        items
            .copy_obs_url
            .set_text(labels.copy_obs_url)
            .context("Failed to update tray menu text")?;
        items
            .stop_stream_service
            .set_text(labels.stop_stream_service)
            .context("Failed to update tray menu text")?;
        items
            .quit
            .set_text(labels.quit)
            .context("Failed to update tray menu text")?;
        Ok(())
    }
}

#[tauri::command]
#[specta::specta]
pub async fn set_app_locale(
    state: tauri::State<'_, TrayMenuState>,
    locale: String,
) -> Result<(), String> {
    let normalized = match locale.as_str() {
        "en" => "en",
        _ => "zh",
    };
    state
        .apply_locale(TrayLocale::from_code(normalized))
        .map_err(|error| crate::problem::error_diagnostic(&error))
}

fn should_show_main_window_for_tray_event(event: &TrayIconEvent) -> bool {
    matches!(
        event,
        TrayIconEvent::Click {
            button: MouseButton::Left,
            ..
        } | TrayIconEvent::DoubleClick {
            button: MouseButton::Left,
            ..
        }
    )
}

fn quit_app(app: &tauri::AppHandle) {
    app.state::<crate::main_window::MainWindowState>()
        .mark_quitting();
    let app_handle = app.clone();
    tauri::async_runtime::spawn(async move {
        let stream_runtime = app_handle.state::<crate::stream::runtime::StreamRuntime>();
        let ghost_runtime = app_handle.state::<crate::ghost_push::GhostPushRuntime>();
        let _ = tokio::join!(stream_runtime.stop(), ghost_runtime.stop());
        app_handle.exit(0);
    });
}

fn show_main_window(app: &tauri::AppHandle) {
    crate::main_window::restore(app);
}

fn copy_text_to_clipboard(text: &str) -> anyhow::Result<()> {
    #[cfg(target_os = "macos")]
    {
        use std::io::Write;
        use std::process::{Command, Stdio};

        let mut child = Command::new("pbcopy")
            .stdin(Stdio::piped())
            .spawn()
            .context("failed to launch pbcopy")?;
        let stdin = child.stdin.as_mut().context("pbcopy stdin unavailable")?;
        stdin
            .write_all(text.as_bytes())
            .context("failed to write to pbcopy")?;
        child.wait().context("failed to wait for pbcopy")?;
        Ok(())
    }

    #[cfg(target_os = "windows")]
    {
        use std::io::Write;
        use std::process::{Command, Stdio};

        let mut child = Command::new("cmd")
            .args(["/C", "clip"])
            .stdin(Stdio::piped())
            .spawn()
            .context("failed to launch clip")?;
        let stdin = child.stdin.as_mut().context("clip stdin unavailable")?;
        stdin
            .write_all(text.as_bytes())
            .context("failed to write to clip")?;
        child.wait().context("failed to wait for clip")?;
        Ok(())
    }

    #[cfg(not(any(target_os = "macos", target_os = "windows")))]
    {
        let _ = text;
        Err(anyhow::anyhow!(
            "clipboard copy is unsupported on this platform"
        ))
    }
}

mod card_catalog;
mod commands;
mod config;
mod ghost_push;
mod headless;
pub use headless::run as run_headless;
#[cfg(test)]
mod goldens;
mod history;
#[cfg(test)]
mod ipc_golden_tests;
mod main_window;
mod problem;
mod services;
mod stream;
#[cfg(test)]
mod test_support;
mod tray;

use tauri::{Manager, WindowEvent};
#[cfg(not(any(target_os = "android", target_os = "ios")))]
use tauri_plugin_window_state::StateFlags;

use services::startup::InstallerContextState;
use tray::{build_tray, TrayMenuState};

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    #[cfg(target_os = "windows")]
    crate::ghost_push::notifier::init_windows_app_identity();

    #[cfg(target_os = "windows")]
    let launch_args: Vec<std::ffi::OsString> = std::env::args_os().skip(1).collect();
    #[cfg(target_os = "windows")]
    let toast_activation_launch = crate::headless::is_toast_activation_args(&launch_args);

    let builder = tauri::Builder::default();
    let command_builder = crate::commands::registry::builder();

    // single-instance must be registered first; window-state restores only
    // geometry and maximization, never visibility or frame configuration.
    #[cfg(not(any(target_os = "android", target_os = "ios")))]
    let builder = builder
        .plugin(tauri_plugin_single_instance::init(|app, args, _cwd| {
            #[cfg(target_os = "windows")]
            if crate::headless::is_toast_activation_args(args.get(1..).unwrap_or(&[])) {
                return;
            }
            #[cfg(not(target_os = "windows"))]
            let _ = args;
            crate::main_window::restore(app);
        }))
        .plugin(
            tauri_plugin_window_state::Builder::default()
                .with_state_flags(StateFlags::SIZE | StateFlags::POSITION | StateFlags::MAXIMIZED)
                .build(),
        );

    let maintenance = crate::services::data_maintenance::DataMaintenanceLock::default();
    let app = builder
        .plugin(tauri_plugin_updater::Builder::new().build())
        .plugin(tauri_plugin_process::init())
        .plugin(tauri_plugin_dialog::init())
        .manage(
            crate::services::selected_game_installation::SelectedGameInstallationState::default(),
        )
        .manage(crate::stream::runtime::StreamRuntime::default())
        .manage(crate::ghost_push::GhostPushRuntime::default())
        .manage(crate::services::history::CleanupPlans::new(
            maintenance.clone(),
        ))
        .manage(maintenance)
        .manage(crate::stream::history_thumbnails::HistoryThumbnails::default())
        .manage(InstallerContextState::default())
        .manage(crate::card_catalog::CardCatalogState::default())
        .register_asynchronous_uri_scheme_protocol(
            crate::card_catalog::SCHEME,
            |_context, request, responder| {
                let path = request.uri().path().to_owned();
                tauri::async_runtime::spawn_blocking(move || {
                    responder.respond(crate::card_catalog::serve(
                        &crate::services::paths::card_catalog_dir(),
                        &path,
                    ));
                });
            },
        )
        .manage(TrayMenuState::default())
        .manage(crate::main_window::MainWindowState::default())
        .manage(crate::commands::updater::AppUpdaterState::default())
        .plugin(tauri_plugin_opener::init())
        .on_page_load(|webview, payload| {
            crate::main_window::handle_page_load(webview, payload);
        })
        .setup(move |app| {
            #[cfg(target_os = "windows")]
            {
                let window = app
                    .get_webview_window(crate::main_window::MAIN_WINDOW_LABEL)
                    .ok_or_else(|| std::io::Error::other("main window is unavailable"))?;
                crate::main_window::configure_main_window(&window)?;
                if toast_activation_launch {
                    window.hide()?;
                } else {
                    window.show()?;
                }
            }

            let handle = app.app_handle();
            build_tray(handle)?;
            let startup_handle = handle.clone();
            tauri::async_runtime::spawn_blocking(move || {
                let state = startup_handle.state::<InstallerContextState>();
                let _ = state.get_or_initialize(&startup_handle);
            });
            let catalog_handle = handle.clone();
            tauri::async_runtime::spawn_blocking(move || {
                catalog_handle
                    .state::<crate::card_catalog::CardCatalogState>()
                    .ensure(&catalog_handle, false);
            });
            let app_handle = handle.clone();
            tauri::async_runtime::spawn(async move {
                let runtime = app_handle.state::<crate::stream::runtime::StreamRuntime>();
                let _ = runtime.ensure(app_handle.clone()).await;
            });
            let ghost_handle = handle.clone();
            tauri::async_runtime::spawn(async move {
                let runtime = ghost_handle.state::<crate::ghost_push::GhostPushRuntime>();
                if let Err(error) = runtime.ensure().await {
                    eprintln!("failed to start desktop ghost push runtime: {error:#}");
                }
            });
            Ok(())
        })
        // Ghost Push stays resident even when OBS is stopped. Release the WebView on normal close.
        .on_window_event(|window, event| {
            if window.label() != crate::main_window::MAIN_WINDOW_LABEL {
                return;
            }

            match event {
                WindowEvent::CloseRequested { api, .. } => {
                    crate::main_window::handle_close_requested(window, api);
                }
                WindowEvent::Destroyed => {
                    crate::main_window::handle_destroyed(window);
                }
                _ => {}
            }
        })
        .invoke_handler(command_builder.invoke_handler())
        .build(tauri::generate_context!())
        .expect("error while building tauri application");

    app.run(|app_handle, event| match event {
        tauri::RunEvent::Exit => crate::ghost_push::clear_bridge_file_best_effort(),
        tauri::RunEvent::ExitRequested { api, code, .. }
            if app_handle
                .state::<crate::main_window::MainWindowState>()
                .should_prevent_exit(code) =>
        {
            api.prevent_exit();
        }
        #[cfg(target_os = "macos")]
        tauri::RunEvent::Reopen { .. } => {
            crate::main_window::restore(app_handle);
        }
        _ => {}
    });
}

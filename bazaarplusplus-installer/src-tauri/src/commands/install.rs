pub use crate::services::install::*;

use anyhow::Context as _;
use tauri::Manager;
use tauri_plugin_dialog::DialogExt;

use crate::problem::SemanticProblem;
use crate::services::{
    install::{
        detect_install_state, install, launch_selected_game, run_delete_legacy_root,
        run_get_legacy_data_presence, run_get_legacy_data_state, run_reset_bepinex,
        run_reset_bpp_data, run_uninstall, InstallRequest,
    },
    legacy_data::{DeleteLegacyRootResult, LegacyDataPresence, LegacyDataState},
};
use crate::stream::runtime::StreamRuntime;

#[tauri::command]
#[specta::specta]
pub async fn get_install_state(
    app: tauri::AppHandle,
    game_path: Option<String>,
) -> Result<InstallState, SemanticProblem> {
    detect_install_state(app, game_path).await
}

#[tauri::command]
#[specta::specta]
pub async fn choose_game_directory(
    app: tauri::AppHandle,
) -> Result<GameDirectorySelection, SemanticProblem> {
    let folder =
        tauri::async_runtime::spawn_blocking(move || app.dialog().file().blocking_pick_folder())
            .await
            .context("failed to open game directory picker")
            .map_err(|diagnostic| {
                crate::services::install::install_action_problem("choose_directory", diagnostic)
            })?;
    let game_path = folder
        .and_then(|path| path.into_path().ok())
        .map(|path| path.to_string_lossy().into_owned());

    Ok(GameDirectorySelection { game_path })
}

#[tauri::command]
#[specta::specta]
pub async fn install_mod(
    app: tauri::AppHandle,
    game_path: String,
) -> Result<InstallState, SemanticProblem> {
    let _keep_mounted = app
        .state::<crate::main_window::MainWindowState>()
        .try_acquire_native_operation()
        .map_err(|diagnostic| {
            crate::services::install::install_action_problem("install", anyhow::anyhow!(diagnostic))
        })?;
    install(app, InstallRequest { game_path }).await
}

#[tauri::command]
#[specta::specta]
pub async fn reset_bpp_data(
    app: tauri::AppHandle,
    stream_runtime: tauri::State<'_, StreamRuntime>,
    game_path: String,
    data_root_path: String,
) -> Result<ResetBppDataResult, SemanticProblem> {
    let _keep_mounted = app
        .state::<crate::main_window::MainWindowState>()
        .try_acquire_native_operation()
        .map_err(|diagnostic| {
            crate::services::install::install_action_problem(
                "reset_data",
                anyhow::anyhow!(diagnostic),
            )
        })?;
    run_reset_bpp_data(app, stream_runtime, game_path, data_root_path).await
}

#[tauri::command]
#[specta::specta]
pub async fn reset_bepinex(
    app: tauri::AppHandle,
    game_path: String,
) -> Result<ResetBepinexResult, SemanticProblem> {
    let _keep_mounted = app
        .state::<crate::main_window::MainWindowState>()
        .try_acquire_native_operation()
        .map_err(|diagnostic| {
            crate::services::install::install_action_problem(
                "reset_bepinex",
                anyhow::anyhow!(diagnostic),
            )
        })?;
    run_reset_bepinex(app, game_path).await
}

#[tauri::command]
#[specta::specta]
pub async fn get_legacy_data_state(
    app: tauri::AppHandle,
    game_path: Option<String>,
) -> Result<LegacyDataState, SemanticProblem> {
    run_get_legacy_data_state(app, game_path).await
}

/// Which Legacy Roots exist, without measuring them. History's unavailable
/// guidance needs only this; the Install page measures through
/// `get_legacy_data_state`.
#[tauri::command]
#[specta::specta]
pub async fn get_legacy_data_presence(
    app: tauri::AppHandle,
    game_path: Option<String>,
) -> Result<LegacyDataPresence, SemanticProblem> {
    run_get_legacy_data_presence(app, game_path).await
}

/// Deletes one Legacy Root the user confirmed. `name` must be one of the
/// directory names `get_legacy_data_state` lists.
#[tauri::command]
#[specta::specta]
pub async fn delete_legacy_root(
    app: tauri::AppHandle,
    game_path: String,
    name: String,
) -> Result<DeleteLegacyRootResult, SemanticProblem> {
    let _keep_mounted = app
        .state::<crate::main_window::MainWindowState>()
        .try_acquire_native_operation()
        .map_err(|diagnostic| {
            crate::services::install::install_action_problem(
                "delete_legacy_root",
                anyhow::anyhow!(diagnostic),
            )
        })?;
    run_delete_legacy_root(app, game_path, name).await
}

#[tauri::command]
#[specta::specta]
pub async fn uninstall_mod(
    app: tauri::AppHandle,
    game_path: String,
) -> Result<InstallState, SemanticProblem> {
    let _keep_mounted = app
        .state::<crate::main_window::MainWindowState>()
        .try_acquire_native_operation()
        .map_err(|diagnostic| {
            crate::services::install::install_action_problem(
                "uninstall",
                anyhow::anyhow!(diagnostic),
            )
        })?;
    run_uninstall(app, game_path).await
}

#[tauri::command]
#[specta::specta]
pub async fn launch_game(game_path: String) -> Result<(), SemanticProblem> {
    let problem = |diagnostic: anyhow::Error| {
        crate::services::install::install_action_problem("launch", diagnostic)
    };
    crate::problem::run_blocking(problem, move || {
        launch_selected_game(std::path::Path::new(&game_path)).map_err(problem)
    })
    .await
}

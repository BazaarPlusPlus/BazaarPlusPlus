use crate::services::{
    game_process::{GameProcessProbe, SystemGameProcessProbe},
    install::launch_selected_game,
};
use std::path::Path;

pub trait GameFocusLauncher: Send + Sync {
    fn focus_or_launch(&self, game_path: &Path) -> anyhow::Result<()>;
}

#[derive(Default)]
pub struct SystemGameFocusLauncher;

impl GameFocusLauncher for SystemGameFocusLauncher {
    fn focus_or_launch(&self, game_path: &Path) -> anyhow::Result<()> {
        focus_or_launch_with(
            &SystemGameProcessProbe,
            focus_running_game,
            launch_selected_game,
            game_path,
        )
    }
}

fn focus_or_launch_with(
    probe: &impl GameProcessProbe,
    focuser: impl FnOnce(&Path) -> bool,
    launcher: impl FnOnce(&Path) -> anyhow::Result<()>,
    game_path: &Path,
) -> anyhow::Result<()> {
    if probe.is_running(game_path)? {
        // When the selected installation is already running, attempt foreground activation
        // and never spawn a duplicate game/launcher process even if OS foreground-stealing is restricted.
        let _ = focuser(game_path);
        return Ok(());
    }
    launcher(game_path)
}

#[cfg(target_os = "macos")]
fn focus_running_game(game_path: &Path) -> bool {
    let bundle = crate::services::tempo::game_bundle(game_path);
    if !bundle.exists() {
        return false;
    }
    std::process::Command::new("/usr/bin/open")
        .arg(&bundle)
        .status()
        .is_ok_and(|status| status.success())
}

#[cfg(target_os = "windows")]
fn focus_running_game(game_path: &Path) -> bool {
    use windows::{
        core::BOOL,
        Win32::{
            Foundation::{HWND, LPARAM},
            UI::WindowsAndMessaging::{
                EnumWindows, GetWindowThreadProcessId, IsIconic, IsWindowVisible,
                SetForegroundWindow, ShowWindow, SW_RESTORE,
            },
        },
    };

    let target_exe = game_path.join("TheBazaar.exe");
    let Ok(matching_pids) = crate::services::process_snapshot::find_game_pids(&target_exe) else {
        return false;
    };
    if matching_pids.is_empty() {
        return false;
    }

    struct SearchCtx<'a> {
        pids: &'a [u32],
        hwnd: Option<HWND>,
    }

    unsafe extern "system" fn enum_proc(hwnd: HWND, lparam: LPARAM) -> BOOL {
        // SAFETY: `lparam` points to the stack `SearchCtx` outliving synchronous `EnumWindows`.
        let ctx = unsafe { &mut *(lparam.0 as *mut SearchCtx<'_>) };
        let mut window_pid = 0u32;
        // SAFETY: `hwnd` was supplied by Windows during `EnumWindows`.
        unsafe {
            let _ = GetWindowThreadProcessId(hwnd, Some(&mut window_pid));
            if ctx.pids.contains(&window_pid) && IsWindowVisible(hwnd).as_bool() {
                ctx.hwnd = Some(hwnd);
                return BOOL(0);
            }
        }
        BOOL(1)
    }

    let mut ctx = SearchCtx {
        pids: &matching_pids,
        hwnd: None,
    };
    // SAFETY: `ctx` lives on the stack for the full synchronous call to `EnumWindows`.
    unsafe {
        let _ = EnumWindows(
            Some(enum_proc),
            LPARAM(std::ptr::from_mut(&mut ctx) as isize),
        );
        if let Some(hwnd) = ctx.hwnd {
            if IsIconic(hwnd).as_bool() {
                let _ = ShowWindow(hwnd, SW_RESTORE);
            }
            return SetForegroundWindow(hwnd).as_bool();
        }
    }
    false
}

#[cfg(not(any(target_os = "macos", target_os = "windows")))]
fn focus_running_game(_game_path: &Path) -> bool {
    false
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicUsize, Ordering};

    #[test]
    fn running_game_attempts_focus_and_never_falls_through_to_cold_launch() {
        let focused = AtomicUsize::new(0);
        let launched = AtomicUsize::new(0);

        focus_or_launch_with(
            &|_: &Path| Ok(true),
            |_| {
                focused.fetch_add(1, Ordering::SeqCst);
                false // Even if Windows denies SetForegroundWindow, must NOT cold-launch a duplicate copy!
            },
            |_| {
                launched.fetch_add(1, Ordering::SeqCst);
                Ok(())
            },
            Path::new("/Games/TheBazaar"),
        )
        .unwrap();

        assert_eq!(focused.load(Ordering::SeqCst), 1);
        assert_eq!(launched.load(Ordering::SeqCst), 0);
    }

    #[test]
    fn process_inspection_error_prevents_focus_and_duplicate_launch() {
        let err = focus_or_launch_with(
            &|_: &Path| anyhow::bail!("OpenProcess access denied"),
            |_| panic!("unknown process state must not trigger focus"),
            |_| panic!("unknown process state must not trigger launch"),
            Path::new("/Games/TheBazaar"),
        )
        .unwrap_err();
        assert_eq!(err.to_string(), "OpenProcess access denied");
    }

    #[test]
    fn stopped_game_invokes_selected_launcher() {
        let focused = AtomicUsize::new(0);
        let launched = AtomicUsize::new(0);

        focus_or_launch_with(
            &|_: &Path| Ok(false),
            |_| {
                focused.fetch_add(1, Ordering::SeqCst);
                true
            },
            |_| {
                launched.fetch_add(1, Ordering::SeqCst);
                Ok(())
            },
            Path::new("/Games/TheBazaar"),
        )
        .unwrap();

        assert_eq!(focused.load(Ordering::SeqCst), 0);
        assert_eq!(launched.load(Ordering::SeqCst), 1);
    }
}

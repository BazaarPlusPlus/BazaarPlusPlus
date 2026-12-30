use super::{
    current_revision, game_inputs, revision_stamp, usage, CardCatalogProgress, CardCatalogStatus,
    ExportArgs, GameInputs, RevisionStamp, LAST_ERROR_FILE, PROGRESS,
};
use crate::services::game_path::GamePathAcceptance;
use crate::services::selected_game_installation::SelectedGameInstallationState;
use std::collections::VecDeque;
use std::io::BufRead as _;
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::sync::{Arc, Mutex};
use tauri::Manager;

const STDERR_MAX_LINES: usize = 40;
const STDERR_MAX_BYTES: usize = 8 * 1024;
const LAST_ERROR_SUMMARY_MAX_CHARS: usize = 240;

#[derive(Default)]
pub(crate) struct CardCatalogState(Mutex<Running>);

struct CachedUsage {
    dir: PathBuf,
    stamp: Option<RevisionStamp>,
    totals: (u32, u64, Option<i64>),
}

#[derive(Default)]
struct Running {
    usage: Option<CachedUsage>,
    generation: u64,
    child: Option<Export>,
    /// A revision whose export failed is not tried again until asked to.
    failed: Option<String>,
    /// Concise single-line diagnostic summary for `failed`.
    last_error: Option<String>,
    /// Keeps a failed manual rebuild error visible even though the previous catalog is current.
    failed_while_current: bool,
}

impl Running {
    fn usage(&mut self, dir: &Path) -> (u32, u64, Option<i64>) {
        let stamp = revision_stamp(dir);
        if let Some(cached) = &self.usage {
            if cached.dir == dir && (self.child.is_some() || cached.stamp == stamp) {
                return cached.totals;
            }
        }
        let totals = usage(dir, stamp);
        self.usage = Some(CachedUsage {
            dir: dir.to_owned(),
            stamp,
            totals,
        });
        totals
    }

    fn bump_generation(&mut self) -> u64 {
        self.generation = self.generation.wrapping_add(1);
        self.generation
    }
}

struct Export {
    generation: u64,
    revision: String,
    args: ExportArgs,
    child: Child,
    progress: Arc<Mutex<CardCatalogProgress>>,
    stderr: Arc<Mutex<StderrTail>>,
    stderr_thread: Option<std::thread::JoinHandle<()>>,
}

#[derive(Default)]
struct StderrTail {
    lines: VecDeque<String>,
    bytes: usize,
}

impl StderrTail {
    fn push(&mut self, line: &str) {
        let trimmed = line.trim_end_matches(['\r', '\n']);
        let capped = truncate_utf8_bytes(trimmed, STDERR_MAX_BYTES).to_owned();
        self.bytes += capped.len();
        self.lines.push_back(capped);
        while self.lines.len() > STDERR_MAX_LINES
            || (self.bytes > STDERR_MAX_BYTES && self.lines.len() > 1)
        {
            if let Some(removed) = self.lines.pop_front() {
                self.bytes = self.bytes.saturating_sub(removed.len());
            }
        }
    }

    fn lines(&self) -> Vec<String> {
        self.lines.iter().cloned().collect()
    }
}

fn truncate_utf8_bytes(text: &str, max_bytes: usize) -> &str {
    if text.len() <= max_bytes {
        return text;
    }
    let mut end = max_bytes;
    while end > 0 && !text.is_char_boundary(end) {
        end -= 1;
    }
    &text[..end]
}

fn summarize_single_line(text: &str) -> String {
    let collapsed = text.split_whitespace().collect::<Vec<_>>().join(" ");
    let mut chars = collapsed.chars();
    let prefix: String = chars.by_ref().take(LAST_ERROR_SUMMARY_MAX_CHARS).collect();
    if chars.next().is_some() {
        let trimmed: String = prefix
            .chars()
            .take(LAST_ERROR_SUMMARY_MAX_CHARS.saturating_sub(1))
            .collect();
        format!("{trimmed}…")
    } else {
        prefix
    }
}

fn is_non_fatal_stderr_line(line: &str) -> bool {
    line.starts_with("skip ")
        || line.starts_with("Enchantment FX unavailable:")
        || line.starts_with("ignoring unreadable previous index.json:")
        || line.starts_with("GameData.db staging failed (")
}

fn summarize_stderr(lines: &[String], fallback: &str) -> String {
    if let Some(fatal) = lines
        .iter()
        .rev()
        .map(|line| line.trim())
        .find(|line| !line.is_empty() && !is_non_fatal_stderr_line(line))
    {
        return summarize_single_line(fatal);
    }
    if let Some(last_warning) = lines
        .iter()
        .rev()
        .map(|line| line.trim())
        .find(|line| !line.is_empty())
    {
        return summarize_single_line(&format!("{fallback} (last warning: {last_warning})"));
    }
    summarize_single_line(fallback)
}

fn write_last_error_log(
    dir: &Path,
    args: &ExportArgs,
    exit_summary: &str,
    stderr_lines: &[String],
) {
    let _ = std::fs::create_dir_all(dir);
    let timestamp = crate::history::instant::timestamp(time::OffsetDateTime::now_utc(), false);
    let mut report = format!(
        "timestamp: {timestamp}\nrevision: {}\nstatus: {exit_summary}\n--data: {}\n--game-data: {}\n--translations: {}\n--out: {}\n",
        args.revision,
        args.data_dir.display(),
        args.game_data.display(),
        args.translations.display(),
        args.out_dir.display(),
    );
    if stderr_lines.is_empty() {
        report.push_str("stderr: <empty>\n");
    } else {
        report.push_str("stderr:\n");
        for line in stderr_lines {
            report.push_str(line);
            report.push('\n');
        }
    }
    let _ = std::fs::write(dir.join(LAST_ERROR_FILE), report);
}

fn clear_last_error_log(dir: &Path) {
    let _ = std::fs::remove_file(dir.join(LAST_ERROR_FILE));
}

fn record_finished_failure(
    running: &mut Running,
    dir: &Path,
    export_generation: u64,
    args: &ExportArgs,
    exit_summary: &str,
    stderr_lines: &[String],
) -> bool {
    if running.generation != export_generation
        || running.child.is_some()
        || running.failed.as_deref() != Some(args.revision.as_str())
    {
        return false;
    }
    let summary = summarize_stderr(stderr_lines, exit_summary);
    write_last_error_log(dir, args, exit_summary, stderr_lines);
    running.last_error = Some(summary);
    true
}

impl CardCatalogState {
    /// The catalog on disk, starting an export when the installed game has changed since it.
    /// `rebuild` exports again even when the catalog is current or the last export failed.
    pub(crate) fn ensure(&self, app: &tauri::AppHandle, rebuild: bool) -> CardCatalogStatus {
        let dir = crate::services::paths::card_catalog_dir();
        let game = app
            .state::<SelectedGameInstallationState>()
            .resolve(app, None, GamePathAcceptance::Any)
            .map(|resolution| resolution.game_path);
        let inputs =
            game.and_then(|game| game_inputs(&game, &crate::services::paths::game_cache_dir()?));
        self.ensure_with(&dir, inputs, &std::env::current_exe().ok(), rebuild)
    }

    fn ensure_with(
        &self,
        dir: &Path,
        inputs: Option<GameInputs>,
        exe: &Option<PathBuf>,
        rebuild: bool,
    ) -> CardCatalogStatus {
        let mut finished_failure: Option<(Export, String, bool)> = None;
        {
            let Ok(mut running) = self.0.lock() else {
                return CardCatalogStatus::default();
            };
            if let Some(export) = &mut running.child {
                match export.child.try_wait() {
                    Ok(None) => {}
                    Ok(Some(status)) if status.success() => {
                        running.bump_generation();
                        running.child = None;
                        running.failed = None;
                        running.last_error = None;
                        running.failed_while_current = false;
                        clear_last_error_log(dir);
                    }
                    Ok(Some(status)) => {
                        if let Some(export) = running.child.take() {
                            let disk_current =
                                current_revision(dir).as_deref() == Some(export.revision.as_str());
                            let exit_summary = format!("export exited with {status}");
                            // Mark failed before releasing the mutex so concurrent calls do not
                            // spawn a duplicate export while stderr finishes draining.
                            running.failed = Some(export.revision.clone());
                            running.last_error = Some(exit_summary.clone());
                            running.failed_while_current = disk_current;
                            finished_failure = Some((export, exit_summary, true));
                        }
                    }
                    Err(error) => {
                        if let Some(export) = running.child.take() {
                            let disk_current =
                                current_revision(dir).as_deref() == Some(export.revision.as_str());
                            let exit_summary = format!("failed to poll export process: {error}");
                            running.failed = Some(export.revision.clone());
                            running.last_error = Some(exit_summary.clone());
                            running.failed_while_current = disk_current;
                            finished_failure = Some((export, exit_summary, false));
                        }
                    }
                }
                // Even an unsuccessful export can leave new files without a revision change.
                if running.child.is_none() {
                    running.usage = None;
                }
            }
        }
        let finalized_failure = finished_failure.map(|(mut export, exit_summary, join_stderr)| {
            if join_stderr {
                if let Some(thread) = export.stderr_thread.take() {
                    let _ = thread.join();
                }
            }
            let stderr_lines = export
                .stderr
                .lock()
                .map(|tail| tail.lines())
                .unwrap_or_default();
            (export.generation, export.args, exit_summary, stderr_lines)
        });
        let Ok(mut running) = self.0.lock() else {
            return CardCatalogStatus::default();
        };
        if let Some((generation, args, exit_summary, stderr_lines)) = finalized_failure {
            record_finished_failure(
                &mut running,
                dir,
                generation,
                &args,
                &exit_summary,
                &stderr_lines,
            );
        }
        let revision = current_revision(dir);
        let wanted = inputs.as_ref().map(|inputs| inputs.revision.clone());
        let current = revision.is_some() && revision == wanted;
        if current && running.child.is_none() && !running.failed_while_current {
            if running.failed.is_some() || running.last_error.is_some() {
                running.bump_generation();
            }
            running.failed = None;
            running.last_error = None;
            clear_last_error_log(dir);
        }
        if let Some(inputs) = inputs.filter(|_| running.child.is_none()) {
            if rebuild {
                running.usage = None;
                running.bump_generation();
                running.failed = None;
                running.last_error = None;
                running.failed_while_current = false;
            }
            let failed = running.failed.as_deref() == Some(inputs.revision.as_str());
            if (rebuild || !current) && !failed {
                let generation = running.bump_generation();
                let export_args = ExportArgs::from_inputs(dir, &inputs, rebuild);
                match exe
                    .as_deref()
                    .map(|exe| spawn(exe, &export_args, generation))
                {
                    Some(Ok(export)) => running.child = Some(export),
                    Some(Err(error)) => {
                        eprintln!("cannot start the card catalog export: {error:#}");
                        let exit_summary = format!("spawn failed: {error:#}");
                        let summary = summarize_single_line(&exit_summary);
                        write_last_error_log(dir, &export_args, &exit_summary, &[]);
                        running.failed = Some(inputs.revision);
                        running.last_error = Some(summary);
                        running.failed_while_current = current;
                    }
                    None => {
                        let exit_summary = "installer executable path unavailable";
                        write_last_error_log(dir, &export_args, exit_summary, &[]);
                        running.failed = Some(inputs.revision);
                        running.last_error = Some(exit_summary.to_owned());
                        running.failed_while_current = current;
                    }
                }
            }
        }
        let (files, bytes, exported_at_ms) = running.usage(dir);
        let failed = wanted.is_some() && running.failed == wanted;
        CardCatalogStatus {
            revision,
            current,
            game_found: wanted.is_some(),
            progress: running
                .child
                .as_ref()
                .map(|export| export.progress.lock().map(|p| *p).unwrap_or_default()),
            failed,
            last_error: failed.then(|| running.last_error.clone()).flatten(),
            exported_at_ms,
            files,
            bytes,
        }
    }
}

fn spawn(exe: &Path, export_args: &ExportArgs, generation: u64) -> anyhow::Result<Export> {
    std::fs::create_dir_all(&export_args.out_dir)?;
    let cli_args = export_args.to_cli_args();
    let mut command = Command::new(exe);
    // The export ends when its stdin closes, so it never outlives the installer.
    command
        .args(cli_args)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt as _;
        const BELOW_NORMAL_PRIORITY_CLASS: u32 = 0x0000_4000;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        command.creation_flags(BELOW_NORMAL_PRIORITY_CLASS | CREATE_NO_WINDOW);
    }
    let mut child = command.spawn()?;
    let progress = Arc::new(Mutex::new(CardCatalogProgress::default()));
    if let Some(stdout) = child.stdout.take() {
        let progress = Arc::clone(&progress);
        std::thread::spawn(move || {
            for line in std::io::BufReader::new(stdout).lines() {
                let Ok(line) = line else { break };
                if let Some(next) = parse_progress(&line) {
                    if let Ok(mut current) = progress.lock() {
                        *current = next;
                    }
                }
            }
        });
    }
    let stderr = Arc::new(Mutex::new(StderrTail::default()));
    let stderr_thread = child.stderr.take().map(|pipe| {
        let stderr = Arc::clone(&stderr);
        std::thread::spawn(move || {
            let mut reader = std::io::BufReader::new(pipe);
            let mut buf = Vec::new();
            loop {
                buf.clear();
                match reader.read_until(b'\n', &mut buf) {
                    Ok(0) | Err(_) => break,
                    Ok(_) => {
                        let line = String::from_utf8_lossy(&buf);
                        if let Ok(mut tail) = stderr.lock() {
                            tail.push(&line);
                        }
                    }
                }
            }
        })
    });
    Ok(Export {
        generation,
        revision: export_args.revision.clone(),
        args: export_args.clone(),
        child,
        progress,
        stderr,
        stderr_thread,
    })
}

fn parse_progress(line: &str) -> Option<CardCatalogProgress> {
    let (done, total) = line.strip_prefix(PROGRESS)?.split_once(' ')?;
    Some(CardCatalogProgress {
        done: done.parse().ok()?,
        total: total.parse().ok()?,
    })
}

#[cfg(test)]
mod tests {
    use super::super::{tests::game, REVISION_FILE};
    use super::*;
    #[cfg(unix)]
    use std::time::Duration;

    #[test]
    fn a_current_catalog_starts_no_export_and_a_failed_one_is_not_retried() {
        let root = tempfile::tempdir().unwrap();
        let (game, cache) = game(root.path(), "build", "data");
        let inputs = game_inputs(&game, &cache).unwrap();
        let dir = root.path().join("catalog");
        std::fs::create_dir_all(&dir).unwrap();
        let state = CardCatalogState::default();

        // No program to run: the export fails to start and is remembered as failed.
        let status = state.ensure_with(&dir, Some(inputs.clone()), &None, false);
        assert!(status.game_found && status.failed && !status.current);
        assert_eq!(status.revision, None);
        assert_eq!(status.progress, None);

        std::fs::write(dir.join("index.json"), "{}").unwrap();
        std::fs::write(dir.join(REVISION_FILE), &inputs.revision).unwrap();
        let status = state.ensure_with(&dir, Some(inputs.clone()), &None, false);
        assert_eq!(status.revision, Some(inputs.revision.clone()));
        assert!(status.current);
        assert_eq!((status.files, status.bytes), (2, 2 + 16));
        assert!(status.exported_at_ms.is_some());

        // Without the game, the catalog on disk is still served.
        let status = state.ensure_with(&dir, None, &None, true);
        assert!(!status.game_found && !status.current && !status.failed);
        assert_eq!(status.revision, Some(inputs.revision));
    }

    #[test]
    fn usage_reuses_totals_until_the_revision_or_directory_changes() {
        let dir = tempfile::tempdir().unwrap();
        let other = tempfile::tempdir().unwrap();
        let state = CardCatalogState::default();
        let status = || state.ensure_with(dir.path(), None, &None, false);
        let revision = dir.path().join(REVISION_FILE);
        assert_eq!(status().files, 0);
        std::fs::write(dir.path().join("art.webp"), "art").unwrap();
        assert_eq!(status().files, 0);
        std::fs::write(&revision, "a").unwrap();
        let published = status();
        assert_eq!((published.files, published.bytes), (2, 4));
        assert!(published.exported_at_ms.is_some());

        std::fs::write(dir.path().join("more.webp"), "xy").unwrap();
        assert_eq!(status(), published);
        std::fs::write(&revision, "bb").unwrap();
        assert_eq!(status().bytes, 7);
        std::fs::File::options()
            .write(true)
            .open(&revision)
            .unwrap()
            .set_modified(std::time::UNIX_EPOCH + std::time::Duration::from_secs(1234))
            .unwrap();
        assert_eq!(status().exported_at_ms, Some(1_234_000));
        std::fs::remove_file(&revision).unwrap();
        let removed = status();
        assert_eq!(
            (removed.files, removed.bytes, removed.exported_at_ms),
            (2, 5, None)
        );
        assert_eq!(state.ensure_with(other.path(), None, &None, false).files, 0);
    }

    #[cfg(unix)]
    #[test]
    fn rebuild_refreshes_usage_then_freezes_it_until_success_or_failure() {
        use std::os::unix::fs::PermissionsExt as _;

        let root = tempfile::tempdir().unwrap();
        let (game, cache) = game(root.path(), "build", "data");
        let inputs = game_inputs(&game, &cache).unwrap();
        let dir = root.path().join("catalog");
        std::fs::create_dir(&dir).unwrap();
        std::fs::write(dir.join("index.json"), "{}").unwrap();
        std::fs::write(dir.join(REVISION_FILE), &inputs.revision).unwrap();
        let script = root.path().join("export.sh");
        for exit in [0, 1] {
            // The helper waits for stdin to close so the test controls when it finishes.
            std::fs::write(&script, format!("#!/bin/sh\nread line\nexit {exit}\n")).unwrap();
            std::fs::set_permissions(&script, std::fs::Permissions::from_mode(0o755)).unwrap();
            let state = CardCatalogState::default();
            let status = |rebuild| {
                state.ensure_with(&dir, Some(inputs.clone()), &Some(script.clone()), rebuild)
            };
            let before = status(false);
            std::fs::write(dir.join(format!("before-{exit}")), "a").unwrap();
            let started = status(true);
            let cli = state
                .0
                .lock()
                .unwrap()
                .child
                .as_ref()
                .unwrap()
                .args
                .to_cli_args();
            assert!(cli.iter().any(|arg| arg == "--no-art-cache"));
            assert!(cli
                .windows(2)
                .any(|pair| pair[0] == "--catalog-hash"
                    && pair[1] == inputs.catalog_hash_hex.as_str()));
            assert!(started.progress.is_some());
            assert_eq!(started.bytes, before.bytes + 1);
            std::fs::write(dir.join(format!("during-{exit}")), "more").unwrap();
            assert_eq!(status(false), started);

            state
                .0
                .lock()
                .unwrap()
                .child
                .as_mut()
                .unwrap()
                .child
                .wait()
                .unwrap();
            let finished = status(false);
            assert!(finished.progress.is_none());
            assert_eq!(finished.failed, exit != 0);
            assert_eq!(finished.files, started.files + 1);
            assert_eq!(finished.bytes, started.bytes + 4);
        }
    }

    #[test]
    fn progress_lines_parse() {
        assert_eq!(
            parse_progress("progress 12 1500"),
            Some(CardCatalogProgress {
                done: 12,
                total: 1500
            })
        );
        assert_eq!(parse_progress("skip TCardItem x"), None);
    }

    #[test]
    fn summarize_stderr_does_not_mistake_skip_warnings_for_fatal_error() {
        let lines = vec![
            "skip TCardItem foo bar".to_owned(),
            "Enchantment FX unavailable: missing shader".to_owned(),
        ];
        assert_eq!(
            summarize_stderr(&lines, "export exited with exit status: 2"),
            "export exited with exit status: 2 (last warning: Enchantment FX unavailable: missing shader)"
        );
        let with_fatal = vec![
            "skip TCardItem foo bar".to_owned(),
            "cannot read Addressables catalog".to_owned(),
            "skip TCardSkill baz".to_owned(),
        ];
        assert_eq!(
            summarize_stderr(&with_fatal, "export exited with exit status: 1"),
            "cannot read Addressables catalog"
        );
    }

    #[test]
    fn stale_export_generation_cannot_overwrite_newer_failure_or_success() {
        let root = tempfile::tempdir().unwrap();
        let (game_dir, cache_dir) = game(root.path(), "build-gen", "data-gen");
        let inputs = game_inputs(&game_dir, &cache_dir).unwrap();
        let dir = root.path().join("catalog");
        std::fs::create_dir_all(&dir).unwrap();
        let args = ExportArgs::from_inputs(&dir, &inputs, false);

        // Newer failure on the same revision advanced `generation` from 1 to 2.
        let mut running = Running {
            generation: 2,
            usage: None,
            child: None,
            failed: Some(inputs.revision.clone()),
            last_error: Some("newer error".to_owned()),
            failed_while_current: false,
        };
        let log_path = dir.join(LAST_ERROR_FILE);
        std::fs::write(&log_path, "newer log").unwrap();

        let applied = record_finished_failure(
            &mut running,
            &dir,
            1,
            &args,
            "export exited with exit status: 1",
            &["older error".to_owned()],
        );
        assert!(!applied);
        assert_eq!(running.last_error.as_deref(), Some("newer error"));
        assert_eq!(std::fs::read_to_string(&log_path).unwrap(), "newer log");

        // Matching generation updates `last_error` and writes `last-error.log`.
        let applied = record_finished_failure(
            &mut running,
            &dir,
            2,
            &args,
            "export exited with exit status: 1",
            &["confirmed error".to_owned()],
        );
        assert!(applied);
        assert_eq!(running.last_error.as_deref(), Some("confirmed error"));
        assert!(std::fs::read_to_string(&log_path)
            .unwrap()
            .contains("confirmed error"));
    }

    #[cfg(unix)]
    #[test]
    fn captures_stderr_into_last_error_and_log_then_clears_on_success() {
        use std::os::unix::fs::PermissionsExt as _;

        let root = tempfile::tempdir().unwrap();
        let (game_dir, cache_dir) = game(root.path(), "build-err", "data-err");
        let inputs = game_inputs(&game_dir, &cache_dir).unwrap();
        let dir = root.path().join("catalog");
        std::fs::create_dir_all(&dir).unwrap();

        let failing_script = root.path().join("fail-export.sh");
        std::fs::write(
            &failing_script,
            "#!/bin/sh\necho 'skip minor warning' >&2\necho 'cannot read StreamingAssets/aa/catalog.bin: permission denied' >&2\nexit 1\n",
        )
        .unwrap();
        std::fs::set_permissions(&failing_script, std::fs::Permissions::from_mode(0o755)).unwrap();

        let state = CardCatalogState::default();
        let first = state.ensure_with(&dir, Some(inputs.clone()), &Some(failing_script), false);
        assert!(first.progress.is_some());
        assert!(!first.failed);

        let mut failed_status = first;
        for _ in 0..50 {
            std::thread::sleep(Duration::from_millis(20));
            failed_status = state.ensure_with(&dir, Some(inputs.clone()), &None, false);
            if failed_status.failed {
                break;
            }
        }
        assert!(failed_status.failed);
        assert_eq!(
            failed_status.last_error.as_deref(),
            Some("cannot read StreamingAssets/aa/catalog.bin: permission denied")
        );
        let log_path = dir.join(LAST_ERROR_FILE);
        assert!(log_path.is_file());
        let log_body = std::fs::read_to_string(&log_path).unwrap();
        assert!(log_body.contains(&inputs.revision));
        assert!(log_body.contains("skip minor warning"));
        assert!(log_body.contains("cannot read StreamingAssets/aa/catalog.bin: permission denied"));
        assert!(log_body.contains("--game-data:"));

        // Rebuild with a succeeding helper clears last_error and removes last-error.log.
        let ok_script = root.path().join("ok-export.sh");
        std::fs::write(
            &ok_script,
            format!(
                "#!/bin/sh\nprintf '{{}}' > '{}'\nprintf '{}' > '{}'\nexit 0\n",
                dir.join("index.json").display(),
                inputs.revision,
                dir.join(REVISION_FILE).display(),
            ),
        )
        .unwrap();
        std::fs::set_permissions(&ok_script, std::fs::Permissions::from_mode(0o755)).unwrap();

        let started = state.ensure_with(&dir, Some(inputs.clone()), &Some(ok_script), true);
        assert!(started.progress.is_some());
        assert!(!started.failed);
        assert_eq!(started.last_error, None);

        let mut ok_status = started;
        for _ in 0..50 {
            std::thread::sleep(Duration::from_millis(20));
            ok_status = state.ensure_with(&dir, Some(inputs.clone()), &None, false);
            if ok_status.progress.is_none() {
                break;
            }
        }
        assert!(ok_status.current);
        assert!(!ok_status.failed);
        assert_eq!(ok_status.last_error, None);
        assert!(!log_path.exists());
    }
}

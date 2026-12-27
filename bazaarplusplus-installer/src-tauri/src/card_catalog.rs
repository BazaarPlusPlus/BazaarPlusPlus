use crate::services::game_path::GamePathAcceptance;
use crate::services::selected_game_installation::SelectedGameInstallationState;
use anyhow::Context as _;
use rusqlite::OptionalExtension as _;
use serde::Serialize;
use sha2::{Digest, Sha256};
use std::collections::VecDeque;
use std::ffi::OsString;
use std::io::{BufRead as _, Read as _, Write as _};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::sync::{Arc, Mutex};
use std::time::Duration;
use tauri::http::{header, Response, StatusCode};
use tauri::Manager;

pub(crate) const SCHEME: &str = "bppcard";
/// Changing what an export writes changes this, so every installed catalog exports again.
const EXPORT_FORMAT: &str = "7";
const REVISION_FILE: &str = "revision";
const LAST_ERROR_FILE: &str = "last-error.log";
const STAGING_PREFIX: &str = ".staging-";
const STDERR_MAX_LINES: usize = 40;
const STDERR_MAX_BYTES: usize = 8 * 1024;
const LAST_ERROR_SUMMARY_MAX_CHARS: usize = 240;
const COPY_RETRY_DELAYS: [Duration; 2] = [Duration::from_millis(150), Duration::from_millis(300)];
const MAX_EXTRACTED_GAME_DATA_BYTES: u64 = 512 * 1024 * 1024;

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, specta::Type)]
#[serde(rename_all = "camelCase")]
pub struct CardCatalogStatus {
    /// Names the catalog on disk; null before the first export finishes.
    pub revision: Option<String>,
    /// The catalog on disk matches the installed game.
    pub current: bool,
    /// The installed game and its data cache were found.
    pub game_found: bool,
    /// Set while an export runs.
    pub progress: Option<CardCatalogProgress>,
    /// The last export for the installed game failed.
    pub failed: bool,
    /// Concise diagnostic message for the last failed export of the installed game.
    pub last_error: Option<String>,
    /// When the catalog on disk was exported, in Unix milliseconds.
    pub exported_at_ms: Option<i64>,
    pub files: u32,
    pub bytes: u64,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, specta::Type)]
pub struct CardCatalogProgress {
    pub done: u32,
    pub total: u32,
}

#[derive(Clone, Debug, PartialEq, Eq)]
struct GameInputs {
    data_dir: PathBuf,
    game_data: PathBuf,
    translations: PathBuf,
    gamedata_etag: Option<String>,
    zh_etag: Option<String>,
    revision: String,
}

#[derive(Default)]
pub(crate) struct CardCatalogState(Mutex<Running>);

#[derive(Default)]
struct Running {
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
    let timestamp = chrono::Utc::now().to_rfc3339();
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

fn etag(manifest: &Path, entry: &str) -> Option<String> {
    let text = std::fs::read_to_string(manifest).ok()?;
    let value: serde_json::Value = serde_json::from_str(&text).ok()?;
    value["Entries"][entry]["ETag"]
        .as_str()
        .map(|s| s.trim_matches('"').to_owned())
        .filter(|s| !s.is_empty())
}

fn game_inputs(game: &Path, cache: &Path) -> Option<GameInputs> {
    let data_dir = crate::services::paths::game_data_dir(game);
    let catalog_hash = std::fs::read(data_dir.join("StreamingAssets/aa/catalog.hash")).ok()?;
    let game_data = cache.join("GameData.db");
    let game_data_zip = cache.join("GameData.db.zip");
    let translations = cache.join("translations/zh-CN.bytes");
    if (!game_data.is_file() && !game_data_zip.is_file()) || !translations.is_file() {
        return None;
    }
    let gamedata_etag = etag(&cache.join("manifest.json"), "GameData");
    let zh_etag = etag(&cache.join("translations/manifest.json"), "zh-CN");
    let mut hash = Sha256::new();
    for part in [
        EXPORT_FORMAT.as_bytes(),
        &catalog_hash,
        gamedata_etag.as_deref().unwrap_or_default().as_bytes(),
        zh_etag.as_deref().unwrap_or_default().as_bytes(),
    ] {
        hash.update((part.len() as u64).to_le_bytes());
        hash.update(part);
    }
    let revision = hash
        .finalize()
        .iter()
        .take(8)
        .map(|byte| format!("{byte:02x}"))
        .collect();
    Some(GameInputs {
        data_dir,
        game_data,
        translations,
        gamedata_etag,
        zh_etag,
        revision,
    })
}

fn usage(dir: &Path) -> (u32, u64, Option<i64>) {
    let (mut files, mut bytes) = (0u32, 0u64);
    for entry in std::fs::read_dir(dir).into_iter().flatten().flatten() {
        let name = entry.file_name();
        let name = name.to_string_lossy();
        if name == LAST_ERROR_FILE || name.starts_with(STAGING_PREFIX) || name.starts_with(".tmp") {
            continue;
        }
        if let Ok(metadata) = entry.metadata() {
            if metadata.is_file() {
                files += 1;
                bytes += metadata.len();
            }
        }
    }
    let exported = std::fs::metadata(dir.join(REVISION_FILE))
        .and_then(|metadata| metadata.modified())
        .ok()
        .and_then(|time| time.duration_since(std::time::UNIX_EPOCH).ok())
        .and_then(|elapsed| i64::try_from(elapsed.as_millis()).ok());
    (files, bytes, exported)
}

pub(crate) fn current_revision(dir: &Path) -> Option<String> {
    let revision = std::fs::read_to_string(dir.join(REVISION_FILE)).ok()?;
    dir.join("index.json")
        .is_file()
        .then(|| revision.trim().to_owned())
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
                running.bump_generation();
                running.failed = None;
                running.last_error = None;
                running.failed_while_current = false;
            }
            let failed = running.failed.as_deref() == Some(inputs.revision.as_str());
            if (rebuild || !current) && !failed {
                let generation = running.bump_generation();
                let export_args = ExportArgs::from_inputs(dir, &inputs);
                match exe
                    .as_deref()
                    .map(|exe| spawn(exe, dir, &inputs, generation))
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
        let (files, bytes, exported_at_ms) = usage(dir);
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

const PROGRESS: &str = "progress ";

pub(crate) struct ExportArgs {
    pub data_dir: PathBuf,
    pub game_data: PathBuf,
    pub translations: PathBuf,
    pub out_dir: PathBuf,
    pub revision: String,
    pub gamedata_etag: Option<String>,
    pub zh_etag: Option<String>,
}

impl ExportArgs {
    pub(crate) const CLI_OPTIONS: [&str; 7] = [
        "--data",
        "--game-data",
        "--translations",
        "--out",
        "--revision",
        "--gamedata-etag",
        "--zh-etag",
    ];

    fn from_inputs(dir: &Path, inputs: &GameInputs) -> Self {
        Self {
            data_dir: inputs.data_dir.clone(),
            game_data: inputs.game_data.clone(),
            translations: inputs.translations.clone(),
            out_dir: dir.to_path_buf(),
            revision: inputs.revision.clone(),
            gamedata_etag: inputs.gamedata_etag.clone(),
            zh_etag: inputs.zh_etag.clone(),
        }
    }

    fn to_cli_args(&self) -> Vec<OsString> {
        let mut args: Vec<OsString> = vec![
            "card-catalog".into(),
            Self::CLI_OPTIONS[0].into(),
            self.data_dir.clone().into(),
            Self::CLI_OPTIONS[1].into(),
            self.game_data.clone().into(),
            Self::CLI_OPTIONS[2].into(),
            self.translations.clone().into(),
            Self::CLI_OPTIONS[3].into(),
            self.out_dir.clone().into(),
            Self::CLI_OPTIONS[4].into(),
            self.revision.clone().into(),
        ];
        for (option, value) in [
            (Self::CLI_OPTIONS[5], &self.gamedata_etag),
            (Self::CLI_OPTIONS[6], &self.zh_etag),
        ] {
            if let Some(value) = value {
                args.extend([option.into(), value.into()]);
            }
        }
        args
    }

    pub(crate) fn from_cli_values(values: [Option<OsString>; 7]) -> anyhow::Result<Self> {
        let [data, game_data, translations, out, revision, gamedata_etag, zh_etag] = values;
        let path = |value: Option<OsString>, option: &str| {
            value
                .map(PathBuf::from)
                .with_context(|| format!("card-catalog requires {option}"))
        };
        let text = |value: Option<OsString>| value.map(|v| v.to_string_lossy().into_owned());
        Ok(Self {
            data_dir: path(data, Self::CLI_OPTIONS[0])?,
            game_data: path(game_data, Self::CLI_OPTIONS[1])?,
            translations: path(translations, Self::CLI_OPTIONS[2])?,
            out_dir: path(out, Self::CLI_OPTIONS[3])?,
            revision: text(revision)
                .with_context(|| format!("card-catalog requires {}", Self::CLI_OPTIONS[4]))?,
            gamedata_etag: text(gamedata_etag),
            zh_etag: text(zh_etag),
        })
    }
}

fn spawn(exe: &Path, dir: &Path, inputs: &GameInputs, generation: u64) -> anyhow::Result<Export> {
    std::fs::create_dir_all(dir)?;
    let export_args = ExportArgs::from_inputs(dir, inputs);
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
        revision: inputs.revision.clone(),
        args: export_args,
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

struct StagedInputs {
    _dir: tempfile::TempDir,
    game_data: PathBuf,
    translations: PathBuf,
}

fn copy_file_streaming(src: &Path, dst: &Path) -> anyhow::Result<u64> {
    let mut reader =
        std::fs::File::open(src).with_context(|| format!("cannot open {}", src.display()))?;
    let mut writer =
        std::fs::File::create(dst).with_context(|| format!("cannot create {}", dst.display()))?;
    let bytes = std::io::copy(&mut reader, &mut writer)
        .with_context(|| format!("cannot copy {} to {}", src.display(), dst.display()))?;
    writer
        .flush()
        .with_context(|| format!("cannot flush {}", dst.display()))?;
    Ok(bytes)
}

fn copy_file_with_retries(src: &Path, dst: &Path) -> anyhow::Result<u64> {
    let mut last_error = None;
    for attempt in 0..=COPY_RETRY_DELAYS.len() {
        match copy_file_streaming(src, dst) {
            Ok(bytes) => return Ok(bytes),
            Err(error) => {
                last_error = Some(error);
                if let Some(&delay) = COPY_RETRY_DELAYS.get(attempt) {
                    std::thread::sleep(delay);
                }
            }
        }
    }
    Err(last_error.expect("at least one copy attempt runs"))
}

fn verify_staged_game_data(staged_db: &Path) -> anyhow::Result<()> {
    let db = rusqlite::Connection::open_with_flags(
        staged_db,
        rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY | rusqlite::OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )
    .with_context(|| format!("cannot open staged GameData.db at {}", staged_db.display()))?;
    for table in ["cards", "tooltips"] {
        let query = format!("SELECT 1 FROM {table} LIMIT 1");
        db.query_row(&query, [], |_| Ok(()))
            .optional()
            .with_context(|| {
                format!(
                    "staged GameData.db cannot query `{table}` table at {}",
                    staged_db.display()
                )
            })?;
    }
    Ok(())
}

fn cleanup_stale_staging_dirs(out_dir: &Path) {
    for entry in std::fs::read_dir(out_dir).into_iter().flatten().flatten() {
        let name = entry.file_name();
        if name.to_string_lossy().starts_with(STAGING_PREFIX) {
            let path = entry.path();
            if path.is_dir() {
                let _ = std::fs::remove_dir_all(&path);
            } else {
                let _ = std::fs::remove_file(&path);
            }
        }
    }
}

fn extract_game_data_from_zip_once(zip_path: &Path, staged_db: &Path) -> anyhow::Result<u64> {
    let file = std::fs::File::open(zip_path)
        .with_context(|| format!("cannot open {}", zip_path.display()))?;
    let mut archive = zip::ZipArchive::new(file)
        .with_context(|| format!("cannot read zip archive {}", zip_path.display()))?;
    let name = archive
        .file_names()
        .filter_map(Result::ok)
        .find(|name| name.ends_with("GameData.db"))
        .map(std::borrow::Cow::into_owned)
        .with_context(|| format!("no GameData.db entry in {}", zip_path.display()))?;
    let entry = archive
        .by_name(&name)
        .with_context(|| format!("cannot open {name} in {}", zip_path.display()))?;
    let mut out = std::fs::File::create(staged_db)
        .with_context(|| format!("cannot create {}", staged_db.display()))?;
    let mut limited = entry.take(MAX_EXTRACTED_GAME_DATA_BYTES + 1);
    let bytes = std::io::copy(&mut limited, &mut out)
        .with_context(|| format!("cannot extract {name} to {}", staged_db.display()))?;
    if bytes > MAX_EXTRACTED_GAME_DATA_BYTES {
        anyhow::bail!(
            "extracted GameData.db from {} exceeds {} bytes limit",
            zip_path.display(),
            MAX_EXTRACTED_GAME_DATA_BYTES
        );
    }
    out.flush()
        .with_context(|| format!("cannot flush {}", staged_db.display()))?;
    Ok(bytes)
}

fn extract_game_data_from_zip(zip_path: &Path, staged_db: &Path) -> anyhow::Result<()> {
    let mut last_error = None;
    for attempt in 0..=COPY_RETRY_DELAYS.len() {
        let _ = std::fs::remove_file(staged_db);
        match extract_game_data_from_zip_once(zip_path, staged_db) {
            Ok(bytes) if bytes > 0 => return Ok(()),
            Ok(_) => {
                last_error = Some(anyhow::anyhow!(
                    "extracted GameData.db from {} is empty",
                    zip_path.display()
                ));
            }
            Err(error) => {
                last_error = Some(error);
            }
        }
        if let Some(&delay) = COPY_RETRY_DELAYS.get(attempt) {
            std::thread::sleep(delay);
        }
    }
    let _ = std::fs::remove_file(staged_db);
    Err(last_error.expect("at least one zip extraction attempt runs"))
}

fn backup_game_data_once(game_data: &Path, staged_db: &Path) -> anyhow::Result<()> {
    let metadata = std::fs::metadata(game_data)
        .with_context(|| format!("cannot stat GameData.db at {}", game_data.display()))?;
    if metadata.len() == 0 {
        anyhow::bail!("GameData.db is empty ({})", game_data.display());
    }
    let _ = std::fs::remove_file(staged_db);
    let src = rusqlite::Connection::open_with_flags(
        game_data,
        rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY | rusqlite::OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )
    .with_context(|| format!("cannot open GameData.db at {}", game_data.display()))?;
    src.busy_timeout(Duration::from_millis(500))
        .context("cannot configure SQLite busy_timeout for GameData.db")?;
    let mut dst = rusqlite::Connection::open(staged_db).with_context(|| {
        format!(
            "cannot create staged GameData.db at {}",
            staged_db.display()
        )
    })?;
    let backup = rusqlite::backup::Backup::new(&src, &mut dst)
        .with_context(|| format!("cannot start SQLite backup from {}", game_data.display()))?;
    const PAGES_PER_STEP: i32 = 256;
    const MAX_BUSY_STEPS: usize = 20;
    let mut busy_steps = 0;
    loop {
        match backup
            .step(PAGES_PER_STEP)
            .with_context(|| format!("SQLite backup failed for {}", game_data.display()))?
        {
            rusqlite::backup::StepResult::Done => break,
            rusqlite::backup::StepResult::More => busy_steps = 0,
            rusqlite::backup::StepResult::Busy | rusqlite::backup::StepResult::Locked => {
                busy_steps += 1;
                if busy_steps > MAX_BUSY_STEPS {
                    anyhow::bail!(
                        "GameData.db remained busy/locked during SQLite backup ({})",
                        game_data.display()
                    );
                }
                std::thread::sleep(Duration::from_millis(25));
            }
            other => {
                anyhow::bail!(
                    "unexpected SQLite backup state {other:?} for {}",
                    game_data.display()
                );
            }
        }
    }
    drop(backup);
    // Page 1 copied from a WAL-mode source still advertises WAL format; switch the
    // private staging copy back to DELETE so read-only readers need no -wal/-shm files.
    dst.execute_batch("PRAGMA journal_mode = DELETE;")
        .with_context(|| {
            format!(
                "cannot finalize journal mode on staged GameData.db at {}",
                staged_db.display()
            )
        })?;
    drop(dst);
    verify_staged_game_data(staged_db)
}

fn stage_game_data_direct(game_data: &Path, staged_db: &Path) -> anyhow::Result<()> {
    let mut last_error = None;
    for attempt in 0..=COPY_RETRY_DELAYS.len() {
        match backup_game_data_once(game_data, staged_db) {
            Ok(()) => return Ok(()),
            Err(error) => {
                let _ = std::fs::remove_file(staged_db);
                last_error = Some(error);
                if let Some(&delay) = COPY_RETRY_DELAYS.get(attempt) {
                    std::thread::sleep(delay);
                }
            }
        }
    }
    Err(last_error.expect("at least one SQLite backup attempt runs"))
}

fn stage_game_data(game_data: &Path, staging_dir: &Path) -> anyhow::Result<PathBuf> {
    let staged_db = staging_dir.join("GameData.db");
    match stage_game_data_direct(game_data, &staged_db) {
        Ok(()) => Ok(staged_db),
        Err(direct_error) => {
            let fallback_zip = game_data.with_file_name("GameData.db.zip");
            if !fallback_zip.is_file() {
                return Err(direct_error);
            }
            eprintln!(
                "GameData.db staging failed ({direct_error:#}); falling back to {}",
                fallback_zip.display()
            );
            let _ = std::fs::remove_file(&staged_db);
            extract_game_data_from_zip(&fallback_zip, &staged_db).with_context(|| {
                format!(
                    "cannot extract GameData.db from fallback archive {} (after direct staging failed: {direct_error:#})",
                    fallback_zip.display()
                )
            })?;
            verify_staged_game_data(&staged_db)?;
            Ok(staged_db)
        }
    }
}

fn stage_export_inputs(args: &ExportArgs) -> anyhow::Result<StagedInputs> {
    std::fs::create_dir_all(&args.out_dir).with_context(|| {
        format!(
            "cannot create catalog output directory {}",
            args.out_dir.display()
        )
    })?;
    cleanup_stale_staging_dirs(&args.out_dir);
    let staging = tempfile::Builder::new()
        .prefix(STAGING_PREFIX)
        .tempdir_in(&args.out_dir)
        .or_else(|_| tempfile::tempdir())
        .context("cannot create staging directory for card catalog export")?;
    let game_data = stage_game_data(&args.game_data, staging.path())?;
    let translations = staging.path().join("zh-CN.bytes");
    copy_file_with_retries(&args.translations, &translations).with_context(|| {
        format!(
            "cannot copy zh-CN.bytes from {}",
            args.translations.display()
        )
    })?;
    Ok(StagedInputs {
        _dir: staging,
        game_data,
        translations,
    })
}

/// `bppinstaller card-catalog`: one export, run by the installer as its own child process.
/// It reports `progress <done> <total>` lines on stdout.
pub(crate) fn export(args: &ExportArgs) -> anyhow::Result<()> {
    std::thread::spawn(|| {
        let _ = std::io::stdin().read_to_end(&mut Vec::new());
        std::process::exit(2);
    });
    #[cfg(unix)]
    // SAFETY: setpriority only changes this process's scheduling priority.
    unsafe {
        libc::setpriority(libc::PRIO_PROCESS, 0, 10);
    }
    // The game replaces these files when it updates; the export reads copies.
    let staged = stage_export_inputs(args)?;
    let previous = args.out_dir.join("index.json");
    let reported = std::cell::Cell::new(usize::MAX);
    let report = |done: usize, total: usize| {
        let percent = done * 100 / total.max(1);
        if reported.replace(percent) != percent {
            let mut stdout = std::io::stdout().lock();
            let _ = writeln!(stdout, "{PROGRESS}{done} {total}");
            let _ = stdout.flush();
        }
    };
    let summary = card_catalog::extract(&card_catalog::Inputs {
        data_dir: &args.data_dir,
        game_data: &staged.game_data,
        translations: &staged.translations,
        previous: previous.is_file().then_some(previous.as_path()),
        out_dir: &args.out_dir,
        buildid: None,
        gamedata_etag: args.gamedata_etag.clone(),
        zh_etag: args.zh_etag.clone(),
        publication: false,
        require_fx: false,
        progress: Some(&report),
        threads: std::thread::available_parallelism().map_or(1, |n| (n.get() / 2).clamp(1, 4)),
    })?;
    prune_locale_files(&args.out_dir, "text-", &summary.text)?;
    prune_locale_files(&args.out_dir, "encounters-", &summary.encounter_files)?;
    std::fs::write(args.out_dir.join(REVISION_FILE), &args.revision)?;
    Ok(())
}

/// Locale JSON files are replaced on every game update; keep only the current ones.
fn prune_locale_files(
    out_dir: &Path,
    prefix: &str,
    files: &std::collections::BTreeMap<String, String>,
) -> anyhow::Result<()> {
    let keep: Vec<&str> = files.values().map(String::as_str).collect();
    for entry in std::fs::read_dir(out_dir)? {
        let name = entry?.file_name();
        let name = name.to_string_lossy();
        if name.starts_with(prefix) && !keep.contains(&name.as_ref()) {
            std::fs::remove_file(out_dir.join(name.as_ref()))?;
        }
    }
    Ok(())
}

pub(crate) fn serve(dir: &Path, path: &str) -> Response<Vec<u8>> {
    let name = path.trim_start_matches('/');
    let found = card_catalog::catalog_mime(name)
        .and_then(|kind| Some((kind, std::fs::read(dir.join(name)).ok()?)));
    let builder = Response::builder().header(header::ACCESS_CONTROL_ALLOW_ORIGIN, "*");
    let response = match found {
        Some((kind, body)) => builder
            .header(header::CONTENT_TYPE, kind)
            .header(
                header::CACHE_CONTROL,
                if name == "index.json" {
                    "no-store"
                } else {
                    "public, max-age=31536000, immutable"
                },
            )
            .body(body),
        None => builder.status(StatusCode::NOT_FOUND).body(Vec::new()),
    };
    response.unwrap_or_else(|_| Response::new(Vec::new()))
}

#[tauri::command]
#[specta::specta]
pub async fn get_card_catalog(app: tauri::AppHandle) -> CardCatalogStatus {
    tauri::async_runtime::spawn_blocking(move || {
        app.state::<CardCatalogState>().ensure(&app, false)
    })
    .await
    .unwrap_or_default()
}

/// Exports the catalog again from the installed game.
#[tauri::command]
#[specta::specta]
pub async fn rebuild_card_catalog(app: tauri::AppHandle) -> CardCatalogStatus {
    tauri::async_runtime::spawn_blocking(move || app.state::<CardCatalogState>().ensure(&app, true))
        .await
        .unwrap_or_default()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn serves_only_catalog_files_with_cors() {
        let dir = tempfile::tempdir().unwrap();
        for name in [
            "index.json",
            "0123456789abcdef0123.webp",
            "tex-0123456789abcdef0123.webp",
            "fx-0123456789abcdef0123.json",
            "text-zh-0123456789abcdef0123.json",
            "revision",
        ] {
            std::fs::write(dir.path().join(name), name).unwrap();
        }
        let index = serve(dir.path(), "/index.json");
        assert_eq!(index.status(), StatusCode::OK);
        assert_eq!(index.headers()[header::ACCESS_CONTROL_ALLOW_ORIGIN], "*");
        assert_eq!(index.headers()[header::CACHE_CONTROL], "no-store");
        let art = serve(dir.path(), "/0123456789abcdef0123.webp");
        assert_eq!(art.headers()[header::CONTENT_TYPE], "image/webp");
        assert_eq!(art.body(), b"0123456789abcdef0123.webp");
        for path in [
            "/tex-0123456789abcdef0123.webp",
            "/fx-0123456789abcdef0123.json",
            "/text-zh-0123456789abcdef0123.json",
        ] {
            assert_eq!(serve(dir.path(), path).status(), StatusCode::OK, "{path}");
        }
        for path in [
            "/revision",
            "/../index.json",
            "/sub/index.json",
            "/missing0.webp",
            "/0123456789ABCDEF0123.webp",
            "/text-de-0123456789abcdef0123.json",
            "/%2e%2e/index.json",
        ] {
            let response = serve(dir.path(), path);
            assert_eq!(response.status(), StatusCode::NOT_FOUND, "{path}");
            assert_eq!(response.headers()[header::ACCESS_CONTROL_ALLOW_ORIGIN], "*");
        }
    }

    fn game(root: &Path, catalog_hash: &str, etag: &str) -> (PathBuf, PathBuf) {
        let game = root.join("game");
        let aa = crate::services::paths::game_data_dir(&game).join("StreamingAssets/aa");
        std::fs::create_dir_all(&aa).unwrap();
        std::fs::write(aa.join("catalog.hash"), catalog_hash).unwrap();
        let cache = root.join("cache");
        std::fs::create_dir_all(cache.join("translations")).unwrap();
        std::fs::write(cache.join("GameData.db"), "").unwrap();
        std::fs::write(cache.join("translations/zh-CN.bytes"), "").unwrap();
        std::fs::write(
            cache.join("manifest.json"),
            format!(r#"{{"Entries":{{"GameData":{{"ETag":"{etag}"}}}}}}"#),
        )
        .unwrap();
        std::fs::write(
            cache.join("translations/manifest.json"),
            r#"{"Entries":{"zh-CN":{"ETag":"zh"}}}"#,
        )
        .unwrap();
        (game, cache)
    }

    #[test]
    fn the_revision_follows_the_game_build_and_its_data() {
        let root = tempfile::tempdir().unwrap();
        let (game, cache) = game(root.path(), "build-1", "data-1");
        let first = game_inputs(&game, &cache).unwrap();
        assert_eq!(first.gamedata_etag.as_deref(), Some("data-1"));
        assert_eq!(first.zh_etag.as_deref(), Some("zh"));
        assert_eq!(first.revision.len(), 16);
        assert_eq!(game_inputs(&game, &cache).unwrap().revision, first.revision);
        // HTTP ETags often carry surrounding quotes; strip them consistently with release/card-art.ts.
        std::fs::write(
            cache.join("manifest.json"),
            r#"{"Entries":{"GameData":{"ETag":"\"data-1\""}}}"#,
        )
        .unwrap();
        let quoted = game_inputs(&game, &cache).unwrap();
        assert_eq!(quoted.gamedata_etag.as_deref(), Some("data-1"));
        assert_eq!(quoted.revision, first.revision);
        let (game, cache) = self::game(root.path(), "build-2", "data-1");
        assert_ne!(game_inputs(&game, &cache).unwrap().revision, first.revision);
        let (game, cache) = self::game(root.path(), "build-1", "data-2");
        assert_ne!(game_inputs(&game, &cache).unwrap().revision, first.revision);
    }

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
    fn pruning_keeps_the_card_text_the_index_names() {
        let dir = tempfile::tempdir().unwrap();
        let old = "text-zh-00000000000000000000.json";
        let kept = [
            "text-en-11111111111111111111.json",
            "text-zh-22222222222222222222.json",
        ];
        for name in [old, kept[0], kept[1], "0123456789abcdef0123.webp"] {
            std::fs::write(dir.path().join(name), "").unwrap();
        }
        let text = std::collections::BTreeMap::from([
            ("en".to_owned(), kept[0].to_owned()),
            ("zh".to_owned(), kept[1].to_owned()),
        ]);
        prune_locale_files(dir.path(), "text-", &text).unwrap();
        assert!(!dir.path().join(old).exists());
        for name in [kept[0], kept[1], "0123456789abcdef0123.webp"] {
            assert!(dir.path().join(name).exists(), "{name}");
        }
        let old_enc = "encounters-zh-00000000000000000000.json";
        let kept_enc = "encounters-zh-33333333333333333333.json";
        for name in [old_enc, kept_enc] {
            std::fs::write(dir.path().join(name), "").unwrap();
        }
        let encounters = std::collections::BTreeMap::from([("zh".to_owned(), kept_enc.to_owned())]);
        prune_locale_files(dir.path(), "encounters-", &encounters).unwrap();
        assert!(!dir.path().join(old_enc).exists());
        assert!(dir.path().join(kept_enc).exists());
        assert_eq!(
            card_catalog::catalog_mime(kept_enc),
            Some("application/json")
        );
    }

    #[test]
    fn usage_ignores_last_error_log_and_staging_or_tmp_dirs() {
        let dir = tempfile::tempdir().unwrap();
        std::fs::write(dir.path().join("index.json"), "{}").unwrap();
        std::fs::write(dir.path().join(REVISION_FILE), "0123456789abcdef").unwrap();
        std::fs::write(dir.path().join(LAST_ERROR_FILE), "stderr: boom\n").unwrap();
        let staging = dir.path().join(".staging-abc123");
        std::fs::create_dir_all(&staging).unwrap();
        std::fs::write(staging.join("GameData.db"), "temporary").unwrap();
        let tmp_dir = dir.path().join(".tmpXYZ");
        std::fs::create_dir_all(&tmp_dir).unwrap();
        std::fs::write(tmp_dir.join("part"), "temp").unwrap();
        std::fs::write(dir.path().join(".tmpfile"), "temp").unwrap();

        let (files, bytes, exported_at_ms) = usage(dir.path());
        assert_eq!((files, bytes), (2, 2 + 16));
        assert!(exported_at_ms.is_some());
    }

    fn create_valid_sqlite_db(path: &Path, marker: &str) {
        let conn = rusqlite::Connection::open(path).unwrap();
        conn.execute_batch(
            "CREATE TABLE cards (id TEXT PRIMARY KEY, data TEXT);
             CREATE TABLE tooltips (data TEXT);",
        )
        .unwrap();
        conn.execute("INSERT INTO cards VALUES ('1', ?1)", [marker])
            .unwrap();
        conn.execute("INSERT INTO tooltips VALUES ('{}')", [])
            .unwrap();
    }

    fn write_zip_with_game_data(zip_path: &Path, db_bytes: &[u8]) {
        let file = std::fs::File::create(zip_path).unwrap();
        let mut writer = zip::ZipWriter::new(file);
        writer
            .start_file("GameData.db", zip::write::SimpleFileOptions::default())
            .unwrap();
        writer.write_all(db_bytes).unwrap();
        writer.finish().unwrap();
    }

    #[test]
    fn stage_game_data_falls_back_to_zip_when_db_is_empty_or_unreadable() {
        let root = tempfile::tempdir().unwrap();
        let cache = root.path().join("cache");
        std::fs::create_dir_all(&cache).unwrap();

        let zip_source_db = root.path().join("source.db");
        create_valid_sqlite_db(&zip_source_db, "from-zip");
        let zip_db_bytes = std::fs::read(&zip_source_db).unwrap();
        write_zip_with_game_data(&cache.join("GameData.db.zip"), &zip_db_bytes);

        // Case 1: GameData.db is 0 bytes.
        let empty_db = cache.join("GameData.db");
        std::fs::write(&empty_db, b"").unwrap();
        let staging1 = tempfile::tempdir().unwrap();
        let staged1 = stage_game_data(&empty_db, staging1.path()).unwrap();
        let conn1 = rusqlite::Connection::open_with_flags(
            &staged1,
            rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY,
        )
        .unwrap();
        let marker1: String = conn1
            .query_row("SELECT data FROM cards WHERE id = '1'", [], |r| r.get(0))
            .unwrap();
        assert_eq!(marker1, "from-zip");

        // Case 2: GameData.db is corrupt / unreadable SQLite bytes.
        std::fs::write(&empty_db, b"not a sqlite database").unwrap();
        let staging2 = tempfile::tempdir().unwrap();
        let staged2 = stage_game_data(&empty_db, staging2.path()).unwrap();
        let conn2 = rusqlite::Connection::open_with_flags(
            &staged2,
            rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY,
        )
        .unwrap();
        let marker2: String = conn2
            .query_row("SELECT data FROM cards WHERE id = '1'", [], |r| r.get(0))
            .unwrap();
        assert_eq!(marker2, "from-zip");

        // Case 3: GameData.db is missing entirely.
        std::fs::remove_file(&empty_db).unwrap();
        let staging3 = tempfile::tempdir().unwrap();
        let staged3 = stage_game_data(&empty_db, staging3.path()).unwrap();
        let conn3 = rusqlite::Connection::open_with_flags(
            &staged3,
            rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY,
        )
        .unwrap();
        let marker3: String = conn3
            .query_row("SELECT data FROM cards WHERE id = '1'", [], |r| r.get(0))
            .unwrap();
        assert_eq!(marker3, "from-zip");
    }

    #[test]
    fn stage_game_data_falls_back_to_zip_when_required_tables_are_missing() {
        let root = tempfile::tempdir().unwrap();
        let cache = root.path().join("cache");
        std::fs::create_dir_all(&cache).unwrap();

        let zip_source_db = root.path().join("source.db");
        create_valid_sqlite_db(&zip_source_db, "complete-from-zip");
        write_zip_with_game_data(
            &cache.join("GameData.db.zip"),
            &std::fs::read(&zip_source_db).unwrap(),
        );

        let incomplete_db = cache.join("GameData.db");
        // Missing `tooltips` table.
        {
            let conn = rusqlite::Connection::open(&incomplete_db).unwrap();
            conn.execute_batch("CREATE TABLE cards (id TEXT PRIMARY KEY, data TEXT);")
                .unwrap();
            conn.execute("INSERT INTO cards VALUES ('1', 'incomplete')", [])
                .unwrap();
        }
        let staging1 = tempfile::tempdir().unwrap();
        let staged1 = stage_game_data(&incomplete_db, staging1.path()).unwrap();
        let ro1 = rusqlite::Connection::open_with_flags(
            &staged1,
            rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY,
        )
        .unwrap();
        let marker1: String = ro1
            .query_row("SELECT data FROM cards WHERE id = '1'", [], |r| r.get(0))
            .unwrap();
        assert_eq!(marker1, "complete-from-zip");

        // Missing `cards` table.
        std::fs::remove_file(&incomplete_db).unwrap();
        {
            let conn = rusqlite::Connection::open(&incomplete_db).unwrap();
            conn.execute_batch("CREATE TABLE tooltips (data TEXT);")
                .unwrap();
        }
        let staging2 = tempfile::tempdir().unwrap();
        let staged2 = stage_game_data(&incomplete_db, staging2.path()).unwrap();
        let ro2 = rusqlite::Connection::open_with_flags(
            &staged2,
            rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY,
        )
        .unwrap();
        let marker2: String = ro2
            .query_row("SELECT data FROM cards WHERE id = '1'", [], |r| r.get(0))
            .unwrap();
        assert_eq!(marker2, "complete-from-zip");
    }

    #[test]
    fn game_inputs_accepts_zip_only_cache_and_stages_it() {
        let root = tempfile::tempdir().unwrap();
        let (game_dir, cache_dir) = game(root.path(), "build-zip", "data-zip");
        std::fs::remove_file(cache_dir.join("GameData.db")).unwrap();

        let source_db = root.path().join("source.db");
        create_valid_sqlite_db(&source_db, "zip-only-card");
        write_zip_with_game_data(
            &cache_dir.join("GameData.db.zip"),
            &std::fs::read(&source_db).unwrap(),
        );

        let inputs = game_inputs(&game_dir, &cache_dir).unwrap();
        assert_eq!(inputs.game_data, cache_dir.join("GameData.db"));

        let out_dir = root.path().join("catalog");
        let staged = stage_export_inputs(&ExportArgs::from_inputs(&out_dir, &inputs)).unwrap();
        let conn = rusqlite::Connection::open_with_flags(
            &staged.game_data,
            rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY,
        )
        .unwrap();
        let marker: String = conn
            .query_row("SELECT data FROM cards WHERE id = '1'", [], |r| r.get(0))
            .unwrap();
        assert_eq!(marker, "zip-only-card");
    }

    #[test]
    fn stage_export_inputs_cleans_up_stale_staging_dirs() {
        let root = tempfile::tempdir().unwrap();
        let (game_dir, cache_dir) = game(root.path(), "build-clean", "data-clean");
        create_valid_sqlite_db(&cache_dir.join("GameData.db"), "fresh");
        let inputs = game_inputs(&game_dir, &cache_dir).unwrap();

        let out_dir = root.path().join("catalog");
        std::fs::create_dir_all(&out_dir).unwrap();
        std::fs::write(out_dir.join("index.json"), "{}").unwrap();
        let stale_one = out_dir.join(".staging-stale-1");
        let stale_two = out_dir.join(".staging-stale-2");
        std::fs::create_dir_all(&stale_one).unwrap();
        std::fs::create_dir_all(&stale_two).unwrap();
        std::fs::write(stale_one.join("GameData.db"), "leftover").unwrap();
        std::fs::write(stale_two.join("zh-CN.bytes"), "leftover").unwrap();

        let staged = stage_export_inputs(&ExportArgs::from_inputs(&out_dir, &inputs)).unwrap();
        assert!(!stale_one.exists());
        assert!(!stale_two.exists());
        assert!(out_dir.join("index.json").is_file());
        assert!(staged.game_data.is_file());
    }

    #[test]
    fn stage_game_data_preserves_live_wal_transactions_via_sqlite_backup() {
        let root = tempfile::tempdir().unwrap();
        let db_path = root.path().join("GameData.db");
        let live_conn = rusqlite::Connection::open(&db_path).unwrap();
        live_conn
            .execute_batch(
                "PRAGMA journal_mode = WAL;
                 PRAGMA wal_autocheckpoint = 0;
                 CREATE TABLE cards (id TEXT PRIMARY KEY, data TEXT);
                 CREATE TABLE tooltips (data TEXT);
                 INSERT INTO cards VALUES ('wal-row', 'live-wal-value');
                 INSERT INTO tooltips VALUES ('{}');",
            )
            .unwrap();
        let wal_path = {
            let mut os = db_path.as_os_str().to_os_string();
            os.push("-wal");
            PathBuf::from(os)
        };
        assert!(wal_path.is_file());

        let staging = tempfile::tempdir().unwrap();
        let staged = stage_game_data(&db_path, staging.path()).unwrap();
        // Online backup produces a standalone DB with no copied -wal/-shm sidecars.
        assert!(!staging.path().join("GameData.db-shm").exists());
        assert!(!staging.path().join("GameData.db-wal").exists());
        let ro = rusqlite::Connection::open_with_flags(
            &staged,
            rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY,
        )
        .unwrap();
        let value: String = ro
            .query_row("SELECT data FROM cards WHERE id = 'wal-row'", [], |r| {
                r.get(0)
            })
            .unwrap();
        assert_eq!(value, "live-wal-value");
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
        let args = ExportArgs::from_inputs(&dir, &inputs);

        // Newer failure on the same revision advanced `generation` from 1 to 2.
        let mut running = Running {
            generation: 2,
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

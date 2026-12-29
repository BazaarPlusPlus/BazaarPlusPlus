use super::{ExportArgs, STAGING_PREFIX};
use anyhow::Context as _;
use rusqlite::OptionalExtension as _;
use std::io::{Read as _, Write as _};
use std::path::{Path, PathBuf};
use std::time::Duration;

const COPY_RETRY_DELAYS: [Duration; 2] = [Duration::from_millis(150), Duration::from_millis(300)];
const MAX_EXTRACTED_GAME_DATA_BYTES: u64 = 512 * 1024 * 1024;

pub(super) struct StagedInputs {
    _dir: tempfile::TempDir,
    pub(super) game_data: PathBuf,
    pub(super) translations: PathBuf,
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

pub(super) fn stage_export_inputs(args: &ExportArgs) -> anyhow::Result<StagedInputs> {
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

#[cfg(test)]
mod tests {
    use super::super::{game_inputs, tests::game};
    use super::*;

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
        let staged =
            stage_export_inputs(&ExportArgs::from_inputs(&out_dir, &inputs, false)).unwrap();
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

        let staged =
            stage_export_inputs(&ExportArgs::from_inputs(&out_dir, &inputs, false)).unwrap();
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
}

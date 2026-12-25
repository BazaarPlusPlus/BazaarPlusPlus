//! The game's cache lives under Unity's persistent data path (`DataManifestType.GetCachePath`).

use rusqlite::{params_from_iter, Connection, OpenFlags};
use std::collections::HashMap;
use std::fs::{File, Metadata};
use std::io::Read;
use std::path::{Path, PathBuf};
use std::time::{Duration, SystemTime};

#[derive(Clone, Debug, PartialEq, Eq)]
struct FileStamp {
    modified: SystemTime,
    len: u64,
    #[cfg(unix)]
    identity: (u64, u64, i64, i64),
    #[cfg(windows)]
    identity: (u64, u64, u64),
}

impl FileStamp {
    fn new(meta: &Metadata) -> Option<Self> {
        #[cfg(unix)]
        use std::os::unix::fs::MetadataExt;
        #[cfg(windows)]
        use std::os::windows::fs::MetadataExt;
        Some(Self {
            modified: meta.modified().ok()?,
            len: meta.len(),
            #[cfg(unix)]
            identity: (meta.dev(), meta.ino(), meta.ctime(), meta.ctime_nsec()),
            #[cfg(windows)]
            identity: (
                meta.creation_time(),
                meta.file_size(),
                meta.last_write_time(),
            ),
        })
    }
}

fn prefix<const N: usize>(path: &Path) -> Option<[u8; N]> {
    let mut bytes = [0; N];
    File::open(path).ok()?.read_exact(&mut bytes).ok()?;
    Some(bytes)
}

// Closing an independent descriptor on Unix drops the process's POSIX locks
// on that inode, including SQLite's database and WAL-index locks. Keep one
// reader per installed file until it disappears or is replaced.
#[cfg(unix)]
fn locked_file_header(path: &Path, meta: Option<&Metadata>) -> Option<[u8; 96]> {
    use std::os::unix::fs::{FileExt, MetadataExt};
    use std::sync::{LazyLock, Mutex};

    struct Reader {
        id: (u64, u64),
        file: File,
    }
    static READERS: LazyLock<Mutex<HashMap<PathBuf, Reader>>> = LazyLock::new(Default::default);
    let mut readers = READERS
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner);
    let Some(meta) = meta else {
        readers.remove(path);
        return None;
    };
    let id = (meta.dev(), meta.ino());
    if readers.get(path).is_none_or(|reader| reader.id != id) {
        let file = File::open(path).ok()?;
        readers.insert(path.to_owned(), Reader { id, file });
    }
    let mut bytes = [0; 96];
    readers.get(path)?.file.read_exact_at(&mut bytes, 0).ok()?;
    Some(bytes)
}

#[cfg(not(unix))]
fn locked_file_header(path: &Path, meta: Option<&Metadata>) -> Option<[u8; 96]> {
    meta.and_then(|_| prefix(path))
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) struct DatabaseStamp {
    path: PathBuf,
    main: Option<FileStamp>,
    wal: Option<FileStamp>,
    counters: Option<[u8; 24]>,
    wal_header: Option<[u8; 32]>,
    wal_index: Option<[u8; 96]>,
}

impl DatabaseStamp {
    pub(crate) fn read(path: &Path) -> Self {
        let sidecar = |suffix: &str| {
            let mut name = path.as_os_str().to_owned();
            name.push(suffix);
            PathBuf::from(name)
        };
        let wal = sidecar("-wal");
        let shm = sidecar("-shm");
        let main = path.metadata().ok();
        let wal_meta = wal.metadata().ok();
        let counters = locked_file_header(path, main.as_ref()).map(|header| {
            let mut bytes = [0; 24];
            bytes[..20].copy_from_slice(&header[24..44]);
            bytes[20..].copy_from_slice(&header[92..96]);
            bytes
        });
        let mut stamp = Self {
            path: path.to_owned(),
            main: main.as_ref().and_then(FileStamp::new),
            wal: wal_meta.as_ref().and_then(FileStamp::new),
            counters,
            wal_header: wal_meta.and_then(|_| prefix(&wal)),
            // Both WalIndexHdr copies change at publication, after the WAL write.
            wal_index: locked_file_header(&shm, shm.metadata().ok().as_ref()),
        };
        // Opening a cleanly closed WAL database creates empty sidecars before
        // the first read. Ignore them only if both WalIndexHdr copies agree
        // and neither a commit (iChange) nor a frame (mxFrame) is present.
        if stamp.wal_header.is_none()
            && stamp.wal.as_ref().is_none_or(|file| file.len == 0)
            && stamp.wal_index.as_ref().is_none_or(|index| {
                index[..48] == index[48..] && index[8..12] == [0; 4] && index[16..20] == [0; 4]
            })
        {
            stamp.wal = None;
            stamp.wal_index = None;
        }
        stamp
    }

    pub(crate) fn pin_matches(&self, conn: &rusqlite::Transaction<'_>) -> rusqlite::Result<bool> {
        // BEGIN DEFERRED alone does not establish the read snapshot.
        conn.query_row("select 1 from sqlite_schema limit 1", [], |_| Ok(()))?;
        Ok(*self == Self::read(&self.path))
    }
}

pub(crate) type TitleStamp = Option<[DatabaseStamp; 2]>;

// Both languages are loaded together. Cache misses too, but retry failed reads.
#[derive(Default)]
pub(crate) struct TitleCache {
    stamp: TitleStamp,
    entries: HashMap<String, Option<CardTitles>>,
}

impl TitleCache {
    pub(crate) fn resolve(
        &mut self,
        names: &GameCardNames,
        stamp: &TitleStamp,
        ids: Vec<String>,
    ) -> anyhow::Result<&HashMap<String, Option<CardTitles>>> {
        if &self.stamp != stamp {
            self.entries.clear();
            self.stamp.clone_from(stamp);
        }
        let missing: Vec<_> = ids
            .into_iter()
            .filter(|id| !self.entries.contains_key(id))
            .collect();
        if let Some(cache) = &names.cache {
            if !missing.is_empty() {
                let mut titles = read_titles(cache, &missing)?;
                for id in missing {
                    let title = titles.remove(&id);
                    self.entries.insert(id, title);
                }
            }
        }
        Ok(&self.entries)
    }
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub(crate) struct CardTitles {
    pub(crate) en: Option<String>,
    pub(crate) zh: Option<String>,
}

#[derive(Clone, Debug)]
pub(crate) struct GameCardNames {
    cache: Option<PathBuf>,
}

impl GameCardNames {
    pub(crate) fn stamp(&self) -> TitleStamp {
        self.cache.as_ref().map(|cache| {
            [
                DatabaseStamp::read(&cache.join("GameData.db")),
                DatabaseStamp::read(&cache.join("translations/zh-CN.bytes")),
            ]
        })
    }

    pub(crate) fn installed() -> Self {
        crate::services::paths::game_cache_dir().map_or_else(Self::none, Self::at)
    }

    pub(crate) fn at(cache: PathBuf) -> Self {
        Self { cache: Some(cache) }
    }

    pub(crate) fn none() -> Self {
        Self { cache: None }
    }

    pub(crate) fn titles(&self, template_ids: &[String]) -> HashMap<String, CardTitles> {
        let Some(cache) = &self.cache else {
            return HashMap::new();
        };
        if template_ids.is_empty() {
            return HashMap::new();
        }
        match read_titles(cache, template_ids) {
            Ok(titles) => titles,
            Err(error) => {
                eprintln!(
                    "cannot read card titles from the game cache {}: {error}",
                    cache.display()
                );
                HashMap::new()
            }
        }
    }
}

/// The game replaces its data files during updates, so do not keep cache connections open across reads.
fn open_read_only(path: &Path) -> rusqlite::Result<Connection> {
    let conn = Connection::open_with_flags(
        path,
        OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )?;
    conn.busy_timeout(Duration::from_millis(500))?;
    Ok(conn)
}

fn placeholders(count: usize) -> String {
    std::iter::repeat_n("?", count)
        .collect::<Vec<_>>()
        .join(", ")
}

fn read_titles(
    cache: &Path,
    template_ids: &[String],
) -> anyhow::Result<HashMap<String, CardTitles>> {
    let game_data = cache.join("GameData.db");
    if !game_data.is_file() {
        return Ok(HashMap::new());
    }
    // `Data` holds JSON text in a BLOB column; read it as text, not as JSONB.
    let mut keyed = Vec::new();
    {
        let conn = open_read_only(&game_data)?;
        let mut stmt = conn.prepare(&format!(
            "
            select
              Id,
              case when json_valid(cast(Data as text))
                then json_extract(cast(Data as text), '$.Localization.Title.Key') end,
              case when json_valid(cast(Data as text))
                then json_extract(cast(Data as text), '$.Localization.Title.Text') end
            from cards
            where Id in ({})
            ",
            placeholders(template_ids.len())
        ))?;
        let rows = stmt.query_map(params_from_iter(template_ids), |row| {
            Ok((
                row.get::<_, String>(0)?,
                row.get::<_, Option<String>>(1)?,
                row.get::<_, Option<String>>(2)?,
            ))
        })?;
        for row in rows {
            keyed.push(row?);
        }
    }

    let keys = keyed
        .iter()
        .filter_map(|(_, key, _)| key.clone())
        .collect::<Vec<_>>();
    let mut zh = HashMap::new();
    let translations = cache.join("translations/zh-CN.bytes");
    if !keys.is_empty() && translations.is_file() {
        let conn = open_read_only(&translations)?;
        let mut stmt = conn.prepare(&format!(
            "select hash, text from translation where hash in ({})",
            placeholders(keys.len())
        ))?;
        let rows = stmt.query_map(params_from_iter(&keys), |row| {
            Ok((row.get::<_, String>(0)?, row.get::<_, String>(1)?))
        })?;
        for row in rows {
            let (hash, text) = row?;
            zh.insert(hash, text);
        }
    }

    Ok(keyed
        .into_iter()
        .map(|(id, key, en)| {
            let zh = key.and_then(|key| zh.get(&key).cloned());
            (id, CardTitles { en, zh })
        })
        .collect())
}

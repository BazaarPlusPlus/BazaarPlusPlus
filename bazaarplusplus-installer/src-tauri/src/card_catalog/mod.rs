mod staging;
mod supervisor;
mod worker;

pub(crate) use supervisor::CardCatalogState;
pub(crate) use worker::{export, ExportArgs};

use serde::Serialize;
use sha2::{Digest, Sha256};
use std::path::{Path, PathBuf};
use tauri::http::{header, Response, StatusCode};
use tauri::Manager;

pub(crate) const SCHEME: &str = "bppcard";
/// Changing what an export writes changes this, so every installed catalog exports again.
const EXPORT_FORMAT: &str = "7";
const REVISION_FILE: &str = "revision";
const LAST_ERROR_FILE: &str = "last-error.log";
const STAGING_PREFIX: &str = ".staging-";
const PROGRESS: &str = "progress ";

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
    catalog_hash_hex: String,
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
        catalog_hash_hex: Sha256::digest(&catalog_hash)
            .iter()
            .map(|byte| format!("{byte:02x}"))
            .collect(),
    })
}

#[derive(Clone, Copy, PartialEq, Eq)]
struct RevisionStamp {
    len: u64,
    modified: Option<std::time::SystemTime>,
}

fn revision_stamp(dir: &Path) -> Option<RevisionStamp> {
    let metadata = dir.join(REVISION_FILE).metadata().ok()?;
    Some(RevisionStamp {
        len: metadata.len(),
        modified: metadata.modified().ok(),
    })
}

fn usage(dir: &Path, stamp: Option<RevisionStamp>) -> (u32, u64, Option<i64>) {
    let (mut files, mut bytes) = (0u32, 0u64);
    for entry in std::fs::read_dir(dir).into_iter().flatten().flatten() {
        let name = entry.file_name();
        let name = name.to_string_lossy();
        if name == LAST_ERROR_FILE
            || name == card_catalog::ART_CACHE_FILE
            || name.starts_with(STAGING_PREFIX)
            || name.starts_with(".tmp")
        {
            continue;
        }
        if let Ok(metadata) = entry.metadata() {
            if metadata.is_file() {
                files += 1;
                bytes += metadata.len();
            }
        }
    }
    let exported = stamp
        .and_then(|stamp| stamp.modified)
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
            ".art-cache.json",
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
            "/.art-cache.json",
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

    pub(super) fn game(root: &Path, catalog_hash: &str, etag: &str) -> (PathBuf, PathBuf) {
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
        assert_eq!(
            first.catalog_hash_hex,
            "e844adc60c72d254b27e713b88e72a8338fbb13944b1499c212495e376cd3d11"
        );
        assert_eq!(game_inputs(&game, &cache).unwrap().revision, first.revision);
        // HTTP ETags often carry surrounding quotes; strip them consistently with release/snapshots/card-art.ts.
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
    fn usage_ignores_last_error_log_and_staging_or_tmp_dirs() {
        let dir = tempfile::tempdir().unwrap();
        std::fs::write(dir.path().join("index.json"), "{}").unwrap();
        std::fs::write(dir.path().join(REVISION_FILE), "0123456789abcdef").unwrap();
        std::fs::write(dir.path().join(LAST_ERROR_FILE), "stderr: boom\n").unwrap();
        std::fs::write(dir.path().join(".art-cache.json"), "{}").unwrap();
        let staging = dir.path().join(".staging-abc123");
        std::fs::create_dir_all(&staging).unwrap();
        std::fs::write(staging.join("GameData.db"), "temporary").unwrap();
        let tmp_dir = dir.path().join(".tmpXYZ");
        std::fs::create_dir_all(&tmp_dir).unwrap();
        std::fs::write(tmp_dir.join("part"), "temp").unwrap();
        std::fs::write(dir.path().join(".tmpfile"), "temp").unwrap();

        let (files, bytes, exported_at_ms) = usage(dir.path(), revision_stamp(dir.path()));
        assert_eq!((files, bytes), (2, 2 + 16));
        assert!(exported_at_ms.is_some());
    }
}

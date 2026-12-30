//! SQLite, image decoding, and disk I/O require callers to use a blocking thread.
#![warn(clippy::cast_possible_truncation, clippy::cast_sign_loss)]

use super::overlay_settings::{OverlayCropSettings, OverlaySettingsStore};
use super::records::OverlayRecordRepository;
use crate::services::paths;
use anyhow::{anyhow, bail, Context as _};
use png::{ColorType, Transformations};
use sha2::{Digest, Sha256};
use std::{
    collections::HashMap,
    io::{Cursor, ErrorKind, Read as _},
    path::{Path, PathBuf},
    sync::{
        atomic::{AtomicU64, Ordering},
        Arc, Mutex, OnceLock,
    },
    time::{Duration, SystemTime, UNIX_EPOCH},
};

pub(super) const TEMP_SUFFIX: &str = ".tmp";
pub(super) const HISTORY_THUMBNAIL_CACHE: &str = "history-thumbnails";
pub(super) const OBS_STRIP_CACHE: &str = "obs-strips";
const STRIP_CACHES: [&str; 2] = [HISTORY_THUMBNAIL_CACHE, OBS_STRIP_CACHE];
const STRIP_SUFFIX: &str = "-strip.png";
/// Part of every cache name. Bump it when `crop_strip_image` renders the same
/// source differently, so entries from the previous rendering miss and age out.
const STRIP_RENDER_VERSION: u8 = 2;
const CACHE_LIMITS: CacheLimits = CacheLimits {
    unused_for: Duration::from_secs(30 * 24 * 60 * 60),
    max_entries: 1000,
    fresh_for: Duration::from_secs(10),
};
/// Refresh timestamps sparingly to limit disk writes while approximating LRU eviction.
const REFRESH_AFTER: Duration = Duration::from_secs(24 * 60 * 60);
const SOURCE_PATH_CAPACITY: usize = 512;

pub(super) fn cache_namespace(cache_root: &Path, cache: &str, game_path: &Path) -> PathBuf {
    let digest = Sha256::digest(game_path.as_os_str().as_encoded_bytes());
    let namespace = digest[..8]
        .iter()
        .map(|byte| format!("{byte:02x}"))
        .collect::<String>();
    cache_root.join(cache).join(namespace)
}

/// Screenshot paths are immutable once published, so cached paths can bypass SQLite until the file disappears.
#[derive(Clone, Default)]
pub(super) struct SourcePaths {
    entries: Arc<Mutex<SourcePathEntries>>,
}

#[derive(Default)]
struct SourcePathEntries {
    paths: HashMap<(PathBuf, String), (PathBuf, u64)>,
    clock: u64,
}

impl SourcePaths {
    pub(super) fn resolve(
        &self,
        game_path: &Path,
        screenshot_id: &str,
        lookup: impl FnOnce() -> anyhow::Result<Option<PathBuf>>,
    ) -> anyhow::Result<Option<PathBuf>> {
        let key = (game_path.to_path_buf(), screenshot_id.to_string());
        if let Some(path) = self.get(&key) {
            if path.is_file() {
                return Ok(Some(path));
            }
            self.lock().paths.remove(&key);
        }
        let found = lookup()?;
        if let Some(path) = &found {
            self.insert(key, path.clone());
        }
        Ok(found)
    }

    fn lock(&self) -> std::sync::MutexGuard<'_, SourcePathEntries> {
        self.entries.lock().expect("strip source paths poisoned")
    }

    fn get(&self, key: &(PathBuf, String)) -> Option<PathBuf> {
        let mut entries = self.lock();
        entries.clock += 1;
        let now = entries.clock;
        entries.paths.get_mut(key).map(|(path, used)| {
            *used = now;
            path.clone()
        })
    }

    fn insert(&self, key: (PathBuf, String), path: PathBuf) {
        let mut entries = self.lock();
        entries.clock += 1;
        let now = entries.clock;
        if entries.paths.len() >= SOURCE_PATH_CAPACITY && !entries.paths.contains_key(&key) {
            let oldest = entries
                .paths
                .iter()
                .min_by_key(|(_, (_, used))| *used)
                .map(|(key, _)| key.clone());
            if let Some(oldest) = oldest {
                entries.paths.remove(&oldest);
            }
        }
        entries.paths.insert(key, (path, now));
    }
}

#[derive(Debug)]
pub(super) struct StripRequest {
    pub(super) record_id: String,
    pub(super) crop: Option<OverlayCropSettings>,
    pub(super) preview: bool,
}

pub(super) fn render_strip(
    records: &OverlayRecordRepository,
    settings: &OverlaySettingsStore,
    source_paths: &SourcePaths,
    cache_root: &Path,
    request: &StripRequest,
) -> anyhow::Result<Option<Vec<u8>>> {
    let crop = match request.crop {
        Some(crop) => crop,
        None => settings.load()?.crop,
    };
    let Some(game_path) = records.game_path() else {
        return Ok(None);
    };
    let Some(path) = source_paths.resolve(game_path, &request.record_id, || {
        records.load_image_path(&request.record_id)
    })?
    else {
        return Ok(None);
    };

    if request.preview {
        let bytes = std::fs::read(&path).context("Failed to read overlay source image")?;
        return crop_strip_image(&bytes, crop).map(Some);
    }

    let cache_directory = cache_namespace(cache_root, OBS_STRIP_CACHE, game_path);
    cached_strip(&cache_directory, &request.record_id, &path, crop).map(Some)
}

fn sanitized_cache_name(value: &str) -> String {
    value
        .chars()
        .map(|ch| match ch {
            'a'..='z' | 'A'..='Z' | '0'..='9' | '-' | '_' => ch,
            _ => '_',
        })
        .collect()
}

fn crop_cache_path(
    cache_directory: &Path,
    record_id: &str,
    source_path: &Path,
    crop: OverlayCropSettings,
) -> anyhow::Result<PathBuf> {
    let metadata = std::fs::metadata(source_path).with_context(|| {
        format!(
            "Failed to read source image metadata from {}",
            source_path.display()
        )
    })?;
    let modified = metadata
        .modified()
        .ok()
        .and_then(|value| value.duration_since(UNIX_EPOCH).ok())
        .map(|value| value.as_secs())
        .unwrap_or(0);
    let cache_name = format!(
        "{}-{}-{}-{}-{}-{}-{}-r{STRIP_RENDER_VERSION}{STRIP_SUFFIX}",
        sanitized_cache_name(record_id),
        metadata.len(),
        modified,
        basis_points(crop.left),
        basis_points(crop.top),
        basis_points(crop.width),
        basis_points(crop.height)
    );

    Ok(cache_directory.join(cache_name))
}

pub(super) fn cached_strip(
    cache_directory: &Path,
    record_id: &str,
    source_path: &Path,
    crop: OverlayCropSettings,
) -> anyhow::Result<Vec<u8>> {
    let cache_path = crop_cache_path(cache_directory, record_id, source_path, crop)?;
    match read_cache_entry(&cache_path) {
        Ok((bytes, modified)) => {
            let age = SystemTime::now()
                .duration_since(modified)
                .unwrap_or_default();
            if age >= REFRESH_AFTER {
                touch(&cache_path);
            }
            return Ok(bytes);
        }
        Err(err) if err.kind() == ErrorKind::NotFound => {}
        Err(err) => {
            bail!(
                "Failed to read cached overlay strip from {}: {err}",
                cache_path.display()
            )
        }
    }

    let source_bytes = std::fs::read(source_path).with_context(|| {
        format!(
            "Failed to read overlay source image from {}",
            source_path.display()
        )
    })?;
    let bytes = crop_strip_image(&source_bytes, crop)?;
    write_cache_entry(&cache_path, &bytes)?;
    Ok(bytes)
}

fn read_cache_entry(path: &Path) -> std::io::Result<(Vec<u8>, SystemTime)> {
    let mut file = std::fs::File::open(path)?;
    let modified = file.metadata()?.modified().unwrap_or(UNIX_EPOCH);
    let mut bytes = Vec::new();
    file.read_to_end(&mut bytes)?;
    Ok((bytes, modified))
}

/// Best effort: a file another process holds open (Windows) keeps its time.
fn touch(path: &Path) {
    if let Ok(file) = std::fs::File::options().write(true).open(path) {
        let _ = file.set_modified(SystemTime::now());
    }
}

/// Writes through a uniquely named temporary file, so concurrent requests for
/// one entry never read a partial PNG.
fn write_cache_entry(cache_path: &Path, bytes: &[u8]) -> anyhow::Result<()> {
    static NEXT_TEMP: AtomicU64 = AtomicU64::new(0);

    if let Some(parent) = cache_path.parent() {
        std::fs::create_dir_all(parent).with_context(|| {
            format!(
                "Failed to create overlay cache directory {}",
                parent.display()
            )
        })?;
    }
    let mut temp_name = cache_path.file_name().unwrap_or_default().to_os_string();
    temp_name.push(format!(
        ".{}-{}{TEMP_SUFFIX}",
        std::process::id(),
        NEXT_TEMP.fetch_add(1, Ordering::Relaxed)
    ));
    let temp_path = cache_path.with_file_name(temp_name);

    if let Err(err) = std::fs::write(&temp_path, bytes) {
        let _ = std::fs::remove_file(&temp_path);
        bail!(
            "Failed to write cached overlay strip to {}: {err}",
            temp_path.display()
        );
    }
    match std::fs::rename(&temp_path, cache_path) {
        Ok(()) => Ok(()),
        Err(err) => {
            let _ = std::fs::remove_file(&temp_path);
            // Windows refuses to replace an entry another request holds open;
            // that entry already has the same content.
            if cache_path.exists() {
                Ok(())
            } else {
                Err(anyhow!(
                    "Failed to store cached overlay strip at {}: {err}",
                    cache_path.display()
                ))
            }
        }
    }
}

pub(super) fn sweep_cache() {
    static SWEPT: OnceLock<()> = OnceLock::new();
    if SWEPT.set(()).is_err() {
        return;
    }
    let cache_root = paths::overlay_cache_dir();
    tauri::async_runtime::spawn_blocking(move || {
        sweep(&cache_root, SystemTime::now(), &CACHE_LIMITS);
    });
}

struct CacheLimits {
    unused_for: Duration,
    max_entries: usize,
    /// Entries this recent may be in use and are left alone.
    fresh_for: Duration,
}

/// Keep namespace directories so concurrent writes retain their parent. Windows can refuse removal of open entries.
fn sweep(cache_root: &Path, now: SystemTime, limits: &CacheLimits) {
    let age_of = |metadata: &std::fs::Metadata| {
        let modified = metadata.modified().unwrap_or(UNIX_EPOCH);
        (modified, now.duration_since(modified).unwrap_or_default())
    };
    let is_orphan = |path: &Path| path.to_string_lossy().ends_with(TEMP_SUFFIX);

    if let Ok(files) = std::fs::read_dir(cache_root) {
        for file in files.flatten() {
            let Ok(metadata) = file.metadata() else {
                continue;
            };
            let name = file.file_name().to_string_lossy().into_owned();
            let legacy = name.ends_with(STRIP_SUFFIX)
                || (name.contains(&format!("{STRIP_SUFFIX}.")) && name.ends_with(TEMP_SUFFIX));
            if metadata.is_file() && legacy && age_of(&metadata).1 >= limits.fresh_for {
                let _ = std::fs::remove_file(file.path());
            }
        }
    }

    let mut kept = Vec::new();
    for cache in STRIP_CACHES {
        let Ok(namespaces) = std::fs::read_dir(cache_root.join(cache)) else {
            continue;
        };
        for namespace in namespaces.flatten() {
            let Ok(files) = std::fs::read_dir(namespace.path()) else {
                continue;
            };
            for file in files.flatten() {
                let Ok(metadata) = file.metadata() else {
                    continue;
                };
                if !metadata.is_file() {
                    continue;
                }
                let (modified, age) = age_of(&metadata);
                if age < limits.fresh_for {
                    continue;
                }
                let path = file.path();
                if is_orphan(&path) || age > limits.unused_for {
                    let _ = std::fs::remove_file(&path);
                } else {
                    kept.push((modified, path));
                }
            }
        }
    }

    if kept.len() > limits.max_entries {
        kept.sort_by_key(|(modified, _)| *modified);
        let excess = kept.len() - limits.max_entries;
        for (_, path) in kept.into_iter().take(excess) {
            let _ = std::fs::remove_file(path);
        }
    }
}

fn crop_strip_image(source_bytes: &[u8], crop: OverlayCropSettings) -> anyhow::Result<Vec<u8>> {
    let mut decoder = png::Decoder::new(Cursor::new(source_bytes));
    decoder.set_transformations(Transformations::EXPAND | Transformations::STRIP_16);
    let mut reader = decoder
        .read_info()
        .context("Failed to decode overlay source image")?;
    let size = reader
        .output_buffer_size()
        .context("Overlay PNG is too large")?;
    let mut pixels = vec![0; size];
    let frame = reader
        .next_frame(&mut pixels)
        .context("Failed to decode overlay PNG pixels")?;
    let (width, height) = (frame.width, frame.height);
    if width == 0 || height == 0 {
        bail!("Overlay source image is empty.");
    }

    let left = pixel_offset(
        (f64::from(width) * crop.left)
            .floor()
            .clamp(0.0, f64::from(width - 1)),
    );
    let top = pixel_offset(
        (f64::from(height) * crop.top)
            .floor()
            .clamp(0.0, f64::from(height - 1)),
    );
    let crop_width = pixel_offset(
        (f64::from(width) * crop.width)
            .round()
            .clamp(1.0, f64::from(width - left)),
    );
    let crop_height = pixel_offset(
        (f64::from(height) * crop.height)
            .round()
            .clamp(1.0, f64::from(height - top)),
    );

    // Keep the framebuffer colours even when its alpha is zero.
    let channels = frame.color_type.samples();
    let start = left as usize * channels;
    let end = start + crop_width as usize * channels;
    let mut rgb = Vec::with_capacity(crop_width as usize * crop_height as usize * 3);
    for row in pixels
        .chunks_exact(frame.line_size)
        .skip(top as usize)
        .take(crop_height as usize)
    {
        for pixel in row[start..end].chunks_exact(channels) {
            match frame.color_type {
                ColorType::Rgb | ColorType::Rgba => rgb.extend_from_slice(&pixel[..3]),
                ColorType::Grayscale | ColorType::GrayscaleAlpha => {
                    rgb.extend_from_slice(&[pixel[0]; 3])
                }
                ColorType::Indexed => bail!("Unexpanded overlay PNG palette"),
            }
        }
    }
    let mut output = Vec::new();
    let mut encoder = png::Encoder::new(&mut output, crop_width, crop_height);
    encoder.set_color(ColorType::Rgb);
    encoder.set_depth(png::BitDepth::Eight);
    // Preserve the strip bytes used by existing caches and HTTP goldens.
    encoder.set_compression(png::Compression::Fast);
    encoder.set_filter(png::Filter::Adaptive);
    encoder
        .write_header()?
        .write_image_data(&rgb)
        .context("Failed to encode overlay strip image")?;
    Ok(output)
}

/// `clamp` preserves NaN, and Rust's saturating float cast maps it to zero.
#[expect(
    clippy::cast_possible_truncation,
    clippy::cast_sign_loss,
    reason = "callers clamp into [0, u32 image dimension]; `as` saturates and maps NaN to 0"
)]
fn pixel_offset(clamped: f64) -> u32 {
    clamped as u32
}

/// Out-of-range inputs saturate, which at worst yields a cache miss.
#[expect(
    clippy::cast_possible_truncation,
    reason = "a cache key; `as` saturates out-of-range values and maps NaN to 0"
)]
fn basis_points(fraction: f64) -> i64 {
    (fraction * 10_000.0).round() as i64
}

#[cfg(test)]
mod tests {
    use super::{
        cache_namespace, cached_strip, crop_cache_path, crop_strip_image, sweep, CacheLimits,
        HISTORY_THUMBNAIL_CACHE, OBS_STRIP_CACHE, TEMP_SUFFIX,
    };
    use crate::stream::overlay_settings::OverlayCropSettings;

    use std::{
        path::{Path, PathBuf},
        time::{Duration, SystemTime},
    };

    fn cache_file(path: PathBuf, now: SystemTime, age: u64) -> PathBuf {
        std::fs::create_dir_all(path.parent().unwrap()).unwrap();
        std::fs::write(&path, b"png").unwrap();
        std::fs::File::options()
            .write(true)
            .open(&path)
            .unwrap()
            .set_modified(now - Duration::from_secs(age))
            .unwrap();
        path
    }

    #[test]
    fn sweep_removes_stale_entries_orphans_and_root_strips_but_keeps_fresh_ones() {
        let temp = tempfile::tempdir().unwrap();
        let root = temp.path();
        let now = SystemTime::now();
        let limits = CacheLimits {
            unused_for: Duration::from_secs(3600),
            max_entries: 100,
            fresh_for: Duration::from_secs(10),
        };
        let game = Path::new("/Games/The Bazaar");
        let history = cache_namespace(root, HISTORY_THUMBNAIL_CACHE, game);
        let obs = cache_namespace(root, OBS_STRIP_CACHE, game);
        let stale = cache_file(history.join("stale-strip.png"), now, 7200);
        let used = cache_file(history.join("used-strip.png"), now, 60);
        let orphan = cache_file(history.join("used-strip.png.1-0.tmp"), now, 60);
        let writing = cache_file(history.join("used-strip.png.1-1.tmp"), now, 1);
        let just_served = cache_file(history.join("just-served-strip.png"), now, 1);
        let obs_stale = cache_file(obs.join("shot-1-strip.png"), now, 7200);
        let obs_used = cache_file(obs.join("shot-2-strip.png"), now, 60);
        // Older versions cached OBS strips at the root, where nothing swept them.
        let root_strip = cache_file(root.join("shot-1-1-2-3-4-5-6-strip.png"), now, 60);
        let root_orphan = cache_file(root.join("shot-1-strip.png.1-0.tmp"), now, 60);
        let root_writing = cache_file(root.join("shot-2-strip.png"), now, 1);
        let unrelated = cache_file(root.join("notes.txt"), now, 7200);

        sweep(root, now, &limits);

        for removed in [&stale, &orphan, &obs_stale, &root_strip, &root_orphan] {
            assert!(!removed.exists(), "{} survived", removed.display());
        }
        for kept in [
            &used,
            &writing,
            &just_served,
            &obs_used,
            &root_writing,
            &unrelated,
        ] {
            assert!(kept.exists(), "{} was removed", kept.display());
        }
    }

    #[test]
    fn sweep_caps_the_entry_count_across_caches_by_removing_the_oldest() {
        let temp = tempfile::tempdir().unwrap();
        let root = temp.path();
        let now = SystemTime::now();
        let limits = CacheLimits {
            unused_for: Duration::from_secs(3600),
            max_entries: 2,
            fresh_for: Duration::from_secs(10),
        };
        let entries = [
            (HISTORY_THUMBNAIL_CACHE, "/Games/A", 300),
            (OBS_STRIP_CACHE, "/Games/B", 200),
            (HISTORY_THUMBNAIL_CACHE, "/Games/A", 100),
        ]
        .into_iter()
        .enumerate()
        .map(|(index, (cache, game, age))| {
            let namespace = cache_namespace(root, cache, Path::new(game));
            cache_file(namespace.join(format!("shot-{index}-strip.png")), now, age)
        })
        .collect::<Vec<_>>();

        sweep(root, now, &limits);

        assert_eq!(
            entries.iter().map(|path| path.exists()).collect::<Vec<_>>(),
            [false, true, true]
        );
    }

    #[test]
    fn the_count_cap_keeps_a_strip_served_daily_over_thumbnails_viewed_once() {
        let temp = tempfile::tempdir().unwrap();
        let root = temp.path();
        let now = SystemTime::now();
        let limits = CacheLimits {
            unused_for: Duration::from_secs(30 * 24 * 60 * 60),
            max_entries: 2,
            fresh_for: Duration::from_secs(10),
        };
        let source = root.join("source.png");
        crate::test_support::write_test_png(&source, [1, 2, 3, 255]);
        let obs = cache_namespace(root, OBS_STRIP_CACHE, Path::new("/Games/A"));
        let crop = OverlayCropSettings::default();
        cached_strip(&obs, "shot-1", &source, crop).unwrap();
        let served = crop_cache_path(&obs, "shot-1", &source, crop).unwrap();
        let set_age = |path: &Path, age: u64| {
            std::fs::File::options()
                .write(true)
                .open(path)
                .unwrap()
                .set_modified(now - Duration::from_secs(age))
                .unwrap();
        };
        set_age(&served, 2 * 24 * 60 * 60);
        let history = cache_namespace(root, HISTORY_THUMBNAIL_CACHE, Path::new("/Games/A"));
        let viewed_once = [
            cache_file(history.join("shot-2-strip.png"), now, 24 * 60 * 60),
            cache_file(history.join("shot-3-strip.png"), now, 23 * 60 * 60),
        ];
        cached_strip(&obs, "shot-1", &source, crop).unwrap();

        sweep(root, SystemTime::now() + Duration::from_secs(60), &limits);

        assert!(served.exists());
        assert!(!viewed_once[0].exists());
        assert!(viewed_once[1].exists());
    }

    #[test]
    fn crop_returns_expected_dimensions() {
        let image = crate::test_support::rgba_png(1000, 500, &vec![0; 1000 * 500 * 4]);
        let crop = OverlayCropSettings {
            left: 0.25,
            top: 0.2,
            width: 0.5,
            height: 0.3,
        };

        let (cropped, _) =
            crate::test_support::decode_png(&crop_strip_image(&image, crop).unwrap());

        assert_eq!((cropped.width, cropped.height), (500, 150));
    }

    #[test]
    fn strip_drops_the_framebuffer_alpha_and_keeps_its_colours() {
        let mut source = [200, 100, 50, 64].repeat(8);
        source[4..8].copy_from_slice(&[10, 20, 30, 0]);
        let bytes = crate::test_support::rgba_png(4, 2, &source);
        let crop = OverlayCropSettings {
            left: 0.0,
            top: 0.0,
            width: 1.0,
            height: 1.0,
        };

        let (info, strip) =
            crate::test_support::decode_png(&crop_strip_image(&bytes, crop).unwrap());
        assert_eq!(info.color_type, png::ColorType::Rgb);
        assert_eq!(&strip[..6], &[200, 100, 50, 10, 20, 30]);
    }

    #[test]
    fn strip_expands_grayscale_and_strips_16_bit_samples() {
        use png::{BitDepth, ColorType};
        for (color, depth, samples) in [
            (ColorType::Grayscale, BitDepth::Eight, &[42][..]),
            (ColorType::GrayscaleAlpha, BitDepth::Eight, &[42, 0]),
            (ColorType::Rgb, BitDepth::Sixteen, &[42, 1, 42, 2, 42, 3]),
        ] {
            let mut source = Vec::new();
            let mut encoder = png::Encoder::new(&mut source, 1, 1);
            encoder.set_color(color);
            encoder.set_depth(depth);
            encoder
                .write_header()
                .unwrap()
                .write_image_data(samples)
                .unwrap();
            let strip = crop_strip_image(&source, OverlayCropSettings::default()).unwrap();
            assert_eq!(crate::test_support::png_pixel(&strip), [42, 42, 42, 255]);
        }
    }

    #[test]
    fn invalid_png_is_rejected() {
        for bytes in [b"".as_slice(), b"corrupt"] {
            assert!(crop_strip_image(bytes, OverlayCropSettings::default()).is_err());
        }
    }

    #[test]
    fn strip_cache_miss_stores_one_entry_without_a_temporary_file() {
        let temp_dir = tempfile::tempdir().unwrap();
        let source_path = temp_dir.path().join("source.png");
        let cache_directory = temp_dir.path().join("cache");
        let crop = OverlayCropSettings::default();
        crate::test_support::write_test_png(&source_path, [1, 2, 3, 255]);

        let bytes = cached_strip(&cache_directory, "shot-1", &source_path, crop).unwrap();

        let entries = std::fs::read_dir(&cache_directory)
            .unwrap()
            .map(|entry| entry.unwrap().path())
            .collect::<Vec<_>>();
        assert_eq!(
            entries,
            [crop_cache_path(&cache_directory, "shot-1", &source_path, crop).unwrap()]
        );
        assert!(!entries[0].to_string_lossy().ends_with(TEMP_SUFFIX));
        assert_eq!(std::fs::read(&entries[0]).unwrap(), bytes);

        let shifted = OverlayCropSettings {
            left: crop.left + 0.01,
            ..crop
        };
        let shifted_path =
            crop_cache_path(&cache_directory, "shot-1", &source_path, shifted).unwrap();
        assert_ne!(entries[0], shifted_path);
        cached_strip(&cache_directory, "shot-1", &source_path, shifted).unwrap();
        assert!(shifted_path.is_file());
        assert_eq!(std::fs::read(&entries[0]).unwrap(), bytes);
    }
}

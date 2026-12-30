use anyhow::{bail, Context as _};
use base64::{engine::general_purpose::STANDARD, Engine as _};
use serde::{Deserialize, Serialize};
use std::{
    path::PathBuf,
    sync::{Arc, Mutex, MutexGuard, OnceLock},
    time::SystemTime,
};

const OVERLAY_SETTINGS_VERSION: u8 = 4;

#[derive(Clone, Copy, Debug, Deserialize, Serialize, PartialEq, specta::Type)]
#[serde(rename = "StreamOverlayCropSettings")]
pub struct OverlayCropSettings {
    pub left: f64,
    pub top: f64,
    pub width: f64,
    pub height: f64,
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize, PartialEq, Eq, Default, specta::Type)]
#[serde(rename = "StreamOverlayDisplayMode")]
#[serde(rename_all = "snake_case")]
pub enum StreamOverlayDisplayMode {
    #[default]
    Current,
    Hero,
    Herohalf,
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize, PartialEq, Eq, Default, specta::Type)]
#[serde(rename = "StreamOverlayVersion")]
#[serde(rename_all = "snake_case")]
pub enum StreamOverlayVersion {
    #[default]
    V2,
    V1,
}

#[derive(Clone, Copy, Debug, Deserialize, Serialize, PartialEq, Eq, specta::Type)]
#[serde(rename = "StreamOverlayV2Settings")]
pub struct OverlayV2Settings {
    #[serde(default = "default_true")]
    pub show_stash: bool,
    #[serde(default = "default_true")]
    pub show_days: bool,
    #[serde(default = "default_true")]
    pub show_history: bool,
}

fn default_true() -> bool {
    true
}

impl Default for OverlayV2Settings {
    fn default() -> Self {
        Self {
            show_stash: true,
            show_days: true,
            show_history: true,
        }
    }
}

#[derive(Clone, Copy, Debug, Default, Deserialize, Serialize, PartialEq)]
pub struct OverlaySettings {
    pub crop: OverlayCropSettings,
    pub display_mode: StreamOverlayDisplayMode,
    #[serde(default)]
    pub overlay_version: StreamOverlayVersion,
    #[serde(default)]
    pub v2: OverlayV2Settings,
}

impl Default for OverlayCropSettings {
    fn default() -> Self {
        Self {
            left: 0.342,
            top: 0.313,
            width: 0.58,
            height: 0.22,
        }
    }
}

#[derive(Clone, Debug, Deserialize, Serialize, PartialEq)]
struct OverlayCropDocument {
    v: u8,
    #[serde(flatten)]
    settings: OverlaySettings,
}

#[derive(Clone, Debug, Serialize, PartialEq, specta::Type)]
#[serde(rename = "StreamOverlayCropSettingsPayload")]
pub struct OverlayCropSettingsPayload {
    pub crop: OverlayCropSettings,
    pub code: String,
    pub display_mode: StreamOverlayDisplayMode,
    pub overlay_version: StreamOverlayVersion,
    pub v2: OverlayV2Settings,
}

/// Share one memo across default stores so Tauri writes invalidate the OBS HTTP reader's cache.
#[derive(Clone, Debug)]
pub struct OverlaySettingsStore {
    path: PathBuf,
    memo: Arc<Mutex<Option<SettingsMemo>>>,
}

/// Only outside edits depend on the file stamp because writes through the store invalidate the cache.
#[derive(Debug)]
struct SettingsMemo {
    modified: SystemTime,
    len: u64,
    settings: OverlaySettings,
}

impl Default for OverlaySettingsStore {
    fn default() -> Self {
        static SHARED: OnceLock<OverlaySettingsStore> = OnceLock::new();
        SHARED
            .get_or_init(|| Self::new(default_settings_path()))
            .clone()
    }
}

impl OverlaySettingsStore {
    pub(crate) fn new(path: PathBuf) -> Self {
        Self {
            path,
            memo: Arc::default(),
        }
    }

    pub fn load(&self) -> anyhow::Result<OverlaySettings> {
        let Ok(metadata) = std::fs::metadata(&self.path) else {
            return Ok(OverlaySettings::default());
        };
        // Only a regular file has a stamp that follows its contents.
        let stamp = metadata
            .is_file()
            .then(|| metadata.modified().ok())
            .flatten()
            .map(|modified| (modified, metadata.len()));
        if let Some((modified, len)) = stamp {
            if let Some(memo) = self.memo().as_ref() {
                if memo.modified == modified && memo.len == len {
                    return Ok(memo.settings);
                }
            }
        }

        // The stamp is taken before the read: a write racing this parse leaves
        // a different stamp on the file, so the next load parses again.
        let Some(raw) = self.read_raw() else {
            // A failed read may be transient (another process holding the
            // file), so it is not remembered: the next load reads again.
            return Ok(OverlaySettings::default());
        };
        let settings = self.parse_settings(&raw);
        if let Some((modified, len)) = stamp {
            *self.memo() = Some(SettingsMemo {
                modified,
                len,
                settings,
            });
        }
        Ok(settings)
    }

    fn memo(&self) -> MutexGuard<'_, Option<SettingsMemo>> {
        self.memo.lock().expect("overlay settings memo poisoned")
    }

    fn read_raw(&self) -> Option<String> {
        std::fs::read_to_string(&self.path)
            .inspect_err(|err| {
                crate::services::debug_error!(
                    "Failed to read overlay crop settings from {}: {err}",
                    self.path.display()
                );
            })
            .ok()
    }

    fn parse_settings(&self, raw: &str) -> OverlaySettings {
        let read_path = &self.path;
        let document = match serde_json::from_str::<OverlayCropDocument>(raw) {
            Ok(document) => document,
            Err(err) => {
                crate::services::debug_error!(
                    "Failed to parse overlay crop settings from {}: {err}",
                    read_path.display()
                );
                return OverlaySettings::default();
            }
        };
        if document.v != OVERLAY_SETTINGS_VERSION {
            crate::services::debug_error!(
                "Unsupported overlay crop settings version {}.",
                document.v
            );
            return OverlaySettings::default();
        }

        let crop = match validate_crop_settings(document.settings.crop) {
            Ok(crop) => crop,
            Err(err) => {
                crate::services::debug_error!(
                    "Invalid overlay crop settings in {}: {err}",
                    read_path.display()
                );
                return OverlaySettings::default();
            }
        };
        OverlaySettings {
            crop,
            display_mode: document.settings.display_mode,
            overlay_version: document.settings.overlay_version,
            v2: document.settings.v2,
        }
    }

    pub fn save(&self, crop: OverlayCropSettings) -> anyhow::Result<OverlayCropSettingsPayload> {
        let crop = validate_crop_settings(crop)?;
        let current = self.load().unwrap_or_default();
        self.write_settings(OverlaySettings { crop, ..current })
    }

    pub fn save_display_mode(
        &self,
        display_mode: StreamOverlayDisplayMode,
    ) -> anyhow::Result<OverlayCropSettingsPayload> {
        let current = self.load().unwrap_or_default();
        self.write_settings(OverlaySettings {
            display_mode,
            ..current
        })
    }

    pub fn save_overlay_version(
        &self,
        overlay_version: StreamOverlayVersion,
    ) -> anyhow::Result<OverlayCropSettingsPayload> {
        let current = self.load().unwrap_or_default();
        self.write_settings(OverlaySettings {
            overlay_version,
            ..current
        })
    }

    pub fn save_v2_settings(
        &self,
        v2: OverlayV2Settings,
    ) -> anyhow::Result<OverlayCropSettingsPayload> {
        let current = self.load().unwrap_or_default();
        self.write_settings(OverlaySettings { v2, ..current })
    }

    fn write_settings(
        &self,
        settings: OverlaySettings,
    ) -> anyhow::Result<OverlayCropSettingsPayload> {
        let document = OverlayCropDocument {
            v: OVERLAY_SETTINGS_VERSION,
            settings,
        };
        let raw = serde_json::to_string_pretty(&document)
            .context("Failed to serialize overlay crop settings")?;

        if let Some(parent) = self.path.parent() {
            std::fs::create_dir_all(parent).with_context(|| {
                format!(
                    "Failed to create overlay settings directory {}",
                    parent.display()
                )
            })?;
        }

        let written = std::fs::write(&self.path, raw);
        // Cleared even when the write fails part way: the next load must read
        // whatever reached the file.
        *self.memo() = None;
        written.with_context(|| {
            format!(
                "Failed to write overlay crop settings to {}",
                self.path.display()
            )
        })?;

        Ok(self.payload(settings))
    }

    pub fn payload(&self, settings: OverlaySettings) -> OverlayCropSettingsPayload {
        OverlayCropSettingsPayload {
            crop: settings.crop,
            code: encode_crop_code(settings.crop),
            display_mode: settings.display_mode,
            overlay_version: settings.overlay_version,
            v2: settings.v2,
        }
    }

    pub fn load_payload(&self) -> anyhow::Result<OverlayCropSettingsPayload> {
        let settings = self.load()?;
        Ok(self.payload(settings))
    }

    pub fn import_code(&self, code: &str) -> anyhow::Result<OverlayCropSettingsPayload> {
        let crop = decode_crop_code(code)?;
        self.save(crop)
    }
}

fn default_settings_path() -> PathBuf {
    crate::services::paths::overlay_settings_path()
}

pub fn validate_crop_settings(crop: OverlayCropSettings) -> anyhow::Result<OverlayCropSettings> {
    fn valid_ratio(value: f64) -> bool {
        value.is_finite() && value > 0.0 && value < 1.0
    }

    if !valid_ratio(crop.left) {
        bail!("Overlay crop left must be between 0 and 1.");
    }
    if !valid_ratio(crop.top) {
        bail!("Overlay crop top must be between 0 and 1.");
    }
    if !valid_ratio(crop.width) {
        bail!("Overlay crop width must be between 0 and 1.");
    }
    if !valid_ratio(crop.height) {
        bail!("Overlay crop height must be between 0 and 1.");
    }
    if crop.left + crop.width > 1.0 {
        bail!("Overlay crop left + width must stay within the image.");
    }
    if crop.top + crop.height > 1.0 {
        bail!("Overlay crop top + height must stay within the image.");
    }

    Ok(crop)
}

pub fn encode_crop_code(crop: OverlayCropSettings) -> String {
    #[derive(Serialize)]
    struct CropCodeDocument {
        v: u8,
        crop: OverlayCropSettings,
        display_mode: StreamOverlayDisplayMode,
    }
    let document = CropCodeDocument {
        v: OVERLAY_SETTINGS_VERSION,
        crop,
        display_mode: StreamOverlayDisplayMode::Current,
    };
    let raw =
        serde_json::to_vec(&document).expect("overlay crop document should serialize to JSON");
    STANDARD.encode(raw)
}

pub fn decode_crop_code(code: &str) -> anyhow::Result<OverlayCropSettings> {
    let trimmed = code.trim();
    if trimmed.is_empty() {
        bail!("Overlay crop code is empty.");
    }

    let bytes = STANDARD
        .decode(trimmed)
        .context("Overlay crop code is not valid Base64")?;
    let document = serde_json::from_slice::<OverlayCropDocument>(&bytes)
        .context("Overlay crop code payload is invalid JSON")?;

    if document.v != OVERLAY_SETTINGS_VERSION {
        bail!("Unsupported overlay crop code version {}.", document.v);
    }

    validate_crop_settings(document.settings.crop)
}

#[cfg(test)]
mod tests {
    use super::{
        decode_crop_code, encode_crop_code, OverlayCropSettings, OverlaySettingsStore,
        OverlayV2Settings, StreamOverlayDisplayMode, StreamOverlayVersion,
    };

    fn sample_crop() -> OverlayCropSettings {
        OverlayCropSettings {
            left: 0.29,
            top: 0.27,
            width: 0.61,
            height: 0.21,
        }
    }

    #[test]
    fn crop_code_round_trip_preserves_values() {
        let crop = OverlayCropSettings {
            left: 0.31,
            top: 0.28,
            width: 0.55,
            height: 0.19,
        };

        let decoded = decode_crop_code(&encode_crop_code(crop)).unwrap();

        assert_eq!(decoded, crop);
    }

    #[test]
    fn invalid_crops_and_codes_cannot_replace_saved_settings() {
        use base64::Engine as _;
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("overlay.json");
        let store = OverlaySettingsStore::new(path.clone());
        store.save(sample_crop()).unwrap();
        let saved = std::fs::read(&path).unwrap();
        let mut codes = vec![String::new(), "%%%".into(), super::STANDARD.encode("{")];
        for version in [3, 5] {
            let mut doc: serde_json::Value = serde_json::from_slice(&saved).unwrap();
            doc["v"] = version.into();
            codes.push(super::STANDARD.encode(doc.to_string()));
        }
        for crop in [
            OverlayCropSettings {
                left: 0.6,
                width: 0.5,
                ..sample_crop()
            },
            OverlayCropSettings {
                top: 0.8,
                height: 0.3,
                ..sample_crop()
            },
            OverlayCropSettings {
                left: f64::NAN,
                ..sample_crop()
            },
            OverlayCropSettings {
                height: f64::INFINITY,
                ..sample_crop()
            },
        ] {
            assert!(super::validate_crop_settings(crop).is_err());
            codes.push(encode_crop_code(crop));
        }
        for code in codes {
            assert!(decode_crop_code(&code).is_err(), "{code}");
            assert!(store.import_code(&code).is_err(), "{code}");
            assert_eq!(std::fs::read(&path).unwrap(), saved);
        }
    }

    #[test]
    fn invalid_disk_documents_fall_back_to_all_defaults() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("overlay.json");
        let document = |v: u8, left: f64, top: f64| {
            serde_json::json!({
                "v":v,"display_mode":"hero",
                "crop":{"left":left,"top":top,"width":0.5,"height":0.3}
            })
            .to_string()
        };
        for raw in [
            String::new(),
            "{".into(),
            document(3, 0.1, 0.1),
            document(5, 0.1, 0.1),
            document(4, 0.6, 0.1),
            document(4, 0.1, 0.8),
        ] {
            std::fs::write(&path, &raw).unwrap();
            let store = OverlaySettingsStore::new(path.clone());
            assert_eq!(
                store.load().unwrap(),
                super::OverlaySettings::default(),
                "{raw}"
            );
        }
    }

    #[test]
    fn store_returns_default_when_file_is_missing() {
        let dir = tempfile::tempdir().unwrap();
        let store = OverlaySettingsStore::new(dir.path().join("missing.json"));

        let loaded = store.load_payload().unwrap();

        assert_eq!(loaded.crop, OverlayCropSettings::default());
        assert_eq!(loaded.display_mode, StreamOverlayDisplayMode::Current);
    }

    #[test]
    fn store_can_save_and_reload_payload() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("overlay.json");
        let store = OverlaySettingsStore::new(path);
        let crop = sample_crop();

        let saved = store.save(crop).unwrap();
        let loaded = store.load_payload().unwrap();

        assert_eq!(saved, loaded);
        assert_eq!(loaded.crop, crop);
        assert_eq!(loaded.display_mode, StreamOverlayDisplayMode::Current);
    }

    #[test]
    fn store_uses_default_for_old_crop_document() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("old-overlay.json");
        let store = OverlaySettingsStore::new(path.clone());

        std::fs::write(
            path,
            serde_json::json!({
                "v": 1,
                "crop": sample_crop()
            })
            .to_string(),
        )
        .unwrap();

        let loaded = store.load_payload().unwrap();

        assert_eq!(loaded.crop, OverlayCropSettings::default());
        assert_eq!(loaded.display_mode, StreamOverlayDisplayMode::Current);
    }

    #[test]
    fn store_can_save_and_reload_display_mode() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("overlay.json");
        let store = OverlaySettingsStore::new(path);

        store.save(sample_crop()).unwrap();
        let saved = store
            .save_display_mode(StreamOverlayDisplayMode::Herohalf)
            .unwrap();
        let loaded = store.load_payload().unwrap();

        assert_eq!(saved, loaded);
        assert_eq!(loaded.crop, sample_crop());
        assert_eq!(loaded.display_mode, StreamOverlayDisplayMode::Herohalf);
    }

    #[test]
    fn store_parses_again_only_when_the_file_stamp_changes() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("overlay.json");
        let reader = OverlaySettingsStore::new(path.clone());
        let writer = OverlaySettingsStore::new(path.clone());
        let document = |mode: &str| {
            serde_json::json!({ "v": 4, "crop": sample_crop(), "display_mode": mode }).to_string()
        };
        let stamp = |modified_secs: u64| {
            std::fs::File::options()
                .write(true)
                .open(&path)
                .unwrap()
                .set_modified(std::time::UNIX_EPOCH + std::time::Duration::from_secs(modified_secs))
                .unwrap();
        };
        std::fs::write(&path, document("hero")).unwrap();
        stamp(1_700_000_000);
        assert_eq!(
            reader.load().unwrap().display_mode,
            StreamOverlayDisplayMode::Hero
        );

        std::fs::write(&path, document("hero").replace("\"hero\"", "\"HERO\"")).unwrap();
        stamp(1_700_000_000);
        assert_eq!(
            reader.load().unwrap().display_mode,
            StreamOverlayDisplayMode::Hero
        );

        std::fs::write(&path, document("herohalf")).unwrap();
        stamp(1_700_000_100);
        assert_eq!(
            reader.load().unwrap().display_mode,
            StreamOverlayDisplayMode::Herohalf
        );

        writer
            .save_display_mode(StreamOverlayDisplayMode::Current)
            .unwrap();
        assert_eq!(
            reader.load().unwrap().display_mode,
            StreamOverlayDisplayMode::Current
        );
    }

    #[cfg(unix)]
    #[test]
    fn a_failed_read_is_not_remembered() {
        use std::os::unix::fs::PermissionsExt as _;
        if crate::test_support::permission_bits_are_bypassed() {
            return;
        }
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("overlay.json");
        let store = OverlaySettingsStore::new(path.clone());
        OverlaySettingsStore::new(path.clone())
            .save(sample_crop())
            .unwrap();
        let set_mode = |mode| {
            std::fs::set_permissions(&path, std::fs::Permissions::from_mode(mode)).unwrap();
        };

        set_mode(0o000);
        let unreadable = store.load().unwrap().crop;
        set_mode(0o600);

        assert_eq!(unreadable, OverlayCropSettings::default());
        assert_eq!(store.load().unwrap().crop, sample_crop());
    }

    #[test]
    fn a_save_clears_the_memo_of_every_store_sharing_it() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("overlay.json");
        let reader = OverlaySettingsStore::new(path.clone());
        let writer = reader.clone();
        writer.save(sample_crop()).unwrap();
        let modified = std::fs::metadata(&path).unwrap().modified().unwrap();
        assert_eq!(reader.load().unwrap().crop, sample_crop());

        // Same length, and the stamp is pinned, so only the cleared memo can
        // show the new crop.
        let moved = OverlayCropSettings {
            left: 0.28,
            ..sample_crop()
        };
        writer.save(moved).unwrap();
        std::fs::File::options()
            .write(true)
            .open(&path)
            .unwrap()
            .set_modified(modified)
            .unwrap();

        assert_eq!(reader.load().unwrap().crop, moved);
    }

    #[test]
    fn store_can_save_and_reload_v2_settings_and_defaults_legacy_v4_files() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("overlay.json");
        let store = OverlaySettingsStore::new(path.clone());

        std::fs::write(
            &path,
            serde_json::json!({
                "v": 4,
                "crop": sample_crop(),
                "display_mode": "hero"
            })
            .to_string(),
        )
        .unwrap();

        let loaded = store.load_payload().unwrap();
        assert_eq!(loaded.overlay_version, StreamOverlayVersion::V2);
        assert_eq!(loaded.v2, OverlayV2Settings::default());
        assert_eq!(loaded.display_mode, StreamOverlayDisplayMode::Hero);

        let custom = OverlayV2Settings {
            show_stash: true,
            show_days: false,
            show_history: true,
        };
        let saved = store.save_v2_settings(custom).unwrap();
        let reloaded = store.load_payload().unwrap();
        assert_eq!(saved, reloaded);
        assert_eq!(reloaded.overlay_version, StreamOverlayVersion::V2);
        assert_eq!(reloaded.v2, custom);
        assert_eq!(reloaded.crop, sample_crop());
        assert_eq!(reloaded.display_mode, StreamOverlayDisplayMode::Hero);

        let switched = store
            .save_overlay_version(StreamOverlayVersion::V1)
            .unwrap();
        assert_eq!(switched.overlay_version, StreamOverlayVersion::V1);
        assert_eq!(
            store.load_payload().unwrap().overlay_version,
            StreamOverlayVersion::V1
        );
        assert_eq!(store.load_payload().unwrap().v2, custom);
    }
}

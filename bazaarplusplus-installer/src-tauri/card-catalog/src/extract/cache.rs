use super::{Asset, Bucket, Described, EncounterArt, HeroIcons, Inputs};
use crate::json::hex;
use anyhow::Result;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, BTreeSet};
use std::io::Write;
use std::path::Path;

pub const ART_CACHE_FILE: &str = ".art-cache.json";
const VERSION: u32 = 1;

#[derive(Clone, Copy)]
pub struct ArtCacheOptions<'a> {
    pub export_format: &'a str,
    pub catalog_hash: &'a str,
    pub use_existing_cache: bool,
}

#[derive(Default, Deserialize, Serialize)]
pub(super) struct ArtCache {
    version: u32,
    export_format: String,
    catalog_hash: String,
    pub cards_by_art: BTreeMap<String, String>,
    pub fx_by_art: BTreeMap<String, Described>,
    pub layers_by_art: BTreeMap<String, EncounterArt>,
    pub heroes: BTreeMap<String, HeroIcons>,
    pub icons: BTreeMap<String, String>,
    pub card_chrome: BTreeMap<String, String>,
    unresolved_art: BTreeSet<String>,
    unresolved_fx: BTreeSet<String>,
    unresolved_layers: BTreeSet<String>,
}

impl Bucket {
    pub(super) fn key(self, art: &str) -> String {
        let prefix = match self {
            Self::Item => "item",
            Self::Skill => "skill",
            Self::Encounter => "encounter",
            Self::Step => "step",
        };
        format!("{prefix}:{art}")
    }
}

impl ArtCache {
    pub fn load(inputs: &Inputs<'_>) -> Self {
        let Some(options) = inputs.art_cache.filter(|_| !inputs.publication) else {
            return Self::default();
        };
        if options.use_existing_cache {
            if let Some(mut cache) = Self::read(inputs.out_dir, options) {
                cache.verify(inputs.out_dir);
                return cache;
            }
        }
        Self {
            version: VERSION,
            export_format: options.export_format.to_owned(),
            catalog_hash: options.catalog_hash.to_owned(),
            ..Self::default()
        }
    }

    fn read(dir: &Path, options: ArtCacheOptions<'_>) -> Option<Self> {
        let bytes = std::fs::read(dir.join(ART_CACHE_FILE)).ok()?;
        let cache: Self = serde_json::from_slice(&bytes).ok()?;
        (cache.version == VERSION
            && cache.export_format == options.export_format
            && cache.catalog_hash == options.catalog_hash)
            .then_some(cache)
    }

    fn verify(&mut self, dir: &Path) {
        // Avoid re-reading the whole art directory on every hotfix. Files
        // written since the manifest must still match their content address.
        let saved = dir
            .join(ART_CACHE_FILE)
            .metadata()
            .and_then(|m| m.modified())
            .ok();
        let exists = |kind: Asset<'_>, file: &str| {
            let Some(digest) = kind.digest(file) else {
                return false;
            };
            let path = dir.join(file);
            let Ok(meta) = path.metadata() else {
                return false;
            };
            if !meta.is_file() {
                return false;
            }
            if saved
                .zip(meta.modified().ok())
                .is_some_and(|(saved, modified)| modified < saved)
            {
                return true;
            }
            std::fs::read(path).is_ok_and(|data| hex(&Sha256::digest(data)).starts_with(digest))
        };
        let art = |file: &String| exists(Asset::Art, file);
        self.cards_by_art.retain(|_, file| art(file));
        self.fx_by_art.retain(|key, fx| {
            self.cards_by_art.contains_key(&Bucket::Item.key(key))
                && exists(Asset::Material, &fx.file)
                && fx.textures.iter().all(|file| exists(Asset::Texture, file))
        });
        self.layers_by_art.retain(|key, layers| {
            self.cards_by_art.contains_key(&Bucket::Encounter.key(key))
                && art(&layers.background)
                && art(&layers.portrait)
        });
        if self.heroes.len() < super::MIN_HERO_COUNT
            || !self.heroes.values().all(|hero| {
                hero.portrait.as_ref().is_some_and(art) && hero.emblem.as_ref().is_some_and(art)
            })
            || self.icons.is_empty()
            || self.card_chrome.is_empty()
            || !self
                .icons
                .values()
                .chain(self.card_chrome.values())
                .all(art)
        {
            self.heroes.clear();
            self.icons.clear();
            self.card_chrome.clear();
        }
    }

    // Item art and FX, and encounter composites and layers, are extracted as pairs.
    pub fn needs_work(&self, bucket: Bucket, art: &str) -> bool {
        let key = bucket.key(art);
        if !self.cards_by_art.contains_key(&key) {
            return !self.unresolved_art.contains(&key);
        }
        match bucket {
            Bucket::Item => !self.fx_by_art.contains_key(art) && !self.unresolved_fx.contains(art),
            Bucket::Encounter => {
                !self.layers_by_art.contains_key(art) && !self.unresolved_layers.contains(art)
            }
            _ => false,
        }
    }

    pub fn record_misses(&mut self, bucket: Bucket, art: &str) {
        let key = bucket.key(art);
        if !self.cards_by_art.contains_key(&key) {
            self.unresolved_art.insert(key);
        } else if bucket == Bucket::Item && !self.fx_by_art.contains_key(art) {
            self.unresolved_fx.insert(art.to_owned());
        } else if bucket == Bucket::Encounter && !self.layers_by_art.contains_key(art) {
            self.unresolved_layers.insert(art.to_owned());
        }
    }

    pub fn save(&self, dir: &Path) -> Result<()> {
        let mut tmp = tempfile::NamedTempFile::new_in(dir)?;
        tmp.write_all(&serde_json::to_vec(self)?)?;
        tmp.persist(dir.join(ART_CACHE_FILE))?;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::extract::HERO_CODES;

    #[test]
    fn only_missing_assets_and_new_keys_need_work() -> Result<()> {
        let tmp = tempfile::tempdir()?;
        let dir = tmp.path();
        let art = Asset::Art.write(dir, b"art")?;
        let texture = Asset::Texture.write(dir, b"mask")?;
        let file = Asset::Material.write(dir, b"material")?;
        let layer = Asset::Art.write(dir, b"layer")?;
        let icon = Asset::Art.write(dir, b"icon")?;
        let mut cache = ArtCache::default();
        for (bucket, key) in [
            (Bucket::Item, "a"),
            (Bucket::Skill, "a"),
            (Bucket::Encounter, "e"),
            (Bucket::Encounter, "flat"),
            (Bucket::Item, "plain"),
        ] {
            cache.cards_by_art.insert(bucket.key(key), art.clone());
        }
        cache.fx_by_art.insert(
            "a".into(),
            Described {
                file: file.clone(),
                size: "small".into(),
                has_mask: true,
                textures: vec![texture.clone()],
            },
        );
        cache.layers_by_art.insert(
            "e".into(),
            EncounterArt {
                portrait: art.clone(),
                background: layer.clone(),
                full_bleed: true,
            },
        );
        cache.record_misses(Bucket::Item, "plain");
        cache.record_misses(Bucket::Encounter, "flat");
        cache.record_misses(Bucket::Step, "legacy");
        for (name, _) in HERO_CODES {
            cache.heroes.insert(
                name.into(),
                HeroIcons {
                    portrait: Some(art.clone()),
                    emblem: Some(art.clone()),
                },
            );
        }
        cache.icons.insert("gem".into(), icon.clone());
        cache.card_chrome.insert("frame".into(), art.clone());
        let bytes = serde_json::to_vec(&cache)?;
        let verified = || -> Result<ArtCache> {
            let mut cache: ArtCache = serde_json::from_slice(&bytes)?;
            cache.verify(dir);
            Ok(cache)
        };
        let hit = verified()?;
        assert!(!hit.needs_work(Bucket::Item, "plain"));
        assert!(!hit.needs_work(Bucket::Encounter, "flat"));
        assert!(!hit.needs_work(Bucket::Step, "legacy"));
        assert!(hit.needs_work(Bucket::Step, "new"));
        assert!(hit.needs_work(Bucket::Skill, "legacy"));
        assert!(hit.layers_by_art["e"].full_bleed);
        for missing in [&file, &texture, &art, &icon, &layer] {
            let path = dir.join(missing);
            let data = std::fs::read(&path)?;
            std::fs::remove_file(&path)?;
            let checked = verified()?;
            assert_eq!(
                checked.needs_work(Bucket::Item, "a"),
                [&file, &texture, &art].contains(&missing)
            );
            assert_eq!(checked.needs_work(Bucket::Skill, "a"), missing == &art);
            assert_eq!(
                checked.needs_work(Bucket::Encounter, "e"),
                missing == &layer || missing == &art
            );
            assert_eq!(
                checked.heroes.is_empty(),
                missing == &icon || missing == &art
            );
            std::fs::write(path, data)?;
        }
        Ok(())
    }
}

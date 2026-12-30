//! The Addressables binary catalog (`StreamingAssets/aa/catalog.bin`): asset key → internal path.

use anyhow::{bail, Context, Result};
use std::collections::{HashMap, HashSet};
use std::path::PathBuf;

const NONE: u32 = 0xFFFF_FFFF;

struct Catalog<'a> {
    b: &'a [u8],
    version: u32,
}

impl Catalog<'_> {
    fn u32(&self, o: u32) -> Option<u32> {
        let o = o as usize;
        Some(u32::from_le_bytes(self.b.get(o..o + 4)?.try_into().ok()?))
    }
    fn offsets(&self, o: u32) -> Option<Vec<u32>> {
        if o == NONE {
            return Some(vec![]);
        }
        let len = self.u32(o.checked_sub(4)?)?;
        self.b.get(o as usize..o.checked_add(len)? as usize)?;
        let n = len / 4;
        (0..n).map(|i| self.u32(o + 4 * i)).collect()
    }
    fn string(&self, encoded: u32, sep: char) -> Option<String> {
        // Share the step budget across nested parts, including repeated subchains.
        self.expand(encoded, sep, 32, &mut 4096)
    }
    fn expand(
        &self,
        encoded: u32,
        sep: char,
        depth: usize,
        remaining: &mut usize,
    ) -> Option<String> {
        if encoded == NONE {
            return None;
        }
        let unicode = encoded & 0x8000_0000 != 0;
        let mut offset = encoded & 0x3FFF_FFFF;
        if encoded & 0x4000_0000 == 0 {
            let len = self.u32(offset.checked_sub(4)?)? as usize;
            let raw = self.b.get(offset as usize..offset as usize + len)?;
            return Some(if unicode {
                let units: Vec<u16> = raw
                    .as_chunks::<2>()
                    .0
                    .iter()
                    .map(|c| u16::from_le_bytes(*c))
                    .collect();
                String::from_utf16_lossy(&units)
            } else {
                String::from_utf8_lossy(raw).into_owned()
            });
        }
        let depth = depth.checked_sub(1)?;
        let mut parts = Vec::new();
        loop {
            *remaining = remaining.checked_sub(1)?;
            let part = self.u32(offset)?;
            let following = self.u32(offset.checked_add(4)?)?;
            parts.push(self.expand(part, sep, depth, remaining)?);
            if following == NONE {
                break;
            }
            offset = following;
        }
        if self.version > 1 {
            parts.reverse();
        }
        Some(parts.join(&sep.to_string()))
    }
    fn key(&self, o: u32) -> Result<Option<String>> {
        let ty = self
            .u32(o)
            .and_then(|p| self.u32(p.checked_add(4)?))
            .context("missing key type")?;
        if self.string(ty, '.').context("invalid key type")? != "System.String" {
            return Ok(None);
        }
        let obj = self.u32(o + 4).context("missing key object")?;
        let encoded = self.u32(obj).context("missing key")?;
        let sep = self
            .u32(obj + 4)
            .and_then(char::from_u32)
            .context("invalid separator")?;
        Ok(Some(
            self.string(encoded, sep).context("invalid key string")?,
        ))
    }
}

#[derive(Default)]
pub struct Locations {
    paths: HashMap<String, String>,
    dependencies: HashMap<String, HashSet<String>>,
}

impl Locations {
    pub fn get(&self, key: &str) -> Option<&String> {
        self.paths.get(key)
    }

    /// Restrict a partial pass to the bundles named by the requested locations.
    /// Direct paths and stale encounter GUIDs still need the original container lookup.
    pub fn select<'a>(
        &self,
        paths: &mut Vec<PathBuf>,
        keys: impl Iterator<Item = &'a str>,
        extra: Option<&str>,
    ) {
        let mut needed: HashSet<_> = extra.into_iter().collect();
        for key in keys {
            let Some(names) = self.dependencies.get(key) else {
                return;
            };
            needed.extend(names.iter().map(String::as_str));
        }
        paths.retain(|path| {
            path.file_name()
                .and_then(|name| name.to_str())
                .is_some_and(|name| needed.contains(name))
        });
    }
}

/// Each string key's first location, as the path the asset bundles' containers use.
pub fn paths(bytes: &[u8], requested: &HashSet<&str>) -> Result<Locations> {
    let head = |i: usize| {
        bytes
            .get(i..i + 4)
            .map(|b| u32::from_le_bytes([b[0], b[1], b[2], b[3]]))
    };
    let (Some(magic), Some(version), Some(keys)) = (head(0), head(4), head(8)) else {
        bail!("truncated Addressables catalog");
    };
    if magic != 0x0DE3_8942 || !(1..=2).contains(&version) {
        bail!("not an Addressables binary catalog");
    }
    let catalog = Catalog { b: bytes, version };
    let mut out = Locations::default();
    let offsets = catalog.offsets(keys).unwrap_or_default();
    for pair in offsets.as_chunks::<2>().0 {
        let Some(key) = catalog.key(pair[0])? else {
            continue;
        };
        let Some(&first) = catalog.offsets(pair[1]).as_deref().and_then(<[u32]>::first) else {
            continue;
        };
        let path = first
            .checked_add(4)
            .and_then(|o| catalog.u32(o))
            .and_then(|internal| catalog.string(internal, '/'))
            .context("invalid internal path")?;
        if requested.contains(key.as_str()) && !out.paths.contains_key(&key) {
            // ResourceLocation stores the array of dependency locations at byte 12.
            let mut names = HashSet::new();
            for loc in catalog
                .u32(first + 12)
                .and_then(|o| catalog.offsets(o))
                .unwrap_or_default()
            {
                let dependency = loc
                    .checked_add(4)
                    .and_then(|o| catalog.u32(o))
                    .and_then(|o| catalog.string(o, '/'))
                    .context("invalid dependency path")?;
                if dependency.ends_with(".bundle") {
                    names.insert(dependency.rsplit('/').next().unwrap_or_default().to_owned());
                }
            }
            if !names.is_empty() {
                out.dependencies.insert(key.clone(), names);
            }
        }
        out.paths.entry(key).or_insert(path);
    }
    Ok(out)
}

#[cfg(test)]
#[path = "../tests/fixtures/catalog.rs"]
mod fixture;

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn both_versions_resolve_unicode_paths_and_prune_only_known_dependencies() {
        for version in [1, 2] {
            let (bytes, _) = fixture::catalog(version);
            let locations = paths(&bytes, &HashSet::from(["draft"])).unwrap();
            assert_eq!(locations.get("draft").unwrap(), "assets/星.png");
            let mut bundles = vec![
                PathBuf::from("aa/skills_assets_all.bundle"),
                PathBuf::from("aa/other.bundle"),
            ];
            locations.select(&mut bundles, ["draft", "unknown"].into_iter(), None);
            assert_eq!(bundles.len(), 2);
            locations.select(&mut bundles, ["draft"].into_iter(), None);
            assert_eq!(bundles, [PathBuf::from("aa/skills_assets_all.bundle")]);
        }
    }

    #[test]
    fn invalid_following_offset_is_an_error() {
        let (mut bytes, node) = fixture::catalog(1);
        bytes[node + 4..node + 8].copy_from_slice(&99999u32.to_le_bytes());
        assert!(paths(&bytes, &HashSet::new()).is_err());
    }

    #[test]
    fn cyclic_following_is_an_error() {
        let (mut bytes, node) = fixture::catalog(1);
        bytes[node + 4..node + 8].copy_from_slice(&(node as u32).to_le_bytes());
        assert!(paths(&bytes, &HashSet::new()).is_err());
    }

    #[test]
    fn recursive_part_is_an_error() {
        let (mut bytes, node) = fixture::catalog(2);
        bytes[node..node + 4].copy_from_slice(&(node as u32 | 0x4000_0000).to_le_bytes());
        assert!(paths(&bytes, &HashSet::new()).is_err());
    }
}

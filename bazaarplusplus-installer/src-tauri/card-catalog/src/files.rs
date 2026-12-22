//! The exporter and the offline protocol serve the same immutable file names.
use crate::json::hex;
use anyhow::{bail, Context, Result};
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::io::Write as _;
use std::path::Path;

pub const INDEX_VERSION: u32 = 4;
pub const TEXT_VERSION: u32 = 2;
pub const ENCOUNTERS_VERSION: u32 = 1;
pub const MATERIAL_VERSION: u32 = 1;
const DIGEST_LEN: usize = 20;

pub const LOCALES: [&str; 2] = ["en", "zh"];

#[derive(Clone, Copy)]
pub enum Asset<'a> {
    Art,
    Texture,
    Material,
    Text(&'a str),
    Encounters(&'a str),
}

impl Asset<'_> {
    fn parts(self) -> (std::borrow::Cow<'static, str>, &'static str) {
        match self {
            Self::Art => ("".into(), ".webp"),
            Self::Texture => ("tex-".into(), ".webp"),
            Self::Material => ("fx-".into(), ".json"),
            Self::Text(locale) => (format!("text-{locale}-").into(), ".json"),
            Self::Encounters(locale) => (format!("encounters-{locale}-").into(), ".json"),
        }
    }

    pub fn digest(self, file: &str) -> Option<&str> {
        let (prefix, extension) = self.parts();
        let hex = file
            .strip_prefix(prefix.as_ref())?
            .strip_suffix(extension)?;
        (hex.len() == DIGEST_LEN
            && hex
                .bytes()
                .all(|b| b.is_ascii_hexdigit() && !b.is_ascii_uppercase()))
        .then_some(hex)
    }

    /// Atomic while bppcard:// serves this directory live.
    pub fn write(self, output: &Path, data: &[u8]) -> Result<String> {
        let (prefix, suffix) = self.parts();
        let filename = format!(
            "{prefix}{}{suffix}",
            &hex(&Sha256::digest(data))[..DIGEST_LEN]
        );
        let path = output.join(&filename);
        if path.exists() {
            return Ok(filename);
        }
        let mut tmp = tempfile::NamedTempFile::new_in(output)?;
        tmp.write_all(data)?;
        match tmp.persist_noclobber(&path) {
            Ok(_) => Ok(filename),
            Err(err) if err.error.kind() == std::io::ErrorKind::AlreadyExists => Ok(filename),
            Err(err) => Err(err.error.into()),
        }
    }
}

/// Both readers of prior locale payloads must verify the file before merging retired IDs.
pub fn previous(
    dir: &Path,
    filename: &str,
    kind: Asset<'_>,
    version: u32,
    label: &str,
) -> Result<Value> {
    let data = read_verified(dir, filename, kind, &format!("previous {label}"))?;
    let prior: Value = serde_json::from_slice(&data)?;
    if prior["version"] != version {
        bail!("unexpected previous {label} version: {filename}");
    }
    Ok(prior)
}

pub fn read_verified(dir: &Path, filename: &str, kind: Asset<'_>, label: &str) -> Result<Vec<u8>> {
    let digest = kind
        .digest(filename)
        .with_context(|| format!("unexpected {label} file: {filename}"))?;
    let data = std::fs::read(dir.join(filename))
        .with_context(|| format!("missing {label} file: {filename}"))?;
    if !hex(&Sha256::digest(&data)).starts_with(digest) {
        bail!("{label} digest mismatch: {filename}");
    }
    Ok(data)
}

pub fn catalog_mime(name: &str) -> Option<&'static str> {
    if Asset::Art.digest(name).is_some() || Asset::Texture.digest(name).is_some() {
        return Some("image/webp");
    }
    (name == "index.json"
        || Asset::Material.digest(name).is_some()
        || LOCALES.iter().any(|locale| {
            Asset::Text(locale).digest(name).is_some()
                || Asset::Encounters(locale).digest(name).is_some()
        }))
    .then_some("application/json")
}

#[cfg(test)]
pub fn contract() -> Value {
    serde_json::from_str(include_str!(
        "../../../../packages/ui/src/catalog/contract.json"
    ))
    .unwrap()
}

#[test]
fn published_files_match_the_catalog_contract_and_are_servable_offline() {
    let schema = contract();
    assert_eq!(schema["properties"]["version"]["const"], INDEX_VERSION);
    assert_eq!(
        schema["payloadVersions"],
        serde_json::json!({
            "text": TEXT_VERSION, "encounters": ENCOUNTERS_VERSION, "material": MATERIAL_VERSION, "socketFx": 1
        })
    );
    let dir = tempfile::tempdir().unwrap();
    let check = |asset: Asset<'_>, spec: &Value, mime: &str| {
        let (prefix, suffix) = asset.parts();
        assert_eq!(
            spec["pattern"],
            format!(r"^{prefix}([0-9a-f]{{{DIGEST_LEN}}})\{suffix}$")
        );
        let file = asset.write(dir.path(), b"catalog asset").unwrap();
        assert_eq!(catalog_mime(&file), Some(mime));
        assert_eq!(
            asset.digest(&file),
            Some(&hex(&Sha256::digest(b"catalog asset"))[..DIGEST_LEN])
        );
    };
    let defs = &schema["$defs"];
    check(Asset::Art, &defs["art"], "image/webp");
    check(Asset::Texture, &defs["texture"], "image/webp");
    check(Asset::Material, &defs["material"], "application/json");
    for locale in LOCALES {
        for (field, asset) in [
            ("text", Asset::Text(locale)),
            ("encounters", Asset::Encounters(locale)),
        ] {
            let files = &schema["properties"][field]["properties"];
            assert_eq!(files.as_object().unwrap().len(), LOCALES.len());
            check(asset, &files[locale], "application/json");
        }
    }
}

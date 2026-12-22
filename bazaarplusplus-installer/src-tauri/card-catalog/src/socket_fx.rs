//! Verify all socket dependencies before making a required-FX index visible.
use crate::files::{read_verified, Asset};
use anyhow::{bail, Context, Result};
use serde_json::Value;
use std::collections::HashSet;
use std::path::Path;

pub fn require(index: &Value, output: &Path, previous: Option<&Path>) -> Result<()> {
    // Incremental builds may reference descriptors staged next to the previous index.
    let stage = |asset: Asset<'_>, name: &str| -> Result<Vec<u8>> {
        let source = if output.join(name).exists() {
            output
        } else {
            previous.unwrap_or(output)
        };
        let bytes = read_verified(source, name, asset, "socket FX")?;
        if source != output {
            asset.write(output, &bytes)?;
        }
        Ok(bytes)
    };
    let mut textures = HashSet::new();
    for key in ["heated", "chilled"] {
        let name = index["socketFx"][key]
            .as_str()
            .with_context(|| format!("missing socketFx.{key}"))?;
        let fx: Value = serde_json::from_slice(&stage(Asset::Material, name)?)?;
        if fx["version"] != 1
            || fx["attribute"] != key
            || fx["profile"] != "layered-master-socket-v1"
        {
            bail!("invalid socketFx.{key} descriptor: {name}");
        }
        for (layer, slots) in [
            ("frame", &["base", "overlay", "mask"][..]),
            ("glow", &["shape", "mask"][..]),
            ("particles", &["sprite", "distortion"][..]),
        ] {
            for &slot in slots {
                let texture = fx[layer]["textures"][slot]["file"]
                    .as_str()
                    .with_context(|| format!("missing socketFx.{key}.{layer}.{slot} texture"))?;
                if textures.insert(texture.to_owned()) {
                    stage(Asset::Texture, texture)?;
                }
            }
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn required_sockets_need_both_descriptors_and_their_textures() -> Result<()> {
        let prior = tempfile::tempdir()?;
        let output = tempfile::tempdir()?;
        let dir = prior.path();
        let file = Asset::Texture.write(dir, b"shared texture")?;
        let binding = json!({"file": file});
        let mut index = json!({"socketFx": {}});
        let check = |index: &Value| require(index, output.path(), Some(dir));
        assert!(check(&index).unwrap_err().to_string().contains("heated"));
        for key in ["heated", "chilled"] {
            let descriptor = json!({
                "version": 1, "profile": "layered-master-socket-v1", "attribute": key,
                "frame": {"textures": {"base": binding, "overlay": binding, "mask": binding}},
                "glow": {"textures": {"shape": binding, "mask": binding}},
                "particles": {"textures": {"sprite": binding, "distortion": binding}},
            });
            let name = Asset::Material.write(dir, &serde_json::to_vec(&descriptor)?)?;
            index["socketFx"][key] = json!(name);
            if key == "heated" {
                assert!(check(&index).unwrap_err().to_string().contains("chilled"));
            }
        }
        check(&index)?;
        require(&index, output.path(), None)?;
        std::fs::remove_file(output.path().join(&file))?;
        assert!(require(&index, output.path(), None).is_err());
        std::fs::write(output.path().join(&file), b"corrupt")?;
        assert!(check(&index)
            .unwrap_err()
            .to_string()
            .contains("digest mismatch"));
        Ok(())
    }
}

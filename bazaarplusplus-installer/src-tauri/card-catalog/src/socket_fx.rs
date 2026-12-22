//! Verify all socket dependencies before making a required-FX index visible.
use crate::files::{read_verified, Asset};
use anyhow::{bail, Context, Result};
use serde_json::Value;
use std::collections::HashSet;
use std::path::Path;

fn vector(value: &Value, size: usize) -> bool {
    value
        .as_array()
        .is_some_and(|v| v.len() == size && v.iter().all(Value::is_number))
}

fn positive(value: &Value) -> bool {
    value.as_f64().is_some_and(|x| x > 0.0)
}

fn count(value: &Value) -> bool {
    positive(value) && value.as_f64().is_some_and(|x| x.fract() == 0.0)
}

/// Match the catalog reader's v1 requirements before following any texture references.
fn bindings<'a>(fx: &'a Value, key: &str) -> Result<Vec<&'a str>> {
    let frame = &fx["frame"]["values"];
    let particles = &fx["particles"]["values"];
    if fx["version"] != 1
        || fx["attribute"] != key
        || fx["profile"] != "layered-master-socket-v1"
        || !["pan", "overlayPan", "cutoff"]
            .iter()
            .all(|&field| frame[field].is_number())
        || !positive(&frame["feather"])
        || !count(&particles["columns"])
        || !count(&particles["rows"])
        || !particles["distortion"].is_number()
    {
        bail!("invalid socketFx.{key} descriptor");
    }
    for size in ["S", "M", "L"] {
        let geometry = &fx["sizes"][size];
        if !positive(&geometry["width"])
            || !positive(&geometry["lifetime"])
            || !count(&geometry["count"])
            || !geometry["rise"].is_number()
        {
            bail!("invalid socketFx.{key}.sizes.{size}");
        }
    }
    let mut files = Vec::new();
    for (layer, slots) in [
        ("frame", &["base", "overlay", "mask"][..]),
        ("glow", &["shape", "mask"][..]),
        ("particles", &["sprite", "distortion"][..]),
    ] {
        let data = &fx[layer];
        if !vector(&data["color"], 4)
            || !data["keywords"]
                .as_array()
                .is_some_and(|v| v.iter().all(Value::is_string))
            || !data["values"].is_object()
            || !data["textures"]
                .as_object()
                .is_some_and(|t| t.len() == slots.len())
        {
            bail!("invalid socketFx.{key}.{layer}");
        }
        for &slot in slots {
            let binding = &data["textures"][slot];
            let file = binding["file"]
                .as_str()
                .filter(|f| Asset::Texture.digest(f).is_some())
                .with_context(|| format!("invalid socketFx.{key}.{layer}.{slot} texture"))?;
            if !vector(&binding["st"], 4)
                || !vector(&binding["size"], 2)
                || !vector(&binding["wrap"], 2)
                || !["filter", "mipCount", "colorSpace"]
                    .iter()
                    .all(|&k| binding[k].is_number())
                || !["mipBias", "aniso", "anisotropy"]
                    .iter()
                    .all(|&k| binding.get(k).is_none_or(Value::is_number))
            {
                bail!("invalid socketFx.{key}.{layer}.{slot} sampler");
            }
            files.push(file);
        }
    }
    Ok(files)
}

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
            .filter(|name| Asset::Material.digest(name).is_some())
            .with_context(|| format!("missing socketFx.{key}"))?;
        let fx: Value = serde_json::from_slice(&stage(Asset::Material, name)?)?;
        for texture in bindings(&fx, key)? {
            if textures.insert(texture.to_owned()) {
                stage(Asset::Texture, texture)?;
            }
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn descriptor(key: &str, file: &str) -> Value {
        let binding = json!({"file":file, "st":[1,1,0,0], "wrap":[0,0], "size":[8,8],
                            "filter":1, "mipCount":1, "colorSpace":0});
        let size = json!({"count":1, "rise":0, "width":1, "lifetime":1});
        json!({
            "version":1, "profile":"layered-master-socket-v1", "attribute":key,
            "sizes":{"S":size,"M":size,"L":size},
            "frame":{"keywords":[], "color":[1,1,1,1], "values":{"pan":0,"overlayPan":0,"cutoff":0,"feather":1},
                     "textures":{"base":binding,"overlay":binding,"mask":binding}},
            "glow":{"keywords":[], "color":[1,1,1,1], "values":{}, "textures":{"shape":binding,"mask":binding}},
            "particles":{"keywords":[], "color":[1,1,1,1], "values":{"columns":1,"rows":1,"distortion":0},
                         "textures":{"sprite":binding,"distortion":binding}},
        })
    }

    #[test]
    fn reject_invalid_socket_geometry_layers_and_samplers() {
        for (pointer, bad) in [
            ("/sizes/S/width", json!(0)),
            ("/sizes/M/count", json!(1.5)),
            ("/sizes/L", Value::Null),
            ("/glow/color", json!([1, 2])),
            ("/particles/keywords", json!([1])),
            ("/frame/values/feather", json!(0)),
            ("/particles/values/columns", json!(0)),
            ("/frame/textures/overlay/st", json!([1])),
            ("/glow/textures/mask/filter", Value::Null),
            ("/particles/textures/sprite/size", Value::Null),
        ] {
            let mut fx = descriptor("heated", "tex-0123456789abcdef0123.webp");
            *fx.pointer_mut(pointer).unwrap() = bad;
            assert!(bindings(&fx, "heated").is_err(), "{pointer}");
        }
        let mut fx = descriptor("heated", "tex-0123456789abcdef0123.webp");
        fx["glow"]["textures"]["extra"] = json!({});
        assert!(bindings(&fx, "heated").is_err());
    }

    #[test]
    fn required_sockets_need_both_descriptors_and_their_textures() -> Result<()> {
        let prior = tempfile::tempdir()?;
        let output = tempfile::tempdir()?;
        let dir = prior.path();
        let file = Asset::Texture.write(dir, b"shared texture")?;
        let mut index = json!({"socketFx": {}});
        let check = |index: &Value| require(index, output.path(), Some(dir));
        assert!(check(&index).unwrap_err().to_string().contains("heated"));
        for key in ["heated", "chilled"] {
            let descriptor = descriptor(key, &file);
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

//! Extract and verify `The Bazaar/FX/Layered Master` socket FX descriptors (`heated`, `chilled`)
//! directly from Unity bundles (`card_vfx_assets_all.bundle`, `materials_fx_assets_all.bundle`,
//! `textures_fx_assets_all.bundle`).

use crate::files::{read_verified, Asset, MATERIAL_VERSION};
use crate::fx::texture_webp;
use crate::json::canonical;
use crate::texture::{py_round, texture_raw};
use crate::unity::{Env, Serialized, Value as UnityValue};
use anyhow::{anyhow, bail, Context, Result};
use serde_json::{json, Map, Value};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::rc::Rc;

const PROFILE: &str = "layered-master-socket-v1";
const TEXTURE_MAX_EDGE: usize = 512;

const SOCKET_BUNDLES: [&str; 3] = [
    "card_vfx_assets_all.bundle",
    "materials_fx_assets_all.bundle",
    "textures_fx_assets_all.bundle",
];

const DISTORTION_TEX_PROP: &str = "_DistortionTexture_BASEDISTORTION_ON_OVERLAY1DISTORTION_ON_OVERLAY1_ON_OVERLAY2DISTORTION_ON_OVERLAY2_ON";

const COLOR_KEYS: [&str; 8] = [
    "_Color",
    "_OverlayColor1",
    "_OverlayColor2",
    "_EdgeColor",
    "_BaseRemapRGBA",
    "_Overlay1RemapRGBA",
    "_Overlay2RemapRGBA",
    "_Layer2ChannelMask",
];

const VALUE_KEYS: [&str; 19] = [
    "_UPan",
    "_VPan",
    "_UScale",
    "_VScale",
    "_Overlay1UPan",
    "_Overlay1VPan",
    "_Overlay1UScale",
    "_Overlay1VScale",
    "_Overlay1UOffset",
    "_Overlay1VOffset",
    "_Layer2Cutoff",
    "_Layer2Feather",
    "_EdgeMaskUSize",
    "_EdgeMaskVSize",
    "_DistortionUPan",
    "_DistortionVPan",
    "_DistortionRotatorSpeed",
    "_DistortionInitialRotation",
    "_LocalVFXAlpha",
];

struct AttributeSpec {
    key: &'static str,
    particle_child: &'static str,
    prefabs: [(&'static str, &'static str); 3],
}

const ATTRIBUTES: [AttributeSpec; 2] = [
    AttributeSpec {
        key: "heated",
        particle_child: "Flames_01_PS",
        prefabs: [
            (
                "S",
                "Assets/TheBazaar/Art/FX/Prefabs/HeatChill/FX_HeatCard_S_P.prefab",
            ),
            (
                "M",
                "Assets/TheBazaar/Art/FX/Prefabs/HeatChill/FX_HeatCard_M_P.prefab",
            ),
            (
                "L",
                "Assets/TheBazaar/Art/FX/Prefabs/HeatChill/FX_HeatCard_L_P.prefab",
            ),
        ],
    },
    AttributeSpec {
        key: "chilled",
        particle_child: "Smoke_01_PS",
        prefabs: [
            (
                "S",
                "Assets/TheBazaar/Art/FX/Prefabs/HeatChill/FX_ChillCard_S_P.prefab",
            ),
            (
                "M",
                "Assets/TheBazaar/Art/FX/Prefabs/HeatChill/FX_ChillCard_M_P.prefab",
            ),
            (
                "L",
                "Assets/TheBazaar/Art/FX/Prefabs/HeatChill/FX_ChillCard_L_P.prefab",
            ),
        ],
    },
];

fn locate_bundles(data_dir: &Path) -> Result<Option<Vec<PathBuf>>> {
    let aa = data_dir.join("StreamingAssets").join("aa");
    let Ok(entries) = std::fs::read_dir(&aa) else {
        return Ok(None);
    };
    let mut found: HashMap<String, PathBuf> = HashMap::new();
    for entry in entries {
        let dir = entry?.path();
        if !dir.is_dir() {
            continue;
        }
        for file in std::fs::read_dir(&dir)? {
            let path = file?.path();
            let Some(name) = path.file_name().and_then(|n| n.to_str()) else {
                continue;
            };
            if SOCKET_BUNDLES.contains(&name) {
                found.entry(name.to_owned()).or_insert(path);
            }
        }
    }
    if SOCKET_BUNDLES.iter().any(|name| !found.contains_key(*name)) {
        return Ok(None);
    }
    Ok(Some(
        SOCKET_BUNDLES
            .iter()
            .map(|name| found[*name].clone())
            .collect(),
    ))
}

type ObjectRef = (Rc<Serialized>, i64);

fn collect_containers(env: &Env, files: &[String]) -> Result<HashMap<String, ObjectRef>> {
    let mut objects = HashMap::new();
    for name in files {
        let file = env.file(name)?;
        let mut ids: Vec<i64> = file
            .objects
            .keys()
            .copied()
            .filter(|&id| file.class_id(id) == Some(142))
            .collect();
        ids.sort_unstable();
        for id in ids {
            let bundle = file.read(id)?;
            for pair in bundle.at("m_Container")?.list()? {
                let path = pair.at("first")?.str()?.to_owned();
                let Ok((target, pid)) = env.deref(&file, pair.at("second.asset")?) else {
                    continue;
                };
                objects.entry(path).or_insert((target, pid));
            }
        }
    }
    Ok(objects)
}

fn find_child_game_objects(
    env: &Env,
    file: &Rc<Serialized>,
    go_id: i64,
    out: &mut HashMap<String, ObjectRef>,
) -> Result<()> {
    let go = file.read(go_id)?;
    let name = go.at("m_Name")?.str()?.to_owned();
    out.insert(name, (Rc::clone(file), go_id));
    for comp in go.at("m_Component")?.list()? {
        let (comp_file, comp_id) = env.deref(file, comp.at("component")?)?;
        if comp_file.class_id(comp_id) != Some(4) {
            continue;
        }
        let transform = comp_file.read(comp_id)?;
        for child_ptr in transform.at("m_Children")?.list()? {
            let (child_tf_file, child_tf_id) = env.deref(&comp_file, child_ptr)?;
            let child_tf = child_tf_file.read(child_tf_id)?;
            let (child_go_file, child_go_id) =
                env.deref(&child_tf_file, child_tf.at("m_GameObject")?)?;
            find_child_game_objects(env, &child_go_file, child_go_id, out)?;
        }
    }
    Ok(())
}

struct ParticleLayerRef {
    ps: UnityValue,
    psr: UnityValue,
    material: ObjectRef,
}

fn read_particle_layer(
    env: &Env,
    file: &Rc<Serialized>,
    go_id: i64,
    label: &str,
) -> Result<ParticleLayerRef> {
    let go = file.read(go_id)?;
    let mut ps = None;
    let mut psr = None;
    let mut material = None;
    for comp in go.at("m_Component")?.list()? {
        let (comp_file, comp_id) = env.deref(file, comp.at("component")?)?;
        match comp_file.class_id(comp_id) {
            Some(198) => ps = Some(comp_file.read(comp_id)?),
            Some(199) => {
                let renderer = comp_file.read(comp_id)?;
                if let Some(first_mat) = renderer.at("m_Materials")?.list()?.first() {
                    if first_mat.at("m_PathID")?.int()? != 0 {
                        material = Some(env.deref(&comp_file, first_mat)?);
                    }
                }
                psr = Some(renderer);
            }
            _ => {}
        }
    }
    Ok(ParticleLayerRef {
        ps: ps.with_context(|| format!("{label} missing ParticleSystem"))?,
        psr: psr.with_context(|| format!("{label} missing ParticleSystemRenderer"))?,
        material: material.with_context(|| format!("{label} missing Material"))?,
    })
}

fn min_max_pair(curve: &UnityValue) -> Result<[f64; 2]> {
    let state = curve.at("minMaxState")?.int()?;
    let max = curve.at("scalar")?.float()?;
    let min = if state == 3 {
        curve.at("minScalar")?.float()?
    } else {
        max
    };
    Ok(if min <= max { [min, max] } else { [max, min] })
}

fn animation_curve(curve: &UnityValue) -> Result<Vec<[f64; 2]>> {
    let state = curve.at("minMaxState")?.int()?;
    let scalar = curve.at("scalar")?.float()?;
    let keys = curve.at("maxCurve.m_Curve")?.list()?;
    if state == 0 || keys.is_empty() {
        return Ok(vec![[0.0, scalar], [1.0, scalar]]);
    }
    keys.iter()
        .map(|k| Ok([k.at("time")?.float()?, k.at("value")?.float()? * scalar]))
        .collect()
}

fn color_gradient(gradient: &UnityValue) -> Result<Value> {
    let num_colors = usize::try_from(gradient.at("m_NumColorKeys")?.int()?)?.min(8);
    let num_alphas = usize::try_from(gradient.at("m_NumAlphaKeys")?.int()?)?.min(8);
    let mut colors = Vec::with_capacity(num_colors);
    for i in 0..num_colors {
        let key = gradient.at(&format!("key{i}"))?;
        let t = gradient.at(&format!("ctime{i}"))?.float()? / 65535.0;
        colors.push(json!([
            t,
            key.at("r")?.float()?,
            key.at("g")?.float()?,
            key.at("b")?.float()?,
        ]));
    }
    let mut alphas = Vec::with_capacity(num_alphas);
    for i in 0..num_alphas {
        let key = gradient.at(&format!("key{i}"))?;
        let t = gradient.at(&format!("atime{i}"))?.float()? / 65535.0;
        alphas.push(json!([t, key.at("a")?.float()?]));
    }
    Ok(json!({ "colors": colors, "alphas": alphas }))
}

fn texture_target_size(width: usize, height: usize) -> (usize, usize) {
    let longest = width.max(height);
    if longest <= TEXTURE_MAX_EDGE {
        return (width, height);
    }
    let scale = TEXTURE_MAX_EDGE as f64 / longest as f64;
    let side = |s: usize| usize::try_from(py_round(s as f64 * scale).max(1)).unwrap_or(1);
    (side(width), side(height))
}

fn max_mip_count(width: usize, height: usize) -> i64 {
    let longest = width.max(height).max(1);
    i64::from(usize::BITS - longest.leading_zeros())
}

struct TextureEncoder<'a> {
    env: &'a Env,
    out_dir: &'a Path,
    cache: HashMap<(String, i64), Map<String, Value>>,
}

impl TextureEncoder<'_> {
    fn encode_binding(
        &mut self,
        material_file: &Serialized,
        tex_env: &UnityValue,
    ) -> Result<Value> {
        let transform = [
            tex_env.at("m_Scale.x")?.float()?,
            tex_env.at("m_Scale.y")?.float()?,
            tex_env.at("m_Offset.x")?.float()?,
            tex_env.at("m_Offset.y")?.float()?,
        ];
        if tex_env.at("m_Texture.m_PathID")?.int()? == 0 {
            bail!("socket FX texture slot has null Texture2D reference");
        }
        let (tex_file, tex_id) = self.env.deref(material_file, tex_env.at("m_Texture")?)?;
        let key = (tex_file.name.clone(), tex_id);
        let mut entry = if let Some(cached) = self.cache.get(&key) {
            cached.clone()
        } else {
            let tex = tex_file.read(tex_id)?;
            let src_w = usize::try_from(tex.at("m_Width")?.int()?)?;
            let src_h = usize::try_from(tex.at("m_Height")?.int()?)?;
            let target = texture_target_size(src_w, src_h);
            let image = texture_raw(self.env, &tex_file, tex_id, true)?.decode()?;
            let webp = texture_webp(&image.rgba, image.width, image.height, target)?;
            let file = Asset::Texture.write(self.out_dir, &webp)?;
            let settings = tex.at("m_TextureSettings")?;
            let raw_mips = tex.at("m_MipCount")?.int()?.max(1);
            let mip_count = if raw_mips <= 1 {
                1
            } else {
                raw_mips.min(max_mip_count(target.0, target.1))
            };
            let mut built = Map::new();
            built.insert("file".into(), json!(file));
            built.insert("size".into(), json!([target.0, target.1]));
            built.insert("sourceSize".into(), json!([src_w, src_h]));
            built.insert("colorSpace".into(), json!(tex.at("m_ColorSpace")?.int()?));
            built.insert(
                "wrap".into(),
                json!([
                    settings.at("m_WrapU")?.int()?,
                    settings.at("m_WrapV")?.int()?
                ]),
            );
            built.insert("filter".into(), json!(settings.at("m_FilterMode")?.int()?));
            built.insert("mipCount".into(), json!(mip_count));
            built.insert("mipBias".into(), json!(settings.at("m_MipBias")?.float()?));
            built.insert("aniso".into(), json!(settings.at("m_Aniso")?.int()?));
            self.cache.insert(key, built.clone());
            built
        };
        entry.insert("st".into(), json!(transform));
        Ok(Value::Object(entry))
    }
}

fn build_layer(
    encoder: &mut TextureEncoder<'_>,
    material_ref: &ObjectRef,
    sort_order: i64,
    layer_kind: &str,
) -> Result<Value> {
    let (mat_file, mat_id) = material_ref;
    let mat = mat_file.read(*mat_id)?;
    let keywords: Vec<String> = mat
        .at("m_ValidKeywords")?
        .list()?
        .iter()
        .map(|k| k.str().map(str::to_owned))
        .collect::<Result<BTreeSet<_>>>()?
        .into_iter()
        .collect();
    let keyword_set: HashSet<&str> = keywords.iter().map(String::as_str).collect();

    let saved = mat.at("m_SavedProperties")?;
    let mut floats: HashMap<String, f64> = HashMap::new();
    for pair in saved.at("m_Floats")?.list()? {
        floats.insert(
            pair.at("first")?.str()?.to_owned(),
            pair.at("second")?.float()?,
        );
    }
    let mut colors: HashMap<String, [f64; 4]> = HashMap::new();
    for pair in saved.at("m_Colors")?.list()? {
        let c = pair.at("second")?;
        colors.insert(
            pair.at("first")?.str()?.to_owned(),
            [
                c.at("r")?.float()?,
                c.at("g")?.float()?,
                c.at("b")?.float()?,
                c.at("a")?.float()?,
            ],
        );
    }
    let mut tex_envs: HashMap<String, &UnityValue> = HashMap::new();
    for pair in saved.at("m_TexEnvs")?.list()? {
        tex_envs.insert(pair.at("first")?.str()?.to_owned(), pair.at("second")?);
    }

    let src_blend = floats
        .get("_SourceBlendRGB")
        .copied()
        .with_context(|| format!("{layer_kind} material missing _SourceBlendRGB"))?
        .round() as i64;
    let dst_blend = floats
        .get("_DestinationBlendRGB")
        .copied()
        .with_context(|| format!("{layer_kind} material missing _DestinationBlendRGB"))?
        .round() as i64;

    let mut out_colors = Map::new();
    for &key in &COLOR_KEYS {
        let val = colors
            .get(key)
            .copied()
            .with_context(|| format!("{layer_kind} material missing color {key}"))?;
        out_colors.insert(key.into(), json!(val));
    }

    let mut out_values = Map::new();
    for &key in &VALUE_KEYS {
        let val = floats
            .get(key)
            .copied()
            .with_context(|| format!("{layer_kind} material missing float {key}"))?;
        out_values.insert(key.into(), json!(val));
    }

    let mut slots: Vec<(&str, &str)> = match layer_kind {
        "frame" => vec![
            ("_MainTex", "_MainTex"),
            ("_OverlayTexture1", "_OverlayTexture1"),
            ("_OverlayTexture2", "_OverlayTexture2"),
        ],
        "glow" => vec![
            ("_MainTex", "_MainTex"),
            ("_OverlayTexture1", "_OverlayTexture1"),
        ],
        "particles" => {
            let mut s = vec![
                ("_MainTex", "_MainTex"),
                ("_DistortionTexture", DISTORTION_TEX_PROP),
            ];
            if keyword_set.contains("_OVERLAY1_ON") {
                s.push(("_OverlayTexture1", "_OverlayTexture1"));
            }
            if keyword_set.contains("_OVERLAY2_ON") {
                s.push(("_OverlayTexture2", "_OverlayTexture2"));
            }
            s
        }
        other => bail!("unknown socket FX layer kind {other}"),
    };
    let mut out_textures = Map::new();
    for (out_slot, unity_prop) in slots.drain(..) {
        let tex_env = tex_envs
            .get(unity_prop)
            .with_context(|| format!("{layer_kind} material missing texture {unity_prop}"))?;
        out_textures.insert(out_slot.into(), encoder.encode_binding(mat_file, tex_env)?);
    }

    Ok(json!({
        "blend": [src_blend, dst_blend],
        "sortOrder": sort_order,
        "keywords": keywords,
        "colors": out_colors,
        "values": out_values,
        "textures": out_textures,
    }))
}

fn build_size_geometry(frame: &ParticleLayerRef, particles: &ParticleLayerRef) -> Result<Value> {
    let f_init = frame.ps.at("InitialModule")?;
    let frame_w = f_init.at("startSize.scalar")?.float()?;
    let frame_h = if f_init.at("size3D")?.int()? != 0 {
        f_init.at("startSizeY.scalar")?.float()?
    } else {
        frame_w
    };

    let p_init = particles.ps.at("InitialModule")?;
    let rate = particles
        .ps
        .at("EmissionModule.rateOverTime.scalar")?
        .float()?;
    let lifetime = min_max_pair(p_init.at("startLifetime")?)?;
    let size = min_max_pair(p_init.at("startSize")?)?;
    let shape_scale = [
        particles.ps.at("ShapeModule.m_Scale.x")?.float()?,
        particles.ps.at("ShapeModule.m_Scale.y")?.float()?,
    ];
    let tiles = [
        particles.ps.at("UVModule.tilesX")?.int()?,
        particles.ps.at("UVModule.tilesY")?.int()?,
    ];
    let sc = p_init.at("startColor.maxColor")?;
    let start_color = [
        sc.at("r")?.float()?,
        sc.at("g")?.float()?,
        sc.at("b")?.float()?,
        sc.at("a")?.float()?,
    ];
    let gradient = color_gradient(particles.ps.at("ColorModule.gradient.maxGradient")?)?;
    let size_curve = if particles.ps.at("SizeModule.enabled")?.int()? != 0 {
        animation_curve(particles.ps.at("SizeModule.curve")?)?
    } else {
        vec![[0.0, 1.0], [1.0, 1.0]]
    };
    let pivot = [
        particles.psr.at("m_Pivot.x")?.float()?,
        particles.psr.at("m_Pivot.y")?.float()?,
    ];

    let mut particle_obj = Map::new();
    particle_obj.insert("rate".into(), json!(rate));
    particle_obj.insert("lifetime".into(), json!(lifetime));
    particle_obj.insert("size".into(), json!(size));
    particle_obj.insert("shapeScale".into(), json!(shape_scale));
    particle_obj.insert("tiles".into(), json!(tiles));
    particle_obj.insert("startColor".into(), json!(start_color));
    particle_obj.insert("colorGradient".into(), gradient);
    particle_obj.insert("sizeCurve".into(), json!(size_curve));
    particle_obj.insert("pivot".into(), json!(pivot));

    if particles.ps.at("CustomDataModule.enabled")?.int()? != 0 {
        let custom_curve = animation_curve(particles.ps.at("CustomDataModule.vector0_0")?)?;
        particle_obj.insert("custom1X".into(), json!(custom_curve));
    }

    Ok(json!({
        "frameSize": [frame_w, frame_h],
        "particles": particle_obj,
    }))
}

/// Extract `heated` and `chilled` socket FX descriptors and their referenced lossless WebP
/// textures from the Unity bundles under `data_dir`. Returns `Ok(None)` when the socket FX
/// bundles are absent so non-required exports can degrade cleanly.
pub fn extract(data_dir: &Path, out_dir: &Path) -> Result<Option<BTreeMap<String, String>>> {
    let Some(bundle_paths) = locate_bundles(data_dir)? else {
        return Ok(None);
    };
    let mut env = Env::new();
    let mut files = Vec::new();
    for path in &bundle_paths {
        files.extend(env.add(path)?);
    }
    let containers = collect_containers(&env, &files)?;
    let mut encoder = TextureEncoder {
        env: &env,
        out_dir,
        cache: HashMap::new(),
    };
    let mut descriptors = BTreeMap::new();

    for spec in &ATTRIBUTES {
        let mut sizes = Map::new();
        let mut frame_mat: Option<(ObjectRef, i64)> = None;
        let mut glow_mat: Option<(ObjectRef, i64)> = None;
        let mut particle_mat: Option<(ObjectRef, i64)> = None;

        for (size_key, prefab_path) in spec.prefabs {
            let (prefab_file, prefab_id) = containers
                .get(prefab_path)
                .ok_or_else(|| anyhow!("socket FX prefab missing: {prefab_path}"))?;
            let mut children = HashMap::new();
            find_child_game_objects(&env, prefab_file, *prefab_id, &mut children)?;

            let load_child = |child_name: &str| -> Result<ParticleLayerRef> {
                let (cf, cid) = children
                    .get(child_name)
                    .ok_or_else(|| anyhow!("{prefab_path} missing child {child_name}"))?;
                read_particle_layer(&env, cf, *cid, &format!("{prefab_path}/{child_name}"))
            };
            let frame_layer = load_child("Frame_01_PS")?;
            let glow_layer = load_child("Glow_01_PS")?;
            let particle_layer = load_child(spec.particle_child)?;

            let check_same = |slot: &mut Option<(ObjectRef, i64)>,
                              layer: &ParticleLayerRef,
                              label: &str|
             -> Result<()> {
                let order = layer.psr.at("m_SortingOrder")?.int()?;
                let mat_id = (layer.material.0.name.clone(), layer.material.1);
                if let Some((prev, prev_order)) = slot {
                    if (prev.0.name.as_str(), prev.1) != (mat_id.0.as_str(), mat_id.1)
                        || *prev_order != order
                    {
                        bail!(
                            "socket FX {} {label} diverged across sizes ({size_key})",
                            spec.key
                        );
                    }
                } else {
                    *slot = Some(((Rc::clone(&layer.material.0), layer.material.1), order));
                }
                Ok(())
            };
            check_same(&mut frame_mat, &frame_layer, "frame")?;
            check_same(&mut glow_mat, &glow_layer, "glow")?;
            check_same(&mut particle_mat, &particle_layer, "particles")?;

            sizes.insert(
                size_key.into(),
                build_size_geometry(&frame_layer, &particle_layer)?,
            );
        }

        let (frame_ref, frame_order) = frame_mat.context("missing socket FX frame material")?;
        let (glow_ref, glow_order) = glow_mat.context("missing socket FX glow material")?;
        let (particle_ref, particle_order) =
            particle_mat.context("missing socket FX particle material")?;

        let descriptor = json!({
            "version": MATERIAL_VERSION,
            "profile": PROFILE,
            "attribute": spec.key,
            "frame": build_layer(&mut encoder, &frame_ref, frame_order, "frame")?,
            "glow": build_layer(&mut encoder, &glow_ref, glow_order, "glow")?,
            "particles": build_layer(&mut encoder, &particle_ref, particle_order, "particles")?,
            "sizes": sizes,
        });
        // Guarantee extracted descriptors always satisfy the strict validator.
        bindings(&descriptor, spec.key)?;
        let file = Asset::Material.write(out_dir, canonical(&descriptor).as_bytes())?;
        descriptors.insert(spec.key.to_owned(), file);
    }

    Ok(Some(descriptors))
}

fn finite(value: &Value) -> bool {
    value.as_f64().is_some_and(f64::is_finite)
}

fn vector(value: &Value, size: usize) -> bool {
    value
        .as_array()
        .is_some_and(|v| v.len() == size && v.iter().all(finite))
}

fn positive(value: &Value) -> bool {
    value.as_f64().is_some_and(|x| x.is_finite() && x > 0.0)
}

fn int_in(value: &Value, min: i64, max: i64) -> bool {
    value
        .as_f64()
        .is_some_and(|x| x.is_finite() && x.fract() == 0.0 && x >= min as f64 && x <= max as f64)
}

fn positive_int(value: &Value) -> bool {
    value
        .as_f64()
        .is_some_and(|x| x.is_finite() && x.fract() == 0.0 && x >= 1.0)
}

fn positive_int_pair(value: &Value) -> bool {
    value
        .as_array()
        .is_some_and(|v| v.len() == 2 && v.iter().all(positive_int))
}

fn positive_range(value: &Value) -> bool {
    value.as_array().is_some_and(|v| {
        if v.len() != 2 {
            return false;
        }
        match (v[0].as_f64(), v[1].as_f64()) {
            (Some(min), Some(max)) => min.is_finite() && max.is_finite() && min > 0.0 && min <= max,
            _ => false,
        }
    })
}

fn tuple_list(value: &Value, tuple_len: usize) -> bool {
    value
        .as_array()
        .is_some_and(|v| !v.is_empty() && v.iter().all(|item| vector(item, tuple_len)))
}

/// Match the catalog reader's v1 requirements before following any texture references.
fn bindings<'a>(fx: &'a Value, key: &str) -> Result<Vec<&'a str>> {
    if fx["version"] != MATERIAL_VERSION || fx["attribute"] != key || fx["profile"] != PROFILE {
        bail!("invalid socketFx.{key} descriptor header");
    }

    let Some(sizes_obj) = fx["sizes"].as_object() else {
        bail!("invalid socketFx.{key}.sizes");
    };
    if sizes_obj.len() != 3 || !["S", "M", "L"].iter().all(|s| sizes_obj.contains_key(*s)) {
        bail!("invalid socketFx.{key}.sizes keys");
    }
    for size in ["S", "M", "L"] {
        let geometry = &sizes_obj[size];
        let p = &geometry["particles"];
        if !geometry["frameSize"]
            .as_array()
            .is_some_and(|v| v.len() == 2 && v.iter().all(positive))
            || !positive(&p["rate"])
            || !positive_range(&p["lifetime"])
            || !positive_range(&p["size"])
            || !p["shapeScale"]
                .as_array()
                .is_some_and(|v| v.len() == 2 && v.iter().all(positive))
            || !positive_int_pair(&p["tiles"])
            || !vector(&p["startColor"], 4)
            || !tuple_list(&p["colorGradient"]["colors"], 4)
            || !tuple_list(&p["colorGradient"]["alphas"], 2)
            || !tuple_list(&p["sizeCurve"], 2)
            || !vector(&p["pivot"], 2)
            || p.get("custom1X").is_some_and(|curve| !tuple_list(curve, 2))
        {
            bail!("invalid socketFx.{key}.sizes.{size}");
        }
    }

    let mut files = Vec::new();
    for layer in ["frame", "glow", "particles"] {
        let data = &fx[layer];
        let Some(keywords) = data["keywords"]
            .as_array()
            .filter(|v| v.iter().all(Value::is_string))
        else {
            bail!("invalid socketFx.{key}.{layer} keywords");
        };
        let kw_set: HashSet<&str> = keywords.iter().filter_map(Value::as_str).collect();
        if !data["blend"]
            .as_array()
            .is_some_and(|v| v.len() == 2 && v.iter().all(|n| int_in(n, 0, 10)))
            || !int_in(&data["sortOrder"], -32768, 32767)
            || !data["colors"].is_object()
            || !COLOR_KEYS.iter().all(|&k| vector(&data["colors"][k], 4))
            || !data["values"].is_object()
            || !VALUE_KEYS.iter().all(|&k| finite(&data["values"][k]))
        {
            bail!("invalid socketFx.{key}.{layer}");
        }
        if (kw_set.contains("_OVERLAY2BLENDMODE_ERODECHANNELONLY")
            || kw_set.contains("_OVERLAY2BLENDMODE_ERODE"))
            && kw_set.contains("_OVERLAY2_ON")
            && !positive(&data["values"]["_Layer2Feather"])
        {
            bail!("invalid socketFx.{key}.{layer}._Layer2Feather");
        }
        let expected_slots: Vec<&str> = match layer {
            "frame" => vec!["_MainTex", "_OverlayTexture1", "_OverlayTexture2"],
            "glow" => vec!["_MainTex", "_OverlayTexture1"],
            "particles" => {
                let mut s = vec!["_MainTex", "_DistortionTexture"];
                if kw_set.contains("_OVERLAY1_ON") {
                    s.push("_OverlayTexture1");
                }
                if kw_set.contains("_OVERLAY2_ON") {
                    s.push("_OverlayTexture2");
                }
                s
            }
            _ => unreachable!(),
        };
        let Some(textures) = data["textures"].as_object() else {
            bail!("invalid socketFx.{key}.{layer} textures");
        };
        if textures.len() != expected_slots.len()
            || !expected_slots
                .iter()
                .all(|slot| textures.contains_key(*slot))
        {
            bail!("invalid socketFx.{key}.{layer} texture slots");
        }
        for slot in expected_slots {
            let binding = &textures[slot];
            let file = binding["file"]
                .as_str()
                .filter(|f| Asset::Texture.digest(f).is_some())
                .with_context(|| format!("invalid socketFx.{key}.{layer}.{slot} texture"))?;
            if !vector(&binding["st"], 4)
                || !positive_int_pair(&binding["size"])
                || binding
                    .get("sourceSize")
                    .is_some_and(|s| !positive_int_pair(s))
                || !binding["wrap"]
                    .as_array()
                    .is_some_and(|w| w.len() == 2 && w.iter().all(|n| int_in(n, 0, 3)))
                || !int_in(&binding["filter"], 0, 2)
                || !positive_int(&binding["mipCount"])
                || !int_in(&binding["colorSpace"], 0, 1)
                || !["mipBias", "aniso", "anisotropy"]
                    .iter()
                    .all(|&k| binding.get(k).is_none_or(finite))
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

    fn sample_colors() -> Value {
        let mut map = Map::new();
        for &k in &COLOR_KEYS {
            map.insert(k.into(), json!([1.0, 1.0, 1.0, 1.0]));
        }
        Value::Object(map)
    }

    fn sample_values() -> Value {
        let mut map = Map::new();
        for &k in &VALUE_KEYS {
            map.insert(
                k.into(),
                json!(if k == "_Layer2Feather" { 0.4 } else { 0.0 }),
            );
        }
        Value::Object(map)
    }

    fn descriptor(key: &str, file: &str) -> Value {
        let binding = json!({
            "file": file, "st": [1, 1, 0, 0], "wrap": [0, 0], "size": [8, 8],
            "sourceSize": [8, 8], "filter": 1, "mipCount": 1, "mipBias": 0.0,
            "aniso": 1, "colorSpace": 1
        });
        let size = json!({
            "frameSize": [3.8, 3.5],
            "particles": {
                "rate": 5.0,
                "lifetime": [2.0, 2.8],
                "size": [1.0, 2.0],
                "shapeScale": [1.0, 1.0],
                "tiles": [3, 3],
                "startColor": [1.0, 1.0, 1.0, 1.0],
                "colorGradient": {
                    "colors": [[0.0, 1.0, 0.5, 0.0], [1.0, 0.0, 0.0, 0.0]],
                    "alphas": [[0.0, 0.0], [0.5, 1.0], [1.0, 0.0]]
                },
                "sizeCurve": [[0.0, 0.0], [1.0, 1.0]],
                "pivot": [0.0, 0.5]
            }
        });
        json!({
            "version": 1,
            "profile": "layered-master-socket-v1",
            "attribute": key,
            "sizes": { "S": size, "M": size, "L": size },
            "frame": {
                "blend": [1, 10],
                "sortOrder": 0,
                "keywords": ["_OVERLAY1_ON", "_OVERLAY2_ON", "_OVERLAY2BLENDMODE_ERODECHANNELONLY"],
                "colors": sample_colors(),
                "values": sample_values(),
                "textures": {
                    "_MainTex": binding,
                    "_OverlayTexture1": binding,
                    "_OverlayTexture2": binding
                }
            },
            "glow": {
                "blend": [1, 10],
                "sortOrder": 15,
                "keywords": ["_OVERLAY1_ON"],
                "colors": sample_colors(),
                "values": sample_values(),
                "textures": {
                    "_MainTex": binding,
                    "_OverlayTexture1": binding
                }
            },
            "particles": {
                "blend": [5, 10],
                "sortOrder": 0,
                "keywords": ["_BASEDISTORTION_ON"],
                "colors": sample_colors(),
                "values": sample_values(),
                "textures": {
                    "_MainTex": binding,
                    "_DistortionTexture": binding
                }
            }
        })
    }

    #[test]
    fn reject_invalid_socket_geometry_layers_and_samplers() {
        for (pointer, bad) in [
            ("/sizes/S/frameSize", json!([0, 3.5])),
            ("/sizes/M/particles/tiles", json!([1.5, 2])),
            ("/sizes/M/particles/lifetime", json!([3.0, 2.0])),
            ("/sizes/L", Value::Null),
            ("/glow/colors/_Color", json!([1, 2])),
            ("/particles/keywords", json!([1])),
            ("/frame/values/_Layer2Feather", json!(0)),
            ("/frame/blend", json!([1, 99])),
            ("/frame/textures/_OverlayTexture1/st", json!([1])),
            ("/glow/textures/_MainTex/filter", json!(3)),
            (
                "/glow/textures/_MainTex/file",
                json!(["tex-0123456789abcdef0123.webp"]),
            ),
            ("/particles/textures/_MainTex/size", Value::Null),
        ] {
            let mut fx = descriptor("heated", "tex-0123456789abcdef0123.webp");
            *fx.pointer_mut(pointer).unwrap() = bad;
            assert!(bindings(&fx, "heated").is_err(), "{pointer}");
        }
        let mut fx = descriptor("heated", "tex-0123456789abcdef0123.webp");
        fx["glow"]["textures"]["extra"] = json!({});
        assert!(bindings(&fx, "heated").is_err());

        let mut fx = descriptor("heated", "tex-0123456789abcdef0123.webp");
        fx["sizes"]["XL"] = fx["sizes"]["L"].clone();
        assert!(bindings(&fx, "heated").is_err());

        let mut fx = descriptor("heated", "tex-0123456789abcdef0123.webp");
        fx["glow"]["textures"]["_MainTex"]["mipBias"] = Value::Null;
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

    #[test]
    fn extract_returns_none_when_socket_bundles_are_absent() -> Result<()> {
        let data = tempfile::tempdir()?;
        let out = tempfile::tempdir()?;
        assert!(extract(data.path(), out.path())?.is_none());
        Ok(())
    }

    #[test]
    #[ignore]
    fn extract_from_game_data_dir() -> Result<()> {
        let data = PathBuf::from(
            std::env::var("THE_BAZAAR_DATA_DIR")
                .context("set THE_BAZAAR_DATA_DIR to The Bazaar's Data directory")?,
        );
        let out = tempfile::tempdir()?;
        let extracted = extract(&data, out.path())?.context("expected socket bundles")?;
        assert_eq!(extracted.len(), 2);
        let index = json!({ "socketFx": extracted });
        require(&index, out.path(), None)?;
        Ok(())
    }
}

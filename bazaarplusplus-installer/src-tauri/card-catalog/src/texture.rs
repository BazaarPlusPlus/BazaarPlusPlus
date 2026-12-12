//! Texture2D and Sprite pixels as UnityPy's `.image` gives them: RGBA rows, top row first.

use crate::unity::{Env, Serialized, Value};
use anyhow::{anyhow, bail, Result};
use std::collections::HashMap;
use std::rc::Rc;

pub struct Image {
    pub width: usize,
    pub height: usize,
    /// RGBA, 4 bytes per pixel.
    pub rgba: Vec<u8>,
}

/// Packed sprite render-data key: Unity's `Pair<GUID, long>` in `Sprite.m_RenderDataKey`.
pub type RenderDataKey = ([u32; 4], i64);

pub struct AtlasSprite {
    pub texture_file: Rc<Serialized>,
    pub texture_id: i64,
    pub rect: (f64, f64, f64, f64),
    pub settings: i64,
}

/// Maps `Sprite.m_RenderDataKey` → its atlas texture and crop rectangle.
#[derive(Default)]
pub struct SpriteAtlasIndex {
    entries: HashMap<RenderDataKey, AtlasSprite>,
}

fn render_data_key(value: &Value) -> Option<RenderDataKey> {
    let first = value.at("first").ok()?;
    let guid = [
        first.at("data[0]").ok()?.int().ok()? as u32,
        first.at("data[1]").ok()?.int().ok()? as u32,
        first.at("data[2]").ok()?.int().ok()? as u32,
        first.at("data[3]").ok()?.int().ok()? as u32,
    ];
    let second = value.at("second").ok()?.int().ok()?;
    Some((guid, second))
}

impl SpriteAtlasIndex {
    /// Index the named `SpriteAtlas` objects (class 687078895) loaded into `env`.
    pub fn collect(env: &Env, files: &[String], allowed_names: &[&str]) -> Result<Self> {
        let mut entries = HashMap::new();
        for name in files {
            let file = env.file(name)?;
            for &id in file.objects.keys() {
                if file.class_id(id) != Some(687_078_895) {
                    continue;
                }
                let Ok(atlas) = file.read(id) else {
                    continue;
                };
                let atlas_name = atlas.at("m_Name").and_then(Value::str).unwrap_or("");
                if !allowed_names.is_empty() && !allowed_names.contains(&atlas_name) {
                    continue;
                }
                let Ok(pairs) = atlas.at("m_RenderDataMap").and_then(Value::list) else {
                    continue;
                };
                for pair in pairs {
                    let Some(key) = pair.at("first").ok().and_then(render_data_key) else {
                        continue;
                    };
                    let Ok(val) = pair.at("second") else {
                        continue;
                    };
                    let Ok(settings) = val.at("settingsRaw").and_then(Value::int) else {
                        continue;
                    };
                    let Ok((tf, tid)) = val.at("texture").and_then(|t| env.deref(&file, t)) else {
                        continue;
                    };
                    let Ok(r) = val.at("textureRect") else {
                        continue;
                    };
                    let (Ok(x), Ok(y), Ok(w), Ok(h)) = (
                        r.at("x").and_then(Value::float),
                        r.at("y").and_then(Value::float),
                        r.at("width").and_then(Value::float),
                        r.at("height").and_then(Value::float),
                    ) else {
                        continue;
                    };
                    entries.insert(
                        key,
                        AtlasSprite {
                            texture_file: tf,
                            texture_id: tid,
                            rect: (x, y, w, h),
                            settings,
                        },
                    );
                }
            }
        }
        Ok(Self { entries })
    }
}

fn flip_rows(px: &[u8], stride: usize) -> Vec<u8> {
    px.chunks(stride).rev().flatten().copied().collect()
}

fn from_decoder(px: &[u32]) -> Vec<u8> {
    px.iter()
        .flat_map(|p| {
            let [b, g, r, a] = p.to_le_bytes();
            [r, g, b, a]
        })
        .collect()
}

/// A texture's stored pixels, read from its bundle but not decoded yet, so decoding can run
/// on another thread.
pub struct Raw {
    width: usize,
    height: usize,
    format: i64,
    data: Vec<u8>,
    /// Unity's rows are bottom-up; `flip` turns them top-down.
    flip: bool,
    /// A sprite's rectangle (x0, y0, x1, y1), cropped from the unflipped rows and flipped.
    crop: Option<(usize, usize, usize, usize)>,
}

pub fn texture_raw(env: &Env, file: &Serialized, path_id: i64, flip: bool) -> Result<Raw> {
    let t = file.read(path_id)?;
    let width = usize::try_from(t.at("m_Width")?.int()?)?;
    let height = usize::try_from(t.at("m_Height")?.int()?)?;
    let format = t.at("m_TextureFormat")?.int()?;
    let mut data = t.at("image data")?.bytes()?.to_vec();
    if data.is_empty() {
        let s = t.at("m_StreamData")?;
        let offset = u64::try_from(s.at("offset")?.int()?)?;
        let size = usize::try_from(s.at("size")?.int()?)?;
        data = env.stream(s.at("path")?.str()?, offset, size)?;
    }
    Ok(Raw {
        width,
        height,
        format,
        data,
        flip,
        crop: None,
    })
}

impl Raw {
    pub fn decode(&self) -> Result<Image> {
        let image = decode(self.width, self.height, self.format, &self.data)?;
        let Some((x0, y0, x1, y1)) = self.crop else {
            return Ok(if self.flip {
                Image {
                    rgba: flip_rows(&image.rgba, image.width * 4),
                    ..image
                }
            } else {
                image
            });
        };
        let (cw, ch) = (x1 - x0, y1 - y0);
        let mut crop = Vec::with_capacity(cw * ch * 4);
        for row in y0..y1 {
            crop.extend_from_slice(
                &image.rgba[(row * image.width + x0) * 4..(row * image.width + x1) * 4],
            );
        }
        Ok(Image {
            width: cw,
            height: ch,
            rgba: flip_rows(&crop, cw * 4),
        })
    }
}

fn decode(width: usize, height: usize, format: i64, data: &[u8]) -> Result<Image> {
    let n = width * height;
    let need = |bytes: usize| -> Result<&[u8]> {
        data.get(..bytes)
            .ok_or_else(|| anyhow!("texture data shorter than {width}x{height} format {format}"))
    };
    let rgba: Vec<u8> = match format {
        // Alpha8: alpha only.
        1 => need(n)?.iter().flat_map(|&a| [0, 0, 0, a]).collect(),
        3 => need(n * 3)?
            .chunks(3)
            .flat_map(|c| [c[0], c[1], c[2], 255])
            .collect(),
        4 => need(n * 4)?.to_vec(),
        5 => need(n * 4)?
            .chunks(4)
            .flat_map(|c| [c[1], c[2], c[3], c[0]])
            .collect(),
        14 => need(n * 4)?
            .chunks(4)
            .flat_map(|c| [c[2], c[1], c[0], c[3]])
            .collect(),
        // R8 into RGB.
        63 => need(n)?.iter().flat_map(|&r| [r, 0, 0, 255]).collect(),
        10 | 12 | 25 | 26 | 27 | 28 | 29 => {
            let mut px = vec![0u32; n];
            let result = match format {
                10 => texture2ddecoder::decode_bc1(data, width, height, &mut px),
                12 => texture2ddecoder::decode_bc3(data, width, height, &mut px),
                25 => texture2ddecoder::decode_bc7(data, width, height, &mut px),
                26 => texture2ddecoder::decode_bc4(data, width, height, &mut px),
                27 => texture2ddecoder::decode_bc5(data, width, height, &mut px),
                _ => texture2ddecoder::decode_unity_crunch(data, width, height, &mut px),
            };
            result.map_err(|e| anyhow!("decode texture format {format}: {e}"))?;
            let mut out = from_decoder(&px);
            // UnityPy reads BC4 as L and BC5 as RGB: no alpha.
            if matches!(format, 26 | 27) {
                for p in out.chunks_mut(4) {
                    if format == 26 {
                        p[1] = p[0];
                        p[2] = p[0];
                    } else {
                        p[2] = 0;
                    }
                    p[3] = 255;
                }
            }
            out
        }
        other => bail!("unsupported texture format {other}"),
    };
    Ok(Image {
        width,
        height,
        rgba,
    })
}

/// Python's `round()` on a float: halves go to the even neighbour.
pub fn py_round(x: f64) -> i64 {
    let r = x.round();
    #[expect(clippy::cast_possible_truncation, reason = "image coordinates")]
    let r = r as i64;
    if (x - x.trunc()).abs() == 0.5 && r % 2 != 0 {
        r - x.signum() as i64
    } else {
        r
    }
}

/// A plain sprite: its texture cropped to `textureRect`. Atlas, rotated and tight sprites
/// are refused rather than drawn differently from the published set.
pub fn sprite_raw(env: &Env, file: &Serialized, path_id: i64) -> Result<Raw> {
    sprite_raw_with_atlas(env, file, path_id, None)
}

/// Like `sprite_raw`, but resolves atlas-packed sprites when `atlas` is provided.
/// Rotated sprites (`(settingsRaw >> 2) & 0xF != 0`) are still refused.
pub fn sprite_raw_with_atlas(
    env: &Env,
    file: &Serialized,
    path_id: i64,
    atlas: Option<&SpriteAtlasIndex>,
) -> Result<Raw> {
    let s = file.read(path_id)?;
    let atlas_pid = s.at("m_SpriteAtlas.m_PathID")?.int()?;
    let (raw, rect) = if atlas_pid != 0 {
        let Some(index) = atlas else {
            let settings = s.at("m_RD.settingsRaw")?.int()?;
            bail!("sprite needs atlas, rotation or mesh handling (settings {settings})");
        };
        let key = s
            .at("m_RenderDataKey")
            .ok()
            .and_then(render_data_key)
            .ok_or_else(|| anyhow!("packed sprite missing m_RenderDataKey"))?;
        let entry = index
            .entries
            .get(&key)
            .ok_or_else(|| anyhow!("packed sprite not found in indexed SpriteAtlas"))?;
        let rotation = (entry.settings >> 2) & 0xF;
        if rotation != 0 {
            bail!("rotated atlas sprite unsupported (rotation {rotation})");
        }
        (
            texture_raw(env, &entry.texture_file, entry.texture_id, false)?,
            entry.rect,
        )
    } else {
        let rd = s.at("m_RD")?;
        let settings = rd.at("settingsRaw")?.int()?;
        if settings & 0b11 != 0 {
            bail!("sprite needs atlas, rotation or mesh handling (settings {settings})");
        }
        let (tf, tid) = env.deref(file, rd.at("texture")?)?;
        let r = rd.at("textureRect")?;
        let rect = (
            r.at("x")?.float()?,
            r.at("y")?.float()?,
            r.at("width")?.float()?,
            r.at("height")?.float()?,
        );
        (texture_raw(env, &tf, tid, false)?, rect)
    };
    crop_sprite(raw, rect)
}

/// Some TextMesh Pro icons (notably Rage) have a glyph but no standalone Sprite.
pub fn text_icon_raw(env: &Env, file: &Serialized, id: i64, name: &str) -> Result<Raw> {
    let sheet = file.read(id)?;
    let character = sheet
        .at("m_SpriteCharacterTable")?
        .list()?
        .iter()
        .find(|c| c.at("m_Name").and_then(Value::str).ok() == Some(name))
        .ok_or_else(|| anyhow!("no character named {name}"))?;
    let index = character.at("m_GlyphIndex")?.int()?;
    let glyph = sheet
        .at("m_GlyphTable")?
        .list()?
        .iter()
        .find(|g| g.at("m_Index").and_then(Value::int).ok() == Some(index))
        .ok_or_else(|| anyhow!("missing glyph {index} for {name}"))?;
    let rect = glyph.at("m_GlyphRect")?;
    let (tf, tid) = env.deref(file, sheet.at("spriteSheet")?)?;
    crop_sprite(
        texture_raw(env, &tf, tid, false)?,
        (
            rect.at("m_X")?.float()?,
            rect.at("m_Y")?.float()?,
            rect.at("m_Width")?.float()?,
            rect.at("m_Height")?.float()?,
        ),
    )
}

fn crop_sprite(mut raw: Raw, (x, y, w, h): (f64, f64, f64, f64)) -> Result<Raw> {
    let to = |v: f64| usize::try_from(py_round(v)).map_err(|_| anyhow!("negative sprite rect"));
    let (x0, y0, x1, y1) = (to(x)?, to(y)?, to(x + w)?, to(y + h)?);
    if x1 > raw.width || y1 > raw.height || x0 > x1 || y0 > y1 {
        bail!("sprite rect outside its texture");
    }
    raw.crop = Some((x0, y0, x1, y1));
    Ok(raw)
}

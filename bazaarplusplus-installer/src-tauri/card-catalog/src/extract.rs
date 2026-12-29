mod cache;
use crate::addressables;
use crate::encounters::{write_encounters, PreviousEncounters};
use crate::files::{Asset, INDEX_VERSION};
use crate::fx::{Described, MaterialExporter, Prepared};
use crate::json::json_string;
use crate::resample::{resize, resize_rgba, Filter};
use crate::text::{read_game_cards, write_card_text, GameCards, Previous};
use crate::texture::{
    py_round, sprite_raw, sprite_raw_with_atlas, text_icon_raw, texture_raw, Image, Raw,
    SpriteAtlasIndex,
};
use crate::unity::{Env, Serialized};
use crate::webp;
use anyhow::{anyhow, bail, Context, Result};
use cache::ArtCache;
pub use cache::{ArtCacheOptions, ART_CACHE_FILE};
use rusqlite::Connection;
use serde_json::{json, Map, Value as Json};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};
use std::fmt::Write as _;
use std::path::{Path, PathBuf};
use std::rc::Rc;
use std::sync::mpsc::SyncSender;

/// A Large card is 3 board units wide. Keep enough source detail for 2x Retina display sizes.
pub const ITEM_HEIGHT: usize = 768;
pub const SKILL_HEIGHT: usize = 128;
pub const ENCOUNTER_HEIGHT: usize = 256;
pub const STEP_HEIGHT: usize = 128;
pub const HERO_PORTRAIT_SIZE: usize = 192;
pub const HERO_EMBLEM_SIZE: usize = 96;
pub const UI_ICON_SIZE: usize = 64;

const MIN_ITEM_SHARE: f64 = 0.95;
const MIN_SKILL_SHARE: f64 = 0.90;
const MIN_ENCOUNTER_SHARE: f64 = 0.90;
const MIN_HERO_COUNT: usize = 8;
const MIN_ICON_COUNT: usize = 30;
const MIN_CARD_CHROME_COUNT: usize = 39;

const CARD_CHROME_BUNDLE: &str = "cardframes_assets_all.bundle";

// Normalized canvas geometry for 2D item frames (`Card_PreviewFrame_*_TUI`).
// All five tiers share one inner aperture per size; padding to one shared outer canvas lets
// CSS overlay every tier with a single fixed inset and zero per-tier magic numbers.
const ITEM_FRAME_BLEED_X: usize = 21;
const ITEM_FRAME_BLEED_TOP: usize = 38;
const ITEM_FRAME_BLEED_BOTTOM: usize = 52;
const ITEM_FRAME_INNER_HEIGHT: usize = 426;
const ITEM_FRAME_HEIGHT: usize =
    ITEM_FRAME_INNER_HEIGHT + ITEM_FRAME_BLEED_TOP + ITEM_FRAME_BLEED_BOTTOM;
const ITEM_FRAME_SMALL_WIDTH: usize = 206 + ITEM_FRAME_BLEED_X * 2;
const ITEM_FRAME_MEDIUM_WIDTH: usize = 446 + ITEM_FRAME_BLEED_X * 2;
const ITEM_FRAME_LARGE_WIDTH: usize = 688 + ITEM_FRAME_BLEED_X * 2;

// Normalized canvas geometry for 2D skill frames (`Card_PreviewFrame_*_Skill_TUI`).
// All five tiers share a ~300 px circular inner window; centering each tier on 492x492
// before downscaling to 256x256 aligns every tier's inner circle identically.
const SKILL_FRAME_CANVAS: usize = 492;
const SKILL_FRAME_OUTPUT_SIZE: usize = 256;
// All encounter tiers use the same canvas. The interior sprite is registered to it
// in normalized coordinates but authored at a lower resolution (512 x 454).
const ENCOUNTER_FRAME_WIDTH: usize = 729;
const ENCOUNTER_FRAME_HEIGHT: usize = 647;
const ENCOUNTER_MASK_SPRITE: &str = "EncounterFrame_Interior_TUI";
const ENCOUNTER_MASK_KEY: &str = "frame-encounter-mask";
const REWARD_BUNDLE: &str = "rewards_assets_all.bundle";
const REWARD_FRAME_KEY: &str = "frame-reward";
const REWARD_MASK_KEY: &str = "frame-reward-mask";
const REWARD_SIZE: usize = 256;
const AMMO_PIP_OUTPUT_SIZE: usize = 64;
const MULTICAST_OUTPUT_WIDTH: usize = 134;
const MULTICAST_OUTPUT_HEIGHT: usize = 128;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum CardChromeKind {
    ItemFrame { target_w: usize },
    SkillFrame,
    EncounterFrame,
    Native,
    Resize { width: usize, height: usize },
}

/// Canonical card chrome key → (Unity Sprite `m_Name`, normalization mode).
const CARD_CHROME_SPRITES: [(&str, &str, CardChromeKind); 36] = [
    (
        "frame-bronze-encounter",
        "EncounterFrame_Bronze_TUI",
        CardChromeKind::EncounterFrame,
    ),
    (
        "frame-silver-encounter",
        "EncounterFrame_Silver_TUI",
        CardChromeKind::EncounterFrame,
    ),
    (
        "frame-gold-encounter",
        "EncounterFrame_Gold_TUI",
        CardChromeKind::EncounterFrame,
    ),
    (
        "frame-diamond-encounter",
        "EncounterFrame_Diamond_TUI",
        CardChromeKind::EncounterFrame,
    ),
    (
        "frame-legendary-encounter",
        "EncounterFrame_Legendary_TUI",
        CardChromeKind::EncounterFrame,
    ),
    (
        "frame-bronze-1",
        "Card_PreviewFrame_Bronze_Small_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_SMALL_WIDTH,
        },
    ),
    (
        "frame-bronze-2",
        "Card_PreviewFrame_Bronze_Medium_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_MEDIUM_WIDTH,
        },
    ),
    (
        "frame-bronze-3",
        "Card_PreviewFrame_Bronze_Large_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_LARGE_WIDTH,
        },
    ),
    (
        "frame-silver-1",
        "Card_PreviewFrame_Silver_Small_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_SMALL_WIDTH,
        },
    ),
    (
        "frame-silver-2",
        "Card_PreviewFrame_Silver_Medium_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_MEDIUM_WIDTH,
        },
    ),
    (
        "frame-silver-3",
        "Card_PreviewFrame_Silver_Large_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_LARGE_WIDTH,
        },
    ),
    (
        "frame-gold-1",
        "Card_PreviewFrame_Gold_Small_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_SMALL_WIDTH,
        },
    ),
    (
        "frame-gold-2",
        "Card_PreviewFrame_Gold_Medium_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_MEDIUM_WIDTH,
        },
    ),
    (
        "frame-gold-3",
        "Card_PreviewFrame_Gold_Large_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_LARGE_WIDTH,
        },
    ),
    (
        "frame-diamond-1",
        "Card_PreviewFrame_Diamond_Small_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_SMALL_WIDTH,
        },
    ),
    (
        "frame-diamond-2",
        "Card_PreviewFrame_Diamond_Medium_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_MEDIUM_WIDTH,
        },
    ),
    (
        "frame-diamond-3",
        "Card_PreviewFrame_Diamond_Large_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_LARGE_WIDTH,
        },
    ),
    (
        "frame-legendary-1",
        "Card_PreviewFrame_Legendary_Small_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_SMALL_WIDTH,
        },
    ),
    (
        "frame-legendary-2",
        "Card_PreviewFrame_Legendary_Medium_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_MEDIUM_WIDTH,
        },
    ),
    (
        "frame-legendary-3",
        "Card_PreviewFrame_Legendary_Large_TUI",
        CardChromeKind::ItemFrame {
            target_w: ITEM_FRAME_LARGE_WIDTH,
        },
    ),
    (
        "frame-bronze-skill",
        "Card_PreviewFrame_Bronze_Skill_TUI",
        CardChromeKind::SkillFrame,
    ),
    (
        "frame-silver-skill",
        "Card_PreviewFrame_Silver_Skill_TUI",
        CardChromeKind::SkillFrame,
    ),
    (
        "frame-gold-skill",
        "Card_PreviewFrame_Gold_Skill_TUI",
        CardChromeKind::SkillFrame,
    ),
    (
        "frame-diamond-skill",
        "Card_PreviewFrame_Diamond_Skill_TUI",
        CardChromeKind::SkillFrame,
    ),
    (
        "frame-legendary-skill",
        "Card_PreviewFrame_Legendary_Skill_TUI",
        CardChromeKind::SkillFrame,
    ),
    // The game's beveled attribute gems are 126x64.
    (
        "gem-damage",
        "Card_PreviewGem_Damage_TUI",
        CardChromeKind::Native,
    ),
    (
        "gem-burn",
        "Card_PreviewGem_Burn_TUI",
        CardChromeKind::Native,
    ),
    (
        "gem-heal",
        "Card_PreviewGem_Heal_TUI",
        CardChromeKind::Native,
    ),
    (
        "gem-shield",
        "Card_PreviewGem_Shield_TUI",
        CardChromeKind::Native,
    ),
    (
        "gem-poison",
        "Card_PreviewGem_Poison_TUI",
        CardChromeKind::Native,
    ),
    (
        "gem-regen",
        "Card_PreviewGem_Regen_TUI",
        CardChromeKind::Native,
    ),
    (
        "gem-lifesteal",
        "Card_PreviewGem_Lifesteal_TUI",
        CardChromeKind::Native,
    ),
    // The game's ammo bar is a 512x106 9-slice sprite with 62.4 px borders on each side.
    ("ammo-bar", "Ammo_Bar_TUI", CardChromeKind::Native),
    (
        "ammo-pip-glow",
        "Ammo_Pip_Glow_TUI",
        CardChromeKind::Resize {
            width: AMMO_PIP_OUTPUT_SIZE,
            height: AMMO_PIP_OUTPUT_SIZE,
        },
    ),
    (
        "ammo-pip-empty",
        "Ammo_Pip_Empty_TUI",
        CardChromeKind::Resize {
            width: AMMO_PIP_OUTPUT_SIZE,
            height: AMMO_PIP_OUTPUT_SIZE,
        },
    ),
    (
        "multicast-plate",
        "CardFrame_MultiCast_TUI",
        CardChromeKind::Resize {
            width: MULTICAST_OUTPUT_WIDTH,
            height: MULTICAST_OUTPUT_HEIGHT,
        },
    ),
];

const ENCOUNTER_BUNDLES: &[&str] = &[
    "combat_assets_all.bundle",
    "merchant_assets_all.bundle",
    "quest_assets_all.bundle",
    "encounter_assets_all.bundle",
    REWARD_BUNDLE,
    // Merchant portraits and backgrounds shared with the Dooley and Vanessa skins.
    "skin_doo_01_assets_all.bundle",
    "skin_dooley_assets_all.bundle",
    "skin_van_01_assets_all.bundle",
    "skin_vanessa_assets_all.bundle",
];

const HERO_FIXED_BUNDLES: &[&str] = &[
    "heroobjects_assets_all.bundle",
    "defaultlocalgroup_assets_hero_dra.bundle",
    "ui_sprite_atlas_assets_all.bundle",
    "defaultlocalgroup_assets_karnok_icon.bundle",
    "defaultlocalgroup_assets_thedragons_icon.bundle",
    "fonts_assets_all.bundle",
    "clock_assets_all.bundle",
    "ui_gameplay_assets_all.bundle",
    "ranks_assets_all.bundle",
    "defaultlocalgroup_assets_trophy_diamond_tui.bundle",
];

/// Canonical UI/status/keyword icon key → Unity Sprite `m_Name`.
const UI_ICONS: [(&str, &str); 48] = [
    ("ammo", "Ammo"),
    ("burn", "Burn"),
    ("caution", "Caution"),
    ("charge", "Charge"),
    ("coins", "CoinBank"),
    ("reroll", "CoinReroll"),
    ("cooldown", "Cooldown"),
    ("crit", "CritChance"),
    ("gem", "CurrencyGem"),
    ("damage", "Damage"),
    ("destroy", "Destroy"),
    ("flying", "Flying"),
    ("freeze", "Freeze"),
    ("fusion", "Fusion"),
    ("haste", "Haste"),
    ("heal", "Health"),
    ("income", "Income"),
    ("joy", "Joy"),
    ("lifesteal", "Lifesteal"),
    ("health", "MaxHPHeart"),
    ("multicast", "Multicast"),
    ("poison", "Poison"),
    ("rage", "Rage"),
    ("regen", "Regen"),
    ("reload", "Reload"),
    ("repeatable", "Repeatable"),
    ("shield", "Shield"),
    ("slow", "Slowness"),
    ("strength", "Strength"),
    ("tempo", "TempoSpend"),
    ("toughness", "Toughness"),
    ("transform", "Transform"),
    ("upgrade", "Upgrade"),
    ("warning", "Warning"),
    ("stat-health", "Icon_Stat_Health_TUI"),
    ("xp", "Icon_Stat_XP_TUI"),
    ("stat-coins", "Icon_Stat_Coins_TUI"),
    ("prestige", "Icon_Stat_Prestige_TUI"),
    ("prestige-broken", "Icon_Stat_PrestigeBroken_TUI"),
    ("trophy-bronze", "UI_Profile_Trophy_Bronze"),
    ("trophy-silver", "UI_Profile_Trophy_Silver"),
    ("trophy-gold", "UI_Profile_Trophy_Gold"),
    ("trophy-diamond", "Trophy_Diamond_TUI"),
    ("rank-bronze", "Icon_Rank_Bronze_TUI"),
    ("rank-silver", "Icon_Rank_Silver_TUI"),
    ("rank-gold", "Icon_Rank_Gold_TUI"),
    ("rank-diamond", "Icon_Rank_Diamond_TUI"),
    ("rank-legendary", "Icon_Rank_Legendary_TUI"),
];

const HERO_BUTTON_PREFIX: &str =
    "defaultlocalgroup_assets_assets_thebazaar_art_mainmenu_heroselect_hero_button_";

pub struct Inputs<'a> {
    /// The game's `Data` (`TheBazaar_Data`, or `Contents/Resources/Data` on macOS).
    pub data_dir: &'a Path,
    /// An unpacked `GameData.db`.
    pub game_data: &'a Path,
    /// `zh-CN.bytes`.
    pub translations: &'a Path,
    /// The previous `index.json`; its directory holds its Card Text files.
    pub previous: Option<&'a Path>,
    pub out_dir: &'a Path,
    pub buildid: Option<String>,
    pub gamedata_etag: Option<String>,
    pub zh_etag: Option<String>,
    /// Publication refuses a set that resolved too few cards.
    pub publication: bool,
    pub art_cache: Option<ArtCacheOptions<'a>>,
    pub require_fx: bool,
    /// Called with (steps done, total steps) across card art, Enchantment FX and hero export.
    pub progress: Option<&'a dyn Fn(usize, usize)>,
    /// Threads that decode, resize and encode art.
    pub threads: usize,
}

#[derive(Debug, Default)]
pub struct Summary {
    pub items: (usize, usize),
    pub skills: (usize, usize),
    pub encounters: (usize, usize),
    pub steps: (usize, usize),
    pub heroes: usize,
    pub icons: usize,
    pub card_chrome: usize,
    pub files: usize,
    pub names: usize,
    pub fx_items: usize,
    pub fx_materials: usize,
    pub fx_textures: usize,
    pub fx_bytes: u64,
    pub fx_sizes: BTreeMap<String, usize>,
    pub fx_masks: usize,
    pub text: BTreeMap<String, String>,
    pub encounter_files: BTreeMap<String, String>,
}

impl Summary {
    pub fn json(&self) -> String {
        json!({
            "fx": {
                "items": self.fx_items, "materials": self.fx_materials, "textures": self.fx_textures,
                "bytes": self.fx_bytes, "sizes": self.fx_sizes, "masks": self.fx_masks,
            },
            "items": [self.items.0, self.items.1],
            "skills": [self.skills.0, self.skills.1],
            "encounters": [self.encounters.0, self.encounters.1],
            "steps": [self.steps.0, self.steps.1],
            "heroes": self.heroes,
            "icons": self.icons,
            "cardChrome": self.card_chrome,
            "files": self.files,
            "names": self.names,
        })
        .to_string()
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
enum Bucket {
    Item,
    Skill,
    Encounter,
    Step,
}

impl Bucket {
    fn of(kind: &str) -> Self {
        match kind {
            "TCardItem" => Self::Item,
            "TCardSkill" => Self::Skill,
            "TCardEncounterStep" => Self::Step,
            _ => Self::Encounter,
        }
    }
}

#[derive(Clone, Debug, Default, PartialEq, Eq, serde::Deserialize, serde::Serialize)]
struct HeroIcons {
    portrait: Option<String>,
    emblem: Option<String>,
}

fn run_workers<J, R, F>(
    workers: usize,
    produce: impl FnOnce(&SyncSender<J>) -> Result<()>,
    work: F,
) -> Result<Vec<R>>
where
    J: Send,
    R: Send,
    F: Fn(J) -> R + Sync,
{
    let (jobs, queue) = std::sync::mpsc::sync_channel::<J>(workers * 2);
    let queue = std::sync::Mutex::new(queue);
    let (done_tx, done_rx) = std::sync::mpsc::channel::<R>();
    std::thread::scope(|scope| -> Result<()> {
        for _ in 0..workers {
            let (queue, done_tx, work) = (&queue, done_tx.clone(), &work);
            scope.spawn(move || loop {
                let next = queue.lock().ok().and_then(|q| q.recv().ok());
                let Some(job) = next else { break };
                if done_tx.send(work(job)).is_err() {
                    break;
                }
            });
        }
        drop(done_tx);
        let produced = produce(&jobs);
        drop(jobs);
        produced
    })?;
    Ok(done_rx.into_iter().collect())
}

fn aa_bundles(data_dir: &Path, predicate: impl Fn(&str) -> bool) -> Result<Vec<PathBuf>> {
    let aa = data_dir.join("StreamingAssets").join("aa");
    let mut out = Vec::new();
    for entry in std::fs::read_dir(&aa).with_context(|| aa.display().to_string())? {
        let dir = entry?.path();
        if !dir.is_dir() {
            continue;
        }
        for file in std::fs::read_dir(&dir)? {
            let path = file?.path();
            let name = path
                .file_name()
                .map(|n| n.to_string_lossy().into_owned())
                .unwrap_or_default();
            if predicate(&name) {
                out.push(path);
            }
        }
    }
    out.sort();
    Ok(out)
}

fn bundles(data_dir: &Path) -> Result<Vec<PathBuf>> {
    let out = aa_bundles(data_dir, |name| {
        (name.starts_with("card_")
            && name.ends_with("_assets_all.bundle")
            && name != "card_vfx_assets_all.bundle")
            || name == "skills_assets_all.bundle"
            || name == "achievements_assets_all.bundle"
            || name == "defaultlocalgroup_assets_assets_shaders_wip_vanessa_octopus_flat_octopus.png.bundle"
    })?;
    if out.is_empty() {
        bail!("no card or skill bundles under StreamingAssets/aa");
    }
    Ok(out)
}

fn encounter_bundles(data_dir: &Path) -> Result<Vec<PathBuf>> {
    aa_bundles(data_dir, |name| {
        ENCOUNTER_BUNDLES.contains(&name)
            || (name.starts_with("encounter_day") && name.ends_with("_assets_all.bundle"))
    })
}

fn hero_bundles(data_dir: &Path) -> Result<Vec<PathBuf>> {
    aa_bundles(data_dir, |name| {
        HERO_FIXED_BUNDLES.contains(&name)
            || (name.starts_with(HERO_BUTTON_PREFIX) && name.ends_with(".png.bundle"))
    })
}

fn card_chrome_bundles(data_dir: &Path) -> Result<Vec<PathBuf>> {
    aa_bundles(data_dir, |name| name == CARD_CHROME_BUNDLE)
}

type Object = (Rc<Serialized>, i64, i32);

/// Each loaded bundle's container: asset path → object; a Sprite wins over its Texture2D,
/// and entries whose external bundle is not loaded are skipped.
fn containers(env: &Env, files: &[String], objects: &mut HashMap<String, Object>) -> Result<()> {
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
                let class = target.class_id(pid).unwrap_or(-1);
                let replace = match objects.get(&path) {
                    None => true,
                    Some((_, _, existing)) => class == 213 && *existing == 28,
                };
                if replace {
                    objects.insert(path, (target, pid, class));
                }
            }
        }
    }
    Ok(())
}

fn art_webp(image: &Image, height: usize, alpha: bool) -> Result<Vec<u8>> {
    let height = height.min(image.height);
    let width =
        usize::try_from(py_round(image.width as f64 * height as f64 / image.height as f64).max(1))?;
    let pixels = if alpha {
        resize_rgba(
            &image.rgba,
            image.width,
            image.height,
            width,
            height,
            Filter::Lanczos,
        )
    } else {
        // Pillow resizes RGB, so alpha plays no part.
        let rgb: Vec<u8> = image
            .rgba
            .chunks(4)
            .flat_map(|p| [p[0], p[1], p[2]])
            .collect();
        resize(
            &rgb,
            image.width,
            image.height,
            3,
            width,
            height,
            Filter::Lanczos,
        )
        .chunks(3)
        .flat_map(|p| [p[0], p[1], p[2], 255])
        .collect()
    };
    encode_art_webp(&pixels, width, height, alpha)
}

fn encode_art_webp(rgba: &[u8], width: usize, height: usize, alpha: bool) -> Result<Vec<u8>> {
    // Higher quality preserves fine card illustration detail at Retina sizes.
    webp::encode(
        rgba,
        width,
        height,
        alpha,
        &webp::Options {
            lossless: false,
            quality: 88.0,
            method: 4,
            exact: false,
        },
    )
}

fn encode_webp(rgba: &[u8], width: usize, height: usize, alpha: bool) -> Result<Vec<u8>> {
    // method 6 takes ~1 s per RGBA image for a 2 % smaller file.
    webp::encode(
        rgba,
        width,
        height,
        alpha,
        &webp::Options {
            lossless: false,
            quality: 80.0,
            method: 4,
            exact: false,
        },
    )
}

fn encode_chrome_webp(rgba: &[u8], width: usize, height: usize) -> Result<Vec<u8>> {
    webp::encode(
        rgba,
        width,
        height,
        true,
        &webp::Options {
            lossless: false,
            quality: 90.0,
            method: 4,
            exact: false,
        },
    )
}

/// Blit an RGBA image onto a transparent `dst_w x dst_h` canvas at signed offset `(dx, dy)`,
/// clamping safely when the source extends past any edge.
fn blit_rgba_signed(src: &Image, dst_w: usize, dst_h: usize, dx: isize, dy: isize) -> Vec<u8> {
    let mut canvas = vec![0u8; dst_w * dst_h * 4];
    let src_w = src.width as isize;
    let src_h = src.height as isize;
    let dst_w_i = dst_w as isize;
    let dst_h_i = dst_h as isize;

    let x0 = dx.max(0);
    let y0 = dy.max(0);
    let x1 = (dx + src_w).min(dst_w_i);
    let y1 = (dy + src_h).min(dst_h_i);
    if x0 >= x1 || y0 >= y1 {
        return canvas;
    }

    let copy_w = (x1 - x0) as usize;
    let sx0 = (x0 - dx) as usize;
    let dx0 = x0 as usize;
    for dst_y in y0..y1 {
        let src_y = (dst_y - dy) as usize;
        let src_off = (src_y * src.width + sx0) * 4;
        let dst_off = (dst_y as usize * dst_w + dx0) * 4;
        canvas[dst_off..dst_off + copy_w * 4]
            .copy_from_slice(&src.rgba[src_off..src_off + copy_w * 4]);
    }
    canvas
}

fn alpha_at(image: &Image, x: usize, y: usize) -> u8 {
    image.rgba[(y * image.width + x) * 4 + 3]
}

/// Align a 2D item frame onto `(target_w x ITEM_FRAME_HEIGHT)` so its inner transparent window
/// always starts at `(ITEM_FRAME_BLEED_X, ITEM_FRAME_BLEED_TOP)`.
fn normalize_item_frame(image: &Image, target_w: usize) -> (Vec<u8>, usize, usize) {
    let (w, h) = (image.width, image.height);
    let fallback = || {
        let dx = (target_w as isize - w as isize) / 2;
        let dy = (ITEM_FRAME_HEIGHT as isize - h as isize) / 2;
        (
            blit_rgba_signed(image, target_w, ITEM_FRAME_HEIGHT, dx, dy),
            target_w,
            ITEM_FRAME_HEIGHT,
        )
    };
    if w < 16 || h < 16 {
        return fallback();
    }
    let cx = w / 2;
    let cy = h / 2;
    if alpha_at(image, cx, cy) >= 128 {
        return fallback();
    }
    let mut left = cx;
    while left > 0 && alpha_at(image, left, cy) < 128 {
        left -= 1;
    }
    let mut right = cx;
    while right + 1 < w && alpha_at(image, right, cy) < 128 {
        right += 1;
    }
    let il = left + 1;
    let ir = right.saturating_sub(1);
    if il >= ir {
        return fallback();
    }
    // Scan vertically away from the center top/bottom ornaments.
    let sx = (il + cx) / 2;
    let mut top = cy;
    while top > 0 && alpha_at(image, sx, top) < 128 {
        top -= 1;
    }
    let mut bottom = cy;
    while bottom + 1 < h && alpha_at(image, sx, bottom) < 128 {
        bottom += 1;
    }
    let it = top + 1;
    let ib = bottom.saturating_sub(1);
    let inner_w = ir.saturating_sub(il) + 1;
    let inner_h = ib.saturating_sub(it) + 1;
    if it >= ib || inner_w * 2 < w || inner_h * 2 < h {
        return fallback();
    }
    let dx = ITEM_FRAME_BLEED_X as isize - il as isize;
    let dy = ITEM_FRAME_BLEED_TOP as isize - it as isize;
    (
        blit_rgba_signed(image, target_w, ITEM_FRAME_HEIGHT, dx, dy),
        target_w,
        ITEM_FRAME_HEIGHT,
    )
}

/// Center a 2D skill frame's inner circular aperture on `SKILL_FRAME_CANVAS` and downscale
/// to `SKILL_FRAME_OUTPUT_SIZE` so every tier shares an identical inner circle diameter and center.
fn normalize_skill_frame(image: &Image) -> (Vec<u8>, usize, usize) {
    let (w, h) = (image.width, image.height);
    let center = |cx: isize, cy: isize| {
        let half = (SKILL_FRAME_CANVAS / 2) as isize;
        let padded = blit_rgba_signed(
            image,
            SKILL_FRAME_CANVAS,
            SKILL_FRAME_CANVAS,
            half - cx,
            half - cy,
        );
        let scaled = resize_rgba(
            &padded,
            SKILL_FRAME_CANVAS,
            SKILL_FRAME_CANVAS,
            SKILL_FRAME_OUTPUT_SIZE,
            SKILL_FRAME_OUTPUT_SIZE,
            Filter::Lanczos,
        );
        (scaled, SKILL_FRAME_OUTPUT_SIZE, SKILL_FRAME_OUTPUT_SIZE)
    };
    if w < 16 || h < 16 || alpha_at(image, w / 2, h / 2) >= 128 {
        return center((w / 2) as isize, (h / 2) as isize);
    }
    let cx = w / 2;
    let cy = h / 2;
    let mut left = cx;
    while left > 0 && alpha_at(image, left, cy) < 128 {
        left -= 1;
    }
    let mut right = cx;
    while right + 1 < w && alpha_at(image, right, cy) < 128 {
        right += 1;
    }
    let mid_x = (left + right) / 2;
    let mut top = cy;
    while top > 0 && alpha_at(image, mid_x, top) < 128 {
        top -= 1;
    }
    let mut bottom = cy;
    while bottom + 1 < h && alpha_at(image, mid_x, bottom) < 128 {
        bottom += 1;
    }
    let mid_y = (top + bottom) / 2;
    let mut left2 = mid_x;
    while left2 > 0 && alpha_at(image, left2, mid_y) < 128 {
        left2 -= 1;
    }
    let mut right2 = mid_x;
    while right2 + 1 < w && alpha_at(image, right2, mid_y) < 128 {
        right2 += 1;
    }
    let diam_x = right2.saturating_sub(left2);
    let diam_y = bottom.saturating_sub(top);
    let min_side = w.min(h);
    if diam_x * 10 < min_side * 3 || diam_y * 10 < min_side * 3 {
        return center((w / 2) as isize, (h / 2) as isize);
    }
    center(
        ((left2 + right2) / 2) as isize,
        ((top + bottom) / 2) as isize,
    )
}

// The standalone encounter textures include registration padding. Unity's
// textureRect trims different margins from each tier and from the mask.
fn encounter_texture(env: &Env, file: &Serialized, pid: i64) -> Result<Raw> {
    let sprite = file.read(pid)?;
    let (texture, id) = env.deref(file, sprite.at("m_RD.texture")?)?;
    texture_raw(env, &texture, id, true)
}

fn normalize_encounter_mask(image: &Image) -> Image {
    let (width, height) = (ENCOUNTER_FRAME_WIDTH, ENCOUNTER_FRAME_HEIGHT);
    let mut rgba = resize_rgba(
        &image.rgba,
        image.width,
        image.height,
        width,
        height,
        Filter::Lanczos,
    );
    // Remove compression speckles in the solid interior before cutting the frames.
    for pixel in rgba.as_chunks_mut::<4>().0 {
        pixel[3] = if pixel[3] >= 128 { 255 } else { 0 };
    }
    Image {
        width,
        height,
        rgba,
    }
}

fn hollow_encounter_frame(frame: &mut Image, mask: &Image) -> Result<()> {
    let (w, h) = (mask.width, mask.height);
    if (frame.width, frame.height) != (w, h) {
        bail!("unexpected encounter frame dimensions");
    }
    // Leave a two-pixel overlap under the bevel. Complementary alpha edges alone
    // show a seam when the browser downsamples the two layers independently.
    for y in 2..h - 2 {
        for x in 2..w - 2 {
            if [(x, y), (x - 2, y), (x + 2, y), (x, y - 2), (x, y + 2)]
                .into_iter()
                .all(|(i, j)| alpha_at(mask, i, j) != 0)
            {
                frame.rgba[(y * w + x) * 4 + 3] = 0;
            }
        }
    }
    Ok(())
}

// ParentReward_Silver_PV draws a particle bubble. FX_Icon_M multiplies the art by
// FX_CircleDdeform_02_2. Its half-alpha diameter is 80% of the texture. Register
// that circle to the bright ring of FX_Circle_13 (~94%), keeping the soft edge.
fn normalize_reward_texture(image: &Image, mask: bool) -> Result<Vec<u8>> {
    let side = image.width;
    if side != image.height || side < 16 {
        bail!("unexpected reward texture dimensions");
    }
    let inset = if mask { side * 19 / 256 } else { 0 };
    let crop = side - 2 * inset;
    let mut pixels = blit_rgba_signed(image, crop, crop, -(inset as isize), -(inset as isize));
    // These are intensity maps. Keep intensity in alpha only for CSS compositing.
    for pixel in pixels.as_chunks_mut::<4>().0 {
        pixel[..3].fill(255);
    }
    Ok(resize_rgba(
        &pixels,
        crop,
        crop,
        REWARD_SIZE,
        REWARD_SIZE,
        Filter::Lanczos,
    ))
}

fn reward_chrome(
    env: &Env,
    files: &[String],
    out: &Path,
    chrome: &mut BTreeMap<String, String>,
) -> Result<()> {
    for name in files {
        let file = env.file(name)?;
        for &pid in file
            .objects
            .keys()
            .filter(|&&id| file.class_id(id) == Some(21))
        {
            let material = file.read(pid)?;
            // Follow material references: textures_fx contains two different FX_Circle_13s.
            let (key, slot) = match material.at("m_Name")?.str()? {
                "FX_Icon_M" => (REWARD_MASK_KEY, "_OverlayTexture1"),
                "FX_BubbleCircleAll_M" => (REWARD_FRAME_KEY, "_MainTex"),
                _ => continue,
            };
            let textures = material.at("m_SavedProperties.m_TexEnvs")?.list()?;
            let Some(texture) = textures
                .iter()
                .find(|t| t.at("first").and_then(|v| v.str()).ok() == Some(slot))
            else {
                continue;
            };
            let Some(raw) = decode_pptr_raw(env, &file, texture.at("second.m_Texture")?)? else {
                continue;
            };
            let pixels = normalize_reward_texture(&raw.decode()?, key == REWARD_MASK_KEY)?;
            let data = encode_chrome_webp(&pixels, REWARD_SIZE, REWARD_SIZE)?;
            chrome.insert(key.to_owned(), Asset::Art.write(out, &data)?);
        }
    }
    Ok(())
}

fn encode_card_chrome(
    image: &mut Image,
    kind: CardChromeKind,
    encounter_mask: Option<&Image>,
) -> Result<Vec<u8>> {
    match kind {
        CardChromeKind::ItemFrame { target_w } => {
            let (px, w, h) = normalize_item_frame(image, target_w);
            encode_chrome_webp(&px, w, h)
        }
        CardChromeKind::SkillFrame => {
            let (px, w, h) = normalize_skill_frame(image);
            encode_chrome_webp(&px, w, h)
        }
        CardChromeKind::EncounterFrame => {
            hollow_encounter_frame(image, encounter_mask.context("missing encounter mask")?)?;
            encode_chrome_webp(&image.rgba, image.width, image.height)
        }
        CardChromeKind::Native => encode_chrome_webp(&image.rgba, image.width, image.height),
        CardChromeKind::Resize { width, height } => {
            let px = resize_rgba(
                &image.rgba,
                image.width,
                image.height,
                width,
                height,
                Filter::Lanczos,
            );
            encode_chrome_webp(&px, width, height)
        }
    }
}

fn fit_rgba(image: &Image, size: usize) -> (Vec<u8>, usize, usize) {
    let scale =
        (size as f64 / image.width.max(1) as f64).min(size as f64 / image.height.max(1) as f64);
    let out_w = (py_round(image.width as f64 * scale).max(1) as usize).min(size);
    let out_h = (py_round(image.height as f64 * scale).max(1) as usize).min(size);
    let scaled = resize_rgba(
        &image.rgba,
        image.width,
        image.height,
        out_w,
        out_h,
        Filter::Lanczos,
    );
    (scaled, out_w, out_h)
}

/// Center-fit an image into a transparent `size x size` square preserving aspect ratio.
fn fit_square_rgba(image: &Image, size: usize) -> Vec<u8> {
    let (scaled, out_w, out_h) = fit_rgba(image, size);
    if out_w == size && out_h == size {
        return scaled;
    }
    let mut canvas = vec![0u8; size * size * 4];
    let ox = (size - out_w) / 2;
    let oy = (size - out_h) / 2;
    for y in 0..out_h {
        let src = y * out_w * 4;
        let dst = ((oy + y) * size + ox) * 4;
        canvas[dst..dst + out_w * 4].copy_from_slice(&scaled[src..src + out_w * 4]);
    }
    canvas
}

#[derive(Clone, serde::Deserialize, serde::Serialize)]
struct EncounterArt {
    background: String,
    portrait: String,
    full_bleed: bool,
}

/// Detect encounter portraits cropped by hard vertical frame edges on both sides.
/// Some portraits carry 1px sprite padding or a protruding limb past the crop rail,
/// so we check the outer 10% margin on each side for a contiguous vertical alpha cliff
/// spanning at least 15% of the image height.
fn portrait_is_full_bleed(rgba: &[u8], width: usize, height: usize) -> bool {
    const ALPHA_THRESHOLD: u8 = 16;
    const MARGIN_PERCENT: usize = 10;
    const MIN_RUN_PERCENT: usize = 15;
    if width == 0 || height == 0 {
        return false;
    }
    let alpha = |x: usize, y: usize| rgba[(y * width + x) * 4 + 3];
    let has_hard_edge = |xs: std::ops::Range<usize>, outside_left: bool| {
        for x in xs {
            let mut run = 0usize;
            for y in 0..height {
                let opaque = alpha(x, y) > ALPHA_THRESHOLD;
                let outside = if outside_left {
                    x == 0 || alpha(x - 1, y) <= ALPHA_THRESHOLD
                } else {
                    x + 1 == width || alpha(x + 1, y) <= ALPHA_THRESHOLD
                };
                if opaque && outside {
                    run += 1;
                    if run * 100 >= height * MIN_RUN_PERCENT {
                        return true;
                    }
                } else {
                    run = 0;
                }
            }
        }
        false
    };
    let margin = (width * MARGIN_PERCENT / 100).max(1);
    has_hard_edge(0..margin, true) && has_hard_edge((width - margin)..width, false)
}

fn encounter_layers(out: &Path, bg: &Image, fg: &Image) -> Result<EncounterArt> {
    let size = ENCOUNTER_HEIGHT;
    let bg = encode_webp(&cover_square_rgb(bg, size), size, size, false)?;
    let (rgba, width, height) = fit_rgba(fg, size);
    let full_bleed = portrait_is_full_bleed(&rgba, width, height);
    let fg = encode_webp(&rgba, width, height, true)?;
    Ok(EncounterArt {
        background: Asset::Art.write(out, &bg)?,
        portrait: Asset::Art.write(out, &fg)?,
        full_bleed,
    })
}

/// Center-crop or resize an opaque background to `size x size`, returning RGBA (alpha = 255).
fn cover_square_rgb(image: &Image, size: usize) -> Vec<u8> {
    let rgb: Vec<u8> = image
        .rgba
        .chunks(4)
        .flat_map(|p| [p[0], p[1], p[2]])
        .collect();
    let scale =
        (size as f64 / image.width.max(1) as f64).max(size as f64 / image.height.max(1) as f64);
    let out_w = (py_round(image.width as f64 * scale).max(size as i64)) as usize;
    let out_h = (py_round(image.height as f64 * scale).max(size as i64)) as usize;
    let scaled = resize(
        &rgb,
        image.width,
        image.height,
        3,
        out_w,
        out_h,
        Filter::Lanczos,
    );
    let ox = (out_w - size) / 2;
    let oy = (out_h - size) / 2;
    let mut out = Vec::with_capacity(size * size * 4);
    for y in 0..size {
        for x in 0..size {
            let i = ((oy + y) * out_w + (ox + x)) * 3;
            out.extend_from_slice(&[scaled[i], scaled[i + 1], scaled[i + 2], 255]);
        }
    }
    out
}

/// Alpha-composite a portrait (bottom-center aligned, preserving aspect ratio) over a
/// square opaque background.
fn composite_encounter(
    portrait: Option<&Image>,
    background: Option<&Image>,
    size: usize,
) -> Result<Vec<u8>> {
    match (portrait, background) {
        (Some(fg), Some(bg)) => {
            let mut canvas = cover_square_rgb(bg, size);
            let scale =
                (size as f64 / fg.width.max(1) as f64).min(size as f64 / fg.height.max(1) as f64);
            let out_w = (py_round(fg.width as f64 * scale).max(1) as usize).min(size);
            let out_h = (py_round(fg.height as f64 * scale).max(1) as usize).min(size);
            let scaled = resize_rgba(&fg.rgba, fg.width, fg.height, out_w, out_h, Filter::Lanczos);
            let ox = (size - out_w) / 2;
            let oy = size - out_h;
            for y in 0..out_h {
                for x in 0..out_w {
                    let si = (y * out_w + x) * 4;
                    let a = u32::from(scaled[si + 3]);
                    if a == 0 {
                        continue;
                    }
                    let di = ((oy + y) * size + (ox + x)) * 4;
                    let inv = 255 - a;
                    for c in 0..3 {
                        let blended =
                            (u32::from(scaled[si + c]) * a + u32::from(canvas[di + c]) * inv + 127)
                                / 255;
                        canvas[di + c] = blended as u8;
                    }
                    canvas[di + 3] = 255;
                }
            }
            encode_webp(&canvas, size, size, false)
        }
        (None, Some(bg)) => {
            let canvas = cover_square_rgb(bg, size);
            encode_webp(&canvas, size, size, false)
        }
        (Some(fg), None) => {
            let canvas = fit_square_rgba(fg, size);
            encode_webp(&canvas, size, size, true)
        }
        (None, None) => bail!("encounter has neither portrait nor background"),
    }
}

const HERO_CODES: [(&str, &str); 8] = [
    ("Dooley", "DOO"),
    ("Jules", "JUL"),
    ("Karnok", "KAR"),
    ("Mak", "MAK"),
    ("Pygmalien", "PYG"),
    ("Stelle", "STE"),
    ("TheDragons", "DRA"),
    ("Vanessa", "VAN"),
];

fn canonical_hero_name(raw: &str) -> Option<&'static str> {
    let raw = raw.trim();
    if raw.eq_ignore_ascii_case("the dragons") || raw.eq_ignore_ascii_case("hero8") {
        return Some("TheDragons");
    }
    HERO_CODES
        .iter()
        .find(|(name, code)| raw.eq_ignore_ascii_case(name) || raw.eq_ignore_ascii_case(code))
        .map(|&(name, _)| name)
}

fn hero_code(canonical: &str) -> Option<&'static str> {
    HERO_CODES
        .iter()
        .find(|(name, _)| *name == canonical)
        .map(|&(_, code)| code)
}

fn strip_suffix(p: &str) -> String {
    match p.rfind('[') {
        Some(i) if p.ends_with(']') => p[..i].to_owned(),
        _ => p.to_owned(),
    }
}

fn decode_pptr_raw(
    env: &Env,
    file: &Serialized,
    pptr: &crate::unity::Value,
) -> Result<Option<Raw>> {
    let pid = pptr.at("m_PathID")?.int()?;
    if pid == 0 {
        return Ok(None);
    }
    let Ok((tf, tid)) = env.deref(file, pptr) else {
        return Ok(None);
    };
    let raw = match tf.class_id(tid).unwrap_or(-1) {
        28 => texture_raw(env, &tf, tid, true)?,
        213 => sprite_raw(env, &tf, tid)?,
        other => bail!("unexpected encounter texture class {other}"),
    };
    Ok(Some(raw))
}

fn load_previous_index(path: &Path) -> Result<Json> {
    let text =
        std::fs::read_to_string(path).with_context(|| format!("cannot read {}", path.display()))?;
    serde_json::from_str(&text).with_context(|| format!("cannot parse {}", path.display()))
}

pub fn extract(inputs: &Inputs<'_>) -> Result<Summary> {
    std::fs::create_dir_all(inputs.out_dir).with_context(|| {
        format!(
            "cannot create catalog output directory {}",
            inputs.out_dir.display()
        )
    })?;

    let previous: Option<Json> =
        inputs
            .previous
            .filter(|p| p.exists())
            .and_then(|path| match load_previous_index(path) {
                Ok(value) => Some(value),
                Err(error) => {
                    eprintln!("ignoring unreadable previous index.json: {error:#}");
                    None
                }
            });
    let db =
        Connection::open_with_flags(inputs.game_data, rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY)
            .with_context(|| inputs.game_data.display().to_string())?;
    let rows = read_game_cards(&db)?;
    let text = {
        let prior = match (&previous, inputs.previous) {
            (Some(p), Some(path)) => p["text"].as_object().map(|text| Previous {
                dir: path.parent().unwrap_or(Path::new(".")),
                text,
            }),
            _ => None,
        };
        write_card_text(
            &db,
            &rows,
            inputs.translations,
            prior.as_ref(),
            inputs.out_dir,
            !inputs.publication && inputs.art_cache.is_some() && inputs.threads > 1,
        )?
    };
    let encounter_files = {
        let prior = match (&previous, inputs.previous) {
            (Some(p), Some(path)) => {
                p["encounters"]
                    .as_object()
                    .map(|encounters| PreviousEncounters {
                        dir: path.parent().unwrap_or(Path::new(".")),
                        encounters,
                    })
            }
            _ => None,
        };
        write_encounters(
            &db,
            &rows,
            inputs.translations,
            prior.as_ref(),
            inputs.out_dir,
        )?
    };

    let workers = inputs.threads.max(1);
    let out_dir = inputs.out_dir;

    let item_count = rows
        .cards
        .iter()
        .filter(|(_, kind, _)| kind == "TCardItem")
        .count();
    let total_steps = rows.cards.len() + item_count + MIN_HERO_COUNT;
    let progress_done = std::cell::Cell::new(0usize);
    let tick = |delta: usize| {
        let next = progress_done.get().saturating_add(delta);
        progress_done.set(next);
        if let Some(progress) = inputs.progress {
            progress(next.min(total_steps), total_steps);
        }
    };

    let mut cache = ArtCache::load(inputs);
    let static_needed = cache.heroes.is_empty();
    let mut pending = HashSet::new();
    let mut card_arts: Vec<(&String, Bucket, &String)> = Vec::new();
    let (mut items, mut skills, mut encounters, mut steps_count) = (
        (0usize, 0usize),
        (0usize, 0usize),
        (0usize, 0usize),
        (0usize, 0usize),
    );

    for (template_id, kind, art_key) in &rows.cards {
        let Some(art_key) = art_key.as_ref().filter(|k| !k.is_empty()) else {
            continue;
        };
        let bucket = Bucket::of(kind);
        match bucket {
            Bucket::Item => items.1 += 1,
            Bucket::Skill => skills.1 += 1,
            Bucket::Encounter => encounters.1 += 1,
            Bucket::Step => steps_count.1 += 1,
        }
        if cache.needs_work(bucket, art_key) {
            pending.insert((bucket, art_key.clone()));
        }
        card_arts.push((template_id, bucket, art_key));
    }

    let full = cache.cards_by_art.is_empty() && static_needed;
    let needs_bundles = static_needed || !pending.is_empty();
    let paths = if needs_bundles {
        let catalog_bin = inputs.data_dir.join("StreamingAssets/aa/catalog.bin");
        let catalog_bytes = std::fs::read(&catalog_bin).with_context(|| {
            format!("cannot read Addressables catalog {}", catalog_bin.display())
        })?;
        let requested = pending
            .iter()
            .filter(|_| !full)
            .map(|(_, key)| key.as_str())
            .collect();
        addressables::paths(&catalog_bytes, &requested).with_context(|| {
            format!(
                "cannot parse Addressables catalog {}",
                catalog_bin.display()
            )
        })?
    } else {
        addressables::Locations::default()
    };
    let ArtCache {
        cards_by_art: files_by_art,
        fx_by_art,
        layers_by_art,
        heroes,
        icons,
        card_chrome,
        ..
    } = &mut cache;
    if full
        || pending
            .iter()
            .any(|(bucket, _)| *bucket != Bucket::Encounter)
    {
        let mut bundle_paths = bundles(inputs.data_dir)?;
        let bundle_dir = bundle_paths[0]
            .parent()
            .context("missing bundle directory")?
            .to_owned();
        if !full {
            paths.select(
                &mut bundle_paths,
                pending
                    .iter()
                    .filter(|(bucket, _)| *bucket != Bucket::Encounter)
                    .map(|(_, art)| art.as_str()),
                None,
            );
        }
        let mut env = Env::new();
        let mut files = Vec::new();
        for path in &bundle_paths {
            files.extend(env.add(path)?);
        }
        let mut objects = HashMap::new();
        containers(&env, &files, &mut objects)?;
        let needs_fx = full || pending.iter().any(|(bucket, _)| *bucket == Bucket::Item);
        let exporter = needs_fx
            .then(|| -> Result<MaterialExporter> {
                let mut extra = Vec::new();
                for name in ["shaders_cards", "textures_fx"] {
                    let bundle = bundle_dir.join(format!("{name}_assets_all.bundle"));
                    if !bundle.is_file() {
                        bail!("{name}_assets_all.bundle not found");
                    }
                    extra.extend(env.add(&bundle)?);
                }
                containers(&env, &extra, &mut objects)?;
                let (file, id, _) = objects
                    .iter()
                    .find(|(p, _)| p.ends_with("/PremiumCard.shader"))
                    .map(|(_, o)| o.clone())
                    .ok_or_else(|| anyhow!("PremiumCard.shader not found"))?;
                MaterialExporter::new(&file, id, out_dir)
            })
            .and_then(|result| {
                result
                    .map_err(|error| eprintln!("Enchantment FX unavailable: {error:#}"))
                    .ok()
            });

        let asset = |key: &str| {
            paths
                .get(key)
                .and_then(|p| objects.get(&strip_suffix(p)))
                .cloned()
        };

        struct Job {
            key: (Bucket, String),
            raw: Raw,
            height: usize,
            alpha: bool,
            square: bool,
        }

        let mut queued: HashSet<(Bucket, String)> = HashSet::new();
        let mut materials_by_art: Vec<(String, Rc<Serialized>, i64, crate::unity::Value)> =
            Vec::new();

        let art_results = run_workers(
            workers,
            |jobs| {
                for (template_id, kind, art_key) in &rows.cards {
                    let bucket = Bucket::of(kind);
                    if bucket == Bucket::Encounter {
                        continue;
                    }
                    if matches!(bucket, Bucket::Item | Bucket::Skill) {
                        tick(1);
                    }
                    let Some(art_key) = art_key.as_ref().filter(|k| !k.is_empty()) else {
                        continue;
                    };
                    let dedup = (bucket, art_key.clone());
                    if !pending.contains(&dedup) || queued.contains(&dedup) {
                        continue;
                    }
                    let attempt = (|| -> Result<Option<Job>> {
                        let Some((file, pid, class)) = asset(art_key) else {
                            return Ok(None);
                        };
                        if bucket == Bucket::Item {
                            if class != 114 {
                                return Ok(None);
                            }
                            let card_data = file.read(pid)?;
                            let guid = card_data
                                .get("cardMaterialReference")
                                .and_then(|r| r.get("m_AssetGUID"))
                                .and_then(|g| g.str().ok())
                                .unwrap_or("");
                            let Some((material_file, material_id, 21)) = asset(guid) else {
                                return Ok(None);
                            };
                            let material = material_file.read(material_id)?;
                            for pair in material.at("m_SavedProperties.m_TexEnvs")?.list()? {
                                let main = pair.at("second.m_Texture")?;
                                if pair.at("first")?.str()? != "_MainTex"
                                    || main.at("m_PathID")?.int()? == 0
                                {
                                    continue;
                                }
                                let (tf, tid) = env.deref(&material_file, main)?;
                                let raw = texture_raw(&env, &tf, tid, true)?;
                                materials_by_art.push((
                                    art_key.clone(),
                                    material_file.clone(),
                                    material_id,
                                    material.clone(),
                                ));
                                return Ok(Some(Job {
                                    key: dedup.clone(),
                                    raw,
                                    height: ITEM_HEIGHT,
                                    alpha: false,
                                    square: false,
                                }));
                            }
                            Ok(None)
                        } else {
                            let raw = match class {
                                213 => sprite_raw(&env, &file, pid)?,
                                28 => texture_raw(&env, &file, pid, true)?,
                                _ => return Ok(None),
                            };
                            Ok(Some(Job {
                                key: dedup.clone(),
                                raw,
                                height: if bucket == Bucket::Skill {
                                    SKILL_HEIGHT
                                } else {
                                    STEP_HEIGHT
                                },
                                alpha: true,
                                square: bucket == Bucket::Step,
                            }))
                        }
                    })();
                    match attempt {
                        Ok(Some(job)) => {
                            queued.insert(dedup);
                            jobs.send(job)
                                .map_err(|_| anyhow!("the art encoders stopped"))?;
                        }
                        Ok(None) => {}
                        Err(error) => eprintln!("skip {kind} {template_id} {art_key}: {error:#}"),
                    }
                }
                Ok(())
            },
            |job: Job| -> ((Bucket, String), Result<String>) {
                let result = (|| -> Result<String> {
                    let img = job.raw.decode()?;
                    let data = if job.square {
                        let px = fit_square_rgba(&img, job.height);
                        encode_webp(&px, job.height, job.height, job.alpha)?
                    } else {
                        art_webp(&img, job.height, job.alpha)?
                    };
                    Asset::Art.write(out_dir, &data)
                })();
                (job.key, result)
            },
        )?;
        for (key, result) in art_results {
            match result {
                Ok(name) => {
                    files_by_art.insert(key.0.key(&key.1), name);
                }
                Err(error) => eprintln!("skip art {}: {error:#}", key.1),
            }
        }

        if let Some(exporter) = &exporter {
            let mut fx_by_material: HashMap<(String, i64), Described> = HashMap::new();
            let mut identities: Vec<(String, (String, i64))> = Vec::new();
            let describer = exporter.describer();
            let fx_results = run_workers(
                workers,
                |jobs: &SyncSender<((String, i64), Prepared, String)>| {
                    let mut dispatched = HashSet::new();
                    for (art_key, material_file, material_id, material) in &materials_by_art {
                        tick(1);
                        let Some(art) = files_by_art.get(&Bucket::Item.key(art_key)) else {
                            continue;
                        };
                        let identity = (material_file.name.clone(), *material_id);
                        identities.push((art_key.clone(), identity.clone()));
                        if !dispatched.insert(identity.clone()) {
                            continue;
                        }
                        match exporter.prepare(&env, material_file, material) {
                            Ok(prepared) => {
                                if jobs.send((identity, prepared, art.clone())).is_err() {
                                    break;
                                }
                            }
                            Err(error) => eprintln!("skip FX {art_key}: {error:#}"),
                        }
                    }
                    Ok(())
                },
                |(identity, prepared, art)| {
                    let result = describer.describe_prepared(&prepared, &art, ITEM_HEIGHT);
                    (identity, result)
                },
            )?;
            for (identity, result) in fx_results {
                match result {
                    Ok(described) => {
                        fx_by_material.insert(identity, described);
                    }
                    Err(error) => eprintln!("skip FX {}#{}: {error:#}", identity.0, identity.1),
                }
            }
            for (art_key, identity) in identities {
                if let Some(described) = fx_by_material.get(&identity) {
                    fx_by_art.insert(art_key, described.clone());
                }
            }
        }
    }

    // Steps first try the card bundles, then the encounter containers.
    let encounter_keys: Vec<_> = pending
        .iter()
        .filter(|(bucket, art)| {
            *bucket == Bucket::Encounter
                || (*bucket == Bucket::Step && !files_by_art.contains_key(&bucket.key(art)))
        })
        .map(|(_, key)| key.as_str())
        .collect();
    if static_needed || !encounter_keys.is_empty() {
        let mut enc_bundle_paths = encounter_bundles(inputs.data_dir)?;
        if !full {
            paths.select(
                &mut enc_bundle_paths,
                encounter_keys.into_iter(),
                static_needed.then_some(REWARD_BUNDLE),
            );
        }
        if !enc_bundle_paths.is_empty() {
            let mut env = Env::new();
            let mut files = Vec::new();
            for path in &enc_bundle_paths {
                let added = env.add(path)?;
                if path.file_name().is_some_and(|name| name == REWARD_BUNDLE) {
                    for fx in aa_bundles(inputs.data_dir, |name| {
                        name == "textures_fx_assets_all.bundle"
                    })? {
                        env.add(&fx)?;
                    }
                    if static_needed {
                        if let Err(error) = reward_chrome(&env, &added, out_dir, card_chrome) {
                            eprintln!("skip reward chrome: {error:#}");
                        }
                    }
                }
                files.extend(added);
            }
            let mut objects = HashMap::new();
            containers(&env, &files, &mut objects)?;
            let asset = |key: &str| {
                // Vanessa's Quarters has a stale GUID in GameData. Some rewards
                // (e.g. Inspired Brew) already use the full bundle path as ArtKey.
                let path = match paths.get(key) {
                    Some(path) => path.as_str(),
                    None if key == "c85a98b4c88018cd07424b5007424b50" =>
                        "Assets/TheBazaar/Art/Encounters/Events/Event_VanessasQuarters/Event_VanessasQuarters_QuestData.asset",
                    None => key,
                };
                objects.get(&strip_suffix(path)).cloned()
            };

            enum EncJob {
                Composite {
                    key: (Bucket, String),
                    portrait: Option<Raw>,
                    background: Option<Raw>,
                },
                Direct {
                    key: (Bucket, String),
                    raw: Raw,
                    size: usize,
                },
            }

            let mut queued: HashSet<(Bucket, String)> = HashSet::new();
            let enc_results = run_workers(
                workers,
                |jobs| {
                    for (template_id, kind, art_key) in &rows.cards {
                        let bucket = Bucket::of(kind);
                        if !matches!(bucket, Bucket::Encounter | Bucket::Step) {
                            continue;
                        }
                        tick(1);
                        let Some(art_key) = art_key.as_ref().filter(|k| !k.is_empty()) else {
                            continue;
                        };
                        let dedup = (bucket, art_key.clone());
                        if !pending.contains(&dedup)
                            || (bucket == Bucket::Step
                                && files_by_art.contains_key(&bucket.key(art_key)))
                            || queued.contains(&dedup)
                        {
                            continue;
                        }
                        let attempt = (|| -> Result<Option<EncJob>> {
                            let Some((file, pid, class)) = asset(art_key) else {
                                return Ok(None);
                            };
                            if class == 114 {
                                let obj = file.read(pid)?;
                                let portrait = obj
                                    .get("portraitTextureReference")
                                    .map(|p| decode_pptr_raw(&env, &file, p))
                                    .transpose()?
                                    .flatten();
                                let background = obj
                                    .get("backgroundTextureReference")
                                    .map(|p| decode_pptr_raw(&env, &file, p))
                                    .transpose()?
                                    .flatten();
                                if portrait.is_none() && background.is_none() {
                                    return Ok(None);
                                }
                                Ok(Some(EncJob::Composite {
                                    key: dedup.clone(),
                                    portrait,
                                    background,
                                }))
                            } else if class == 28 || class == 213 {
                                let raw = if class == 28 {
                                    texture_raw(&env, &file, pid, true)?
                                } else {
                                    sprite_raw(&env, &file, pid)?
                                };
                                Ok(Some(EncJob::Direct {
                                    key: dedup.clone(),
                                    raw,
                                    size: if bucket == Bucket::Step {
                                        STEP_HEIGHT
                                    } else {
                                        ENCOUNTER_HEIGHT
                                    },
                                }))
                            } else {
                                Ok(None)
                            }
                        })();
                        match attempt {
                            Ok(Some(job)) => {
                                queued.insert(dedup);
                                jobs.send(job)
                                    .map_err(|_| anyhow!("the encounter encoders stopped"))?;
                            }
                            Ok(None) => {}
                            Err(error) => {
                                eprintln!("skip {kind} {template_id} {art_key}: {error:#}")
                            }
                        }
                    }
                    Ok(())
                },
                |job: EncJob| match job {
                    EncJob::Composite {
                        key,
                        portrait,
                        background,
                    } => {
                        let res = (|| -> Result<_> {
                            let fg = portrait.map(|r| r.decode()).transpose()?;
                            let bg = background.map(|r| r.decode()).transpose()?;
                            let data =
                                composite_encounter(fg.as_ref(), bg.as_ref(), ENCOUNTER_HEIGHT)?;
                            let composite = Asset::Art.write(out_dir, &data)?;
                            let layers = match (key.0, bg.as_ref(), fg.as_ref()) {
                                (Bucket::Encounter, Some(bg), Some(fg)) => {
                                    encounter_layers(out_dir, bg, fg)
                                        .map_err(|error| {
                                            eprintln!("skip encounter layers {}: {error:#}", key.1)
                                        })
                                        .ok()
                                }
                                _ => None,
                            };
                            Ok((composite, layers))
                        })();
                        (key, res)
                    }
                    EncJob::Direct { key, raw, size } => {
                        let res = (|| -> Result<_> {
                            let img = raw.decode()?;
                            let px = fit_square_rgba(&img, size);
                            let data = encode_webp(&px, size, size, true)?;
                            Ok((Asset::Art.write(out_dir, &data)?, None))
                        })();
                        (key, res)
                    }
                },
            )?;
            for (key, result) in enc_results {
                match result {
                    Ok((name, layers)) => {
                        if let Some(layers) = layers {
                            layers_by_art.insert(key.1.clone(), layers);
                        }
                        files_by_art.insert(key.0.key(&key.1), name);
                    }
                    Err(error) => eprintln!("skip encounter art {}: {error:#}", key.1),
                }
            }
        }
    }

    if static_needed {
        let h_bundles = hero_bundles(inputs.data_dir)?;
        if !h_bundles.is_empty() {
            let mut env = Env::new();
            let mut files = Vec::new();
            for path in &h_bundles {
                files.extend(env.add(path)?);
            }
            let mut objects = HashMap::new();
            containers(&env, &files, &mut objects)?;
            let atlas = SpriteAtlasIndex::collect(&env, &files, &[])?;

            let mut hero_names: Vec<(String, Option<String>)> = Vec::new();
            for (path, (file, pid, class)) in &objects {
                if *class != 114 || !path.starts_with("Assets/ScriptableObjects/Hero/Hero_") {
                    continue;
                }
                let Ok(obj) = file.read(*pid) else {
                    continue;
                };
                let raw_name = obj
                    .at("_heroName.<Text>k__BackingField")
                    .and_then(crate::unity::Value::str)
                    .unwrap_or("");
                let Some(canonical) = canonical_hero_name(raw_name) else {
                    continue;
                };
                let metal_guid = obj
                    .at("_metalPortraitThumbnail.m_AssetGUID")
                    .and_then(crate::unity::Value::str)
                    .ok()
                    .filter(|s| !s.is_empty())
                    .map(str::to_owned);
                hero_names.push((canonical.to_owned(), metal_guid));
            }
            hero_names.sort_by(|a, b| a.0.cmp(&b.0));

            let wanted_sprites: HashSet<&str> =
                UI_ICONS.iter().map(|&(_, sprite)| sprite).collect();
            let mut named_sprites = HashMap::new();
            for fname in &files {
                let file = env.file(fname)?;
                let mut pids: Vec<i64> = file
                    .objects
                    .keys()
                    .copied()
                    .filter(|&id| file.class_id(id) == Some(213))
                    .collect();
                pids.sort_unstable();
                for pid in pids {
                    let Ok(value) = file.read(pid) else {
                        continue;
                    };
                    let Ok(name) = value.at("m_Name").and_then(crate::unity::Value::str) else {
                        continue;
                    };
                    if wanted_sprites.contains(name) || name.starts_with("Icon_Hero_Metal_") {
                        named_sprites
                            .entry(name.to_owned())
                            .or_insert_with(|| (Rc::clone(&file), pid, 213));
                    }
                }
            }

            enum Pass3Job {
                Hero {
                    hero: String,
                    variant: &'static str,
                    raw: Raw,
                    size: usize,
                },
                Icon {
                    key: &'static str,
                    raw: Raw,
                },
            }

            enum Pass3Done {
                Hero(String, &'static str, Result<String>),
                Icon(&'static str, Result<String>),
            }

            let pass3_results = run_workers(
                workers,
                |jobs| {
                    for (hero, metal_guid) in &hero_names {
                        tick(1);
                        let portrait_path = format!(
                            "Assets/TheBazaar/Art/MainMenu/HeroSelect/Hero/Button/{hero}.png"
                        );
                        if let Some((file, pid, class)) = objects.get(&portrait_path) {
                            let raw = match *class {
                                213 => sprite_raw(&env, file, *pid),
                                28 => texture_raw(&env, file, *pid, true),
                                other => Err(anyhow!("unexpected hero portrait class {other}")),
                            };
                            match raw {
                                Ok(raw) => {
                                    jobs.send(Pass3Job::Hero {
                                        hero: hero.clone(),
                                        variant: "portrait",
                                        raw,
                                        size: HERO_PORTRAIT_SIZE,
                                    })
                                    .map_err(|_| anyhow!("hero encoders stopped"))?;
                                }
                                Err(error) => eprintln!("skip hero portrait {hero}: {error:#}"),
                            }
                        }

                        let emblem_obj = hero_code(hero)
                            .and_then(|code| {
                                let name = format!("Icon_Hero_Metal_{code}_TUI");
                                objects
                                    .get(&format!(
                                        "Assets/TheBazaar/Art/UI/MatchHistory/{name}.png"
                                    ))
                                    // Some bundles expose these sprites only through the atlas.
                                    .or_else(|| named_sprites.get(&name))
                            })
                            .or_else(|| {
                                metal_guid
                                    .as_deref()
                                    .and_then(|g| paths.get(g))
                                    .and_then(|p| objects.get(&strip_suffix(p)))
                            });
                        if let Some((file, pid, class)) = emblem_obj {
                            let raw = match *class {
                                213 => sprite_raw_with_atlas(&env, file, *pid, Some(&atlas)),
                                28 => texture_raw(&env, file, *pid, true),
                                other => Err(anyhow!("unexpected hero emblem class {other}")),
                            };
                            match raw {
                                Ok(raw) => {
                                    jobs.send(Pass3Job::Hero {
                                        hero: hero.clone(),
                                        variant: "emblem",
                                        raw,
                                        size: HERO_EMBLEM_SIZE,
                                    })
                                    .map_err(|_| anyhow!("hero encoders stopped"))?;
                                }
                                Err(error) => eprintln!("skip hero emblem {hero}: {error:#}"),
                            }
                        }
                    }

                    let text_icons = objects.get(
                        "Assets/TextMesh Pro/Fonts/Font_Icons/Text_Icon_Atlas_w_Shadows.asset",
                    );
                    for (key, name) in UI_ICONS {
                        let raw = if let Some((file, pid, _)) = named_sprites.get(name) {
                            sprite_raw_with_atlas(&env, file, *pid, Some(&atlas))
                        } else if let Some((file, pid, _)) = text_icons {
                            text_icon_raw(&env, file, *pid, name)
                        } else {
                            continue;
                        };
                        match raw {
                            Ok(raw) => {
                                jobs.send(Pass3Job::Icon { key, raw })
                                    .map_err(|_| anyhow!("icon encoders stopped"))?;
                            }
                            Err(error) => eprintln!("skip ui icon {key} ({name}): {error:#}"),
                        }
                    }
                    Ok(())
                },
                |job: Pass3Job| -> Pass3Done {
                    match job {
                        Pass3Job::Hero {
                            hero,
                            variant,
                            raw,
                            size,
                        } => {
                            let res = (|| -> Result<String> {
                                let img = raw.decode()?;
                                let px = fit_square_rgba(&img, size);
                                let data = encode_webp(&px, size, size, true)?;
                                Asset::Art.write(out_dir, &data)
                            })();
                            Pass3Done::Hero(hero, variant, res)
                        }
                        Pass3Job::Icon { key, raw } => {
                            let res = (|| -> Result<String> {
                                let img = raw.decode()?;
                                let px = fit_square_rgba(&img, UI_ICON_SIZE);
                                let data = encode_webp(&px, UI_ICON_SIZE, UI_ICON_SIZE, true)?;
                                Asset::Art.write(out_dir, &data)
                            })();
                            Pass3Done::Icon(key, res)
                        }
                    }
                },
            )?;
            for done in pass3_results {
                match done {
                    Pass3Done::Hero(hero, variant, Ok(file)) => {
                        let entry = heroes.entry(hero).or_default();
                        if variant == "portrait" {
                            entry.portrait = Some(file);
                        } else {
                            entry.emblem = Some(file);
                        }
                    }
                    Pass3Done::Hero(hero, variant, Err(error)) => {
                        eprintln!("skip hero {variant} {hero}: {error:#}");
                    }
                    Pass3Done::Icon(key, Ok(file)) => {
                        icons.insert(key.to_owned(), file);
                    }
                    Pass3Done::Icon(key, Err(error)) => {
                        eprintln!("skip ui icon {key}: {error:#}");
                    }
                }
            }
        }
    }

    if static_needed {
        let chrome_bundles = card_chrome_bundles(inputs.data_dir)?;
        if !chrome_bundles.is_empty() {
            let mut env = Env::new();
            let mut files = Vec::new();
            for path in &chrome_bundles {
                files.extend(env.add(path)?);
            }
            let atlas = SpriteAtlasIndex::collect(&env, &files, &[])?;
            let wanted: HashSet<&str> = CARD_CHROME_SPRITES
                .iter()
                .map(|&(_, sprite, _)| sprite)
                .chain([ENCOUNTER_MASK_SPRITE])
                .collect();
            let mut named_sprites = HashMap::new();
            for fname in &files {
                let file = env.file(fname)?;
                let mut pids: Vec<i64> = file
                    .objects
                    .keys()
                    .copied()
                    .filter(|&id| file.class_id(id) == Some(213))
                    .collect();
                pids.sort_unstable();
                for pid in pids {
                    let Ok(value) = file.read(pid) else {
                        continue;
                    };
                    let Ok(name) = value.at("m_Name").and_then(crate::unity::Value::str) else {
                        continue;
                    };
                    if wanted.contains(name) {
                        named_sprites
                            .entry(name.to_owned())
                            .or_insert_with(|| (Rc::clone(&file), pid));
                    }
                }
            }

            // Decode the shared mask once, before the five frame encoders run in parallel.
            let encounter_mask = named_sprites
                .get(ENCOUNTER_MASK_SPRITE)
                .map(|(file, pid)| -> Result<Image> {
                    let raw = encounter_texture(&env, file, *pid)?;
                    let mask = normalize_encounter_mask(&raw.decode()?);
                    let data = encode_chrome_webp(&mask.rgba, mask.width, mask.height)?;
                    card_chrome.insert(
                        ENCOUNTER_MASK_KEY.to_owned(),
                        Asset::Art.write(out_dir, &data)?,
                    );
                    Ok(mask)
                })
                .transpose()?;

            struct Pass4Job {
                key: &'static str,
                kind: CardChromeKind,
                raw: Raw,
            }

            let pass4_results = run_workers(
                workers,
                |jobs| {
                    for &(key, name, kind) in &CARD_CHROME_SPRITES {
                        let Some((file, pid)) = named_sprites.get(name) else {
                            continue;
                        };
                        let sprite = if kind == CardChromeKind::EncounterFrame {
                            encounter_texture(&env, file, *pid)
                        } else {
                            sprite_raw_with_atlas(&env, file, *pid, Some(&atlas))
                        };
                        match sprite {
                            Ok(raw) => {
                                jobs.send(Pass4Job { key, kind, raw })
                                    .map_err(|_| anyhow!("card chrome encoders stopped"))?;
                            }
                            Err(error) => {
                                eprintln!("skip card chrome {key} ({name}): {error:#}");
                            }
                        }
                    }
                    Ok(())
                },
                |job: Pass4Job| -> (&'static str, Result<String>) {
                    let res = (|| -> Result<String> {
                        let mut img = job.raw.decode()?;
                        let data = encode_card_chrome(&mut img, job.kind, encounter_mask.as_ref())?;
                        Asset::Art.write(out_dir, &data)
                    })();
                    (job.key, res)
                },
            )?;
            for (key, result) in pass4_results {
                match result {
                    Ok(file) => {
                        card_chrome.insert(key.to_owned(), file);
                    }
                    Err(error) => eprintln!("skip card chrome {key}: {error:#}"),
                }
            }
        }
    }

    let mut cards: BTreeMap<String, String> = BTreeMap::new();
    let mut encounter_art = BTreeMap::new();
    for (template_id, bucket, art_key) in card_arts {
        if let Some(name) = files_by_art.get(&bucket.key(art_key)) {
            cards.insert(template_id.clone(), name.clone());
            match bucket {
                Bucket::Item => items.0 += 1,
                Bucket::Skill => skills.0 += 1,
                Bucket::Encounter => {
                    encounters.0 += 1;
                    if let Some(layers) = layers_by_art.get(art_key) {
                        encounter_art.insert(template_id.clone(), layers.clone());
                    }
                }
                Bucket::Step => steps_count.0 += 1,
            }
        }
    }

    if let Some(progress) = inputs.progress {
        progress(total_steps, total_steps);
    }

    let fx: Vec<(String, String)> = rows
        .cards
        .iter()
        .filter(|(_, kind, _)| kind == "TCardItem")
        .filter_map(|(id, _, art)| Some((id.clone(), fx_by_art.get(art.as_deref()?)?.file.clone())))
        .collect();

    let mut all_files: HashSet<&str> = cards.values().map(String::as_str).collect();
    for entry in heroes.values() {
        if let Some(p) = entry.portrait.as_deref() {
            all_files.insert(p);
        }
        if let Some(e) = entry.emblem.as_deref() {
            all_files.insert(e);
        }
    }
    for file in icons.values() {
        all_files.insert(file.as_str());
    }
    for file in card_chrome.values() {
        all_files.insert(file.as_str());
    }
    for layers in encounter_art.values() {
        all_files.extend([layers.background.as_str(), layers.portrait.as_str()]);
    }
    let complete_heroes = heroes
        .values()
        .filter(|h| h.portrait.is_some() && h.emblem.is_some())
        .count();

    let mut summary = Summary {
        items,
        skills,
        encounters,
        steps: steps_count,
        heroes: complete_heroes,
        icons: icons.len(),
        card_chrome: card_chrome.len(),
        files: all_files.len(),
        names: rows.names.len(),
        fx_items: fx.len(),
        text: text.clone(),
        encounter_files: encounter_files.clone(),
        ..Summary::default()
    };
    let mut materials: BTreeMap<&str, usize> = BTreeMap::new();
    for (_, file) in &fx {
        *materials.entry(file).or_default() += 1;
    }
    let described_by_file: HashMap<_, _> = fx_by_art
        .values()
        .map(|fx| (fx.file.as_str(), fx))
        .collect();
    let mut textures = HashSet::new();
    for (file, count) in &materials {
        let Some(described) = described_by_file.get(*file) else {
            continue;
        };
        *summary.fx_sizes.entry(described.size.clone()).or_default() += count;
        for f in &described.textures {
            textures.insert(f.as_str());
        }
        if described.has_mask {
            summary.fx_masks += count;
        }
    }
    summary.fx_materials = materials.len();
    summary.fx_textures = textures.len();
    for name in textures.iter().copied().chain(materials.keys().copied()) {
        summary.fx_bytes += std::fs::metadata(out_dir.join(name))?.len();
    }
    if inputs.publication
        && ((items.0 as f64) < items.1 as f64 * MIN_ITEM_SHARE
            || (skills.0 as f64) < skills.1 as f64 * MIN_SKILL_SHARE
            || (encounters.1 > 0
                && (encounters.0 as f64) < encounters.1 as f64 * MIN_ENCOUNTER_SHARE)
            || complete_heroes < MIN_HERO_COUNT
            || icons.len() < MIN_ICON_COUNT
            || card_chrome.len() < MIN_CARD_CHROME_COUNT)
    {
        bail!("too few assets resolved: {}", summary.json());
    }
    let game = [
        inputs.buildid.as_ref(),
        inputs.gamedata_etag.as_ref(),
        inputs.zh_etag.as_ref(),
    ];
    let index = card_index(
        &ExtractedArt {
            cards: &cards,
            heroes,
            icons,
            card_chrome,
            encounters: &encounter_art,
        },
        &rows,
        previous.as_ref(),
        game,
        &text,
        &encounter_files,
        (!fx.is_empty()).then_some(&fx),
    );
    // Readers may serve this directory while it is written; they see the old index or the new one.
    let staged = out_dir.join("index.json.partial");
    std::fs::write(&staged, index)?;
    std::fs::rename(staged, out_dir.join("index.json"))?;
    // All 1,428 resolved item illustrations in build 26592248 have a material and mask.
    if inputs.require_fx
        && (fx.is_empty() || (summary.fx_masks as f64) < items.0 as f64 * MIN_ITEM_SHARE)
    {
        bail!(
            "too few Enchantment FX masks for publication: {}",
            summary.json()
        );
    }
    if !inputs.publication && inputs.art_cache.is_some() && needs_bundles {
        for (bucket, art) in pending {
            cache.record_misses(bucket, &art);
        }
        cache.save(out_dir)?;
    }
    Ok(summary)
}

struct ExtractedArt<'a> {
    cards: &'a BTreeMap<String, String>,
    heroes: &'a BTreeMap<String, HeroIcons>,
    icons: &'a BTreeMap<String, String>,
    card_chrome: &'a BTreeMap<String, String>,
    encounters: &'a BTreeMap<String, EncounterArt>,
}

/// The published index. A TemplateId GameData no longer has keeps its earlier art and name,
/// so Runs from older patches still resolve. Written like Python's `json.dump(...,
/// separators=(",", ":"))`: insertion order, ASCII only.
fn card_index(
    art: &ExtractedArt<'_>,
    rows: &GameCards,
    previous: Option<&Json>,
    game: [Option<&String>; 3],
    text: &BTreeMap<String, String>,
    encounter_files: &BTreeMap<String, String>,
    fx: Option<&Vec<(String, String)>>,
) -> String {
    let mut cards = art.cards.clone();
    let mut names = rows.names.clone();
    let mut merged_heroes = art.heroes.clone();
    let mut merged_icons = art.icons.clone();
    let mut merged_chrome = art.card_chrome.clone();
    let mut encounters = art.encounters.clone();
    let empty = Map::new();
    let prior = |key: &str| previous.and_then(|p| p[key].as_object()).unwrap_or(&empty);
    for (mapping, key) in [(&mut cards, "cards"), (&mut names, "names")] {
        for (id, value) in prior(key) {
            if !rows.current.contains(id) {
                if let Some(v) = value.as_str() {
                    mapping.entry(id.clone()).or_insert_with(|| v.to_owned());
                }
            }
        }
    }
    for (hero, value) in prior("heroes") {
        let Some(obj) = value.as_object() else {
            continue;
        };
        let entry = merged_heroes.entry(hero.clone()).or_default();
        if entry.portrait.is_none() {
            entry.portrait = obj
                .get("portrait")
                .and_then(Json::as_str)
                .map(str::to_owned);
        }
        if entry.emblem.is_none() {
            entry.emblem = obj.get("emblem").and_then(Json::as_str).map(str::to_owned);
        }
    }
    for (icon, value) in prior("icons") {
        if let Some(v) = value.as_str() {
            merged_icons
                .entry(icon.clone())
                .or_insert_with(|| v.to_owned());
        }
    }
    for (chrome, value) in prior("cardChrome") {
        if let Some(v) = value.as_str().filter(|f| Asset::Art.digest(f).is_some()) {
            merged_chrome
                .entry(chrome.clone())
                .or_insert_with(|| v.to_owned());
        }
    }
    let layer_name = |value: &Json, field: &str| {
        let file = value.get(field)?.as_str()?;
        Asset::Art.digest(file).map(|_| file.to_owned())
    };
    for (id, value) in prior("encounterArt") {
        if !rows.current.contains(id) && cards.contains_key(id) {
            if let (Some(background), Some(portrait)) = (
                layer_name(value, "background"),
                layer_name(value, "portrait"),
            ) {
                let full_bleed = value
                    .get("fullBleed")
                    .and_then(Json::as_bool)
                    .unwrap_or(false);
                encounters.entry(id.clone()).or_insert(EncounterArt {
                    background,
                    portrait,
                    full_bleed,
                });
            }
        }
    }
    let object = |entries: &mut dyn Iterator<Item = (&str, String)>| {
        let mut out = String::from("{");
        for (i, (k, v)) in entries.enumerate() {
            if i > 0 {
                out.push(',');
            }
            let _ = write!(out, "{}:{v}", json_string(k, true));
        }
        out.push('}');
        out
    };
    let string_or_null =
        |v: Option<&String>| v.map_or_else(|| "null".to_owned(), |s| json_string(s, true));
    let mut parts: Vec<(&str, String)> = Vec::new();
    if let Some(fx) = fx {
        let retained: Vec<(String, String)> = prior("fx")
            .iter()
            .filter(|(k, _)| !rows.current.contains(*k))
            .filter_map(|(k, v)| Some((k.clone(), v.as_str()?.to_owned())))
            .collect();
        parts.push((
            "fx",
            object(
                &mut retained
                    .iter()
                    .chain(fx.iter())
                    .map(|(k, v)| (k.as_str(), json_string(v, true))),
            ),
        ));
    }
    parts.push(("version", INDEX_VERSION.to_string()));
    parts.push((
        "text",
        object(&mut text.iter().map(|(k, v)| (k.as_str(), json_string(v, true)))),
    ));
    if !encounter_files.is_empty() {
        parts.push((
            "encounters",
            object(
                &mut encounter_files
                    .iter()
                    .map(|(k, v)| (k.as_str(), json_string(v, true))),
            ),
        ));
    }
    parts.push((
        "game",
        object(
            &mut [
                ("buildid", string_or_null(game[0])),
                ("gameData", string_or_null(game[1])),
                ("zh", string_or_null(game[2])),
            ]
            .into_iter(),
        ),
    ));
    parts.push((
        "cards",
        object(
            &mut cards
                .iter()
                .map(|(k, v)| (k.as_str(), json_string(v, true))),
        ),
    ));
    // Some steps (including musical notes) are offered dynamically and never
    // appear in the localized encounter definitions' static options.
    let mut steps: BTreeSet<&str> = rows.steps.keys().map(String::as_str).collect();
    if let Some(retired) = previous.and_then(|p| p["encounterSteps"].as_array()) {
        steps.extend(
            retired
                .iter()
                .filter_map(Json::as_str)
                .filter(|id| !rows.current.contains(*id)),
        );
    }
    if !steps.is_empty() {
        parts.push(("encounterSteps", json!(steps).to_string()));
    }
    if !encounters.is_empty() {
        parts.push((
            "encounterArt",
            object(&mut encounters.iter().map(|(id, layers)| {
                let mut fields = vec![
                    ("background", json_string(&layers.background, true)),
                    ("portrait", json_string(&layers.portrait, true)),
                ];
                if layers.full_bleed {
                    fields.push(("fullBleed", "true".to_owned()));
                }
                (id.as_str(), object(&mut fields.into_iter()))
            })),
        ));
    }
    let complete_heroes: Vec<(&str, String)> = merged_heroes
        .iter()
        .filter_map(|(hero, icons)| {
            let mut fields = Vec::new();
            if let Some(p) = &icons.portrait {
                fields.push(("portrait", json_string(p, true)));
            }
            if let Some(e) = &icons.emblem {
                fields.push(("emblem", json_string(e, true)));
            }
            (!fields.is_empty()).then(|| (hero.as_str(), object(&mut fields.into_iter())))
        })
        .collect();
    if !complete_heroes.is_empty() {
        parts.push(("heroes", object(&mut complete_heroes.into_iter())));
    }
    if !merged_icons.is_empty() {
        parts.push((
            "icons",
            object(
                &mut merged_icons
                    .iter()
                    .map(|(k, v)| (k.as_str(), json_string(v, true))),
            ),
        ));
    }
    if !merged_chrome.is_empty() {
        parts.push((
            "cardChrome",
            object(
                &mut merged_chrome
                    .iter()
                    .map(|(k, v)| (k.as_str(), json_string(v, true))),
            ),
        ));
    }
    parts.push((
        "names",
        object(
            &mut names
                .iter()
                .map(|(k, v)| (k.as_str(), json_string(v, true))),
        ),
    ));
    object(&mut parts.into_iter())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exported_keys_match_the_catalog_contract() {
        let schema = crate::files::contract();
        let check = |field: &str, keys: &[&str]| {
            let expected = schema[field].as_object().unwrap();
            let mut actual = keys.to_vec();
            actual.sort_unstable();
            let mut expected = expected.keys().map(String::as_str).collect::<Vec<_>>();
            expected.sort_unstable();
            assert_eq!(actual, expected, "{field}");
        };
        check("icons", &UI_ICONS.map(|(key, _)| key));
        let mut chrome = CARD_CHROME_SPRITES.map(|(key, _, _)| key).to_vec();
        chrome.extend([ENCOUNTER_MASK_KEY, REWARD_FRAME_KEY, REWARD_MASK_KEY]);
        assert_eq!(chrome.len(), MIN_CARD_CHROME_COUNT);
        check("cardChrome", &chrome);
        assert_eq!(schema["heroCodes"], json!(BTreeMap::from(HERO_CODES)));
        let tiers = crate::text::TIER_ORDER;
        assert_eq!(schema["tierOrder"].as_object().unwrap().len(), tiers.len());
        for (rank, tier) in tiers.into_iter().enumerate() {
            assert_eq!(schema["tierOrder"][tier], rank);
        }
    }

    fn game_data(cards: &[(&str, Json)]) -> Connection {
        let db = Connection::open_in_memory().unwrap();
        db.execute_batch("CREATE TABLE cards (Id TEXT, Data TEXT)")
            .unwrap();
        for (id, data) in cards {
            db.execute("INSERT INTO cards VALUES (?1, ?2)", (id, data.to_string()))
                .unwrap();
        }
        db
    }

    fn card(kind: &str, art: &str, title: Option<&str>) -> Json {
        let mut data = json!({ "$type": kind, "ArtKey": art });
        if let Some(t) = title {
            data["Localization"] = json!({ "Title": { "Text": t } });
        }
        data
    }

    #[test]
    fn every_card_is_named_and_items_skills_encounters_and_steps_carry_art() {
        let db = game_data(&[
            ("aaaa", card("TCardItem", "art-a", Some("Mantis Shrimp"))),
            ("bbbb", card("TCardSkill", "art-b", Some(" Keen Eye "))),
            ("cccc", card("TCardEncounterEvent", "art-c", Some("Ande"))),
            ("dddd", card("TCardEncounterStep", "Invalid", Some(""))),
            ("eeee", card("TCardPlayerEffect", "art-e", None)),
        ]);
        let rows = read_game_cards(&db).unwrap();
        let mut with_art: Vec<&str> = rows
            .cards
            .iter()
            .filter(|r| r.2.is_some())
            .map(|r| r.0.as_str())
            .collect();
        with_art.sort_unstable();
        assert_eq!(with_art, ["aaaa", "bbbb", "cccc"]);
        assert_eq!(rows.definitions.len(), 2);
        assert_eq!(
            rows.names.into_iter().collect::<Vec<_>>(),
            [
                ("aaaa", "Mantis Shrimp"),
                ("bbbb", "Keen Eye"),
                ("cccc", "Ande")
            ]
            .map(|(a, b)| (a.to_owned(), b.to_owned()))
        );
    }

    fn rows(names: &[(&str, &str)], current: &[&str]) -> GameCards {
        GameCards {
            definitions: vec![],
            socket_effects: vec![],
            encounters: vec![],
            steps: HashMap::new(),
            cards: vec![],
            names: names
                .iter()
                .map(|(a, b)| ((*a).to_owned(), (*b).to_owned()))
                .collect(),
            title_keys: BTreeMap::new(),
            current: current.iter().map(|s| (*s).to_owned()).collect(),
        }
    }

    #[test]
    fn the_index_keeps_art_names_heroes_and_encounter_layers_for_retired_ids() {
        let background = "aaaaaaaaaaaaaaaaaaaa.webp";
        let portrait = "bbbbbbbbbbbbbbbbbbbb.webp";
        let previous = json!({
            "cards": { "old": "1.webp", "aaaa": "stale.webp" },
            "names": { "old": "Old Card", "aaaa": "Stale" },
            "encounterSteps": ["retired-step", "aaaa"],
            "encounterArt": {
                "old": { "background": background, "portrait": portrait },
                "aaaa": { "background": background, "portrait": portrait }
            },
            "heroes": {
                "Vanessa": { "portrait": "old-p.webp", "emblem": "old-e.webp" },
                "Retired": { "portrait": "ret-p.webp", "emblem": "ret-e.webp" }
            },
            "icons": { "burn": "old-burn.webp", "legacy": "legacy.webp" },
            "cardChrome": {
                "frame-bronze-1": "cccccccccccccccccccc.webp",
                "gem-damage": "dddddddddddddddddddd.webp",
                "bad-entry": "../evil.webp"
            }
        });
        let cards = BTreeMap::from([("aaaa".to_owned(), "2.webp".to_owned())]);
        let heroes = BTreeMap::from([(
            "Vanessa".to_owned(),
            HeroIcons {
                portrait: Some("new-p.webp".to_owned()),
                emblem: Some("new-e.webp".to_owned()),
            },
        )]);
        let icons = BTreeMap::from([("burn".to_owned(), "new-burn.webp".to_owned())]);
        let card_chrome = BTreeMap::from([(
            "frame-bronze-1".to_owned(),
            "eeeeeeeeeeeeeeeeeeee.webp".to_owned(),
        )]);
        let text = BTreeMap::from([
            ("en".to_owned(), "en.json".to_owned()),
            ("zh".to_owned(), "zh.json".to_owned()),
        ]);
        let encounter_files = BTreeMap::from([
            ("en".to_owned(), "enc-en.json".to_owned()),
            ("zh".to_owned(), "enc-zh.json".to_owned()),
        ]);
        let (b, g, z) = ("7".to_owned(), "e1".to_owned(), "zh1".to_owned());
        let mut game_cards = rows(
            &[("aaaa", "Mantis Shrimp"), ("cccc", "Ande")],
            &["aaaa", "cccc", "note"],
        );
        game_cards.steps.insert("note".to_owned(), json!({}));
        let render = |fx| {
            card_index(
                &ExtractedArt {
                    cards: &cards,
                    heroes: &heroes,
                    icons: &icons,
                    card_chrome: &card_chrome,
                    encounters: &BTreeMap::new(),
                },
                &game_cards,
                Some(&previous),
                [Some(&b), Some(&g), Some(&z)],
                &text,
                &encounter_files,
                fx,
            )
        };
        assert_eq!(
            render(None),
            r#"{"version":4,"text":{"en":"en.json","zh":"zh.json"},"encounters":{"en":"enc-en.json","zh":"enc-zh.json"},"game":{"buildid":"7","gameData":"e1","zh":"zh1"},"cards":{"aaaa":"2.webp","old":"1.webp"},"encounterSteps":["note","retired-step"],"encounterArt":{"old":{"background":"aaaaaaaaaaaaaaaaaaaa.webp","portrait":"bbbbbbbbbbbbbbbbbbbb.webp"}},"heroes":{"Retired":{"portrait":"ret-p.webp","emblem":"ret-e.webp"},"Vanessa":{"portrait":"new-p.webp","emblem":"new-e.webp"}},"icons":{"burn":"new-burn.webp","legacy":"legacy.webp"},"cardChrome":{"frame-bronze-1":"eeeeeeeeeeeeeeeeeeee.webp","gem-damage":"dddddddddddddddddddd.webp"},"names":{"aaaa":"Mantis Shrimp","cccc":"Ande","old":"Old Card"}}"#
        );

        // The complete export must describe exactly the fields in the shared schema.
        let schema = crate::files::contract();
        let fx = vec![("aaaa".to_owned(), "fx-aaaaaaaaaaaaaaaaaaaa.json".to_owned())];
        let index: Json = serde_json::from_str(&render(Some(&fx))).unwrap();
        let check_fields = |value: &Json, shape: &Json| {
            let fields = value.as_object().unwrap();
            let properties = shape["properties"].as_object().unwrap();
            assert_eq!(fields.len(), properties.len());
            for key in properties.keys() {
                assert!(fields.contains_key(key), "missing field {key}");
            }
        };
        check_fields(&index, &schema);
        check_fields(&index["game"], &schema["properties"]["game"]);
        check_fields(
            &index["heroes"]["Vanessa"],
            &schema["properties"]["heroes"]["additionalProperties"],
        );
    }

    #[test]
    fn retired_materials_survive_and_current_skills_stay_plain() {
        let previous = json!({ "fx": { "retired": "old", "plain-skill": "stale" } });
        let fx = vec![("item".to_owned(), "new".to_owned())];
        let empty_cards = BTreeMap::new();
        let empty_heroes = BTreeMap::new();
        let empty_icons = BTreeMap::new();
        let empty_chrome = BTreeMap::new();
        let index = card_index(
            &ExtractedArt {
                cards: &empty_cards,
                heroes: &empty_heroes,
                icons: &empty_icons,
                card_chrome: &empty_chrome,
                encounters: &BTreeMap::new(),
            },
            &rows(&[], &["item", "plain-skill"]),
            Some(&previous),
            [None, None, None],
            &BTreeMap::new(),
            &BTreeMap::new(),
            Some(&fx),
        );
        let parsed: Json = serde_json::from_str(&index).unwrap();
        assert_eq!(parsed["fx"], json!({ "item": "new", "retired": "old" }));
    }

    fn frame_fixture(w: usize, h: usize, il: usize, it: usize, ir: usize, ib: usize) -> Image {
        let mut rgba = vec![255u8; w * h * 4];
        for y in it..=ib {
            for x in il..=ir {
                rgba[(y * w + x) * 4 + 3] = 0;
            }
        }
        Image {
            width: w,
            height: h,
            rgba,
        }
    }

    fn webp_dimensions(data: &[u8]) -> (u32, u32) {
        let (mut width, mut height) = (0, 0);
        // SAFETY: the encoder above returns a complete WebP file.
        unsafe {
            let pixels =
                libwebp_sys::WebPDecodeRGBA(data.as_ptr(), data.len(), &mut width, &mut height);
            assert!(!pixels.is_null());
            libwebp_sys::WebPFree(pixels.cast());
        }
        (width as u32, height as u32)
    }

    #[test]
    fn reward_mask_matches_the_ring_without_losing_its_feather() {
        let mut image = frame_fixture(256, 256, 0, 0, 255, 255);
        for y in 0..256 {
            for x in 0..256 {
                let distance = (x as f64 - 127.5).hypot(y as f64 - 127.5);
                image.rgba[(y * 256 + x) * 4 + 3] = ((110.0 - distance) * 16.0) as u8;
            }
        }
        let mask = normalize_reward_texture(&image, true).unwrap();
        assert_eq!(mask.len(), 256 * 256 * 4);
        let alpha = |x: usize| mask[(128 * 256 + x) * 4 + 3];
        assert_eq!(alpha(128), 255);
        assert!((90..170).contains(&alpha(8)));
        assert!(alpha(0) < 32);
        let center = (128 * 256 + 128) * 4;
        assert_eq!(&mask[center..center + 3], &[255; 3]);
        let ring = normalize_reward_texture(&image, false).unwrap();
        assert_eq!(ring[(128 * 256 + 8) * 4 + 3], 0);
    }

    #[test]
    fn main_art_never_upscales_a_smaller_native_texture() {
        let image = Image {
            width: 320,
            height: 200,
            rgba: vec![255; 320 * 200 * 4],
        };
        assert_eq!(
            webp_dimensions(&art_webp(&image, ITEM_HEIGHT, false).unwrap()),
            (320, 200)
        );
        assert_eq!(
            webp_dimensions(&art_webp(&image, 128, false).unwrap()),
            (205, 128)
        );
    }

    #[test]
    fn normalize_item_frame_aligns_windows_and_handles_oversized_inputs() {
        let bronze = frame_fixture(246, 490, 20, 25, 225, 450);
        let legendary = frame_fixture(246, 512, 20, 36, 225, 460);
        let (b_px, bw, bh) = normalize_item_frame(&bronze, ITEM_FRAME_SMALL_WIDTH);
        let (l_px, lw, lh) = normalize_item_frame(&legendary, ITEM_FRAME_SMALL_WIDTH);
        assert_eq!((bw, bh), (ITEM_FRAME_SMALL_WIDTH, ITEM_FRAME_HEIGHT));
        assert_eq!((lw, lh), (ITEM_FRAME_SMALL_WIDTH, ITEM_FRAME_HEIGHT));
        let alpha = |px: &[u8], x: usize, y: usize| px[(y * bw + x) * 4 + 3];
        assert_eq!(alpha(&b_px, ITEM_FRAME_BLEED_X, ITEM_FRAME_BLEED_TOP), 0);
        assert_eq!(
            alpha(&b_px, ITEM_FRAME_BLEED_X - 1, ITEM_FRAME_BLEED_TOP),
            255
        );
        assert_eq!(alpha(&l_px, ITEM_FRAME_BLEED_X, ITEM_FRAME_BLEED_TOP), 0);
        assert_eq!(
            alpha(&l_px, ITEM_FRAME_BLEED_X, ITEM_FRAME_BLEED_TOP - 1),
            255
        );
        let oversized = frame_fixture(300, 600, 40, 60, 245, 485);
        let (_, ow, oh) = normalize_item_frame(&oversized, ITEM_FRAME_SMALL_WIDTH);
        assert_eq!((ow, oh), (ITEM_FRAME_SMALL_WIDTH, ITEM_FRAME_HEIGHT));
    }

    #[test]
    fn encounter_mask_and_hollow_frame_share_a_canvas_and_overlap_at_the_rim() {
        let mut interior = frame_fixture(100, 100, 12, 16, 88, 88);
        for pixel in interior.rgba.as_chunks_mut::<4>().0 {
            pixel[3] = 255 - pixel[3];
        }
        let mask = normalize_encounter_mask(&interior);
        let (w, h) = (ENCOUNTER_FRAME_WIDTH, ENCOUNTER_FRAME_HEIGHT);
        let mut frame = Image {
            width: w,
            height: h,
            rgba: vec![255; w * h * 4],
        };
        hollow_encounter_frame(&mut frame, &mask).unwrap();
        assert_eq!((mask.width, mask.height), (frame.width, frame.height));
        assert_eq!(alpha_at(&mask, w / 2, h / 2), 255);
        assert_eq!(alpha_at(&mask, 0, 0), 0);
        assert_eq!(alpha_at(&frame, w / 2, h / 2), 0);
        let edge = (0..w).find(|&x| alpha_at(&mask, x, h / 2) > 0).unwrap();
        assert!(alpha_at(&frame, edge - 1, h / 2) > 0);
        assert!(alpha_at(&frame, edge + 1, h / 2) > 0);
        assert_eq!(alpha_at(&frame, edge + 2, h / 2), 0);
    }

    #[test]
    fn normalize_skill_frame_centers_asymmetric_frames_without_panicking() {
        let (w, h) = (454usize, 386usize);
        let mut rgba = vec![255u8; w * h * 4];
        for y in 0..h {
            for x in 0..w {
                let dx = x as isize - 227;
                let dy = y as isize - 189;
                if dx * dx + dy * dy < 150 * 150 {
                    rgba[(y * w + x) * 4 + 3] = 0;
                }
            }
        }
        let (out, ow, oh) = normalize_skill_frame(&Image {
            width: w,
            height: h,
            rgba,
        });
        assert_eq!((ow, oh), (SKILL_FRAME_OUTPUT_SIZE, SKILL_FRAME_OUTPUT_SIZE));
        assert_eq!(out[(128 * ow + 128) * 4 + 3], 0);
        assert_eq!(out[(128 * ow + (128 + 86)) * 4 + 3], 255);
        let huge = Image {
            width: 600,
            height: 600,
            rgba: vec![0u8; 600 * 600 * 4],
        };
        let (_, hw, hh) = normalize_skill_frame(&huge);
        assert_eq!((hw, hh), (SKILL_FRAME_OUTPUT_SIZE, SKILL_FRAME_OUTPUT_SIZE));
    }

    #[test]
    fn portrait_full_bleed_detects_hard_cropped_edges_and_skips_cutouts() {
        let (w, h) = (100usize, 100usize);
        let blank = || vec![0u8; w * h * 4];
        let set_opaque = |rgba: &mut [u8], x: usize, y: usize| {
            rgba[(y * w + x) * 4 + 3] = 255;
        };

        let mut cutout = blank();
        for y in 20usize..80 {
            let half = 30usize.saturating_sub(y.abs_diff(50));
            for x in (50 - half)..=(50 + half) {
                set_opaque(&mut cutout, x, y);
            }
        }
        assert!(!portrait_is_full_bleed(&cutout, w, h));

        let mut left_only = cutout.clone();
        for y in 40..80 {
            for x in 0..25 {
                set_opaque(&mut left_only, x, y);
            }
        }
        assert!(!portrait_is_full_bleed(&left_only, w, h));

        let mut full_bleed = blank();
        for y in 30..100 {
            for x in 0..w {
                set_opaque(&mut full_bleed, x, y);
            }
        }
        assert!(portrait_is_full_bleed(&full_bleed, w, h));

        // Hard-cropped portrait with 1px left padding and a small right protrusion past the
        // vertical crop rail (within the outer 10% margin), matching Lord of the Wastes.
        let mut inset = blank();
        for y in 40..80 {
            for x in 1..94 {
                set_opaque(&mut inset, x, y);
            }
        }
        for y in 55..62 {
            for x in 94..w {
                set_opaque(&mut inset, x, y);
            }
        }
        assert!(portrait_is_full_bleed(&inset, w, h));

        assert!(!portrait_is_full_bleed(&[], 0, 0));
    }

    #[test]
    fn card_index_emits_full_bleed_only_when_true_and_preserves_it_for_retired_ids() {
        let bg = "aaaaaaaaaaaaaaaaaaaa.webp";
        let fg = "bbbbbbbbbbbbbbbbbbbb.webp";
        let previous = json!({
            "cards": { "retired-full": "1.webp", "retired-cutout": "2.webp" },
            "names": { "retired-full": "Retired Full", "retired-cutout": "Retired Cutout" },
            "encounterArt": {
                "retired-full": { "background": bg, "portrait": fg, "fullBleed": true },
                "retired-cutout": { "background": bg, "portrait": fg }
            }
        });
        let cards = BTreeMap::from([
            ("cur-full".to_owned(), "3.webp".to_owned()),
            ("cur-cutout".to_owned(), "4.webp".to_owned()),
        ]);
        let encounters = BTreeMap::from([
            (
                "cur-full".to_owned(),
                EncounterArt {
                    background: bg.to_owned(),
                    portrait: fg.to_owned(),
                    full_bleed: true,
                },
            ),
            (
                "cur-cutout".to_owned(),
                EncounterArt {
                    background: bg.to_owned(),
                    portrait: fg.to_owned(),
                    full_bleed: false,
                },
            ),
        ]);
        let index = card_index(
            &ExtractedArt {
                cards: &cards,
                heroes: &BTreeMap::new(),
                icons: &BTreeMap::new(),
                card_chrome: &BTreeMap::new(),
                encounters: &encounters,
            },
            &rows(
                &[("cur-full", "Cur Full"), ("cur-cutout", "Cur Cutout")],
                &["cur-full", "cur-cutout"],
            ),
            Some(&previous),
            [None, None, None],
            &BTreeMap::new(),
            &BTreeMap::new(),
            None,
        );
        let parsed: Json = serde_json::from_str(&index).unwrap();
        assert_eq!(parsed["version"], 4);
        assert_eq!(
            parsed["encounterArt"]["cur-full"],
            json!({ "background": bg, "portrait": fg, "fullBleed": true })
        );
        assert_eq!(
            parsed["encounterArt"]["cur-cutout"],
            json!({ "background": bg, "portrait": fg })
        );
        assert_eq!(
            parsed["encounterArt"]["retired-full"],
            json!({ "background": bg, "portrait": fg, "fullBleed": true })
        );
        assert_eq!(
            parsed["encounterArt"]["retired-cutout"],
            json!({ "background": bg, "portrait": fg })
        );
    }

    fn minimal_addressables_catalog() -> Vec<u8> {
        let mut bytes = Vec::with_capacity(12);
        bytes.extend_from_slice(&0x0DE3_8942_u32.to_le_bytes());
        bytes.extend_from_slice(&2_u32.to_le_bytes());
        bytes.extend_from_slice(&0xFFFF_FFFF_u32.to_le_bytes());
        bytes
    }

    fn minimal_empty_unityfs_bundle() -> Vec<u8> {
        let mut info = vec![0u8; 24]; // 16-byte hash + 0 blocks + 0 nodes
        let header_len = 8 + 4 + 1 + 1 + 8 + 4 + 4 + 4;
        let total_size = (header_len + info.len()) as i64;
        let mut bundle = Vec::with_capacity(total_size as usize);
        bundle.extend_from_slice(b"UnityFS\0");
        bundle.extend_from_slice(&6_u32.to_be_bytes());
        bundle.push(0);
        bundle.push(0);
        bundle.extend_from_slice(&total_size.to_be_bytes());
        bundle.extend_from_slice(&(info.len() as u32).to_be_bytes());
        bundle.extend_from_slice(&(info.len() as u32).to_be_bytes());
        bundle.extend_from_slice(&0_u32.to_be_bytes());
        bundle.append(&mut info);
        bundle
    }

    fn minimal_game(root: &tempfile::TempDir) -> (PathBuf, PathBuf, PathBuf) {
        let data_dir = root.path().join("TheBazaar_Data");
        let aa_dir = data_dir.join("StreamingAssets/aa");
        let bundle_dir = aa_dir.join("StandaloneWindows64");
        std::fs::create_dir_all(&bundle_dir).unwrap();
        std::fs::write(aa_dir.join("catalog.bin"), minimal_addressables_catalog()).unwrap();
        std::fs::write(
            bundle_dir.join("skills_assets_all.bundle"),
            minimal_empty_unityfs_bundle(),
        )
        .unwrap();

        let game_data_path = root.path().join("GameData.db");
        {
            let db = Connection::open(&game_data_path).unwrap();
            db.execute_batch(
                "CREATE TABLE cards (Id TEXT, Data TEXT);
                 CREATE TABLE tooltips (data TEXT);",
            )
            .unwrap();
            let item = json!({
                "$type": "TCardItem",
                "ArtKey": "draft",
                "Size": "Small",
                "StartingTier": "Bronze",
                "Localization": { "Title": { "Text": "Mantis Shrimp" } },
                "Tiers": {
                    "Bronze": {
                        "Attributes": {},
                        "AbilityIds": [],
                        "AuraIds": [],
                        "TooltipIds": []
                    }
                },
                "Abilities": {},
                "Auras": {},
                "Tooltips": []
            });
            db.execute(
                "INSERT INTO cards VALUES (?1, ?2)",
                ("aaaa", item.to_string()),
            )
            .unwrap();
            db.execute("INSERT INTO tooltips VALUES (?1)", ("{}",))
                .unwrap();
        }

        let translations_path = root.path().join("zh-CN.bytes");
        {
            let zh = Connection::open(&translations_path).unwrap();
            zh.execute_batch("CREATE TABLE translation (hash TEXT, text TEXT);")
                .unwrap();
        }

        (data_dir, game_data_path, translations_path)
    }

    #[test]
    fn corrupt_previous_index_falls_back_to_full_rebuild() {
        let root = tempfile::tempdir().unwrap();
        let (data_dir, game_data_path, translations_path) = minimal_game(&root);
        let out_dir = root.path().join("out");
        std::fs::create_dir_all(&out_dir).unwrap();
        let corrupt_index = out_dir.join("index.json");
        std::fs::write(&corrupt_index, "{truncated corrupt json").unwrap();

        let summary = extract(&Inputs {
            data_dir: &data_dir,
            game_data: &game_data_path,
            translations: &translations_path,
            previous: Some(&corrupt_index),
            out_dir: &out_dir,
            buildid: None,
            gamedata_etag: None,
            zh_etag: None,
            publication: false,
            art_cache: None,
            require_fx: false,
            progress: None,
            threads: 1,
        })
        .unwrap();

        assert_eq!(summary.names, 1);
        let rebuilt: Json =
            serde_json::from_str(&std::fs::read_to_string(&corrupt_index).unwrap()).unwrap();
        assert_eq!(rebuilt["names"]["aaaa"], "Mantis Shrimp");
    }

    #[test]
    fn hotfix_skips_unresolved_art_but_rebuilds_for_new_or_invalid_inputs() -> Result<()> {
        let root = tempfile::tempdir()?;
        let (data, db, zh) = minimal_game(&root);
        let out = root.path().join("out");
        let cache_path = out.join(ART_CACHE_FILE);
        let absent = root.path().join("absent");
        let progress = std::cell::Cell::new((0, 1));
        let mut inputs = Inputs {
            data_dir: &data,
            game_data: &db,
            translations: &zh,
            previous: None,
            out_dir: &out,
            buildid: None,
            gamedata_etag: None,
            zh_etag: None,
            publication: false,
            require_fx: false,
            threads: 1,
            progress: Some(&|n, total| progress.set((n, total))),
            art_cache: Some(ArtCacheOptions {
                export_format: "7",
                catalog_hash: "build",
                use_existing_cache: true,
            }),
        };
        extract(&inputs)?;
        // Empty UnityFS has no static sprites. Supply a complete static set so
        // this fixture can exercise the same hit path as an installed game.
        let mut cache = ArtCache::load(&inputs);
        assert!(!cache.needs_work(Bucket::Item, "draft"));
        let file = Asset::Art.write(&out, b"static")?;
        for (hero, _) in HERO_CODES {
            cache.heroes.insert(
                hero.into(),
                HeroIcons {
                    portrait: Some(file.clone()),
                    emblem: Some(file.clone()),
                },
            );
        }
        cache.icons.insert("ammo".into(), file.clone());
        cache.card_chrome.insert("frame".into(), file);
        cache.save(&out)?;
        let valid = std::fs::read(&cache_path)?;
        inputs.data_dir = &absent;
        inputs.zh_etag = Some("changed".into());
        Connection::open(&db)?.execute(
            "UPDATE cards SET Data = replace(Data, 'Mantis Shrimp', 'Updated')",
            [],
        )?;
        progress.set((0, 1));
        extract(&inputs)?;
        assert_eq!(progress.get().0, progress.get().1);
        let index: Json = serde_json::from_slice(&std::fs::read(out.join("index.json"))?)?;
        assert_eq!(index["names"]["aaaa"], "Updated");
        inputs.publication = true;
        assert!(extract(&inputs)
            .unwrap_err()
            .to_string()
            .contains("catalog.bin"));
        assert_eq!(std::fs::read(&cache_path)?, valid);
        inputs.publication = false;
        inputs.art_cache.as_mut().unwrap().catalog_hash = "new";
        assert!(extract(&inputs).is_err());
        inputs.art_cache.as_mut().unwrap().catalog_hash = "build";
        inputs.art_cache.as_mut().unwrap().use_existing_cache = false;
        assert!(extract(&inputs).is_err());
        inputs.data_dir = &data;
        extract(&inputs)?;
        assert_ne!(std::fs::read(&cache_path)?, valid);
        inputs.art_cache.as_mut().unwrap().use_existing_cache = true;
        std::fs::write(&cache_path, "{broken")?;
        extract(&inputs)?;
        assert!(!ArtCache::load(&inputs).needs_work(Bucket::Item, "draft"));
        Ok(())
    }
}

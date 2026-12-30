//! Exercise the public exporter against real binary formats without a game install.
#[path = "fixtures/catalog.rs"]
mod catalog;
#[path = "fixtures/unity.rs"]
mod unity;

use anyhow::Result;
use card_catalog::{extract, ArtCacheOptions, Inputs, ART_CACHE_FILE};
use rusqlite::Connection;
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::fs;

#[test]
fn skill_pixels_and_cache_survive_a_hotfix_and_rebuild_on_invalid_inputs() -> Result<()> {
    let root = tempfile::tempdir()?;
    let data = root.path();
    let aa = data.join("StreamingAssets/aa");
    let bundles = aa.join("StandaloneWindows64");
    fs::create_dir_all(&bundles)?;
    fs::write(aa.join("catalog.bin"), catalog::catalog(2).0)?;
    let source = bundles.join("skills_assets_all.bundle");
    fs::write(&source, unity::bundle())?;
    let db = data.join("GameData.db");
    let zh = data.join("zh-CN.bytes");
    Connection::open(&zh)?.execute_batch("CREATE TABLE translation (hash TEXT, text TEXT)")?;
    let conn = Connection::open(&db)?;
    conn.execute_batch(
        "CREATE TABLE cards (Id TEXT, Data TEXT);
        CREATE TABLE tooltips (data TEXT); INSERT INTO tooltips VALUES ('{}');",
    )?;
    let card = json!({
        "$type":"TCardSkill","ArtKey":"draft","StartingTier":"Bronze",
        "Localization":{"Title":{"Text":"North Star"}},
        "Tiers":{"Bronze":{"Attributes":{},"AbilityIds":[],"AuraIds":[],"TooltipIds":[]}},
        "Abilities":{},"Auras":{},"Tooltips":[]
    });
    conn.execute("INSERT INTO cards VALUES ('aaaa', ?1)", [card.to_string()])?;
    let out = data.join("out");
    let mut inputs = Inputs {
        data_dir: data,
        game_data: &db,
        translations: &zh,
        previous: None,
        out_dir: &out,
        buildid: None,
        gamedata_etag: None,
        zh_etag: None,
        publication: false,
        require_fx: false,
        progress: None,
        threads: 1,
        art_cache: Some(ArtCacheOptions {
            export_format: "7",
            catalog_hash: "build",
            use_existing_cache: true,
        }),
    };
    let index =
        || -> Result<Value> { Ok(serde_json::from_slice(&fs::read(out.join("index.json"))?)?) };
    let manifest = || -> Result<Value> {
        Ok(serde_json::from_slice(&fs::read(
            out.join(ART_CACHE_FILE),
        )?)?)
    };
    assert_eq!(extract(&inputs)?.skills, (1, 1));
    let first = index()?;
    assert_eq!(first["names"]["aaaa"], "North Star");
    let name = first["cards"]["aaaa"].as_str().unwrap();
    assert_eq!(manifest()?["cards_by_art"]["skill:draft"], name);
    let output = out.join(name);
    let webp = fs::read(&output)?;
    let digest = Sha256::digest(&webp);
    let stem = name.strip_suffix(".webp").unwrap();
    assert_eq!(stem.len(), 20);
    for (i, byte) in digest[..10].iter().enumerate() {
        assert_eq!(&stem[2 * i..2 * i + 2], format!("{byte:02x}"));
    }
    let mut pixels = [0u8; 8];
    // SAFETY: both slices live throughout the call and the decoder checks capacity.
    let decoded = unsafe {
        libwebp_sys::WebPDecodeRGBAInto(
            webp.as_ptr(),
            webp.len(),
            pixels.as_mut_ptr(),
            pixels.len(),
            4,
        )
    };
    assert!(!decoded.is_null());
    // Unity rows are bottom-up. Lossy RGB can round, alpha must be exact.
    assert!(pixels[..3].iter().all(|&v| v >= 250), "{pixels:?}");
    assert!(pixels[4..7].iter().all(|&v| v <= 5), "{pixels:?}");
    assert_eq!([pixels[3], pixels[7]], [128, 255]);

    fs::remove_file(&source)?;
    conn.execute(
        "UPDATE cards SET Data=replace(Data,'North Star','Polaris')",
        [],
    )?;
    assert_eq!(extract(&inputs)?.skills, (1, 1));
    assert_eq!(index()?["names"]["aaaa"], "Polaris");
    assert_eq!(index()?["cards"]["aaaa"], name);
    for (hash, format) in [("next", "7"), ("next", "8")] {
        inputs.art_cache = Some(ArtCacheOptions {
            catalog_hash: hash,
            export_format: format,
            use_existing_cache: true,
        });
        assert!(extract(&inputs)
            .unwrap_err()
            .to_string()
            .contains("no card or skill bundles"));
        fs::write(&source, unity::bundle())?;
        assert_eq!(extract(&inputs)?.skills, (1, 1));
        assert_eq!(manifest()?["catalog_hash"], hash);
        assert_eq!(manifest()?["export_format"], format);
        fs::remove_file(&source)?;
    }
    for modified in [true, false] {
        if modified {
            let mut corrupt = webp.clone();
            corrupt[0] ^= 1;
            fs::write(&output, corrupt)?;
        } else {
            fs::remove_file(&output)?;
        }
        assert!(extract(&inputs)
            .unwrap_err()
            .to_string()
            .contains("no card or skill bundles"));
        fs::write(&source, unity::bundle())?;
        assert_eq!(extract(&inputs)?.skills, (1, 1));
        assert_eq!(fs::read(&output)?, webp);
        assert_eq!(index()?["cards"]["aaaa"], name);
        fs::remove_file(&source)?;
    }
    Ok(())
}

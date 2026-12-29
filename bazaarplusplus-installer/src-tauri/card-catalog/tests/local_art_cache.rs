//! Opt-in integration test with the installed game's Unity bundles. The databases
//! are copied into a temporary directory before simulating an official hotfix.
use anyhow::Result;
use card_catalog::{extract, ArtCacheOptions, Inputs, ART_CACHE_FILE};
use rusqlite::Connection;
use serde_json::Value;
use std::fs;
use std::path::PathBuf;

#[test]
#[ignore = "requires BPP_GAME_DATA_DIR and BPP_GAME_CACHE_DIR"]
fn real_hotfix_matches_full_export_and_repairs_deleted_files() -> Result<()> {
    let data = PathBuf::from(std::env::var("BPP_GAME_DATA_DIR")?);
    let source = PathBuf::from(std::env::var("BPP_GAME_CACHE_DIR")?);
    let temp = tempfile::tempdir()?;
    let db = temp.path().join("GameData.db");
    let zh = temp.path().join("zh-CN.bytes");
    fs::copy(source.join("GameData.db"), &db)?;
    fs::copy(source.join("translations/zh-CN.bytes"), &zh)?;
    let conn = Connection::open(&db)?;
    // Keep the test small while exercising real item materials, skills and layers.
    conn.execute_batch(
        "DELETE FROM cards WHERE Id NOT IN (
           SELECT Id FROM (SELECT Id, row_number() OVER (
             PARTITION BY json_extract(CAST(Data AS TEXT), '$.$type') ORDER BY Id
           ) AS n FROM cards) WHERE n <= 4
         );
         CREATE TABLE new_card AS SELECT * FROM cards
           WHERE json_extract(CAST(Data AS TEXT), '$.$type') = 'TCardItem' LIMIT 1;
         DELETE FROM cards WHERE Id IN (SELECT Id FROM new_card);
         INSERT INTO cards SELECT 'draft', CAST(json_set(CAST(Data AS TEXT), '$.ArtKey', 'missing-draft') AS BLOB) FROM new_card;"
    )?;
    let out = temp.path().join("local");
    let index = out.join("index.json");
    let sidecar = out.join(ART_CACHE_FILE);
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
        progress: None,
        threads: 4,
        art_cache: Some(ArtCacheOptions {
            export_format: "7",
            catalog_hash: "build",
            use_existing_cache: true,
        }),
    };
    let first = extract(&inputs)?;
    let cached: Value = serde_json::from_slice(&fs::read(&sidecar)?)?;
    assert!(cached["unresolved_art"]
        .as_array()
        .unwrap()
        .contains(&Value::from("item:missing-draft")));
    conn.execute_batch("INSERT INTO cards SELECT * FROM new_card;")?;
    inputs.previous = Some(&index);
    inputs.gamedata_etag = Some("hotfix".into());
    let partial = extract(&inputs)?;
    assert_eq!(partial.items.0, first.items.0 + 1);
    let expected = fs::read(&index)?;
    let absent = temp.path().join("no-game-files");
    inputs.data_dir = &absent;
    let hit = extract(&inputs)?;
    assert_eq!(hit.json(), partial.json());
    assert_eq!(fs::read(&index)?, expected);

    let clean = temp.path().join("clean");
    inputs.data_dir = &data;
    inputs.previous = None;
    inputs.out_dir = &clean;
    inputs.art_cache.as_mut().unwrap().use_existing_cache = false;
    let full = extract(&inputs)?;
    assert_eq!(fs::read(clean.join("index.json"))?, expected);
    assert_eq!(full.json(), hit.json());
    for name in full.text.values().chain(full.encounter_files.values()) {
        assert_eq!(fs::read(clean.join(name))?, fs::read(out.join(name))?);
    }
    inputs.out_dir = &out;
    inputs.art_cache.as_mut().unwrap().use_existing_cache = true;
    let cache: Value = serde_json::from_slice(&fs::read(&sidecar)?)?;
    let (key, fx) = cache["fx_by_art"]
        .as_object()
        .unwrap()
        .iter()
        .next()
        .unwrap();
    let layers = cache["layers_by_art"]
        .as_object()
        .unwrap()
        .values()
        .next()
        .unwrap();
    for file in [
        &cache["cards_by_art"][format!("item:{key}")],
        &fx["file"],
        &fx["textures"][0],
        &layers["portrait"],
    ] {
        let name = file.as_str().unwrap();
        fs::remove_file(out.join(name))?;
        assert_eq!(extract(&inputs)?.json(), full.json());
        assert_eq!(fs::read(out.join(name))?, fs::read(clean.join(name))?);
        assert_eq!(fs::read(&index)?, expected);
    }
    // Publication must ignore even explicitly supplied local cache options.
    conn.execute_batch("DELETE FROM cards WHERE Id = 'draft' OR json_extract(CAST(Data AS TEXT), '$.$type') != 'TCardItem'")?;
    let published = temp.path().join("publication");
    inputs.out_dir = &published;
    inputs.publication = true;
    extract(&inputs)?;
    assert!(!published.join(ART_CACHE_FILE).exists());
    Ok(())
}

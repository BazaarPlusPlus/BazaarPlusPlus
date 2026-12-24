//! A snapshot of the captured installation, independent of the v1 screenshot window.
use crate::{
    card_catalog,
    history::{
        card_names::GameCardNames, hero::canonical_hero_id, mapper::map_battle_result,
        open_connection,
    },
    services::paths,
};
use rusqlite::{Connection, OptionalExtension};
use serde::{Deserialize, Serialize};
use std::{collections::BTreeMap, fs, path::Path};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct RawLiveOverlay {
    schema_version: u32,
    in_run: bool,
    #[serde(flatten)]
    run: Run,
    unlocked_stash_sockets_mask: u16,
    stash_cards: Vec<RawStashCard>,
}

struct LiveOverlay {
    run: Run,
    unlocked_stash_sockets_mask: u16,
    stash_cards: Vec<StashCard>,
}

#[derive(Default, Deserialize, Serialize)]
#[serde(rename_all(deserialize = "camelCase"))]
struct Run {
    run_id: Option<String>,
    hero: Option<String>,
    game_mode: Option<String>,
    day: Option<i64>,
    hour: Option<i64>,
    victories: Option<i64>,
    losses: Option<i64>,
    prestige: Option<i64>,
    level: Option<i64>,
    gold: Option<i64>,
    income: Option<i64>,
    player_rank: Option<String>,
    player_rating: Option<i64>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct RawStashCard {
    instance_id: String,
    template_id: String,
    name: Option<String>,
    size: u8,
    slot: Option<u8>,
    tier: Option<String>,
    enchant: Option<String>,
    attributes: BTreeMap<String, serde_json::Number>,
}

#[derive(Serialize)]
struct StashCard {
    instance_id: String,
    template_id: String,
    name: Option<String>,
    name_zh: Option<String>,
    size: u8,
    slot: u8,
    tier: Option<String>,
    enchant: Option<String>,
    attributes: BTreeMap<String, serde_json::Number>,
}

#[derive(Serialize)]
struct Battle {
    battle_id: String,
    day: Option<i64>,
    hour: Option<i64>,
    result: String,
    opponent_hero: Option<String>,
    opponent_name: Option<String>,
    opponent_rank: Option<String>,
    opponent_rating: Option<i64>,
}

#[derive(Serialize)]
pub(super) struct StreamOverlayV2State {
    mode: &'static str,
    in_run: bool,
    run: Option<Run>,
    battles: Vec<Battle>,
    stash_available: bool,
    unlocked_stash_sockets_mask: Option<u16>,
    stash_cards: Vec<StashCard>,
    catalog_revision: Option<String>,
}

fn read_live(game: &Path) -> Option<LiveOverlay> {
    let bytes = fs::read(paths::live_overlay_path(game)).ok()?;
    let raw: RawLiveOverlay = serde_json::from_slice(&bytes).ok()?;
    if raw.schema_version != 1 || !raw.in_run || raw.unlocked_stash_sockets_mask > 1023 {
        return None;
    }
    let stash_cards = raw
        .stash_cards
        .into_iter()
        .filter_map(|card| {
            let slot = card.slot?;
            if !(1..=3).contains(&card.size) || slot > 10 - card.size {
                return None;
            }
            Some(StashCard {
                instance_id: card.instance_id,
                template_id: card.template_id,
                name: card.name,
                name_zh: None,
                size: card.size,
                slot,
                tier: card.tier,
                enchant: card.enchant,
                attributes: card.attributes,
            })
        })
        .collect();
    Some(LiveOverlay {
        run: raw.run,
        unlocked_stash_sockets_mask: raw.unlocked_stash_sockets_mask,
        stash_cards,
    })
}

fn stored_run(
    conn: &Connection,
    live: Option<&LiveOverlay>,
) -> rusqlite::Result<Option<(bool, Run)>> {
    // Never attach an unrelated run's battles while the mod is starting a new run.
    let id = live
        .and_then(|snapshot| snapshot.run.run_id.as_deref())
        .filter(|id| !id.is_empty());
    let filter = match (id, live) {
        (Some(_), _) => "where run_id = ?1",
        (None, Some(_)) => "where status = 'active'",
        (None, None) => "",
    };
    let sql = format!("select status = 'active', run_id, hero, game_mode,
        coalesce(final_day, day), coalesce(final_hour, hour), victories, losses, prestige, level, gold, income,
        coalesce(final_player_rank, player_rank), coalesce(final_player_rating, player_rating)
        from runs {filter}
        order by status = 'active' desc, coalesce(ended_at_ms, last_seen_at_ms) desc, run_id desc limit 1");
    conn.query_row(&sql, rusqlite::params_from_iter(id), |row| {
        Ok((
            row.get(0)?,
            Run {
                run_id: row.get(1)?,
                hero: row.get(2)?,
                game_mode: row.get(3)?,
                day: row.get(4)?,
                hour: row.get(5)?,
                victories: row.get(6)?,
                losses: row.get(7)?,
                prestige: row.get(8)?,
                level: row.get(9)?,
                gold: row.get(10)?,
                income: row.get(11)?,
                player_rank: row.get(12)?,
                player_rating: row.get(13)?,
            },
        ))
    })
    .optional()
}

impl Run {
    fn with_fallback(self, stored: Self) -> Self {
        Self {
            run_id: self.run_id.filter(|id| !id.is_empty()).or(stored.run_id),
            hero: self.hero.or(stored.hero),
            game_mode: self.game_mode.or(stored.game_mode),
            day: self.day.or(stored.day),
            hour: self.hour.or(stored.hour),
            victories: self.victories.or(stored.victories),
            losses: self.losses.or(stored.losses),
            prestige: self.prestige.or(stored.prestige),
            level: self.level.or(stored.level),
            gold: self.gold.or(stored.gold),
            income: self.income.or(stored.income),
            player_rank: self.player_rank.or(stored.player_rank),
            player_rating: self.player_rating.or(stored.player_rating),
        }
    }
}

fn battles(conn: &Connection, id: &str) -> rusqlite::Result<Vec<Battle>> {
    let mut statement = conn.prepare(
        "select battle_id, day, hour, result, lower(winner_combatant_id), opponent_hero,
                opponent_name, opponent_rank, opponent_rating
         from battles where run_id = ?1 and source = 'LOCAL' and upper(combat_kind) = 'PVP'
         order by coalesce(day, 0), coalesce(hour, 0), recorded_at_ms, battle_id",
    )?;
    let rows = statement.query_map([id], |row| {
        let result = match row.get::<_, Option<String>>(4)?.as_deref() {
            Some("player") => "win".to_owned(),
            Some("opponent") => "loss".to_owned(),
            _ => map_battle_result(row.get::<_, Option<String>>(3)?.as_deref()),
        };
        // An unresolved fight is still in progress. Don't count it as a loss.
        if result == "unknown" {
            return Ok(None);
        }
        Ok(Some(Battle {
            battle_id: row.get(0)?,
            day: row.get(1)?,
            hour: row.get(2)?,
            result,
            opponent_hero: row
                .get::<_, Option<String>>(5)?
                .as_deref()
                .map(canonical_hero_id),
            opponent_name: row.get(6)?,
            opponent_rank: row.get(7)?,
            opponent_rating: row.get(8)?,
        }))
    })?;
    rows.filter_map(Result::transpose).collect()
}

pub(super) fn snapshot(
    game: Option<&Path>,
    catalog: &Path,
    names: &GameCardNames,
) -> anyhow::Result<StreamOverlayV2State> {
    let mut state = StreamOverlayV2State {
        mode: "idle",
        in_run: false,
        run: None,
        battles: Vec::new(),
        stash_available: false,
        unlocked_stash_sockets_mask: None,
        stash_cards: Vec::new(),
        catalog_revision: card_catalog::current_revision(catalog),
    };
    let Some(game) = game else { return Ok(state) };
    let live = read_live(game);
    let db = paths::database_path(game);
    let connection = db.is_file().then(|| open_connection(&db)).transpose()?;
    let stored = connection
        .as_ref()
        .map(|conn| stored_run(conn, live.as_ref()))
        .transpose()?
        .flatten();
    let (mut run, in_run) = match (live, stored) {
        (_, Some((false, run))) => (run, false),
        (Some(live), stored) => {
            state.stash_available = true;
            state.unlocked_stash_sockets_mask = Some(live.unlocked_stash_sockets_mask);
            state.stash_cards = live.stash_cards;
            let ids = state
                .stash_cards
                .iter()
                .map(|card| card.template_id.clone())
                .collect::<Vec<_>>();
            let titles = names.titles(&ids);
            for card in &mut state.stash_cards {
                if let Some(title) = titles.get(&card.template_id) {
                    card.name_zh.clone_from(&title.zh);
                    if let Some(en) = title.en.as_deref().filter(|name| !name.trim().is_empty()) {
                        card.name = Some(en.to_owned());
                    }
                }
            }
            (
                live.run
                    .with_fallback(stored.map(|(_, run)| run).unwrap_or_default()),
                true,
            )
        }
        (None, Some((true, run))) => (run, true),
        (None, None) => return Ok(state),
    };
    run.hero = run.hero.as_deref().map(canonical_hero_id);
    if let (Some(conn), Some(id)) = (connection.as_ref(), run.run_id.as_deref()) {
        state.battles = battles(conn, id)?;
    }
    state.mode = if in_run { "live" } else { "recent" };
    state.in_run = in_run;
    state.run = Some(run);
    Ok(state)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::history::mod_schema::create_mod_schema;

    const LIVE: &str = r#"{
        "schemaVersion":1,"updatedAtMs":123,"inRun":true,"runId":"a","hero":"Vanessa",
        "day":6,"gold":0,"victories":4,"playerRank":"Legendary",
        "unlockedStashSocketsMask":515,"stashCards":[
            {"instanceId":"i","templateId":"fish","name":"","size":2,"slot":0,
             "tier":"Gold","enchant":"Fiery","attributes":{"Ammo":0,"AmmoMax":4,"DamageAmount":120}}
        ]
    }"#;

    fn seed(game: &Path) -> Connection {
        fs::create_dir_all(paths::bpp_data_dir(game)).unwrap();
        let db = Connection::open(paths::database_path(game)).unwrap();
        create_mod_schema(&db);
        db.execute_batch("
            insert into runs (run_id,started_at_ms,last_seen_at_ms,status,hero,game_mode,day,gold,player_rating)
            values ('a',1,2,'active','Mak','Ranked',5,20,1064),
                   ('b',2,3,'abandoned','Hero8','Normal',1,1,null);
            insert into battles (battle_id,source,run_id,recorded_at_ms,day,hour,combat_kind,result,winner_combatant_id,opponent_hero,local_payload_state)
            values ('second','LOCAL','a',5,2,6,'pvp',null,'Opponent','Mak','ready'),
                   ('first','LOCAL','a',9,1,6,'PVP',' Won ',null,'Hero8','ready'),
                   ('monster','LOCAL','a',3,2,3,'PVE','Win',null,null,'ready'),
                   ('other','LOCAL','b',1,1,6,'PVP','Lost',null,'Stelle','ready'),
                   ('pending','LOCAL','a',10,6,6,'PVP',null,null,'Jules','ready');").unwrap();
        db
    }

    #[test]
    fn live_values_and_localized_cards_join_only_the_matching_runs_finished_pvp() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        seed(game);
        fs::write(paths::live_overlay_path(game), LIVE).unwrap();
        fs::write(game.join("revision"), "abc\n").unwrap();
        fs::write(game.join("index.json"), "{}").unwrap();
        Connection::open(game.join("GameData.db")).unwrap().execute_batch(r#"
            create table cards (Id text, Data blob);
            insert into cards values ('fish','{"Localization":{"Title":{"Key":"1","Text":"Pufferfish"}}}');"#).unwrap();
        fs::create_dir(game.join("translations")).unwrap();
        Connection::open(game.join("translations/zh-CN.bytes")).unwrap().execute_batch(
            "create table translation (hash text, text text); insert into translation values ('1','河豚');").unwrap();
        let state = snapshot(Some(game), game, &GameCardNames::at(game.to_owned())).unwrap();
        assert_eq!(state.catalog_revision.as_deref(), Some("abc"));
        assert_eq!(state.mode, "live");
        assert!(state.in_run && state.stash_available);
        assert_eq!(state.unlocked_stash_sockets_mask, Some(515));
        let card = &state.stash_cards[0];
        assert_eq!(card.name.as_deref(), Some("Pufferfish"));
        assert_eq!(card.name_zh.as_deref(), Some("河豚"));
        assert_eq!(card.attributes["Ammo"].as_i64(), Some(0));
        let run = state.run.unwrap();
        assert_eq!(
            (run.day, run.gold, run.player_rating),
            (Some(6), Some(0), Some(1064))
        );
        assert_eq!(run.hero.as_deref(), Some("Vanessa"));
        assert_eq!(state.battles.len(), 2);
        assert_eq!(
            state.battles[0].opponent_hero.as_deref(),
            Some("TheDragons")
        );
        assert_eq!(state.battles[0].result, "win");
        assert_eq!(state.battles[1].result, "loss");
    }

    #[test]
    fn completion_overrides_stale_live_stash_even_with_a_newer_unrelated_run() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        seed(game).execute_batch("update runs set status='completed', final_day=7,final_player_rating=1100 where run_id='a'").unwrap();
        fs::write(paths::live_overlay_path(game), LIVE).unwrap();
        let state = snapshot(Some(game), game, &GameCardNames::none()).unwrap();
        assert_eq!(state.mode, "recent");
        assert!(!state.in_run && !state.stash_available);
        assert!(state.stash_cards.is_empty());
        let run = state.run.unwrap();
        assert_eq!((run.day, run.player_rating), (Some(7), Some(1100)));
        assert_eq!(state.battles.len(), 2);
    }

    #[test]
    fn missing_invalid_unsupported_or_inactive_file_prefers_active_then_most_recent() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        let db = seed(game);
        let read = || snapshot(Some(game), game, &GameCardNames::none()).unwrap();
        assert_eq!(read().mode, "live");
        for contents in [
            "{".to_owned(),
            LIVE.replace(":1,", ":2,"),
            LIVE.replace("true", "false"),
        ] {
            fs::write(paths::live_overlay_path(game), contents).unwrap();
            let state = read();
            assert!(state.in_run && !state.stash_available);
            assert_eq!(state.run.unwrap().run_id.as_deref(), Some("a"));
            assert!(state.stash_cards.is_empty());
        }
        fs::remove_file(paths::live_overlay_path(game)).unwrap();
        db.execute_batch("update runs set status='completed' where run_id='a'")
            .unwrap();
        let state = read();
        assert_eq!(state.mode, "recent");
        assert_eq!(state.run.unwrap().hero.as_deref(), Some("TheDragons"));
        assert_eq!(state.battles[0].battle_id, "other");
        db.execute_batch("delete from runs").unwrap();
        assert_eq!(read().mode, "idle");
    }

    #[test]
    fn live_file_works_before_database_creation_and_revision_requires_index() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        fs::create_dir_all(paths::bpp_data_dir(game)).unwrap();
        fs::write(game.join("revision"), "abc").unwrap();
        fs::write(paths::live_overlay_path(game), LIVE).unwrap();
        let state = snapshot(Some(game), game, &GameCardNames::none()).unwrap();
        assert!(state.stash_available && state.catalog_revision.is_none());
        assert!(!paths::database_path(game).exists());
        assert_eq!(
            snapshot(None, game, &GameCardNames::none()).unwrap().mode,
            "idle"
        );
    }

    #[test]
    fn unslotted_mid_drag_card_is_skipped_without_dropping_live_stash() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        fs::create_dir_all(paths::bpp_data_dir(game)).unwrap();
        let payload = r#"{"schemaVersion":1,"updatedAtMs":10,"inRun":true,"runId":"a","hero":"Vanessa","unlockedStashSocketsMask":515,"stashCards":[
          {"instanceId":"1","templateId":"fish","name":"Pufferfish","size":2,"slot":0,"tier":"Gold","enchant":"Fiery","attributes":{"DamageAmount":120}},
          {"instanceId":"2","templateId":"dragged","name":"Dragged","size":1,"slot":null,"tier":"Bronze","enchant":null,"attributes":{}}
        ]}"#;
        fs::write(paths::live_overlay_path(game), payload).unwrap();
        let state = snapshot(Some(game), game, &GameCardNames::none()).unwrap();
        assert_eq!(state.mode, "live");
        assert!(state.stash_available);
        assert_eq!(state.stash_cards.len(), 1);
        assert_eq!(state.stash_cards[0].instance_id, "1");
    }
}

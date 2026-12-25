//! A live + session-history snapshot for Stream Overlay v2.
use super::overlay_settings::{OverlaySettings, StreamOverlayDisplayMode, StreamOverlayVersion};
use crate::{
    card_catalog,
    history::{
        card_names::{DatabaseStamp, GameCardNames, TitleCache, TitleStamp},
        hero::canonical_hero_id,
        mapper::map_battle_result,
        open_connection,
    },
    services::paths,
};
use axum::body::Bytes;
use chrono::DateTime;
use rusqlite::{Connection, OptionalExtension};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, BTreeSet},
    fs,
    path::Path,
};

const HISTORY_RUN_LIMIT: i64 = 20;
const LEGACY_COMBAT_DELAY_MS: i64 = 25_000;

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct CombatPlayback {
    in_pvp_combat: Option<bool>,
    active_pvp_battle_id: Option<String>,
    active_pvp_day: Option<i64>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct RawLiveOverlay {
    schema_version: u32,
    in_run: bool,
    #[serde(flatten)]
    run: Run,
    #[serde(flatten)]
    combat: CombatPlayback,
    unlocked_stash_sockets_mask: u16,
    stash_cards: Vec<RawStashCard>,
}

struct LiveOverlay {
    run: Run,
    combat: CombatPlayback,
    unlocked_stash_sockets_mask: u16,
    stash_cards: Vec<OverlayCard>,
}

enum LiveFile {
    Active(Box<LiveOverlay>),
    Inactive,
    Missing,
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

#[derive(Clone, Serialize)]
struct OverlayCard {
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
    #[serde(skip)]
    recorded_at_ms: Option<i64>,
    day: Option<i64>,
    hour: Option<i64>,
    result: String,
    opponent_hero: Option<String>,
    opponent_name: Option<String>,
    opponent_rank: Option<String>,
    opponent_rating: Option<i64>,
}

#[derive(Clone, Serialize)]
struct HistoryRun {
    run_id: String,
    hero: String,
    victories: Option<i64>,
    losses: Option<i64>,
    prestige: Option<i64>,
    battle_count: Option<i64>,
    board_cards: Vec<OverlayCard>,
    strip_url: Option<String>,
}

#[derive(Serialize)]
struct EffectiveSettings {
    overlay_version: StreamOverlayVersion,
    display_mode: StreamOverlayDisplayMode,
    show_stash: bool,
    show_days: bool,
    show_history: bool,
}

#[derive(Serialize)]
pub(super) struct StreamOverlayV2State {
    #[serde(skip)]
    next_reveal_at: Option<i64>,
    mode: &'static str,
    in_run: bool,
    settings: EffectiveSettings,
    run: Option<Run>,
    battles: Vec<Battle>,
    stash_available: bool,
    unlocked_stash_sockets_mask: Option<u16>,
    stash_cards: Vec<OverlayCard>,
    history_runs: Vec<HistoryRun>,
    catalog_revision: Option<String>,
}

#[derive(Deserialize)]
struct SnapshotCardSet {
    status: String,
    #[serde(default)]
    items: Vec<SnapshotCard>,
}

#[derive(Deserialize)]
struct SnapshotCard {
    instance_id: String,
    template_id: String,
    #[serde(rename = "type")]
    kind: String,
    size: Option<String>,
    socket: Option<String>,
    tier: Option<String>,
    enchant: Option<String>,
    name: Option<String>,
    #[serde(default)]
    attributes: BTreeMap<String, serde_json::Number>,
}

fn parse_live(bytes: Option<&[u8]>) -> LiveFile {
    let Some(bytes) = bytes else {
        return LiveFile::Missing;
    };
    let Ok(raw) = serde_json::from_slice::<RawLiveOverlay>(bytes) else {
        return LiveFile::Missing;
    };
    if raw.schema_version != 1 {
        return LiveFile::Missing;
    }
    if !raw.in_run {
        return LiveFile::Inactive;
    }
    if raw.unlocked_stash_sockets_mask > 1023 {
        return LiveFile::Missing;
    }
    let stash_cards = raw
        .stash_cards
        .into_iter()
        .filter_map(|card| {
            let slot = card.slot?;
            if !(1..=3).contains(&card.size) || slot > 10 - card.size {
                return None;
            }
            Some(OverlayCard {
                instance_id: card.instance_id,
                template_id: card.template_id,
                name: card.name,
                name_zh: None,
                size: card.size,
                slot,
                tier: card.tier,
                enchant: card
                    .enchant
                    .filter(|value| !value.trim().is_empty() && value.trim() != "None"),
                attributes: card.attributes,
            })
        })
        .collect();
    LiveFile::Active(Box::new(LiveOverlay {
        run: raw.run,
        combat: raw.combat,
        unlocked_stash_sockets_mask: raw.unlocked_stash_sockets_mask,
        stash_cards,
    }))
}

fn parse_board_cards(json: Option<String>) -> Vec<OverlayCard> {
    let Some(json) = json else {
        return Vec::new();
    };
    let Ok(set) = serde_json::from_str::<SnapshotCardSet>(&json) else {
        return Vec::new();
    };
    if set.status != "Captured" {
        return Vec::new();
    }
    let mut cards: Vec<OverlayCard> = set
        .items
        .into_iter()
        .filter(|card| card.kind == "Item")
        .filter_map(|card| {
            let size = match card.size.as_deref() {
                Some("Medium") => 2,
                Some("Large") => 3,
                _ => 1,
            };
            let slot = card
                .socket
                .as_deref()
                .and_then(|socket| socket.strip_prefix("Socket_")?.parse::<u8>().ok())?;
            if slot > 10 - size {
                return None;
            }
            Some(OverlayCard {
                instance_id: card.instance_id,
                template_id: card.template_id,
                name: card.name.filter(|name| !name.trim().is_empty()),
                name_zh: None,
                size,
                slot,
                tier: card.tier,
                enchant: card
                    .enchant
                    .filter(|value| !value.trim().is_empty() && value.trim() != "None"),
                attributes: card.attributes,
            })
        })
        .collect();
    cards.sort_by(|left, right| {
        left.slot
            .cmp(&right.slot)
            .then_with(|| left.instance_id.cmp(&right.instance_id))
    });
    cards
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
                opponent_name, opponent_rank, opponent_rating, recorded_at_ms
         from battles where run_id = ?1 and source = 'LOCAL' and upper(combat_kind) like 'PVP%'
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
            recorded_at_ms: row.get(9)?,
        }))
    })?;
    rows.filter_map(Result::transpose).collect()
}

impl CombatPlayback {
    fn hide_unplayed(
        &self,
        battles: &mut Vec<Battle>,
        current_day: Option<i64>,
        now_ms: i64,
    ) -> Option<i64> {
        let mut next = None;
        match self.in_pvp_combat {
            Some(false) => {}
            Some(true) => {
                // Rows are ordered by day, hour and recording time. Never hide an
                // earlier day when the new battle hasn't reached SQLite yet.
                let active = self
                    .active_pvp_battle_id
                    .as_deref()
                    .and_then(|id| battles.iter().position(|battle| battle.battle_id == id))
                    .or_else(|| {
                        self.active_pvp_day.and_then(|day| {
                            battles.iter().rposition(|battle| battle.day == Some(day))
                        })
                    })
                    .or_else(|| {
                        current_day.and_then(|day| {
                            battles.iter().rposition(|battle| battle.day >= Some(day))
                        })
                    });
                if let Some(index) = active {
                    battles.remove(index);
                }
            }
            None => battles.retain(|battle| {
                !battle.recorded_at_ms.is_some_and(|recorded| {
                    let reveal = recorded.saturating_add(LEGACY_COMBAT_DELAY_MS);
                    if now_ms < reveal {
                        // Future timestamps become hidden only when their window starts.
                        let transition = if now_ms < recorded { recorded } else { reveal };
                        next = Some(next.map_or(transition, |old: i64| old.min(transition)));
                    }
                    (0..LEGACY_COMBAT_DELAY_MS).contains(&now_ms.saturating_sub(recorded))
                })
            }),
        }
        next
    }
}

fn from_millis(value: &str) -> i64 {
    DateTime::parse_from_rfc3339(value.trim())
        .map(|parsed| parsed.timestamp_millis())
        .unwrap_or(i64::MAX)
}

fn history_runs(conn: &Connection, from: Option<&str>) -> rusqlite::Result<Vec<HistoryRun>> {
    let run_time = "coalesce(r.ended_at_ms, r.last_seen_at_ms, r.started_at_ms)";
    let time_clause = if from.is_some() {
        format!("and {run_time} >= ?1")
    } else {
        String::new()
    };
    let limit_param = if from.is_some() { "?2" } else { "?1" };
    let sql = format!(
        "select
            r.run_id,
            r.hero,
            r.victories,
            r.losses,
            r.prestige,
            coalesce(r.final_day, r.day) as battle_count,
            (
                select s.player_hand_json
                from battles b
                join battle_snapshots s on s.battle_id = b.battle_id
                where b.run_id = r.run_id
                  and b.source = 'LOCAL'
                  and case when json_valid(s.player_hand_json)
                    then json_extract(s.player_hand_json, '$.status') end = 'Captured'
                order by b.recorded_at_ms desc, b.battle_id desc
                limit 1
            ) as final_hand_json,
            (
                select rs.screenshot_id
                from run_screenshots rs
                where rs.run_id = r.run_id and rs.capture_source = 'end_of_run_auto'
                order by rs.is_primary desc, rs.captured_at_ms desc, rs.screenshot_id desc
                limit 1
            ) as screenshot_id
        from runs r
        where r.status = 'completed'
          {time_clause}
        order by {run_time} desc, r.run_id desc
        limit {limit_param}"
    );
    let mut stmt = conn.prepare(&sql)?;
    let map_row = |row: &rusqlite::Row<'_>| -> rusqlite::Result<HistoryRun> {
        let hero_raw: String = row.get(1)?;
        let board_cards = parse_board_cards(row.get(6)?);
        let screenshot_id: Option<String> = row.get(7)?;
        Ok(HistoryRun {
            run_id: row.get(0)?,
            hero: canonical_hero_id(&hero_raw),
            victories: row.get(2)?,
            losses: row.get(3)?,
            prestige: row.get(4)?,
            battle_count: row.get(5)?,
            board_cards,
            strip_url: screenshot_id.map(|id| format!("/images/{id}/strip")),
        })
    };
    let rows = if let Some(from) = from {
        stmt.query_map((from_millis(from), HISTORY_RUN_LIMIT), map_row)?
            .collect::<rusqlite::Result<Vec<_>>>()?
    } else {
        stmt.query_map([HISTORY_RUN_LIMIT], map_row)?
            .collect::<rusqlite::Result<Vec<_>>>()?
    };
    Ok(rows)
}

fn enrich_card_names(
    cards: &mut [&mut OverlayCard],
    names: &GameCardNames,
    cache: &mut TitleCache,
    stamp: &TitleStamp,
) -> bool {
    let ids: Vec<String> = cards
        .iter()
        .map(|card| card.template_id.clone())
        .collect::<BTreeSet<_>>()
        .into_iter()
        .collect();
    if ids.is_empty() {
        return true;
    }
    let titles = match cache.resolve(names, stamp, ids) {
        Ok(titles) => titles,
        Err(error) => {
            eprintln!("cannot read overlay card titles: {error}");
            return false;
        }
    };
    for card in cards {
        if let Some(Some(title)) = titles.get(&card.template_id) {
            card.name_zh.clone_from(&title.zh);
            if let Some(en) = title.en.as_deref().filter(|name| !name.trim().is_empty()) {
                card.name = Some(en.to_owned());
            }
        }
    }
    true
}

#[derive(Clone, PartialEq)]
struct HistoryKey {
    db: Option<DatabaseStamp>,
    from: Option<String>,
}

#[derive(PartialEq)]
struct SnapshotKey {
    history: HistoryKey,
    titles: TitleStamp,
    revision: Option<String>,
    settings: OverlaySettings,
    running: bool,
    live: Option<Vec<u8>>,
}

struct CachedResponse {
    key: SnapshotKey,
    next_reveal_at: Option<i64>,
    bytes: Bytes,
    tag: String,
}

#[derive(Default)]
pub(super) struct SnapshotCache {
    response: Option<CachedResponse>,
    history: Option<(HistoryKey, Vec<HistoryRun>)>,
    titles: TitleCache,
}

#[derive(Clone, Copy)]
pub(super) struct Poll<'a> {
    pub game: Option<&'a Path>,
    pub catalog: &'a Path,
    pub names: &'a GameCardNames,
    pub from: Option<&'a str>,
    pub settings: OverlaySettings,
    pub game_running: bool,
}

impl Poll<'_> {
    fn live_bytes(&self) -> Option<Vec<u8>> {
        self.game
            .filter(|_| self.game_running)
            .and_then(|game| fs::read(paths::live_overlay_path(game)).ok())
    }

    fn key(&self) -> SnapshotKey {
        SnapshotKey {
            history: HistoryKey {
                db: self
                    .game
                    .map(|game| DatabaseStamp::read(&paths::database_path(game))),
                from: self.from.map(str::to_owned),
            },
            titles: self.names.stamp(),
            revision: card_catalog::current_revision(self.catalog),
            settings: self.settings,
            running: self.game_running,
            live: self.live_bytes(),
        }
    }
}

impl SnapshotCache {
    pub(super) fn poll(&mut self, input: Poll<'_>, now_ms: i64) -> anyhow::Result<(Bytes, String)> {
        let mut key = input.key();
        if let Some(hit) = &self.response {
            if hit.key == key && hit.next_reveal_at.is_none_or(|deadline| now_ms < deadline) {
                return Ok((hit.bytes.clone(), hit.tag.clone()));
            }
        }
        let (state, cacheable) = build_snapshot(self, input, &mut key, now_ms)?;
        let bytes = Bytes::from(serde_json::to_vec(&state)?);
        let digest: String = Sha256::digest(&bytes)
            .iter()
            .map(|byte| format!("{byte:02x}"))
            .collect();
        let tag = format!(r#""{digest}""#);
        self.response = cacheable.then(|| CachedResponse {
            key,
            next_reveal_at: state.next_reveal_at,
            bytes: bytes.clone(),
            tag: tag.clone(),
        });
        Ok((bytes, tag))
    }
}

fn build_snapshot(
    cache: &mut SnapshotCache,
    input: Poll<'_>,
    key: &mut SnapshotKey,
    now_ms: i64,
) -> anyhow::Result<(StreamOverlayV2State, bool)> {
    let Poll {
        game,
        settings: overlay_settings,
        game_running,
        names,
        from,
        ..
    } = input;
    let mut state = StreamOverlayV2State {
        next_reveal_at: None,
        mode: "idle",
        in_run: false,
        settings: EffectiveSettings {
            overlay_version: overlay_settings.overlay_version,
            display_mode: overlay_settings.display_mode,
            show_stash: overlay_settings.v2.show_stash,
            show_days: overlay_settings.v2.show_days,
            show_history: overlay_settings.v2.show_history,
        },
        run: None,
        battles: Vec::new(),
        stash_available: false,
        unlocked_stash_sockets_mask: None,
        stash_cards: Vec::new(),
        history_runs: Vec::new(),
        catalog_revision: key.revision.clone(),
    };
    let Some(game) = game else {
        return Ok((state, true));
    };
    let db = paths::database_path(game);
    let mut db = db.is_file().then(|| open_connection(&db)).transpose()?;
    let connection = db.as_mut().map(Connection::transaction).transpose()?;
    let mut stable = true;
    if let Some(conn) = connection.as_ref() {
        // Pin SQLite before sampling live flags even when history is cached or disabled.
        // A capture must never pair an old combat flag with a newly committed result.
        stable = key
            .history
            .db
            .as_ref()
            .expect("game database stamp")
            .pin_matches(conn)?;
        if state.settings.show_history {
            if !stable {
                state.history_runs = history_runs(conn, from)?;
            } else if let Some((_, runs)) = cache
                .history
                .as_ref()
                .filter(|(old, _)| old == &key.history)
            {
                state.history_runs = runs.clone();
            } else {
                state.history_runs = history_runs(conn, from)?;
                cache.history = Some((key.history.clone(), state.history_runs.clone()));
            }
        }
    }

    let live_file = if game_running {
        key.live = input.live_bytes();
        parse_live(key.live.as_deref())
    } else {
        LiveFile::Inactive
    };
    if !matches!(live_file, LiveFile::Inactive) {
        let live = match live_file {
            LiveFile::Active(live) => Some(live),
            _ => None,
        };
        let stored = connection
            .as_ref()
            .map(|conn| stored_run(conn, live.as_deref()))
            .transpose()?
            .flatten();
        let mut combat = CombatPlayback::default();
        let active = match (live, stored) {
            (_, Some((false, run))) => Some((run, false)),
            (Some(live), stored) => {
                combat = live.combat;
                state.stash_available = true;
                state.unlocked_stash_sockets_mask = Some(live.unlocked_stash_sockets_mask);
                state.stash_cards = live.stash_cards;
                Some((
                    live.run
                        .with_fallback(stored.map(|(_, run)| run).unwrap_or_default()),
                    true,
                ))
            }
            (None, Some((true, run))) => Some((run, true)),
            (None, None) => None,
        };
        if let Some((mut run, in_run)) = active {
            run.hero = run.hero.as_deref().map(canonical_hero_id);
            if let (Some(conn), Some(id)) = (connection.as_ref(), run.run_id.as_deref()) {
                state.battles = battles(conn, id)?;
                if in_run {
                    state.next_reveal_at =
                        combat.hide_unplayed(&mut state.battles, run.day, now_ms);
                }
            }
            state.mode = if in_run { "live" } else { "recent" };
            state.in_run = in_run;
            state.run = Some(run);
        }
    }

    drop(connection);

    let mut all_cards: Vec<&mut OverlayCard> = state
        .stash_cards
        .iter_mut()
        .chain(
            state
                .history_runs
                .iter_mut()
                .flat_map(|run| run.board_cards.iter_mut()),
        )
        .collect();
    let cacheable = enrich_card_names(&mut all_cards, names, &mut cache.titles, &key.titles);
    Ok((state, stable && cacheable))
}

#[cfg(test)]
fn snapshot(
    game: Option<&Path>,
    catalog: &Path,
    names: &GameCardNames,
    from: Option<&str>,
    overlay_settings: OverlaySettings,
    game_running: bool,
) -> anyhow::Result<StreamOverlayV2State> {
    let input = Poll {
        game,
        catalog,
        names,
        from,
        settings: overlay_settings,
        game_running,
    };
    Ok(build_snapshot(
        &mut SnapshotCache::default(),
        input,
        &mut input.key(),
        chrono::Utc::now().timestamp_millis(),
    )?
    .0)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::history::mod_schema::create_mod_schema;

    const LIVE: &str = r#"{"schemaVersion":1,"updatedAtMs":10,"inRun":true,"runId":"a","hero":"Vanessa","day":6,"victories":4,"losses":1,"gold":0,"playerRating":1064,"unlockedStashSocketsMask":515,"stashCards":[{"instanceId":"1","templateId":"fish","name":"Pufferfish","size":2,"slot":0,"tier":"Gold","enchant":"Fiery","attributes":{"DamageAmount":120,"AmmoMax":4,"Ammo":0}}]}"#;

    fn seed(game: &Path) -> Connection {
        fs::create_dir_all(paths::bpp_data_dir(game)).unwrap();
        let db = Connection::open(paths::database_path(game)).unwrap();
        create_mod_schema(&db);
        db.execute_batch(
            "insert into runs (run_id,started_at_ms,last_seen_at_ms,ended_at_ms,status,hero,game_mode,day,final_day,victories,losses,prestige,gold,player_rating)
             values ('a',1,2,null,'active','Vanessa','Ranked',5,null,3,1,16,12,1000),
                    ('b',1,1767260400000,1767260400000,'completed','Hero8','Ranked',10,10,10,0,20,0,1050);
             insert into battles (battle_id,source,run_id,remote_battle_id,uploader_account_id,recorded_at_ms,day,hour,combat_kind,result,winner_combatant_id,opponent_hero,local_payload_state)
             values ('pve','LOCAL','a',null,null,1,1,1,'PVECombat','Won','player','Mak','ready'),
                    ('pvp2','LOCAL','a',null,null,3,2,5,'PVPCombat','Lost','opponent','Dooley','ready'),
                    ('pvp1','LOCAL','a',null,null,2,1,5,'PVP',null,'Player','Hero8','ready'),
                    ('ghost','GHOST',null,'r1','u1',4,3,5,'PVPCombat','Won','player','Stelle',null),
                    ('other','LOCAL','b',null,null,5,10,5,'PVPCombat','Won','player','Dooley','ready'),
                    ('pending','LOCAL','a',null,null,10,6,6,'PVPCombat',null,null,'Jules','ready');
             insert into battle_snapshots (battle_id, player_hand_json, player_skills_json, opponent_hand_json, opponent_skills_json)
             values ('other',
                '{\"status\":\"Captured\",\"items\":[{\"instance_id\":\"h1\",\"template_id\":\"fish\",\"type\":\"Item\",\"size\":\"Medium\",\"socket\":\"Socket_0\",\"tier\":\"Diamond\",\"enchant\":\"Obsidian\",\"name\":\"Pufferfish\",\"attributes\":{\"DamageAmount\":420}}]}',
                '{\"status\":\"CapturedEmpty\",\"items\":[]}',
                '{\"status\":\"CapturedEmpty\",\"items\":[]}',
                '{\"status\":\"CapturedEmpty\",\"items\":[]}');",
        )
        .unwrap();
        db
    }

    fn live_state(game: &Path) -> StreamOverlayV2State {
        snapshot(
            Some(game),
            game,
            &GameCardNames::none(),
            None,
            OverlaySettings::default(),
            true,
        )
        .unwrap()
    }

    #[test]
    fn playing_battle_is_hidden_by_id_even_after_the_legacy_window() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        let db = seed(game);
        db.execute_batch("update battles set result='Won' where battle_id='pending'")
            .unwrap();
        let mut live: serde_json::Value = serde_json::from_str(LIVE).unwrap();
        live["inPvpCombat"] = true.into();
        live["activePvpBattleId"] = "pending".into();
        live["activePvpDay"] = 2.into(); // The ID takes precedence over a stale day.
        fs::write(paths::live_overlay_path(game), live.to_string()).unwrap();
        let state = live_state(game);
        assert_eq!(state.run.unwrap().day, Some(6));
        assert_eq!(state.battles.len(), 2);
        assert_eq!(state.battles[1].battle_id, "pvp2");
        assert_eq!(state.stash_cards.len(), 1);
        assert_eq!(state.history_runs[0].run_id, "b");

        db.execute(
            "update battles set recorded_at_ms=?1 where battle_id='pending'",
            [chrono::Utc::now().timestamp_millis()],
        )
        .unwrap();
        live["inPvpCombat"] = false.into();
        fs::write(paths::live_overlay_path(game), live.to_string()).unwrap();
        let revealed = live_state(game);
        assert_eq!(revealed.battles[2].battle_id, "pending");
        assert!(serde_json::to_value(&revealed.battles[2])
            .unwrap()
            .get("recorded_at_ms")
            .is_none());
    }

    #[test]
    fn combat_without_a_matching_id_uses_active_day_then_latest_current_day() {
        let temp = tempfile::tempdir().unwrap();
        let db = seed(temp.path());
        let mut combat = CombatPlayback {
            in_pvp_combat: Some(true),
            ..Default::default()
        };
        let visible = |combat: &CombatPlayback, day| {
            let mut rows = battles(&db, "a").unwrap();
            combat.hide_unplayed(&mut rows, Some(day), 100_000);
            rows.into_iter()
                .map(|battle| battle.battle_id)
                .collect::<Vec<_>>()
        };
        // Capture can be published before the result exists.
        assert_eq!(visible(&combat, 6), ["pvp1", "pvp2"]);
        assert_eq!(visible(&combat, 2), ["pvp1"]);
        assert_eq!(visible(&combat, 1), ["pvp1"]);
        combat.active_pvp_day = Some(1);
        assert_eq!(visible(&combat, 2), ["pvp2"]);
        combat.active_pvp_battle_id = Some("missing".into());
        assert_eq!(visible(&combat, 2), ["pvp2"]);
        combat.active_pvp_day = Some(3);
        assert_eq!(visible(&combat, 2), ["pvp1"]);
    }

    #[test]
    fn legacy_delay_is_bounded_and_ignores_unknown_or_future_times() {
        let temp = tempfile::tempdir().unwrap();
        let db = seed(temp.path());
        for (recorded, hidden) in [
            (Some(50_000), true),
            (Some(25_001), true),
            (Some(25_000), false),
            (Some(50_001), false),
            (None, false),
            (Some(i64::MIN), false),
        ] {
            let mut rows = battles(&db, "a").unwrap();
            rows[1].recorded_at_ms = recorded;
            CombatPlayback::default().hide_unplayed(&mut rows, Some(2), 50_000);
            assert_eq!(rows.len(), if hidden { 1 } else { 2 }, "{recorded:?}");
            assert_eq!(rows[0].battle_id, "pvp1");
        }
    }

    #[test]
    fn legacy_or_missing_file_delays_only_the_live_run() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        let db = seed(game);
        db.execute(
            "update battles set recorded_at_ms=?1 where battle_id='pvp2'",
            [chrono::Utc::now().timestamp_millis()],
        )
        .unwrap();
        assert_eq!(live_state(game).battles.len(), 1);
        fs::write(paths::live_overlay_path(game), LIVE).unwrap();
        assert_eq!(live_state(game).battles.len(), 1);
        db.execute_batch("update runs set status='completed' where run_id='a'")
            .unwrap();
        let settled = live_state(game);
        assert_eq!(settled.mode, "recent");
        assert_eq!(settled.battles.len(), 2);
        assert_eq!(settled.history_runs.len(), 2);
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
        Connection::open(game.join("translations/zh-CN.bytes"))
            .unwrap()
            .execute_batch(
                "create table translation (hash text, text text); insert into translation values ('1','河豚');",
            )
            .unwrap();
        let state = snapshot(
            Some(game),
            game,
            &GameCardNames::at(game.to_owned()),
            None,
            OverlaySettings::default(),
            true,
        )
        .unwrap();
        assert_eq!(state.catalog_revision.as_deref(), Some("abc"));
        assert_eq!(state.mode, "live");
        assert!(state.in_run && state.stash_available);
        assert!(
            state.settings.show_stash && state.settings.show_days && state.settings.show_history
        );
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

        assert_eq!(state.history_runs.len(), 1);
        let hist = &state.history_runs[0];
        assert_eq!(hist.run_id, "b");
        assert_eq!(hist.hero, "TheDragons");
        assert_eq!(hist.victories, Some(10));
        assert_eq!(hist.prestige, Some(20));
        assert_eq!(hist.battle_count, Some(10));
        assert_eq!(hist.board_cards.len(), 1);
        assert_eq!(hist.board_cards[0].name_zh.as_deref(), Some("河豚"));
        assert_eq!(
            hist.board_cards[0].attributes["DamageAmount"].as_i64(),
            Some(420)
        );
    }

    #[test]
    fn session_from_window_filters_history_runs() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        seed(game);
        let before = snapshot(
            Some(game),
            game,
            &GameCardNames::none(),
            Some("2026-01-01T00:00:00Z"),
            OverlaySettings::default(),
            true,
        )
        .unwrap();
        assert_eq!(before.history_runs.len(), 1);
        let after = snapshot(
            Some(game),
            game,
            &GameCardNames::none(),
            Some("2026-01-02T00:00:00Z"),
            OverlaySettings::default(),
            true,
        )
        .unwrap();
        assert!(after.history_runs.is_empty());
    }

    #[test]
    fn completion_overrides_stale_live_stash_even_with_a_newer_unrelated_run() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        seed(game)
            .execute_batch(
                "update runs set status='completed', final_day=7,final_player_rating=1100 where run_id='a'",
            )
            .unwrap();
        fs::write(paths::live_overlay_path(game), LIVE).unwrap();
        let state = snapshot(
            Some(game),
            game,
            &GameCardNames::none(),
            None,
            OverlaySettings::default(),
            true,
        )
        .unwrap();
        assert_eq!(state.mode, "recent");
        assert!(!state.in_run && !state.stash_available);
        assert!(state.stash_cards.is_empty());
        let run = state.run.unwrap();
        assert_eq!((run.day, run.player_rating), (Some(7), Some(1100)));
        assert_eq!(state.battles.len(), 2);
    }

    #[test]
    fn inactive_file_or_stopped_game_hides_live_stash_while_keeping_history() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        let db = seed(game);
        let read = |running: bool| {
            snapshot(
                Some(game),
                game,
                &GameCardNames::none(),
                None,
                OverlaySettings::default(),
                running,
            )
            .unwrap()
        };

        // When the game process is stopped, even a stale inRun=true file and active SQLite row stay idle.
        fs::write(paths::live_overlay_path(game), LIVE).unwrap();
        let stopped = read(false);
        assert_eq!(stopped.mode, "idle");
        assert!(!stopped.in_run && !stopped.stash_available);
        assert!(stopped.run.is_none());
        assert!(stopped.battles.is_empty());
        assert!(stopped.stash_cards.is_empty());
        assert_eq!(stopped.history_runs.len(), 1);

        // When the mod explicitly reports inRun=false (main menu / paused run), hide live stash & days.
        fs::write(
            paths::live_overlay_path(game),
            LIVE.replace("true", "false"),
        )
        .unwrap();
        let inactive = read(true);
        assert_eq!(inactive.mode, "idle");
        assert!(!inactive.in_run && !inactive.stash_available);
        assert!(inactive.run.is_none());
        assert_eq!(inactive.history_runs.len(), 1);

        // Invalid or unsupported live file falls back to SQLite while keeping stash hidden.
        for contents in ["{".to_owned(), LIVE.replace(":1,", ":2,")] {
            fs::write(paths::live_overlay_path(game), contents).unwrap();
            let state = read(true);
            assert!(state.in_run && !state.stash_available);
            assert_eq!(state.run.unwrap().run_id.as_deref(), Some("a"));
            assert!(state.stash_cards.is_empty());
        }
        fs::remove_file(paths::live_overlay_path(game)).unwrap();
        db.execute_batch("update runs set status='completed' where run_id='a'")
            .unwrap();
        let state = read(true);
        assert_eq!(state.mode, "recent");
        assert_eq!(state.run.unwrap().hero.as_deref(), Some("TheDragons"));
        assert_eq!(state.battles[0].battle_id, "other");
        db.execute_batch("delete from runs").unwrap();
        assert_eq!(read(true).mode, "idle");
    }

    #[test]
    fn live_file_works_before_database_creation_and_revision_requires_index() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        fs::create_dir_all(paths::bpp_data_dir(game)).unwrap();
        fs::write(game.join("revision"), "abc").unwrap();
        fs::write(paths::live_overlay_path(game), LIVE).unwrap();
        let state = snapshot(
            Some(game),
            game,
            &GameCardNames::none(),
            None,
            OverlaySettings::default(),
            true,
        )
        .unwrap();
        assert!(state.stash_available && state.catalog_revision.is_none());
        assert!(!paths::database_path(game).exists());
        assert_eq!(
            snapshot(
                None,
                game,
                &GameCardNames::none(),
                None,
                OverlaySettings::default(),
                true,
            )
            .unwrap()
            .mode,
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
        let state = snapshot(
            Some(game),
            game,
            &GameCardNames::none(),
            None,
            OverlaySettings::default(),
            true,
        )
        .unwrap();
        assert_eq!(state.mode, "live");
        assert!(state.stash_available);
        assert_eq!(state.stash_cards.len(), 1);
        assert_eq!(state.stash_cards[0].instance_id, "1");
    }

    fn poll_input<'a>(game: &'a Path, names: &'a GameCardNames) -> Poll<'a> {
        Poll {
            game: Some(game),
            catalog: game,
            names,
            from: None,
            settings: Default::default(),
            game_running: true,
        }
    }

    #[test]
    fn cache_hits_until_exact_reveal_then_tracks_explicit_combat_flags() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        let db = seed(game);
        db.execute_batch(
            "update battles set result='Won', recorded_at_ms=100000 where battle_id='pending'",
        )
        .unwrap();
        fs::write(paths::live_overlay_path(game), LIVE).unwrap();
        let names = GameCardNames::none();
        let input = poll_input(game, &names);
        let mut cache = SnapshotCache::default();
        let count = |bytes: &Bytes| {
            serde_json::from_slice::<serde_json::Value>(bytes).unwrap()["battles"]
                .as_array()
                .unwrap()
                .len()
        };
        let (hidden, tag) = cache.poll(input, 100_000).unwrap();
        assert_eq!(count(&hidden), 2);
        let (hit, _) = cache.poll(input, 124_999).unwrap();
        assert_eq!(hit.as_ptr(), hidden.as_ptr());
        let (visible, new_tag) = cache.poll(input, 125_000).unwrap();
        assert_ne!(tag, new_tag);
        assert_eq!(count(&visible), 3);

        let mut live: serde_json::Value = serde_json::from_str(LIVE).unwrap();
        live["inPvpCombat"] = true.into();
        fs::write(paths::live_overlay_path(game), live.to_string()).unwrap();
        assert_eq!(count(&cache.poll(input, 150_000).unwrap().0), 2);
        assert_eq!(count(&cache.poll(input, 200_000).unwrap().0), 2);
        live["inPvpCombat"] = false.into();
        fs::write(paths::live_overlay_path(game), live.to_string()).unwrap();
        assert_eq!(count(&cache.poll(input, 200_001).unwrap().0), 3);
    }

    #[test]
    fn closed_wal_overlay_reuses_the_serialized_response() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        let writer = seed(game);
        writer
            .execute_batch("pragma journal_mode=wal; update runs set victories=8 where run_id='b'")
            .unwrap();
        drop(writer);
        let path = paths::database_path(game);
        for suffix in ["-wal", "-shm"] {
            let mut sidecar = path.as_os_str().to_owned();
            sidecar.push(suffix);
            assert!(!Path::new(&sidecar).exists());
        }
        let names = GameCardNames::none();
        let mut input = poll_input(game, &names);
        input.game_running = false;
        let mut cache = SnapshotCache::default();
        let (first, _) = cache.poll(input, 100_000).unwrap();
        let (second, _) = cache.poll(input, 100_350).unwrap();
        assert_eq!(
            serde_json::from_slice::<serde_json::Value>(&first).unwrap()["history_runs"][0]
                ["victories"],
            8
        );
        assert_eq!(first.as_ptr(), second.as_ptr());
    }

    #[test]
    fn same_length_wal_reuse_invalidates_overlay_and_history_pages() {
        use crate::history::{list_history_runs, RunQuery};

        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        let db = seed(game);
        let path = paths::database_path(game);
        let wal = path.with_file_name(format!(
            "{}-wal",
            path.file_name().unwrap().to_str().unwrap()
        ));
        db.execute_batch("pragma journal_mode=wal;
            update battle_snapshots set player_hand_json=replace(player_hand_json,'fish','tuna') where battle_id='other';
            pragma wal_checkpoint(passive);").unwrap();
        let metadata = |file: &Path| {
            let meta = file.metadata().unwrap();
            (meta.modified().unwrap(), meta.len())
        };
        let before = [metadata(&path), metadata(&wal)];
        let names = GameCardNames::none();
        let input = poll_input(game, &names);
        let mut cache = SnapshotCache::default();
        let mut overlay = || {
            let bytes = cache.poll(input, 100_000).unwrap().0;
            serde_json::from_slice::<serde_json::Value>(&bytes).unwrap()["history_runs"][0]
                ["board_cards"][0]["template_id"]
                .clone()
        };
        let page = || {
            list_history_runs(&path, &RunQuery::default(), 10, 0, str::to_string, &names).unwrap()
        };
        assert_eq!(overlay(), "tuna");
        assert_eq!(page().key_cards[0].template_id, "tuna");

        db.execute_batch("update battle_snapshots set player_hand_json=replace(player_hand_json,'tuna','fish') where battle_id='other'").unwrap();
        fs::File::options()
            .write(true)
            .open(&wal)
            .unwrap()
            .set_modified(before[1].0)
            .unwrap();
        assert_eq!([metadata(&path), metadata(&wal)], before);
        assert_eq!(overlay(), "fish");
        assert_eq!(page().key_cards[0].template_id, "fish");
    }

    #[test]
    fn commit_between_stamp_and_pin_bypasses_history_and_response_caches() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        let db = seed(game);
        db.execute_batch("pragma journal_mode=wal; update runs set victories=8 where run_id='b'")
            .unwrap();
        let names = GameCardNames::none();
        let input = poll_input(game, &names);
        let mut cache = SnapshotCache::default();
        cache.poll(input, 100_000).unwrap();
        let mut key = input.key();
        db.execute_batch("update runs set victories=9 where run_id='b'")
            .unwrap();
        let (state, cacheable) = build_snapshot(&mut cache, input, &mut key, 100_001).unwrap();
        assert!(!cacheable);
        assert_eq!(state.history_runs[0].victories, Some(9));
        assert_eq!(cache.history.unwrap().1[0].victories, Some(8));
    }

    #[test]
    fn cache_invalidates_on_wal_session_settings_and_title_changes() {
        let temp = tempfile::tempdir().unwrap();
        let game = temp.path();
        let db = seed(game);
        db.execute_batch("pragma journal_mode=wal; update runs set victories=8 where run_id='b'")
            .unwrap();
        let names = GameCardNames::at(game.to_owned());
        let mut input = poll_input(game, &names);
        let mut cache = SnapshotCache::default();
        let mut read = |input| {
            serde_json::from_slice::<serde_json::Value>(&cache.poll(input, 100_000).unwrap().0)
                .unwrap()
        };
        assert_eq!(read(input)["history_runs"][0]["victories"], 8);
        db.execute_batch("update runs set victories=9 where run_id='b'")
            .unwrap();
        assert_eq!(read(input)["history_runs"][0]["victories"], 9);
        let titles = Connection::open(game.join("GameData.db")).unwrap();
        titles
            .execute_batch(
                r#"create table cards(Id text,Data text);
          insert into cards values('fish','{"Localization":{"Title":{"Text":"New fish"}}}')"#,
            )
            .unwrap();
        assert_eq!(
            read(input)["history_runs"][0]["board_cards"][0]["name"],
            "New fish"
        );
        input.from = Some("2030-01-01T00:00:00Z");
        assert_eq!(read(input)["history_runs"], serde_json::json!([]));
        input.from = None;
        input.settings.v2.show_history = false;
        db.execute_batch("drop table run_screenshots").unwrap();
        assert_eq!(read(input)["history_runs"], serde_json::json!([]));
        input.settings.v2.show_history = true;
        assert!(cache.poll(input, 100_000).is_err());
    }
}

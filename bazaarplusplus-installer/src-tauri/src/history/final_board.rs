//! The mod owns the board JSON shape in `PvpBattleCardSetDocument`.

use super::{
    card_names::DatabaseStamp,
    dto::{HistoryBattleCard, HistoryHeroRating, HistorySummary},
    filter::{BoardItem, FinalBoards, RunCondition, RunQuery},
    queries::{self, HistoryReadError},
};
use rusqlite::{Connection, OptionalExtension};
use std::{
    collections::BTreeMap,
    sync::{Arc, Mutex},
};

pub(super) struct PageContext {
    pub condition: RunCondition,
    pub summary: HistorySummary,
    pub heroes: Vec<String>,
    pub ratings: Vec<HistoryHeroRating>,
    pub options: Vec<(u32, BoardItem)>,
}

struct Index {
    stamp: DatabaseStamp,
    boards: FinalBoards,
    page: Option<(RunQuery, Arc<PageContext>)>,
}

#[cfg(test)]
thread_local! {
    static PAGE_HITS: std::cell::Cell<usize> = const { std::cell::Cell::new(0) };
}

// Keep one database and one filter's page-independent results. Changing
// filters reuses the board index; changing offsets only loads the new rows.
pub(super) fn page_context(
    conn: &Connection,
    stamp: Option<DatabaseStamp>,
    query: &RunQuery,
) -> Result<Arc<PageContext>, HistoryReadError> {
    let Some(stamp) = stamp else {
        return load_context(conn, &load_final_boards(conn)?, query);
    };
    static INDEX: Mutex<Option<Index>> = Mutex::new(None);
    let mut guard = INDEX
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner);
    let index = match guard.as_mut() {
        Some(index) if index.stamp == stamp => index,
        _ => guard.insert(Index {
            stamp,
            boards: load_final_boards(conn)?,
            page: None,
        }),
    };
    if let Some((_, page)) = index.page.as_ref().filter(|(key, _)| key == query) {
        #[cfg(test)]
        PAGE_HITS.set(PAGE_HITS.get() + 1);
        return Ok(Arc::clone(page));
    }
    let page = load_context(conn, &index.boards, query)?;
    index.page = Some((query.clone(), Arc::clone(&page)));
    Ok(page)
}

fn load_context(
    conn: &Connection,
    boards: &FinalBoards,
    query: &RunQuery,
) -> Result<Arc<PageContext>, HistoryReadError> {
    let spellings = queries::load_hero_spellings(conn)?;
    let condition = query.condition(&spellings, boards);
    let option_runs =
        queries::load_run_ids(conn, &query.any_key_card().condition(&spellings, boards))?;
    Ok(Arc::new(PageContext {
        summary: queries::load_summary(conn, &condition)?,
        condition,
        heroes: spellings.heroes(),
        ratings: queries::load_hero_ratings(conn)?,
        options: boards.key_card_options(&option_runs, query.key_card.as_deref()),
    }))
}

// Keep the per-run index lookup for both projections. A Missing snapshot
// falls back to an earlier capture, while CapturedEmpty clears the board.
macro_rules! latest_board {
    ($column:literal, $run_id:literal) => {
        concat!(
            "select ", $column, "
             from battles b
             join battle_snapshots s on s.battle_id = b.battle_id
             where b.run_id = ", $run_id, "
               and b.source = 'LOCAL' and b.deleted_at_ms is null
               and case when json_valid(s.player_hand_json)
                 then json_extract(s.player_hand_json, '$.status') end in ('Captured', 'CapturedEmpty')
             order by b.recorded_at_ms desc, b.battle_id desc
             limit 1"
        )
    };
}

/// Correlated subquery for run lists whose outer runs table is aliased as r.
pub(crate) const FINAL_HAND_JSON_SQL: &str = latest_board!("s.player_hand_json", "r.run_id");

const FINAL_BOARD_ITEMS: &str = concat!(
    "
    select
      final.run_id as run_id,
      json_extract(item.value, '$.template_id') as template_id,
      json_extract(item.value, '$.name') as name
    from (
      select
        r.run_id as run_id,
        (
",
    latest_board!("b.battle_id", "r.run_id"),
    "
        ) as battle_id
      from runs r
    ) as final
    join battle_snapshots s on s.battle_id = final.battle_id,
    json_each(
      case when json_valid(s.player_hand_json) then s.player_hand_json else '{}' end,
      '$.items'
    ) as item
    where json_extract(item.value, '$.type') = 'Item'
      and json_extract(item.value, '$.template_id') is not null
"
);

pub(super) fn load_page_boards(
    conn: &Connection,
    run_ids: &[String],
) -> anyhow::Result<BTreeMap<String, Vec<HistoryBattleCard>>> {
    let mut stmt = conn.prepare(latest_board!("s.player_hand_json", "?1"))?;
    let mut boards = BTreeMap::new();
    for id in run_ids {
        let json = stmt.query_row([id], |row| row.get(0)).optional()?;
        if let Some(cards) = super::battle_cards::read_set(json, "Item") {
            boards.insert(id.clone(), cards);
        }
    }
    Ok(boards)
}

fn load_final_boards(conn: &Connection) -> anyhow::Result<FinalBoards> {
    let mut stmt = conn.prepare(&format!(
        "select run_id, template_id, name from ({FINAL_BOARD_ITEMS})"
    ))?;
    let items = stmt
        .query_map([], |row| {
            Ok((
                row.get::<_, String>(0)?,
                BoardItem {
                    template_id: row.get(1)?,
                    name: row.get(2)?,
                },
            ))
        })?
        .collect::<Result<Vec<_>, _>>()?;
    Ok(FinalBoards::from_items(items))
}

#[cfg(test)]
mod tests {
    // Use the mod's golden because a producer-side rename would silently make Final Boards read as empty.
    use super::FINAL_BOARD_ITEMS;
    use crate::history::mod_schema::create_mod_schema;

    const MOD_SNAPSHOT_GOLDEN: &str = include_str!(
        "../../../../bazaarplusplus-mod/tests/BundlePipeline.Tests/fixtures/battle-snapshots.golden.txt"
    );

    #[test]
    fn closed_wal_history_pages_reuse_the_index() {
        use crate::history::{card_names::GameCardNames, list_history_runs, RunQuery};

        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("history.db");
        let writer = rusqlite::Connection::open(&path).unwrap();
        writer.execute_batch("pragma journal_mode=wal").unwrap();
        create_mod_schema(&writer);
        writer
            .execute_batch(
                "insert into runs(run_id,started_at_ms,last_seen_at_ms,status,hero,game_mode)
            values ('one',1,1,'completed','Mak','Ranked')",
            )
            .unwrap();
        drop(writer);
        assert!(!dir.path().join("history.db-wal").exists());
        assert!(!dir.path().join("history.db-shm").exists());

        let before = super::PAGE_HITS.get();
        // Parallel tests can evict the single shared index between reads.
        for _ in 0..10 {
            let page = list_history_runs(
                &path,
                &RunQuery::default(),
                1,
                0,
                str::to_string,
                &GameCardNames::none(),
            )
            .unwrap();
            assert_eq!(page.runs[0].run_id, "one");
            if super::PAGE_HITS.get() > before {
                return;
            }
        }
        panic!("repeated reads never reused the history index");
    }

    #[test]
    fn relative_period_pagination_reuses_the_page_context_within_the_same_minute() {
        use crate::history::instant::millis;
        use crate::history::{
            card_names::GameCardNames,
            filter::{HistoryPeriod, HistoryRunFilter},
            list_history_runs,
        };
        use time::{Duration, OffsetDateTime};

        let base = OffsetDateTime::parse(
            "2026-02-10T12:34:00Z",
            &time::format_description::well_known::Rfc3339,
        )
        .unwrap();
        let t0 = base + Duration::milliseconds(5_123);
        let t1 = base + Duration::milliseconds(48_987);
        let run1_ms = millis(base - Duration::days(2));
        let run2_ms = millis(base - Duration::days(1));

        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("history.db");
        let writer = rusqlite::Connection::open(&path).unwrap();
        writer.execute_batch("pragma journal_mode=wal").unwrap();
        create_mod_schema(&writer);
        writer
            .execute(
                "insert into runs(run_id,started_at_ms,last_seen_at_ms,ended_at_ms,status,hero,game_mode)
                 values ('run-1',?1,?1,?1,'completed','Mak','Ranked'),
                        ('run-2',?2,?2,?2,'completed','Vanessa','Ranked')",
                rusqlite::params![run1_ms, run2_ms],
            )
            .unwrap();
        drop(writer);

        for period in [HistoryPeriod::Last7Days, HistoryPeriod::Last30Days] {
            let filter = HistoryRunFilter {
                period,
                ..HistoryRunFilter::default()
            };
            let before = super::PAGE_HITS.get();
            let mut hit = false;
            // Parallel tests can evict the single shared index between reads.
            for _ in 0..10 {
                let page0 = list_history_runs(
                    &path,
                    &filter.query_at(t0),
                    1,
                    0,
                    str::to_string,
                    &GameCardNames::none(),
                )
                .unwrap();
                assert_eq!(page0.runs[0].run_id, "run-2");
                let page1 = list_history_runs(
                    &path,
                    &filter.query_at(t1),
                    1,
                    1,
                    str::to_string,
                    &GameCardNames::none(),
                )
                .unwrap();
                assert_eq!(page1.runs[0].run_id, "run-1");
                if super::PAGE_HITS.get() > before {
                    hit = true;
                    break;
                }
            }
            assert!(
                hit,
                "paginating {period:?} within the same minute never reused PageContext"
            );
        }
    }

    #[test]
    fn final_board_reads_the_mod_snapshot_shape() {
        let column = |name: &str| {
            MOD_SNAPSHOT_GOLDEN
                .lines()
                .find_map(|line| line.strip_prefix(&format!("{name} ")))
                .unwrap()
                .to_string()
        };
        let conn = rusqlite::Connection::open_in_memory().unwrap();
        create_mod_schema(&conn);
        conn.execute_batch(
            "insert into runs (run_id, started_at_ms, last_seen_at_ms, status, hero, game_mode)
             values ('run-1', 1, 1, 'completed', 'Pygmalien', 'Ranked');
             insert into battles (battle_id, source, run_id, recorded_at_ms, combat_kind, local_payload_state)
             values ('battle-1', 'LOCAL', 'run-1', 1, 'PVP', 'missing');",
        )
        .unwrap();
        conn.execute(
            "insert into battle_snapshots (battle_id, player_hand_json, player_skills_json, opponent_hand_json, opponent_skills_json)
             values ('battle-1', ?1, ?2, ?3, ?4)",
            rusqlite::params![
                column("player_hand_json"),
                column("player_skills_json"),
                column("opponent_hand_json"),
                column("opponent_skills_json"),
            ],
        )
        .unwrap();

        let page = |ids: &[String]| super::load_page_boards(&conn, ids).unwrap();
        assert!(page(&["other".into()]).is_empty());
        let cards = page(&["run-1".into()]);
        let board = &cards["run-1"];
        assert_eq!(board.len(), 1);
        assert_eq!(board[0].attributes["DamageAmount"], 20);
        assert_eq!(board[0].slot, Some(3));

        conn.execute_batch(
            "insert into battles (battle_id, source, run_id, recorded_at_ms, combat_kind, local_payload_state, deleted_at_ms)
             values ('empty', 'LOCAL', 'run-1', 2, 'PVP', 'missing', 3),
                    ('missing', 'LOCAL', 'run-1', 3, 'PVP', 'missing', null);
             insert into battle_snapshots (battle_id, player_hand_json, player_skills_json, opponent_hand_json, opponent_skills_json)
             values ('empty', '{\"items\":[],\"status\":\"CapturedEmpty\"}', '{}', '{}', '{}'),
                    ('missing', '{\"items\":[],\"status\":\"Missing\"}', '{}', '{}', '{}');"
        ).unwrap();
        assert_eq!(page(&["run-1".into()]), cards);

        let mut stmt = conn
            .prepare(&format!(
                "select run_id, template_id, name from ({FINAL_BOARD_ITEMS})"
            ))
            .unwrap();
        let items = stmt
            .query_map([], |row| {
                Ok((
                    row.get::<_, String>(0)?,
                    row.get::<_, String>(1)?,
                    row.get::<_, Option<String>>(2)?,
                ))
            })
            .unwrap()
            .collect::<Result<Vec<_>, _>>()
            .unwrap();
        assert_eq!(
            items,
            [(
                "run-1".to_string(),
                "6a0c3f5e-0000-4000-8000-000000000001".to_string(),
                Some("Pigomorph".to_string())
            )]
        );
        conn.execute(
            "update battles set deleted_at_ms = null where battle_id = 'empty'",
            [],
        )
        .unwrap();
        assert!(page(&["run-1".into()])["run-1"].is_empty());
        assert!(!stmt.exists([]).unwrap());
    }
}

use std::path::{Path, PathBuf};

use rusqlite::params;

pub use crate::history::dto::{HistoryRunDetail, HistoryRunList, HistorySummary};

use crate::history::card_names::GameCardNames;
use crate::history::dto::HistoryKeyCard;
use crate::history::dto::HistoryRunDetail as HistoryRunDetailDto;
use crate::history::files::{remove_video_file, resolve_screenshot_path, resolve_stored_path};
use crate::history::filter::RunQuery;
use crate::history::final_board;
use crate::history::mapper::{map_run_to_detail_row, map_run_to_list_row};
use crate::history::queries::{
    self, list_run_rows, load_battle_rows, load_battle_video_ref, load_run_row, local_player_name,
    open_connection, open_write_connection, HistoryReadError,
};
use crate::history::screenshots::{primary_screenshot, primary_screenshot_ids};

pub fn list_history_runs(
    database_path: &Path,
    query: &RunQuery,
    limit: usize,
    offset: usize,
    thumbnail_url: impl Fn(&str) -> String,
    card_names: &GameCardNames,
) -> Result<HistoryRunList, HistoryReadError> {
    let empty = || HistoryRunList {
        summary: HistorySummary {
            runs: 0,
            videos: 0,
            win_rate: None,
            peak_rating: None,
        },
        runs: Vec::new(),
        heroes: Vec::new(),
        hero_ratings: Vec::new(),
        key_cards: Vec::new(),
    };

    if !database_path.exists() {
        return Ok(empty());
    }

    let stamp = super::card_names::DatabaseStamp::read(database_path);
    let mut db = open_connection(database_path)?;
    let conn = db.transaction()?;
    let stamp = stamp.pin_matches(&conn)?.then_some(stamp);
    let page = final_board::page_context(&conn, stamp, query)?;
    let effective_limit =
        i64::try_from(limit.max(1)).map_err(|err| HistoryReadError::Failed(err.to_string()))?;
    let effective_offset =
        i64::try_from(offset).map_err(|err| HistoryReadError::Failed(err.to_string()))?;
    let rows = list_run_rows(&conn, &page.condition, effective_limit, effective_offset)?;
    let run_ids = rows
        .iter()
        .map(|row| row.run_id.clone())
        .collect::<Vec<_>>();
    let screenshot_ids = primary_screenshot_ids(&conn, &run_ids)?;

    let mut page_boards = final_board::load_page_boards(&conn, &run_ids)?;
    drop(conn);
    super::battle_cards::resolve_card_titles(page_boards.values_mut().flatten(), card_names);
    let runs = rows
        .into_iter()
        .map(|row| {
            let screenshot_id = screenshot_ids.get(&row.run_id).cloned();
            let final_board = page_boards.remove(&row.run_id);
            map_run_to_list_row(row, screenshot_id, final_board, &thumbnail_url)
        })
        .collect();

    let options = page.options.clone();
    let ids = options
        .iter()
        .map(|(_, item)| item.template_id.clone())
        .collect::<Vec<_>>();
    let mut titles = card_names.titles(&ids);
    let key_cards = options
        .into_iter()
        .map(|(run_count, item)| {
            let titles = titles.remove(&item.template_id).unwrap_or_default();
            HistoryKeyCard {
                run_count,
                name: titles
                    .en
                    .or(item.name)
                    .unwrap_or_else(|| item.template_id.clone()),
                name_zh: titles.zh,
                template_id: item.template_id,
            }
        })
        .collect();

    Ok(HistoryRunList {
        summary: page.summary.clone(),
        runs,
        heroes: page.heroes.clone(),
        hero_ratings: page.ratings.clone(),
        key_cards,
    })
}

pub fn get_history_run_detail(
    database_path: &Path,
    run_id: &str,
    names: &GameCardNames,
) -> Result<Option<HistoryRunDetail>, HistoryReadError> {
    if !database_path.exists() {
        return Ok(None);
    }

    let conn = open_connection(database_path)?;

    let Some(row) = load_run_row(&conn, run_id)? else {
        return Ok(None);
    };
    let screenshot_id = primary_screenshot(&conn, run_id)?.map(|screenshot| screenshot.id);
    let player_name = local_player_name(&conn, run_id)?;
    let mut battles = load_battle_rows(&conn, run_id)?;
    super::battle_cards::resolve_titles(&mut battles, names);

    Ok(Some(HistoryRunDetailDto {
        decision_path: super::decision_path::read(&conn, run_id),
        run: map_run_to_detail_row(row, screenshot_id, player_name),
        battles,
    }))
}

pub fn load_run_screenshot_path(
    database_path: &Path,
    data_root: &Path,
    run_id: &str,
) -> anyhow::Result<Option<PathBuf>> {
    let conn = open_connection(database_path)?;
    let path = primary_screenshot(&conn, run_id)?
        .and_then(|screenshot| resolve_screenshot_path(data_root, &screenshot.image_relative_path));
    Ok(path)
}

pub fn load_battle_video_path(
    database_path: &Path,
    video_dir: &Path,
    battle_id: &str,
    video_id: &str,
) -> anyhow::Result<Option<PathBuf>> {
    let conn = open_connection(database_path)?;
    let row = load_battle_video_ref(&conn, battle_id, video_id)?;
    Ok(row.and_then(|video| resolve_stored_path(video_dir, &video.relative_path)))
}

pub fn load_run_id_for_battle(
    database_path: &Path,
    battle_id: &str,
) -> anyhow::Result<Option<String>> {
    let conn = open_connection(database_path)?;
    queries::load_run_id_for_battle(&conn, battle_id)
}

pub fn delete_battle_video(
    database_path: &Path,
    video_dir: &Path,
    battle_id: &str,
    video_id: &str,
) -> anyhow::Result<bool> {
    let mut conn = open_write_connection(database_path)?;
    let Some(video) = load_battle_video_ref(&conn, battle_id, video_id)? else {
        return Ok(false);
    };
    remove_video_file(video_dir, &video.relative_path)?;
    let transaction = conn.transaction()?;
    let deleted = transaction.execute(
        "delete from combat_replay_videos where battle_id = ?1 and video_id = ?2",
        params![battle_id, video_id],
    )?;
    transaction.commit()?;
    Ok(deleted > 0)
}

#[cfg(test)]
mod tests {
    use super::{delete_battle_video, get_history_run_detail, list_history_runs};
    use crate::config::DATABASE_FILE_NAME;
    use crate::history::card_names::GameCardNames;
    use crate::history::dto::{HistoryBattleRow, HistoryBattleVideo};
    use crate::history::filter::RunQuery;
    use crate::history::mod_schema::{create_legacy_v6_schema, create_mod_schema};
    use crate::history::queries::HistoryReadError;
    use crate::services::paths;

    #[test]
    fn ratings_and_peak_ratings_across_filtered_pages() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join(DATABASE_FILE_NAME);
        let conn = rusqlite::Connection::open(&path).unwrap();
        create_mod_schema(&conn);
        conn.execute_batch(
            "insert into runs(run_id, started_at_ms, last_seen_at_ms, status, hero, game_mode,
                player_peak_rating, final_player_rating, final_player_peak_rating, final_player_rating_delta) values
            ('a',1,1,'completed','Hero8','Ranked',null,937,null,8),
            ('b',2,2,'completed','TheDragons','Ranked',961,930,961,-7),
            ('c',3,3,'completed','Mak','Ranked',930,938,938,8),
            ('d',4,4,'active','Mak','Ranked',null,null,null,null);",
        )
        .unwrap();
        drop(conn);

        let query = RunQuery {
            hero: Some("TheDragons".into()),
            ..RunQuery::default()
        };
        let page =
            list_history_runs(&path, &query, 1, 0, str::to_string, &GameCardNames::none()).unwrap();
        assert_eq!(page.summary.peak_rating, Some(961));
        assert_eq!(
            page.hero_ratings
                .iter()
                .map(|r| (r.hero.as_str(), r.rating))
                .collect::<Vec<_>>(),
            [("Mak", 938), ("TheDragons", 930)]
        );
        assert_eq!(page.runs[0].final_player_peak_rating, Some(961));
        assert!(!page.runs[0].is_new_peak);
        let detail = get_history_run_detail(&path, "c", &GameCardNames::none())
            .unwrap()
            .unwrap();
        assert_eq!(detail.run.final_player_peak_rating, Some(938));
        assert!(detail.run.is_new_peak);
    }

    #[test]
    fn history_repo_rejects_legacy_v6_v1_and_v6_v2_databases() {
        for (include_peaks, version) in [(false, 1_i64), (true, 2_i64)] {
            let dir = tempfile::tempdir().unwrap();
            let path = dir.path().join(DATABASE_FILE_NAME);
            let conn = rusqlite::Connection::open(&path).unwrap();
            create_legacy_v6_schema(&conn, include_peaks, version);
            drop(conn);

            assert_eq!(
                list_history_runs(
                    &path,
                    &RunQuery::default(),
                    10,
                    0,
                    str::to_string,
                    &GameCardNames::none(),
                )
                .unwrap_err(),
                HistoryReadError::UnsupportedSchema {
                    found: version,
                    supported: crate::config::supported_mod_db_user_versions_label(),
                }
            );
            assert_eq!(
                get_history_run_detail(&path, "a", &GameCardNames::none()).unwrap_err(),
                HistoryReadError::UnsupportedSchema {
                    found: version,
                    supported: crate::config::supported_mod_db_user_versions_label(),
                }
            );
        }
    }

    #[test]
    fn cached_pages_match_full_result_and_refresh_key_card_filters_on_wal_writes() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join(DATABASE_FILE_NAME);
        let conn = rusqlite::Connection::open(&path).unwrap();
        create_mod_schema(&conn);
        conn.execute_batch(r#"pragma journal_mode=wal;
            insert into runs(run_id, started_at_ms, last_seen_at_ms, status, hero, game_mode) values
              ('a',1,1,'completed','Mak','Ranked'), ('b',2,2,'completed','Mak','Ranked');
            insert into battles(battle_id,source,run_id,recorded_at_ms,combat_kind,local_payload_state)
              select run_id,'LOCAL',run_id,1,'PVP','ready' from runs;
            insert into battle_snapshots(battle_id,player_hand_json,player_skills_json,opponent_hand_json,opponent_skills_json)
              select run_id,'{"status":"Captured","items":[{"type":"Item","template_id":"fish","instance_id":"1"}]}','{}','{}','{}' from runs;"#).unwrap();
        let page = |query: &RunQuery, limit, offset| {
            list_history_runs(
                &path,
                query,
                limit,
                offset,
                str::to_string,
                &GameCardNames::none(),
            )
            .unwrap()
        };
        let filter = RunQuery {
            key_card: Some("fish".into()),
            ..Default::default()
        };
        let full = page(&filter, 2, 0);
        assert_eq!(full.summary.runs, 2);
        assert_eq!(full.key_cards[0].run_count, 2);
        for offset in 0..2 {
            let mut expected = full.clone();
            expected.runs = vec![full.runs[offset].clone()];
            assert_eq!(page(&filter, 1, offset), expected);
        }
        conn.execute_batch("update battle_snapshots set player_hand_json=replace(player_hand_json,'fish','bird') where battle_id='b'").unwrap();
        let updated = page(&filter, 1, 0);
        assert_eq!(updated.summary.runs, 1);
        assert_eq!(updated.runs[0].run_id, "a");
        assert_eq!(updated.key_cards.len(), 2);
        assert_eq!(page(&RunQuery::default(), 1, 0).runs[0].run_id, "b");
        assert_eq!(page(&filter, 1, 0), updated);
    }

    #[test]
    fn history_pages_reach_older_runs_without_duplicates_and_keep_the_full_summary() {
        let temp_dir = tempfile::tempdir().unwrap();
        let database_path = temp_dir.path().join(DATABASE_FILE_NAME);
        let conn = rusqlite::Connection::open(&database_path).unwrap();
        create_mod_schema(&conn);
        for index in 0..235 {
            conn.execute(
                "insert into runs (run_id, started_at_ms, last_seen_at_ms, status, hero, game_mode)
                 values (?1, 1789207200000, 1789210800000, 'active', 'Vanessa', 'Ranked')",
                [format!("run-{index:03}")],
            )
            .unwrap();
        }

        let mut ids = Vec::new();
        for offset in [0, 50, 100, 150, 200] {
            let page = list_history_runs(
                &database_path,
                &RunQuery::default(),
                50,
                offset,
                str::to_string,
                &GameCardNames::none(),
            )
            .unwrap();
            assert_eq!(page.summary.runs, 235);
            assert_eq!(page.runs.len(), if offset == 200 { 35 } else { 50 });
            ids.extend(page.runs.into_iter().map(|run| run.run_id));
        }
        let expected: Vec<_> = (0..235)
            .rev()
            .map(|index| format!("run-{index:03}"))
            .collect();
        assert_eq!(ids, expected);
        let beyond_end = list_history_runs(
            &database_path,
            &RunQuery::default(),
            50,
            250,
            str::to_string,
            &GameCardNames::none(),
        )
        .unwrap();
        assert!(beyond_end.runs.is_empty());
        assert_eq!(beyond_end.summary.runs, 235);
    }

    #[test]
    fn run_detail_maps_local_battles_latest_completed_video_and_deletes_video_rows() {
        let temp_dir = tempfile::tempdir().unwrap();
        let game_path = temp_dir.path();
        let video_dir = paths::combat_replay_videos_dir(game_path);
        let dated_videos_dir = video_dir.join("2026-05-20");
        std::fs::create_dir_all(&dated_videos_dir).unwrap();
        std::fs::write(dated_videos_dir.join("new.mp4"), b"new-video").unwrap();
        std::fs::write(dated_videos_dir.join("old.mp4"), b"old-video").unwrap();

        let database_path = paths::database_path(game_path);
        let conn = rusqlite::Connection::open(&database_path).unwrap();
        create_mod_schema(&conn);
        conn.execute_batch(
            "
            insert into runs (
                run_id, started_at_ms, last_seen_at_ms, status,
                hero, game_mode, ended_at_ms, final_day, final_hour, victories, losses,
                final_player_rank, final_player_rating
            ) values (
                'run-win', 1779271200000, 1779274800000, 'completed',
                'Vanessa', 'Ranked', 1779274800000, 10, 7, 10, 2,
                'Diamond II', 1450
            );

            insert into run_screenshots (
                screenshot_id, run_id, hero_name, capture_source, is_primary,
                image_relative_path, captured_at_ms, captured_utc_offset_minutes
            ) values (
                'shot-win', 'run-win', 'Vanessa', 'end_of_run_auto', 1,
                'win.png', 1779274800000, 480
            );

            insert into battles (
                battle_id, source, run_id, recorded_at_ms, combat_kind, day, hour,
                player_name, opponent_hero, opponent_name, opponent_rank, opponent_rating, result, local_payload_state, remote_battle_id, uploader_account_id
            ) values
                ('battle-1', 'LOCAL', 'run-win', 1779273000000, 'PVP', 8, 1,
                 'cauyxy', 'Dooley', 'Opponent A', 'Diamond III', 1410, 'Won', 'ready',
                 null, null),
                ('battle-2', 'LOCAL', 'run-win', 1779271800000, 'PVP', 7, 0,
                 'cauyxy', 'Pygmalien', 'Opponent B', 'Diamond IV', 1360, 'Lost', 'missing',
                 null, null),
                ('battle-ghost', 'GHOST', null, 1779273600000, 'PVP', 9, 0,
                 'cauyxy', 'Mak', 'Ghost', 'Diamond I', 1500, 'Won', null,
                 'remote-ghost', 'uploader-1');

            insert into combat_replay_videos (
                video_id, battle_id, source, video_relative_path, width, height, fps, codec,
                started_at_ms, duration_ms, file_size_bytes, status
            ) values
                ('video-old', 'battle-1', 'GAME_CAPTURE', '2026-05-20/old.mp4', 1920, 1080, 60,
                 'h264', 1779273060000, 1000, 2000, 'COMPLETED'),
                ('video-new', 'battle-1', 'GAME_CAPTURE', '2026-05-20/new.mp4', 1920, 1080, 60,
                 'h264', 1779273120000, 1200, 2200, 'COMPLETED'),
                ('video-failed', 'battle-2', 'GAME_CAPTURE', '2026-05-20/failed.mp4', 1920, 1080,
                 60, 'h264', 1779271860000, null, null, 'FAILED');
            ",
        )
        .unwrap();
        let snapshot = include_str!("../../../../bazaarplusplus-mod/tests/BundlePipeline.Tests/fixtures/battle-snapshots.golden.txt");
        let sets: Vec<_> = snapshot
            .lines()
            .map(|line| line.split_once(' ').unwrap().1)
            .collect();
        conn.execute(
            "insert into battle_snapshots (battle_id, player_hand_json, player_skills_json, opponent_hand_json, opponent_skills_json)
             values ('battle-2', ?1, ?2, ?3, ?4)",
            rusqlite::params_from_iter(sets),
        ).unwrap();
        drop(conn);

        let detail = get_history_run_detail(&database_path, "run-win", &GameCardNames::none())
            .unwrap()
            .unwrap();
        assert_eq!(detail.run.player_name.as_deref(), Some("cauyxy"));
        assert_eq!(detail.run.screenshot_id.as_deref(), Some("shot-win"));
        assert_eq!(detail.battles.len(), 2);
        assert_eq!(
            detail.battles[0],
            HistoryBattleRow {
                recorded_at_ms: 1779273000000,
                encounter_id: None,
                combat_kind: "PVP".into(),
                battle_id: "battle-1".to_string(),
                day: Some(8),
                hour: Some(1),
                result: "win".to_string(),
                opponent_hero: Some("Dooley".to_string()),
                opponent_name: Some("Opponent A".to_string()),
                opponent_rank: Some("Diamond III".to_string()),
                opponent_rating: Some(1410),
                player_board: None,
                player_skills: None,
                opponent_board: None,
                opponent_skills: None,
                video: Some(HistoryBattleVideo {
                    video_id: "video-new".to_string(),
                    status: "COMPLETED".to_string(),
                    file_size_bytes: Some(2200),
                    duration_ms: Some(1200),
                }),
            }
        );
        assert_eq!(detail.battles[1].battle_id, "battle-2");
        assert_eq!(detail.battles[1].result, "loss");
        let battle = &detail.battles[1];
        assert_eq!(battle.video, None);
        let board = battle.player_board.as_ref().unwrap();
        assert_eq!(board.len(), 1);
        assert_eq!(board[0].name, "Pigomorph");
        assert_eq!(board[0].size, 2);
        assert_eq!(board[0].slot, Some(3));
        assert_eq!(board[0].tier.as_deref(), Some("Silver"));
        assert_eq!(board[0].enchant.as_deref(), Some("Golden"));
        let skills = battle.player_skills.as_ref().unwrap();
        assert_eq!(skills.len(), 1);
        assert_eq!(skills[0].name, "Coup de Grâce \"终结\"");
        assert_eq!(skills[0].slot, None);
        assert_eq!(skills[0].enchant, None);
        assert_eq!(battle.opponent_board.as_deref(), Some([].as_slice()));
        assert_eq!(battle.opponent_skills, None);

        assert!(delete_battle_video(&database_path, &video_dir, "battle-1", "video-new").unwrap());
        assert!(!dated_videos_dir.join("new.mp4").exists());

        let detail = get_history_run_detail(&database_path, "run-win", &GameCardNames::none())
            .unwrap()
            .unwrap();
        assert_eq!(
            detail.battles[0]
                .video
                .as_ref()
                .map(|video| video.video_id.as_str()),
            Some("video-old")
        );
    }
}

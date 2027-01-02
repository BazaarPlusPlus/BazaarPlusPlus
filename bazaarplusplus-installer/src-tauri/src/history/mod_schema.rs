//! Use the mod's schema so installer validation and tests enforce the writer's actual columns.

use std::sync::OnceLock;

use anyhow::{bail, Context as _};

const MOD_SCHEMA_SQL: &str = include_str!(
    "../../../../bazaarplusplus-mod/src/BazaarPlusPlus.Storage/history-database-v7.schema.sql"
);

#[derive(Clone, Debug, PartialEq, Eq)]
struct TableColumn {
    cid: i64,
    name: String,
    col_type: String,
    not_null: i64,
    default_value: Option<String>,
    pk: i64,
}

pub(crate) fn execute_mod_schema(conn: &rusqlite::Connection) -> anyhow::Result<()> {
    conn.execute_batch(MOD_SCHEMA_SQL)
        .context("Cannot create the history database schema")?;
    let user_version: i64 = conn.query_row("pragma user_version", [], |row| row.get(0))?;
    if Some(&user_version) != crate::config::supported_mod_db_user_versions().last() {
        bail!(
            "The mod schema file sets user_version {user_version}, which is not the newest \
             version history-database-compatibility.json supports"
        );
    }
    Ok(())
}

pub(crate) fn matches_v7_schema(conn: &rusqlite::Connection) -> rusqlite::Result<bool> {
    let expected = expected_v7_tables();
    let actual_names = read_user_table_names(conn)?;
    if actual_names.len() != expected.len()
        || actual_names
            .iter()
            .zip(expected.iter())
            .any(|(actual, (expected_name, _))| actual != expected_name)
    {
        return Ok(false);
    }

    for (table_name, expected_columns) in expected {
        if read_table_columns(conn, table_name)? != *expected_columns {
            return Ok(false);
        }
    }

    Ok(true)
}

fn expected_v7_tables() -> &'static [(String, Vec<TableColumn>)] {
    static EXPECTED: OnceLock<Vec<(String, Vec<TableColumn>)>> = OnceLock::new();
    EXPECTED.get_or_init(|| {
        let scratch = rusqlite::Connection::open_in_memory()
            .expect("in-memory SQLite must open for V7 schema reference");
        execute_mod_schema(&scratch)
            .expect("embedded history-database-v7.schema.sql must execute cleanly");
        let names = read_user_table_names(&scratch)
            .expect("embedded history-database-v7.schema.sql table names must be readable");
        names
            .into_iter()
            .map(|name| {
                let columns = read_table_columns(&scratch, &name)
                    .expect("embedded history-database-v7.schema.sql columns must be readable");
                (name, columns)
            })
            .collect()
    })
}

fn read_user_table_names(conn: &rusqlite::Connection) -> rusqlite::Result<Vec<String>> {
    let mut stmt = conn.prepare(
        "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name",
    )?;
    let rows = stmt.query_map([], |row| row.get::<_, String>(0))?;
    rows.collect()
}

fn read_table_columns(
    conn: &rusqlite::Connection,
    table_name: &str,
) -> rusqlite::Result<Vec<TableColumn>> {
    let escaped = table_name.replace('"', "\"\"");
    let mut stmt = conn.prepare(&format!("PRAGMA table_info(\"{escaped}\")"))?;
    let rows = stmt.query_map([], |row| {
        Ok(TableColumn {
            cid: row.get(0)?,
            name: row.get(1)?,
            col_type: row.get(2)?,
            not_null: row.get(3)?,
            default_value: row.get(4)?,
            pk: row.get(5)?,
        })
    })?;
    rows.collect()
}

#[cfg(test)]
pub(crate) fn create_mod_schema(conn: &rusqlite::Connection) {
    execute_mod_schema(conn).unwrap();
    conn.execute_batch("pragma foreign_keys = on;").unwrap();
}

#[cfg(test)]
pub(crate) fn create_legacy_v6_schema(
    conn: &rusqlite::Connection,
    include_peak_ratings: bool,
    user_version: i64,
) {
    create_mod_schema(conn);
    let peak_columns = if include_peak_ratings {
        ",\n    player_peak_rating INTEGER NULL,\n    final_player_peak_rating INTEGER NULL"
    } else {
        ""
    };
    conn.execute_batch(&format!(
        "
        pragma foreign_keys = off;
        drop table bundle_seal_jobs;
        drop table bundle_outbox;
        drop table runs;

        CREATE TABLE runs (
            run_id TEXT PRIMARY KEY,
            started_at_ms INTEGER NOT NULL,
            last_seen_at_ms INTEGER NOT NULL,
            status TEXT NOT NULL,
            hero TEXT NOT NULL,
            game_mode TEXT NOT NULL,
            player_rank TEXT NULL,
            player_rating INTEGER NULL,
            day INTEGER NULL,
            hour INTEGER NULL,
            max_health INTEGER NULL,
            prestige INTEGER NULL,
            level INTEGER NULL,
            income INTEGER NULL,
            gold INTEGER NULL,
            last_seq INTEGER NOT NULL DEFAULT 0,
            ended_at_ms INTEGER NULL,
            final_day INTEGER NULL,
            final_hour INTEGER NULL,
            victories INTEGER NULL,
            losses INTEGER NULL,
            final_player_rank TEXT NULL,
            final_player_rating INTEGER NULL,
            final_player_rating_delta INTEGER NULL,
            reason TEXT NULL,
            build_channel TEXT NULL,
            player_account_id TEXT NULL,
            bundle_screenshot_requested INTEGER NOT NULL DEFAULT 0,
            mod_version TEXT NULL,
            upload_policy TEXT NOT NULL DEFAULT 'bundle'{peak_columns},
            CHECK (status IN ('active', 'completed', 'abandoned')),
            CHECK (upload_policy IN ('bundle', 'history_only'))
        );

        CREATE TABLE bundle_seal_jobs (
            run_id TEXT PRIMARY KEY,
            state TEXT NOT NULL DEFAULT 'waiting',
            player_account_id TEXT NULL,
            screenshot_requested INTEGER NOT NULL,
            screenshot_state TEXT NOT NULL DEFAULT 'waiting',
            input_deadline_at_ms INTEGER NOT NULL,
            bundle_id TEXT NULL UNIQUE,
            created_at_ms INTEGER NULL,
            attempts INTEGER NOT NULL DEFAULT 0,
            last_attempt_at_ms INTEGER NULL,
            last_error_code TEXT NULL,
            last_error_detail TEXT NULL,
            FOREIGN KEY (run_id) REFERENCES runs(run_id) ON DELETE CASCADE,
            CHECK (state IN ('waiting', 'sealing', 'terminal_failure')),
            CHECK (screenshot_state IN ('not_requested', 'waiting', 'available', 'unavailable', 'timed_out'))
        );

        CREATE TABLE bundle_outbox (
            bundle_id TEXT PRIMARY KEY,
            run_id TEXT NOT NULL,
            file_name TEXT NOT NULL UNIQUE,
            content_sha256_hex TEXT NOT NULL,
            content_digest TEXT NOT NULL,
            total_bytes INTEGER NOT NULL,
            has_screenshot INTEGER NOT NULL,
            sealed_at_ms INTEGER NOT NULL,
            status TEXT NOT NULL DEFAULT 'pending',
            attempts INTEGER NOT NULL DEFAULT 0,
            last_attempt_at_ms INTEGER NULL,
            next_attempt_at_ms INTEGER NULL,
            failed_at_ms INTEGER NULL,
            last_error_code TEXT NULL,
            last_error_detail TEXT NULL,
            server_request_id TEXT NULL,
            server_outcome TEXT NULL,
            uploaded_at_ms INTEGER NULL,
            CHECK (status IN ('pending', 'uploaded', 'permanent_failure'))
        );

        pragma user_version = {user_version};
        pragma foreign_keys = on;
        "
    ))
    .unwrap();
}

#[cfg(test)]
pub(crate) fn mod_schema_sql() -> &'static str {
    MOD_SCHEMA_SQL
}

#[cfg(test)]
pub(crate) fn dump_schema(conn: &rusqlite::Connection) -> String {
    let user_version: i64 = conn
        .query_row("pragma user_version", [], |row| row.get(0))
        .unwrap();
    let mut schema = format!("PRAGMA user_version={user_version};\n");
    let mut statement = conn
        .prepare(
            "select sql from sqlite_master where sql is not null and name not like 'sqlite_%' \
             order by case type when 'table' then 0 when 'index' then 1 when 'trigger' then 2 \
             else 3 end, name",
        )
        .unwrap();
    let rows = statement
        .query_map([], |row| row.get::<_, String>(0))
        .unwrap();
    for sql in rows {
        schema.push_str(&sql.unwrap().replace("\r\n", "\n"));
        schema.push_str(";\n");
    }
    schema
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_database_built_from_the_schema_file_dumps_back_to_it() {
        let conn = rusqlite::Connection::open_in_memory().unwrap();
        execute_mod_schema(&conn).unwrap();
        assert_eq!(dump_schema(&conn), mod_schema_sql());
    }
}

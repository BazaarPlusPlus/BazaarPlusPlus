# ADR-0011: The local schema version names column shape

Status: Accepted

## Context

The installer's History reads the mod's SQLite database and opens only the `user_version` values listed in `../bazaarplusplus-installer/src-tauri/history-database-compatibility.json`. The mod refuses a database newer than `RunLogSchema.LocalDatabaseSchemaVersion`. In V5 a bump made only for a one-time data repair, with no column change, made a downgraded mod refuse the database, made older installers report History unsupported, and changed the installer's list with nothing new to read. V6 starts a new database in `BazaarPlusPlusV6/`, so its numbering restarts at 1.

## Decision

1. `user_version` names the column shape the installer reads. Bump it only for a column change. The bump lands in one pull request with its migration, `BazaarPlusPlus.history-database.json`, and the installer's compatibility list. Index and trigger DDL in `BootstrapSql` needs no bump.
2. A one-time data repair never bumps it. The first repair that must run once adds a mod-private ledger table through `BootstrapSql`, with one row per repair name written in the repair's own transaction. The repair checks that ledger, not the version. No ledger exists yet because no repair needs one.
3. The mod's version is the newest one the installer supports. `assertHistoryDatabaseCompatibility` in root `release/desktop/history-database.ts` checks the source files in `release::check` and the staged Payload in `release::prepare`.

A mod-private table is invisible to the installer. History, cleanup, and the overlay query named tables only, and Reset deletes the whole data root (installer ADR-0008).

## Guardrails

- `RunLogSchemaColumnShapeTests` fails when columns change without a bump and when a bump records a shape an earlier version already had.
- `CREATE INDEX IF NOT EXISTS` never redefines an index, and History pages name theirs in `INDEXED BY`, which errors when the stored definition cannot serve the query. `EnsureInitialized` drops each index whose stored SQL differs from what `BootstrapSql` produces, in the init transaction, so `BootstrapSql` recreates it; `RunLogSchemaIndexTests` and `HistoryPaginationTests` pin this.
- Not covered: CHECK constraints and triggers are outside the fingerprint, a changed trigger or retired index name needs an explicit `DROP`, and a mod older than the database still refuses it.

## Evidence

- `LocalDatabaseSchemaVersion` and `EnsureInitialized` in `src/BazaarPlusPlus.Storage/RunLog/RunLogSchema.cs`
- `tests/RuntimeIntegration.Tests/Storage/RunLogSchemaColumnShapeTests.cs`, `tests/RuntimeIntegration.Tests/Storage/RunLogSchemaReleaseContractTests.cs`, `tests/RuntimeIntegration.Tests/Storage/RunLogSchemaIndexTests.cs`
- Root `release/desktop/history-database.test.ts`

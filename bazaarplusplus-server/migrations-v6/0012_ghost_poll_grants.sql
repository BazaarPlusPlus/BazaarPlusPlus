-- Single-device read-only background inbox poll grants (e.g. Android JobScheduler).
PRAGMA foreign_keys = ON;

CREATE TABLE ghost_poll_grants (
  account_id           TEXT PRIMARY KEY,
  installation_id      TEXT NOT NULL UNIQUE,
  token_hash           TEXT NOT NULL UNIQUE CHECK (
    length(token_hash) = 64
    AND token_hash NOT GLOB '*[^0-9a-f]*'
  ),
  registration_version INTEGER NOT NULL DEFAULT 1 CHECK (registration_version >= 1),
  registered_at_ms     INTEGER NOT NULL,
  generation           TEXT NOT NULL,
  expires_at_ms        INTEGER NOT NULL,
  revoke_hash          TEXT NOT NULL CHECK (
    length(revoke_hash) = 64
    AND revoke_hash NOT GLOB '*[^0-9a-f]*'
  )
) WITHOUT ROWID;

CREATE INDEX idx_ghost_poll_grants_expires
  ON ghost_poll_grants(expires_at_ms, account_id);

CREATE TABLE ghost_poll_revocations (
  installation_id TEXT NOT NULL,
  revoke_hash     TEXT NOT NULL CHECK (
    length(revoke_hash) = 64
    AND revoke_hash NOT GLOB '*[^0-9a-f]*'
  ),
  expires_at_ms   INTEGER NOT NULL,
  PRIMARY KEY (installation_id, revoke_hash)
) WITHOUT ROWID;

CREATE INDEX idx_ghost_poll_revocations_expires
  ON ghost_poll_revocations(expires_at_ms, installation_id, revoke_hash);

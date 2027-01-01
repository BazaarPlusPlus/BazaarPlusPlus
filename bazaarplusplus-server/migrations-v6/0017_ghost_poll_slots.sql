-- Scope background inbox poll grants by (account_id, slot) so Android and Desktop
-- tray installations for the same game account coexist without displacing each other.
PRAGMA foreign_keys = ON;

CREATE TABLE ghost_poll_grants_v2 (
  account_id           TEXT NOT NULL,
  slot                 TEXT NOT NULL DEFAULT 'android' CHECK (slot IN ('android', 'desktop')),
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
  ),
  PRIMARY KEY (account_id, slot)
) WITHOUT ROWID;

INSERT INTO ghost_poll_grants_v2 (
  account_id,
  slot,
  installation_id,
  token_hash,
  registration_version,
  registered_at_ms,
  generation,
  expires_at_ms,
  revoke_hash
)
SELECT
  account_id,
  'android',
  installation_id,
  token_hash,
  registration_version,
  registered_at_ms,
  generation,
  expires_at_ms,
  revoke_hash
FROM ghost_poll_grants;

DROP TABLE ghost_poll_grants;
ALTER TABLE ghost_poll_grants_v2 RENAME TO ghost_poll_grants;

CREATE INDEX idx_ghost_poll_grants_expires
  ON ghost_poll_grants(expires_at_ms, account_id, slot);

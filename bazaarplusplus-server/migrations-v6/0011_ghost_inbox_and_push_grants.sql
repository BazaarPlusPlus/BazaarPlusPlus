-- Cross-platform Ghost Battle inbox (serving in-game cursor sync and APNs outbox)
-- plus single-device iOS APNs push delivery grants.
PRAGMA foreign_keys = ON;

CREATE TABLE push_grants (
  account_id           TEXT PRIMARY KEY,
  installation_id      TEXT UNIQUE,
  token_hmac           TEXT UNIQUE,
  token_cipher         TEXT,
  registration_version INTEGER NOT NULL DEFAULT 1 CHECK (registration_version >= 1),
  registered_at_ms     INTEGER NOT NULL,
  generation           TEXT NOT NULL,
  expires_at_ms        INTEGER NOT NULL,
  revoke_hash          TEXT CHECK (
    revoke_hash IS NULL OR (
      length(revoke_hash) = 64
      AND revoke_hash NOT GLOB '*[^0-9a-f]*'
    )
  ),
  quota_day            TEXT NOT NULL DEFAULT '',
  quota_used           INTEGER NOT NULL DEFAULT 0 CHECK (quota_used >= 0),
  last_sent_at_ms      INTEGER NOT NULL DEFAULT 0 CHECK (last_sent_at_ms >= 0)
) WITHOUT ROWID;

CREATE INDEX idx_push_grants_expires
  ON push_grants(expires_at_ms, quota_day, account_id);

CREATE TABLE ghost_inbox (
  seq                 INTEGER PRIMARY KEY AUTOINCREMENT,
  locator             TEXT NOT NULL UNIQUE,
  receiver_account_id TEXT NOT NULL,
  grant_generation    TEXT,
  uploader_account_id TEXT NOT NULL,
  battle_id           TEXT NOT NULL,
  bundle_id           TEXT NOT NULL,
  source              TEXT NOT NULL,
  event_key           TEXT NOT NULL UNIQUE,
  created_at_ms       INTEGER NOT NULL,
  expires_at_ms       INTEGER NOT NULL,
  delivery_state      TEXT NOT NULL CHECK (
    delivery_state IN ('none', 'pending', 'sending', 'sent', 'skipped', 'failed')
  ),
  due_at_ms           INTEGER,
  attempt_id          TEXT,
  attempted_at_ms     INTEGER,
  attempts            INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
  UNIQUE (uploader_account_id, battle_id)
);

CREATE INDEX idx_ghost_inbox_receiver_seq
  ON ghost_inbox(receiver_account_id, seq);

CREATE INDEX idx_ghost_inbox_receiver_pending
  ON ghost_inbox(receiver_account_id, grant_generation)
  WHERE delivery_state = 'pending';

CREATE INDEX idx_ghost_inbox_due
  ON ghost_inbox(due_at_ms, seq)
  WHERE due_at_ms IS NOT NULL;

CREATE INDEX idx_ghost_inbox_expires
  ON ghost_inbox(expires_at_ms, seq);

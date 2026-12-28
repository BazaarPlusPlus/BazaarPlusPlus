CREATE TABLE groups (
  group_openid TEXT PRIMARY KEY,
  active INTEGER NOT NULL DEFAULT 1,
  first_seen_at_ms INTEGER NOT NULL,
  last_seen_at_ms INTEGER NOT NULL
) WITHOUT ROWID;

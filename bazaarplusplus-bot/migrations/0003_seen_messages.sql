CREATE TABLE seen_messages (
  message_id TEXT PRIMARY KEY,
  state TEXT NOT NULL,
  expires_at_ms INTEGER NOT NULL
) WITHOUT ROWID;
CREATE INDEX idx_seen_messages_expires ON seen_messages(expires_at_ms);

CREATE INDEX IF NOT EXISTS idx_ghost_inbox_pair_created ON ghost_inbox(receiver_account_id, uploader_account_id, created_at_ms DESC);

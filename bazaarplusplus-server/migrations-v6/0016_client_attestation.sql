CREATE TABLE IF NOT EXISTS attest_challenges (
  challenge_id TEXT PRIMARY KEY,
  nonce TEXT NOT NULL,
  platform TEXT,
  version TEXT,
  created_at_ms INTEGER NOT NULL,
  expires_at_ms INTEGER NOT NULL,
  consumed_at_ms INTEGER
);
CREATE INDEX IF NOT EXISTS idx_attest_challenges_expires
  ON attest_challenges (expires_at_ms);

CREATE TABLE IF NOT EXISTS ios_app_attest_keys (
  key_id TEXT PRIMARY KEY,
  account_id TEXT NOT NULL,
  public_key_raw_b64 TEXT NOT NULL,
  sign_count INTEGER NOT NULL DEFAULT 0,
  created_at_ms INTEGER NOT NULL,
  last_used_at_ms INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_ios_app_attest_keys_account
  ON ios_app_attest_keys (account_id);

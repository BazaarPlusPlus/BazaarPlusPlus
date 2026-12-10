-- REVIEWS_DB retains reviews for 15 days from Bundle storage. Owners can read
-- reviews within the 8-day Run history window. Active shares extend retention
-- through their 30-day lifetime. Account achievement credits are permanent.
CREATE TABLE IF NOT EXISTS run_choice_reviews (
  run_id TEXT PRIMARY KEY,
  hero TEXT NOT NULL,
  rev TEXT NOT NULL,
  title TEXT,
  badges_json TEXT NOT NULL DEFAULT '[]',
  stored_at_ms INTEGER NOT NULL,
  payload_gz BLOB NOT NULL,
  updated_at_ms INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_run_choice_reviews_stored_at
  ON run_choice_reviews (stored_at_ms);

CREATE TABLE IF NOT EXISTS review_shares (
  share_id         TEXT PRIMARY KEY,
  run_id           TEXT NOT NULL UNIQUE REFERENCES run_choice_reviews(run_id) ON DELETE CASCADE,
  owner_account_id TEXT NOT NULL,
  hero             TEXT NOT NULL,
  wins             INTEGER,
  losses           INTEGER,
  days             INTEGER,
  created_at_ms    INTEGER NOT NULL,
  expires_at_ms    INTEGER NOT NULL
) WITHOUT ROWID;

CREATE INDEX IF NOT EXISTS idx_review_shares_expires ON review_shares(expires_at_ms);

CREATE TABLE IF NOT EXISTS account_review_achievements (
  account_id TEXT NOT NULL,
  kind TEXT NOT NULL CHECK (kind IN ('title', 'badge')),
  achievement_id TEXT NOT NULL,
  count INTEGER NOT NULL DEFAULT 1,
  first_earned_at_ms INTEGER NOT NULL,
  last_earned_at_ms INTEGER NOT NULL,
  PRIMARY KEY (account_id, kind, achievement_id)
);

-- Tracks which run_ids have already been credited to account_review_achievements (prevents double counting).
CREATE TABLE IF NOT EXISTS account_review_achievement_runs (
  account_id TEXT NOT NULL,
  run_id TEXT NOT NULL,
  counted_at_ms INTEGER NOT NULL,
  PRIMARY KEY (account_id, run_id)
);

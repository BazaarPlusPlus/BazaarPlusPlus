-- Preserve historical legacy UUID game account IDs when a linked BPP Account
-- upgrades to a Bazaar.Sdk int64 game account ID, while enforcing global
-- uniqueness across primary and preserved legacy IDs.
PRAGMA foreign_keys = ON;

CREATE TABLE bpp_account_game_identities (
  game_account_id TEXT PRIMARY KEY,
  account_id      TEXT NOT NULL REFERENCES bpp_accounts(account_id) ON DELETE CASCADE,
  linked_at_ms    INTEGER NOT NULL
) WITHOUT ROWID;

CREATE INDEX idx_bpp_account_game_identities_account
  ON bpp_account_game_identities(account_id);

INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
SELECT game_account_id, account_id, COALESCE(linked_at_ms, updated_at_ms)
FROM bpp_accounts
WHERE game_account_id IS NOT NULL;

-- Preserve historical legacy UUID game account IDs when a linked BPP Account
-- upgrades to a Bazaar.Sdk int64 game account ID, while enforcing global
-- uniqueness across bpp_accounts.game_account_id and bpp_account_game_identities
-- (including across a mixed-version deployment where an older Worker writes only
-- to bpp_accounts and expects UPDATE meta.changes === 1).
PRAGMA foreign_keys = ON;

CREATE TABLE bpp_account_game_identities (
  game_account_id TEXT PRIMARY KEY,
  account_id      TEXT NOT NULL REFERENCES bpp_accounts(account_id) ON DELETE CASCADE,
  linked_at_ms    INTEGER NOT NULL
) WITHOUT ROWID;

CREATE INDEX idx_bpp_account_game_identities_account
  ON bpp_account_game_identities(account_id);

CREATE TRIGGER trg_bpp_accounts_reject_identity_conflict_insert
BEFORE INSERT ON bpp_accounts
WHEN NEW.game_account_id IS NOT NULL
  AND EXISTS (
    SELECT 1 FROM bpp_account_game_identities
    WHERE game_account_id = NEW.game_account_id
      AND account_id != NEW.account_id
  )
BEGIN
  SELECT RAISE(ABORT, 'UNIQUE constraint failed: bpp_account_game_identities.game_account_id');
END;

CREATE TRIGGER trg_bpp_accounts_reject_identity_conflict_update
BEFORE UPDATE OF game_account_id ON bpp_accounts
WHEN NEW.game_account_id IS NOT NULL
  AND EXISTS (
    SELECT 1 FROM bpp_account_game_identities
    WHERE game_account_id = NEW.game_account_id
      AND account_id != NEW.account_id
  )
BEGIN
  SELECT RAISE(ABORT, 'UNIQUE constraint failed: bpp_account_game_identities.game_account_id');
END;

CREATE TRIGGER trg_bpp_identities_reject_account_conflict
BEFORE INSERT ON bpp_account_game_identities
WHEN EXISTS (
  SELECT 1 FROM bpp_accounts
  WHERE game_account_id = NEW.game_account_id
    AND account_id != NEW.account_id
)
BEGIN
  SELECT RAISE(ABORT, 'UNIQUE constraint failed: bpp_accounts.game_account_id');
END;

CREATE TRIGGER trg_bpp_identities_reject_account_conflict_update
BEFORE UPDATE OF game_account_id, account_id ON bpp_account_game_identities
WHEN EXISTS (
  SELECT 1 FROM bpp_accounts
  WHERE game_account_id = NEW.game_account_id
    AND account_id != NEW.account_id
)
BEGIN
  SELECT RAISE(ABORT, 'UNIQUE constraint failed: bpp_accounts.game_account_id');
END;

CREATE TRIGGER trg_bpp_accounts_unlink_identities
AFTER UPDATE OF game_account_id ON bpp_accounts
WHEN OLD.game_account_id IS NOT NULL AND NEW.game_account_id IS NULL
BEGIN
  DELETE FROM bpp_account_game_identities
  WHERE account_id = NEW.account_id;
END;

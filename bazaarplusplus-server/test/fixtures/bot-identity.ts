export const legacy = '12345678-1234-1234-1234-123456789abc';
export const sdk = '1000000928218';

export async function linkBotIdentities(
  db: D1Database,
  uuid = legacy,
  current = sdk
) {
  await db.batch([
    db
      .prepare(`INSERT INTO bpp_accounts
      (account_id,email,password_hash,game_account_id,game_user_name,created_at_ms,updated_at_ms)
      VALUES (?1,?1 || '@example.org','hash',?1,'Fallback',1,1)`)
      .bind(current),
    db
      .prepare('INSERT INTO bpp_account_game_identities VALUES (?1,?2,1)')
      .bind(uuid, current)
  ]);
}

import { env } from 'cloudflare:test';
import { signGhostSessionToken } from '../../src/modules/ghost-session';

export async function ghostHeaders(account: string) {
  const { sessionToken } = await signGhostSessionToken(
    env.ACCOUNT_CODE_SECRET!,
    account
  );
  return { Authorization: `Bearer ${sessionToken}` };
}

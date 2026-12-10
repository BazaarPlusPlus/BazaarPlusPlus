import type { Env } from '../env';

export type ServiceScope =
  | 'bundle_sync'
  | 'bazaardb_delivery'
  | 'bot_stats'
  | 'review_ingest';

const TOKEN_BYTES = 43;
const TOKEN_PATTERN = /^[A-Za-z0-9_-]{43}$/;

function constantTimeTokenEquals(
  candidate: string,
  configured: string
): boolean {
  const candidateBytes = new TextEncoder().encode(candidate);
  const configuredBytes = new TextEncoder().encode(configured);
  let difference = candidateBytes.length ^ configuredBytes.length;

  for (let index = 0; index < TOKEN_BYTES; index += 1) {
    difference |= (candidateBytes[index] ?? 0) ^ (configuredBytes[index] ?? 0);
  }

  return difference === 0;
}

function validToken(token: unknown): token is string {
  return typeof token === 'string' && TOKEN_PATTERN.test(token);
}

export function authenticateServiceToken(
  request: Request,
  env: Env,
  requiredScope: ServiceScope
):
  | 'authorized'
  | 'unauthorized'
  | 'insufficient_scope'
  | 'invalid_configuration' {
  const sync = env.BUNDLE_SYNC_TOKEN;
  const delivery = env.BAZAARDB_DELIVERY_TOKEN;
  const bot = env.BOT_STATS_TOKEN;
  if (
    !validToken(sync) ||
    !validToken(delivery) ||
    sync === delivery ||
    (bot !== undefined &&
      (!validToken(bot) || bot === sync || bot === delivery))
  )
    return 'invalid_configuration';

  const review = validToken(env.REVIEW_INGEST_TOKEN)
    ? env.REVIEW_INGEST_TOKEN
    : undefined;
  const tokens = {
    bundle_sync: sync,
    bazaardb_delivery: delivery,
    bot_stats: bot,
    review_ingest: review
  };
  const required = tokens[requiredScope];
  // A shared credential cannot distinguish its two services. Close both scopes.
  if (
    required === undefined ||
    Object.entries(tokens).some(
      ([scope, token]) => scope !== requiredScope && token === required
    )
  ) {
    return 'invalid_configuration';
  }

  const header = request.headers.get('Authorization');
  const candidate = header?.startsWith('Bearer ') ? header.slice(7) : '';
  // Every configured token is compared, so timing does not name the scope.
  let matched: string | undefined;
  for (const [scope, token] of Object.entries(tokens)) {
    if (token !== undefined && constantTimeTokenEquals(candidate, token)) {
      matched = scope;
    }
  }
  if (matched === requiredScope) return 'authorized';
  return matched === undefined ? 'unauthorized' : 'insufficient_scope';
}

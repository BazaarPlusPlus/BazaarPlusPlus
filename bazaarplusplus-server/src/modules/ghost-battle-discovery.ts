import { toHex } from '../bundle/hex';
import { validIdentifier } from '../bundle/manifest';
import type { Env } from '../env';
import { apiError } from '../errors';
import { clientRateLimitKey, oneQueryValue } from '../http/request';
import type {
  GhostBattleSummary,
  GhostDiscoveryResponse
} from '../http/schemas';
import {
  GHOST_DEFAULT_LIMIT,
  GHOST_LOOKBACK_MS,
  GHOST_MAX_LIMIT,
  GHOST_PRESIGNED_GET_TTL_SECONDS,
  MAX_BUNDLE_FUTURE_SKEW_MS
} from '../limits';
import { logEvent } from '../observability';
import { createBundleDownloadSigner, signDownloadPage } from '../presigner';
import { requireCodeSecret } from './account-service';
import { isAttestationEnforced } from './client-attestation';
import {
  requireAttestation,
  parseBearerToken,
  verifyGhostSessionToken
} from './ghost-session';

interface GhostRow {
  uploader_account_id: string;
  battle_id: string;
  bundle_id: string;
  opponent_account_id: string;
  recorded_at_ms: number;
  is_final_battle: number;
  day: number;
  hour: number;
  result: string;
  winner_combatant_id: string;
  player_display_name: string;
  player_hero_name: string | null;
  opponent_hero_name: string | null;
  player_rank: string | null;
  player_rating: number | null;
  opponent_level: number | null;
  opponent_prestige: number | null;
  opponent_victories: number | null;
  object_key: string;
}

async function accountHash(accountId: string): Promise<string> {
  const bytes = new Uint8Array(
    await crypto.subtle.digest('SHA-256', new TextEncoder().encode(accountId))
  );
  return toHex(bytes.subarray(0, 8));
}

type GhostAuthMode = 'optional' | 'required';

function resolveGhostAuthMode(env: Env): GhostAuthMode {
  const mode = env.GHOST_AUTH_MODE;
  if (mode === undefined || mode === 'required') return 'required';
  if (mode === 'optional') return 'optional';
  throw apiError('internal_error', 'Ghost auth mode configuration is invalid');
}

export async function discoverGhostBattles(
  request: Request,
  env: Env,
  requestId: string
): Promise<GhostDiscoveryResponse> {
  const startedAt = Date.now();
  const rateLimitKey = clientRateLimitKey(request);
  let rateLimit: RateLimitOutcome;
  try {
    rateLimit = await env.GHOST_BATTLE_RATE_LIMITER.limit({
      key: rateLimitKey
    });
  } catch {
    throw apiError('storage_unavailable', 'Ghost rate limiter is unavailable');
  }
  // Workers advance Date.now() only across I/O, so URL signing time reads as zero.
  let rateLimitMs = Date.now() - startedAt;
  if (!rateLimit.success) {
    logEvent('ghost.discovery', {
      request_id: requestId,
      limited: true,
      rate_limit_ms: rateLimitMs
    });
    throw apiError('rate_limited', 'Ghost Battle request rate exceeded', {
      headers: { 'Retry-After': '60' }
    });
  }

  const authMode = resolveGhostAuthMode(env);
  const bearer = parseBearerToken(request);
  let authenticatedAccountId: string | null = null;
  if (bearer.present) {
    const secret = requireCodeSecret(env);
    const verified =
      bearer.token === null
        ? null
        : await verifyGhostSessionToken(secret, bearer.token, Date.now());
    if (verified === null) {
      throw apiError('unauthorized', 'A valid Ghost session token is required');
    }
    requireAttestation(env, verified);
    authenticatedAccountId = verified.gameAccountId;
  } else if (authMode === 'required' || isAttestationEnforced(env)) {
    throw apiError('unauthorized', 'A valid Ghost session token is required');
  } else {
    let unauthLimit: RateLimitOutcome;
    try {
      unauthLimit = await env.GHOST_UNAUTH_RATE_LIMITER.limit({
        key: rateLimitKey
      });
    } catch {
      throw apiError(
        'storage_unavailable',
        'Ghost rate limiter is unavailable'
      );
    }
    rateLimitMs = Date.now() - startedAt;
    if (!unauthLimit.success) {
      logEvent('ghost.discovery', {
        request_id: requestId,
        limited: true,
        auth: 'none',
        rate_limit_ms: rateLimitMs
      });
      throw apiError('rate_limited', 'Ghost Battle request rate exceeded', {
        headers: { 'Retry-After': '60' }
      });
    }
  }

  const url = new URL(request.url);
  const allowed = new Set(['player_account_id', 'limit']);
  for (const key of url.searchParams.keys()) {
    if (!allowed.has(key)) {
      throw apiError('invalid_query', `Unknown query parameter: ${key}`, {
        details: {
          field: key
        }
      });
    }
  }
  let accountId: string;
  if (authenticatedAccountId !== null) {
    const claimedAccountId = oneQueryValue(
      url.searchParams,
      'player_account_id',
      false
    );
    if (claimedAccountId !== null) {
      if (!validIdentifier(claimedAccountId)) {
        throw apiError('invalid_query', 'player_account_id is invalid', {
          details: {
            field: 'player_account_id'
          }
        });
      }
      if (claimedAccountId !== authenticatedAccountId) {
        throw apiError(
          'account_mismatch',
          'Authenticated Ghost session does not match player_account_id'
        );
      }
    }
    accountId = authenticatedAccountId;
  } else {
    const queriedAccountId = oneQueryValue(
      url.searchParams,
      'player_account_id',
      true
    );
    if (queriedAccountId === null || !validIdentifier(queriedAccountId)) {
      throw apiError('invalid_query', 'player_account_id is invalid', {
        details: {
          field: 'player_account_id'
        }
      });
    }
    accountId = queriedAccountId;
  }
  const limitValue = oneQueryValue(url.searchParams, 'limit', false);
  let limit = GHOST_DEFAULT_LIMIT;
  if (limitValue !== null) {
    if (!/^[1-9][0-9]*$/.test(limitValue)) {
      throw apiError('invalid_query', 'limit must be an integer', {
        details: {
          field: 'limit'
        }
      });
    }
    limit = Number(limitValue);
  }
  if (!Number.isSafeInteger(limit) || limit < 1 || limit > GHOST_MAX_LIMIT) {
    throw apiError('invalid_query', 'limit must be between 1 and 200', {
      details: {
        field: 'limit'
      }
    });
  }

  const issuedAt = Date.now();
  let rows: GhostRow[];
  try {
    const result = await env.DB.prepare(
      `SELECT
         g.battle_id,
         g.bundle_id,
         g.recorded_at_ms,
         g.is_final_battle,
         g.uploader_account_id, g.opponent_account_id,
         g.day, g.hour, g.result, g.winner_combatant_id,
         g.player_display_name, g.player_hero_name, g.opponent_hero_name,
         g.player_rank, g.player_rating,
         g.opponent_level, g.opponent_prestige, g.opponent_victories,
         g.object_key
       FROM ghost_battle_summaries AS g INDEXED BY idx_ghost_summaries_query
       WHERE g.opponent_account_id = ?1
         AND g.recorded_at_ms >= ?2
         AND g.recorded_at_ms <= ?4
       ORDER BY g.recorded_at_ms DESC, g.battle_id DESC
       LIMIT ?3`
    )
      .bind(
        accountId,
        issuedAt - GHOST_LOOKBACK_MS,
        limit,
        issuedAt + MAX_BUNDLE_FUTURE_SKEW_MS
      )
      .all<GhostRow>();
    rows = result.results;
  } catch {
    throw apiError('storage_unavailable', 'Ghost Battle query failed');
  }
  const queryMs = Date.now() - issuedAt;

  const downloads = await signDownloadPage(
    createBundleDownloadSigner(env),
    rows.map((row) => row.object_key),
    issuedAt,
    'Ghost Battle URL signing failed',
    GHOST_PRESIGNED_GET_TTL_SECONDS
  );
  const battles = rows.map((row, index): GhostBattleSummary => {
    return {
      battle_id: row.battle_id,
      bundle_id: row.bundle_id,
      recorded_at_ms: row.recorded_at_ms,
      is_final_battle: row.is_final_battle === 1,
      day: row.day,
      hour: row.hour,
      result: row.result,
      winner_combatant_id: row.winner_combatant_id,
      player: {
        account_id: row.uploader_account_id,
        display_name: row.player_display_name,
        hero_name: row.player_hero_name,
        rank: row.player_rank,
        rating: row.player_rating
      },
      opponent: {
        account_id: row.opponent_account_id,
        hero_name: row.opponent_hero_name,
        level: row.opponent_level,
        prestige: row.opponent_prestige,
        victories: row.opponent_victories
      },
      download_url: downloads[index].url,
      download_expires_at_ms: downloads[index].expiresAtMs
    };
  });
  logEvent('ghost.discovery', {
    request_id: requestId,
    account_hash: await accountHash(accountId),
    auth: authenticatedAccountId !== null ? 'session' : 'none',
    row_count: rows.length,
    limited: false,
    rate_limit_ms: rateLimitMs,
    query_ms: queryMs,
    total_ms: Date.now() - startedAt
  });
  return { battles };
}

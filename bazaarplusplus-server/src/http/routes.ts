import { z } from 'zod';
import { BUNDLE_CONTENT_TYPE } from '../bundle/prefix';
import { MAX_BUNDLE_BYTES } from '../limits';
import { bindGameAccount } from '../modules/account-service';
import {
  collectBazaarDbBundles,
  collectBundles
} from '../modules/bundle-collection';
import { collectBotBundles, findBotPlayers } from '../modules/bot-queries';
import { ingestBundle } from '../modules/bundle-ingest';
import { createAttestChallenge } from '../modules/client-attestation';
import { discoverGhostBattles } from '../modules/ghost-battle-discovery';
import {
  pollGhostInbox,
  registerPollGrant,
  revokePollGrant
} from '../modules/ghost-poll';
import {
  listGhostInbox,
  registerPushGrant,
  resolveGhostBattle,
  revokePushGrant
} from '../modules/ghost-push';
import { createGhostSession } from '../modules/ghost-session';
import {
  ingestRunReviews,
  listPendingRunReviews
} from '../modules/run-reviews';
import { buildOpenApiDocument, scalarPage } from './openapi';
import type { RouteDefinition } from './route-shell';
import {
  AttestChallengeRequest,
  AttestChallengeResponse,
  AccountBindRequest,
  AccountBindResponse,
  BotPlayersQuery,
  BotPlayersResponse,
  BotBundlesQuery,
  BotBundlesResponse,
  BazaarDbBundlePage,
  BundleCollectionPage,
  BundleReceipt,
  CollectionQuery,
  GhostAuthHeaders,
  GhostDiscoveryResponse,
  GhostInboxQuery,
  GhostInboxResponse,
  GhostPollInboxQuery,
  GhostPollInboxResponse,
  GhostQuery,
  GhostResolveRequest,
  GhostResolveResponse,
  GhostSessionRequest,
  GhostSessionResponse,
  HealthResponse,
  IngestHeaders,
  PushPollRegisterRequest,
  PushPollRegisterResponse,
  PushPollRevokeRequest,
  PushRegisterRequest,
  PushRegisterResponse,
  PushRevokeRequest,
  RequiredGhostAuthHeaders,
  RequiredGhostPollAuthHeaders,
  RunReviewBatchRequest,
  RunReviewBatchResponse,
  RunReviewPendingQuery,
  RunReviewPendingResponse
} from './schemas';

const COLLECTION_ERRORS = [
  'invalid_query',
  'window_not_settled',
  'unauthorized',
  'insufficient_scope',
  'window_expired',
  'storage_unavailable'
] as const;

let openApiDocument: object | undefined;

export const ROUTES = [
  {
    path: '/bot/players',
    method: 'GET',
    auth: 'bot_stats',
    handler: async (context) => ({
      status: 200,
      body: await findBotPlayers(context.request, context.env)
    }),
    docs: {
      tags: ['Bot'],
      summary:
        'Supply exactly one of name (exact match) or account_id (non-zero UUID or positive SDK int64)',
      requestParams: { query: BotPlayersQuery },
      responses: {
        '200': {
          description:
            'Recent named players; Ghost projections do not cover every uploader',
          content: { 'application/json': { schema: BotPlayersResponse } }
        }
      },
      errors: [
        'invalid_query',
        'unauthorized',
        'insufficient_scope',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/bot/bundles',
    method: 'GET',
    auth: 'bot_stats',
    handler: async (context) => ({
      status: 200,
      body: await collectBotBundles(context.request, context.env)
    }),
    docs: {
      tags: ['Bot'],
      summary: 'List recent Bundle candidates for one account',
      requestParams: { query: BotBundlesQuery },
      responses: {
        '200': {
          description:
            'A fixed window, keyset-paged in stored time; filter decoded Run end times in the consumer',
          content: { 'application/json': { schema: BotBundlesResponse } }
        }
      },
      errors: [
        'invalid_query',
        'unauthorized',
        'insufficient_scope',
        'storage_unavailable'
      ]
    }
  },

  {
    path: '/health',
    method: 'GET',
    handler: async () => ({
      status: 200,
      body: { status: 'ok', server_time_ms: Date.now() }
    }),
    docs: {
      tags: ['Health'],
      summary: 'Liveness probe',
      description: 'Touches no D1, R2, secret, limiter, or presigner.',
      responses: {
        '200': {
          description: 'Alive',
          content: { 'application/json': { schema: HealthResponse } }
        }
      },
      errors: []
    }
  },
  {
    path: '/bundles',
    method: 'GET',
    auth: 'bundle_sync',
    handler: async (context) => ({
      status: 200,
      body: await collectBundles(
        context.request,
        context.env,
        context.requestId
      )
    }),
    docs: {
      tags: ['Discovery'],
      summary: 'Enumerate Bundles for the analyzer',
      description:
        'Keyset pages over a fixed, stateless availability window. Parameters may appear only ' +
        'once and unknown parameters are invalid. The Worker signs only returned rows.',
      requestParams: { query: CollectionQuery },
      responses: {
        '200': {
          description: 'One page of the window',
          content: { 'application/json': { schema: BundleCollectionPage } }
        }
      },
      errors: COLLECTION_ERRORS
    }
  },
  {
    path: '/bundles',
    method: 'POST',
    handler: async (context) => {
      const result = await ingestBundle(
        context.request,
        context.env,
        context.requestId
      );
      return { status: result.status, body: result.receipt };
    },
    docs: {
      tags: ['Ingest'],
      summary: 'Upload one sealed Bundle',
      description:
        'Public upload. Only a valid Ghost session matching `run.player_account_id` permits notifications. Missing or invalid Ghost session credentials never block storage, except read-only `bppp1.…` poll tokens which are explicitly rejected with `401 unauthorized`. Per-client ' +
        'rate limited before any header or body is read. The body ' +
        'is the Bundle V6 binary (prefix, manifest, Run, optional Screenshot), streamed into R2 ' +
        'while length and digests are validated. Stable `invalid_bundle.details.reason` values ' +
        'are listed in `docs/api-reference.md`.',
      requestParams: { header: IngestHeaders },
      requestBody: {
        required: true,
        content: {
          [BUNDLE_CONTENT_TYPE]: {
            schema: z.string().meta({
              override: {
                type: 'string',
                contentMediaType: BUNDLE_CONTENT_TYPE
              },
              description: `Bundle V6 binary, 1–${MAX_BUNDLE_BYTES} bytes`
            })
          }
        }
      },
      responses: {
        '201': {
          description: 'First logical commit',
          content: { 'application/json': { schema: BundleReceipt } }
        },
        '200': {
          description: 'Identical Bundle already stored',
          content: { 'application/json': { schema: BundleReceipt } }
        }
      },
      errors: [
        'invalid_content_length',
        'invalid_content_digest',
        'unauthorized',
        'bundle_id_conflict',
        'run_already_bundled',
        'content_length_required',
        'bundle_too_large',
        'unsupported_content_type',
        'invalid_bundle',
        'unsupported_bundle_version',
        'unsupported_run_format',
        'bundle_digest_mismatch',
        'segment_digest_mismatch',
        'run_without_battles',
        'bundle_too_old',
        'rate_limited',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/attest/challenge',
    method: 'POST',
    handler: async ({ request, env }) => ({
      status: 200,
      body: await createAttestChallenge(request, env)
    }),
    docs: {
      tags: ['Discovery'],
      summary: 'Issue a single-use client attestation challenge',
      requestBody: {
        required: false,
        content: { 'application/json': { schema: AttestChallengeRequest } }
      },
      responses: {
        '200': {
          description: 'Challenge valid for 60 seconds',
          content: { 'application/json': { schema: AttestChallengeResponse } }
        }
      },
      errors: ['invalid_body', 'rate_limited', 'storage_unavailable']
    }
  },
  {
    path: '/ghost-battles/session',
    method: 'POST',
    handler: async (context) => ({
      status: 200,
      body: await createGhostSession(
        context.request,
        context.env,
        context.requestId
      )
    }),
    docs: {
      tags: ['Discovery'],
      summary: 'Exchange an official game token for a Ghost discovery session',
      description:
        'Per-client rate limited before parsing. Verifies the official game token against the ' +
        'read-only official account endpoint and mints a 12-hour stateless HMAC-signed Bearer ' +
        'token (`bppg1.…`) scoped to the verified game account for `GET /ghost-battles`.',
      requestBody: {
        required: true,
        content: {
          'application/json': { schema: GhostSessionRequest }
        }
      },
      responses: {
        '200': {
          description: 'Ghost discovery session issued',
          content: { 'application/json': { schema: GhostSessionResponse } }
        }
      },
      errors: [
        'invalid_body',
        'attestation_required',
        'attestation_invalid',
        'game_token_rejected',
        'account_mismatch',
        'rate_limited',
        'game_api_unavailable',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/ghost-battles',
    method: 'GET',
    handler: async (context) => ({
      status: 200,
      body: await discoverGhostBattles(
        context.request,
        context.env,
        context.requestId
      )
    }),
    docs: {
      tags: ['Discovery'],
      summary: 'Discover Ghost Battles against a player',
      description:
        'Per-client rate limited before parsing. Accepts a `Bearer` session token from ' +
        '`POST /ghost-battles/session` (mandatory when `GHOST_AUTH_MODE=required`; legacy ' +
        'unauthenticated callers under `GHOST_AUTH_MODE=optional` are capped by a stricter ' +
        'rate limiter). Looks back exactly five days and signs 15-minute R2 download URLs. ' +
        'An unknown account returns an empty list.',
      requestParams: { query: GhostQuery, header: GhostAuthHeaders },
      responses: {
        '200': {
          description: 'Ghost Battle summaries',
          content: { 'application/json': { schema: GhostDiscoveryResponse } }
        }
      },
      errors: [
        'invalid_query',
        'attestation_required',
        'unauthorized',
        'account_mismatch',
        'rate_limited',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/ghost-battles/inbox',
    method: 'GET',
    handler: async (context) => ({
      status: 200,
      body: await listGhostInbox(
        context.request,
        context.env,
        context.requestId
      )
    }),
    docs: {
      tags: ['Discovery'],
      summary: 'Read incremental Ghost Battle inbox cursors',
      description:
        'Per-client rate limited before authentication or D1 access. Always requires a verified ' +
        '`Bearer bppg1.…` Ghost session token regardless of `GHOST_AUTH_MODE`. Returns unexpired ' +
        'opaque locators ordered oldest-first without signing any R2 download URLs.',
      requestParams: {
        query: GhostInboxQuery,
        header: RequiredGhostAuthHeaders
      },
      responses: {
        '200': {
          description: 'Incremental inbox page',
          content: { 'application/json': { schema: GhostInboxResponse } }
        }
      },
      errors: [
        'invalid_query',
        'attestation_required',
        'unauthorized',
        'account_mismatch',
        'rate_limited',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/ghost-battles/inbox/poll',
    method: 'GET',
    handler: async (context) => ({
      status: 200,
      body: await pollGhostInbox(
        context.request,
        context.env,
        context.requestId
      )
    }),
    docs: {
      tags: ['Discovery'],
      summary:
        'Read incremental Ghost Battle locators with a narrow poll token',
      description:
        'Rate limited by both client key and poll token hash before any D1 read. Requires a ' +
        'read-only `Bearer bppp1.…` token minted by `POST /push/poll/register` and a required ' +
        'HMAC-signed `after` cursor. Performs a strictly bounded read-only raw-row scan and ' +
        'returns only opaque locators without battle summaries or R2 presigned URLs.',
      requestParams: {
        query: GhostPollInboxQuery,
        header: RequiredGhostPollAuthHeaders
      },
      responses: {
        '200': {
          description: 'Incremental poll inbox page',
          content: { 'application/json': { schema: GhostPollInboxResponse } }
        }
      },
      errors: [
        'invalid_query',
        'attestation_required',
        'unauthorized',
        'rate_limited',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/ghost-battles/resolve',
    method: 'POST',
    handler: async (context) => ({
      status: 200,
      body: await resolveGhostBattle(
        context.request,
        context.env,
        context.requestId
      )
    }),
    docs: {
      tags: ['Discovery'],
      summary: 'Resolve one Ghost Battle and sign its download URL',
      description:
        'Per-client rate limited before authentication or D1 access. Always requires a verified ' +
        '`Bearer bppg1.…` Ghost session token. Resolves either an opaque inbox locator (`id`) or ' +
        'an explicit `(uploader_account_id, battle_id, bundle_id)` tuple owned by the authenticated ' +
        'account and signs a single short-lived R2 GET URL.',
      requestParams: { header: RequiredGhostAuthHeaders },
      requestBody: {
        required: true,
        content: {
          'application/json': { schema: GhostResolveRequest }
        }
      },
      responses: {
        '200': {
          description:
            'Resolved Ghost Battle summary with a single presigned URL',
          content: { 'application/json': { schema: GhostResolveResponse } }
        }
      },
      errors: [
        'invalid_body',
        'attestation_required',
        'unauthorized',
        'not_found',
        'rate_limited',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/push/register',
    method: 'POST',
    handler: async (context) => ({
      status: 200,
      body: await registerPushGrant(
        context.request,
        context.env,
        context.requestId
      )
    }),
    docs: {
      tags: ['Push'],
      summary:
        'Register or renew the active iOS APNs push grant for a game account',
      description:
        'Per-client rate limited before parsing. Verifies the official game token and binds at ' +
        'most one active installation per game account for 30 days. Renewing the same installation ' +
        'preserves `generation` and daily quota; switching installations requires `replace: true`.',
      requestBody: {
        required: true,
        content: {
          'application/json': { schema: PushRegisterRequest }
        }
      },
      responses: {
        '200': {
          description: 'Push grant registered or renewed',
          content: { 'application/json': { schema: PushRegisterResponse } }
        }
      },
      errors: [
        'attestation_required',
        'invalid_body',
        'game_token_rejected',
        'account_mismatch',
        'push_device_conflict',
        'rate_limited',
        'game_api_unavailable',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/push/register',
    method: 'DELETE',
    handler: async (context) => {
      await revokePushGrant(context.request, context.env, context.requestId);
      return { status: 204 };
    },
    docs: {
      tags: ['Push'],
      summary: 'Revoke an iOS APNs push grant',
      description:
        'Per-client rate limited before parsing. Accepts either device revoke credentials ' +
        '(`installation_id`, `generation`, `revoke_secret`) or an official game account claim. ' +
        'Clears the stored push token, rotates `generation`, skips pending APNs deliveries, and ' +
        'returns `204` idempotently.',
      requestBody: {
        required: true,
        content: {
          'application/json': { schema: PushRevokeRequest }
        }
      },
      responses: {
        '204': {
          description: 'Push grant revoked or already absent'
        }
      },
      errors: [
        'attestation_required',
        'invalid_body',
        'game_token_rejected',
        'account_mismatch',
        'rate_limited',
        'game_api_unavailable',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/push/poll/register',
    method: 'POST',
    handler: async (context) => ({
      status: 200,
      body: await registerPollGrant(
        context.request,
        context.env,
        context.requestId
      )
    }),
    docs: {
      tags: ['Push'],
      summary:
        'Register or renew a read-only background Ghost inbox poll grant for a game account',
      description:
        'Per-client rate limited before parsing. Verifies an official game token and binds at ' +
        'most one active poll installation per game account for 30 days, independent of iOS APNs ' +
        'push grants. Returns a narrow `bppp1.…` Bearer token usable only on ' +
        '`GET /ghost-battles/inbox/poll` and an HMAC-signed `initial_cursor` at the current high-water mark.',
      requestBody: {
        required: true,
        content: {
          'application/json': { schema: PushPollRegisterRequest }
        }
      },
      responses: {
        '200': {
          description: 'Poll grant registered or renewed',
          content: { 'application/json': { schema: PushPollRegisterResponse } }
        }
      },
      errors: [
        'attestation_required',
        'invalid_body',
        'game_token_rejected',
        'account_mismatch',
        'push_device_conflict',
        'rate_limited',
        'game_api_unavailable',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/push/poll/register',
    method: 'DELETE',
    handler: async (context) => {
      await revokePollGrant(context.request, context.env, context.requestId);
      return { status: 204 };
    },
    docs: {
      tags: ['Push'],
      summary: 'Revoke a read-only background Ghost inbox poll grant',
      description:
        'Per-client rate limited before parsing. Accepts either device revoke credentials ' +
        '(`installation_id`, `generation`, `revoke_secret`) or an official game account claim, ' +
        'deletes the matching poll grant, and returns `204` idempotently.',
      requestBody: {
        required: true,
        content: {
          'application/json': { schema: PushPollRevokeRequest }
        }
      },
      responses: {
        '204': {
          description: 'Poll grant revoked or already absent'
        }
      },
      errors: [
        'attestation_required',
        'invalid_body',
        'game_token_rejected',
        'account_mismatch',
        'rate_limited',
        'game_api_unavailable',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/bazaardb/bundles',
    method: 'GET',
    auth: 'bazaardb_delivery',
    handler: async (context) => ({
      status: 200,
      body: await collectBazaarDbBundles(
        context.request,
        context.env,
        context.requestId
      )
    }),
    docs: {
      tags: ['Discovery'],
      summary: 'BazaarDB Feed of Screenshot-bearing Bundles',
      description:
        '`GET /bundles` with a Screenshot filter: same query, settle point, lookback, keyset ' +
        'order, and cursor. The consumer stores its own cursor.',
      requestParams: { query: CollectionQuery },
      responses: {
        '200': {
          description: 'One page of the window',
          content: { 'application/json': { schema: BazaarDbBundlePage } }
        }
      },
      errors: COLLECTION_ERRORS
    }
  },
  {
    path: '/account/bind',
    method: 'POST',
    handler: async (context) => ({
      status: 200,
      body: await bindGameAccount(context.request, context.env)
    }),
    docs: {
      tags: ['Account'],
      summary: 'Link a game account to a BPP Account with a Bind Code',
      description:
        'The player creates the BPP Account and its Bind Code on bazaarplusplus.com. The Worker ' +
        'verifies the official game token against the hardcoded read-only official account ' +
        'endpoint (legacy enter.playthebazaar.com or Bazaar.Sdk api.playthebazaar.com) and ' +
        'links or upgrades the game account in one D1 batch that consumes the code while ' +
        'preserving any prior legacy UUID identity. A game account linked to another BPP ' +
        'Account leaves the code unused.',
      requestBody: {
        required: true,
        content: {
          'application/json': { schema: AccountBindRequest }
        }
      },
      responses: {
        '200': {
          description: 'Game account linked',
          content: { 'application/json': { schema: AccountBindResponse } }
        }
      },
      errors: [
        'invalid_body',
        'invalid_bind_code',
        'game_token_rejected',
        'account_mismatch',
        'game_account_already_bound',
        'rate_limited',
        'game_api_unavailable',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/internal/reviews/batch',
    method: 'POST',
    auth: 'review_ingest',
    handler: async (context) => ({
      status: 200,
      body: await ingestRunReviews(context.request, context.env)
    }),
    docs: {
      tags: ['Reviews'],
      summary: 'Store encounter-choice reviews of Runs',
      description:
        'One batch in the dedicated review database upserts every review by `run_id`, so pushing a Run again replaces its ' +
        'review. The whole batch is rejected when one item is invalid. The website reads a ' +
        'review through `GET /api/runs/<run_id>/review`.',
      requestBody: {
        required: true,
        content: {
          'application/json': { schema: RunReviewBatchRequest }
        }
      },
      responses: {
        '200': {
          description: 'Every review stored',
          content: { 'application/json': { schema: RunReviewBatchResponse } }
        }
      },
      errors: [
        'invalid_body',
        'unauthorized',
        'insufficient_scope',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/internal/reviews/pending',
    method: 'GET',
    auth: 'review_ingest',
    handler: async (context) => ({
      status: 200,
      body: await listPendingRunReviews(context.request, context.env)
    }),
    docs: {
      tags: ['Reviews'],
      summary: 'List finished Runs of linked accounts that need a review',
      description:
        'Newest first by `stored_at_ms DESC, run_id DESC`. Returns finished Bundles uploaded by a game ' +
        'account linked to a BPP Account and stored within the last 8 days, skipping Runs that already ' +
        'have a stored review of `rev`. One request scans at most 2,000 candidates and 6,000 raw rows. When `has_more` is ' +
        'true, pass `next_cursor` back as `after_stored_at_ms` and `after_run_id`; it names the last ' +
        'scanned candidate, so a caller may skip a returned Run without seeing it again.',
      requestParams: { query: RunReviewPendingQuery },
      responses: {
        '200': {
          description: 'Runs without a stored review of `rev`',
          content: { 'application/json': { schema: RunReviewPendingResponse } }
        }
      },
      errors: [
        'invalid_query',
        'unauthorized',
        'insufficient_scope',
        'storage_unavailable'
      ]
    }
  },
  {
    path: '/openapi.json',
    method: 'GET',
    handler: async () => {
      openApiDocument ??= buildOpenApiDocument(ROUTES);
      return { status: 200, body: openApiDocument };
    },
    docs: {
      tags: ['Documentation'],
      summary: 'OpenAPI 3.1 document',
      description: 'Generated from the route table and its Zod schemas.',
      responses: { '200': { description: 'This document' } },
      errors: []
    }
  },
  {
    path: '/docs',
    method: 'GET',
    handler: async () => ({ status: 200, html: scalarPage('/openapi.json') }),
    docs: {
      tags: ['Documentation'],
      summary: 'Interactive API reference',
      description: 'A Scalar page rendering `/openapi.json`.',
      responses: {
        '200': { description: 'HTML page', content: { 'text/html': {} } }
      },
      errors: []
    }
  }
] as const satisfies readonly RouteDefinition[];

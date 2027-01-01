import { z } from 'zod';
import { BUNDLE_ID, IDENTIFIER } from '../bundle/manifest';
import { BUNDLE_CONTENT_TYPE } from '../bundle/prefix';
import { API_ERROR_CODES } from '../errors';
import {
  GHOST_DEFAULT_LIMIT,
  GHOST_INBOX_DEFAULT_LIMIT,
  GHOST_INBOX_MAX_LIMIT,
  GHOST_MAX_LIMIT,
  MAX_BUNDLE_BYTES,
  REVIEW_BATCH_MAX_ITEMS,
  REVIEW_PAYLOAD_MAX_BYTES,
  REVIEW_PENDING_DEFAULT_LIMIT,
  REVIEW_PENDING_MAX_LIMIT,
  SYNC_DEFAULT_LIMIT,
  SYNC_MAX_LIMIT
} from '../limits';

// Query schemas describe the wire shape for OpenAPI. The handwritten parsers own error semantics.

const unixMs = z
  .int()
  .nonnegative()
  .meta({ description: 'Unix time in milliseconds' });
const bundleId = z.string().regex(BUNDLE_ID).meta({
  description: 'Canonical uppercase ULID',
  example: '01J00000000000000000000001'
});
const identifier = z
  .string()
  .regex(IDENTIFIER)
  .meta({ description: 'Opaque identity' });
const sha256Hex = z
  .string()
  .regex(/^[0-9a-f]{64}$/)
  .meta({ description: 'Lowercase hex SHA-256' });
const download = {
  download_url: z.url().meta({
    description:
      'Seven-day R2 presigned GET URL; a bearer capability for the complete Bundle'
  }),
  download_expires_at_ms: unixMs
};
const ghostDownload = {
  download_url: z.url().meta({
    description:
      'Fifteen-minute R2 presigned GET URL; a bearer capability for the complete Bundle'
  }),
  download_expires_at_ms: unixMs
};

export const HealthResponse = z
  .strictObject({ status: z.literal('ok'), server_time_ms: unixMs })
  .meta({ id: 'HealthResponse' });

export const BundleReceipt = z
  .strictObject({
    bundle_id: bundleId,
    run_id: identifier,
    outcome: z.enum(['stored', 'duplicate']).meta({
      description:
        '`stored` on the first logical commit (201), `duplicate` for identical bytes (200)'
    })
  })
  .meta({ id: 'BundleReceipt' });
export type BundleReceipt = z.infer<typeof BundleReceipt>;

export const BundleCollectionItem = z
  .strictObject({ bundle_id: bundleId, available_at_ms: unixMs, ...download })
  .meta({ id: 'BundleCollectionItem' });
export type BundleCollectionItem = z.infer<typeof BundleCollectionItem>;

export const BazaarDbBundleItem = z
  .strictObject({
    ...BundleCollectionItem.shape,
    run_id: identifier,
    content_type: z.literal(BUNDLE_CONTENT_TYPE),
    sha256: sha256Hex.meta({ description: 'Digest of the complete Bundle' })
  })
  .meta({ id: 'BazaarDbBundleItem' });
export type BazaarDbBundleItem = z.infer<typeof BazaarDbBundleItem>;

const CollectionWindow = z
  .strictObject({ available_from_ms: unixMs, available_before_ms: unixMs })
  .meta({ id: 'CollectionWindow' });
const CollectionCursor = z
  .strictObject({ available_at_ms: unixMs, bundle_id: bundleId })
  .nullable()
  .meta({ id: 'CollectionCursor', description: '`null` on the final page' });

function collectionPage<Item extends z.ZodType>(item: Item, id: string) {
  return z
    .strictObject({
      window: CollectionWindow,
      items: z.array(item).meta({
        description: 'Sorted by `available_at_ms ASC, bundle_id ASC`'
      }),
      next_after: CollectionCursor
    })
    .meta({ id });
}

export const BundleCollectionPage = collectionPage(
  BundleCollectionItem,
  'BundleCollectionPage'
);
export const BazaarDbBundlePage = collectionPage(
  BazaarDbBundleItem,
  'BazaarDbBundlePage'
);
export interface CollectionPage<Item> {
  window: z.infer<typeof CollectionWindow>;
  items: Item[];
  next_after: z.infer<typeof CollectionCursor>;
}

export const GhostBattleSummary = z
  .strictObject({
    battle_id: identifier,
    bundle_id: bundleId,
    recorded_at_ms: unixMs,
    day: z.int(),
    hour: z.int(),
    result: z.string(),
    winner_combatant_id: z.string(),
    is_final_battle: z.boolean(),
    player: z
      .strictObject({
        account_id: identifier,
        display_name: z.string(),
        hero_name: z.string().nullable(),
        rank: z.string().nullable(),
        rating: z.number().nullable()
      })
      .meta({ description: 'The uploader, who becomes the challenger' }),
    opponent: z
      .strictObject({
        account_id: identifier,
        hero_name: z.string().nullable(),
        level: z.int().nullable(),
        prestige: z.int().nullable(),
        victories: z.int().nullable()
      })
      .meta({
        description:
          'The queried local player, with the progress the challenger fought; null on rows stored before the progress columns'
      }),
    ...ghostDownload
  })
  .meta({ id: 'GhostBattleSummary' });
export type GhostBattleSummary = z.infer<typeof GhostBattleSummary>;

export const GhostDiscoveryResponse = z
  .strictObject({
    battles: z
      .array(GhostBattleSummary)
      .meta({ description: 'Sorted by `recorded_at_ms DESC, battle_id DESC`' })
  })
  .meta({ id: 'GhostDiscoveryResponse' });
export type GhostDiscoveryResponse = z.infer<typeof GhostDiscoveryResponse>;

export const ApiErrorResponse = z
  .strictObject({
    error: z.strictObject({
      code: z.enum(API_ERROR_CODES),
      message: z
        .string()
        .meta({ description: 'Diagnostic text; clients do not match it' }),
      retryable: z.boolean(),
      request_id: z.string(),
      details: z.record(z.string(), z.unknown()).optional()
    })
  })
  .meta({ id: 'ApiErrorResponse' });

const queryInteger = z.int().nonnegative();

export const CollectionQuery = z.strictObject({
  available_from_ms: queryInteger.meta({
    description:
      'Inclusive window start; no earlier than server time minus 8 days'
  }),
  available_before_ms: queryInteger.optional().meta({
    description:
      'Exclusive window end; defaults to and may not exceed `server_now_ms - 60000`'
  }),
  limit: z
    .int()
    .min(1)
    .max(SYNC_MAX_LIMIT)
    .optional()
    .meta({ default: SYNC_DEFAULT_LIMIT }),
  after_available_at_ms: queryInteger.optional().meta({
    description:
      'Keyset cursor, paired with `after_bundle_id`: the last returned availability time'
  }),
  after_bundle_id: bundleId.optional().meta({
    description:
      'Keyset cursor, paired with `after_available_at_ms`: the last returned Bundle ID'
  })
});

export const GhostQuery = z.strictObject({
  player_account_id: identifier.optional().meta({
    description:
      'The local player whose Ghosts to find; optional when authenticated via a Ghost session token (must match the token subject if provided), required for legacy unauthenticated requests'
  }),
  limit: z
    .int()
    .min(1)
    .max(GHOST_MAX_LIMIT)
    .optional()
    .meta({ default: GHOST_DEFAULT_LIMIT })
});

export const GhostAuthHeaders = z.object({
  Authorization: z.string().optional().meta({
    description:
      'Required in production (`GHOST_AUTH_MODE=required`); optional only under the `GHOST_AUTH_MODE=optional` fallback: `Bearer <session_token>` from `POST /ghost-battles/session`'
  })
});

export const RequiredGhostAuthHeaders = z.object({
  Authorization: z.string().meta({
    description:
      'Required regardless of `GHOST_AUTH_MODE`: `Bearer <session_token>` from `POST /ghost-battles/session`'
  })
});

export const RequiredGhostPollAuthHeaders = z.object({
  Authorization: z.string().meta({
    description:
      'Required read-only poll Bearer token (`Bearer bppp1.…`) minted by `POST /push/poll/register`'
  })
});

export const IngestHeaders = z.object({
  Authorization: z.string().optional().meta({
    description:
      'Bearer bppg1 session matching the uploader for Ghost notifications'
  }),
  'Content-Length': z.int().min(1).max(MAX_BUNDLE_BYTES).meta({
    description: 'Exact Bundle byte length'
  }),
  'Content-Digest': z.string().meta({
    description: 'Exactly one RFC 9530 value: `sha-256=:<base64 SHA-256>:`'
  })
});

export const BotPlayersResponse = z
  .strictObject({
    players: z.array(
      z.strictObject({ account_id: identifier, display_name: z.string() })
    ),
    has_more: z.boolean()
  })
  .meta({ id: 'BotPlayersResponse' });
export type BotPlayersResponse = z.infer<typeof BotPlayersResponse>;
export const BotPlayersQuery = z
  .strictObject({
    name: z.string().min(1).max(128).optional(),
    account_id: identifier.optional()
  })
  .refine((q) => (q.name === undefined) !== (q.account_id === undefined));
export const BotBundlesResponse = z
  .strictObject({
    window: z.strictObject({
      stored_from_ms: unixMs,
      stored_before_ms: unixMs
    }),
    items: z.array(
      z.strictObject({
        bundle_id: bundleId,
        run_id: identifier,
        uploader_account_id: identifier,
        stored_at_ms: unixMs,
        sha256: sha256Hex,
        ...download
      })
    ),
    next_after: z
      .strictObject({ stored_at_ms: unixMs, bundle_id: bundleId })
      .nullable()
  })
  .meta({ id: 'BotBundlesResponse' });
export type BotBundlesResponse = z.infer<typeof BotBundlesResponse>;
export const BotBundlesQuery = z.strictObject({
  account_id: identifier,
  stored_from_ms: queryInteger.optional().meta({
    description:
      'Inclusive candidate window start, default Beijing midnight two days ago'
  }),
  stored_before_ms: queryInteger.optional().meta({
    description:
      'Exclusive candidate window end, default server now. Repeat the returned window on every page.'
  }),
  after_stored_at_ms: queryInteger.optional(),
  after_bundle_id: bundleId.optional()
});

const headerToken = z
  .string()
  .min(1)
  .max(64)
  .regex(/^[^\r\n\t]{1,64}$/);

// Exact positive signed 64-bit decimal integer (1 .. 9223372036854775807), matching runtime verifier.
const sdkInt64AccountId = z
  .string()
  .regex(
    /^(?:[1-9][0-9]{0,17}|[1-8][0-9]{18}|9[0-1][0-9]{17}|92[0-1][0-9]{16}|922[0-2][0-9]{15}|9223[0-2][0-9]{14}|92233[0-6][0-9]{13}|922337[0-1][0-9]{12}|92233720[0-2][0-9]{10}|922337203[0-5][0-9]{9}|9223372036[0-7][0-9]{8}|92233720368[0-4][0-9]{7}|922337203685[0-3][0-9]{6}|9223372036854[0-6][0-9]{5}|92233720368547[0-6][0-9]{4}|922337203685477[0-4][0-9]{3}|9223372036854775[0-7][0-9]{2}|922337203685477580[0-7])$/
  );

const LegacyAccountBindRequest = z
  .strictObject({
    bind_code: z.string().meta({
      description:
        'The 8-character Bind Code from bazaarplusplus.com/account; spaces and `-` are ignored, case-insensitive'
    }),
    game_token: z.string().min(1).max(8192),
    game_account_id: identifier,
    auth_provider: z.literal('legacy').optional().meta({
      description:
        'Legacy official verification backend (`enter.playthebazaar.com`); default when omitted'
    }),
    platform: headerToken,
    flavor: headerToken
  })
  .meta({ id: 'LegacyAccountBindRequest' });

const SdkAccountBindRequest = z
  .strictObject({
    bind_code: z.string().meta({
      description:
        'The 8-character Bind Code from bazaarplusplus.com/account; spaces and `-` are ignored, case-insensitive'
    }),
    game_token: z.string().min(1).max(8192),
    game_account_id: sdkInt64AccountId.meta({
      description: 'Positive signed 64-bit decimal Bazaar.Sdk account ID'
    }),
    auth_provider: z.literal('sdk').meta({
      description:
        'Bazaar.Sdk official verification backend (`api.playthebazaar.com`)'
    }),
    platform: headerToken.optional(),
    flavor: headerToken.optional()
  })
  .meta({ id: 'SdkAccountBindRequest' });

export const AccountBindRequest = z
  .xor([LegacyAccountBindRequest, SdkAccountBindRequest])
  .meta({ id: 'AccountBindRequest' });

export const AccountBindResponse = z
  .strictObject({
    user_name: z.string(),
    email_masked: z.string()
  })
  .meta({ id: 'AccountBindResponse' });
export type AccountBindResponse = z.infer<typeof AccountBindResponse>;

const challengeId = z.string().regex(/^[A-Za-z0-9_-]{22}$/);
export const AttestChallengeRequest = z.strictObject({
  platform: headerToken.optional(),
  version: identifier.optional()
});
export const AttestChallengeResponse = z.strictObject({
  challenge_id: challengeId,
  nonce: z.string().regex(/^[A-Za-z0-9_-]{43}$/),
  expires_at_ms: unixMs,
  server_time_ms: unixMs
});
const proofFields = {
  challenge_id: challengeId,
  key_id: z.string().min(1).max(128)
};
const appleFields = { ...proofFields, provider: z.literal('apple_app_attest') };
export const ClientAttestation = z
  .union([
    z.strictObject({
      ...proofFields,
      provider: z.literal('ed25519'),
      payload: z
        .string()
        .min(1)
        .max(4096)
        .regex(/^[A-Za-z0-9_-]+$/),
      signature: z.string().regex(/^[A-Za-z0-9_-]{86}$/)
    }),
    z.strictObject({
      ...appleFields,
      mode: z.literal('attest'),
      attestation_object: z.string().min(1).max(32768)
    }),
    z.strictObject({
      ...appleFields,
      mode: z.literal('assert'),
      assertion: z.string().min(1).max(4096)
    })
  ])
  .meta({ id: 'ClientAttestation' });

const LegacyGameClaim = z
  .strictObject({
    game_token: z.string().min(1).max(8192),
    game_account_id: identifier,
    auth_provider: z.literal('legacy').optional().meta({
      description:
        'Legacy official verification backend (`enter.playthebazaar.com`); default when omitted'
    }),
    platform: headerToken,
    flavor: headerToken
  })
  .meta({ id: 'LegacyGameClaim' });

const SdkGameClaim = z
  .strictObject({
    game_token: z.string().min(1).max(8192),
    game_account_id: sdkInt64AccountId.meta({
      description: 'Positive signed 64-bit decimal Bazaar.Sdk account ID'
    }),
    auth_provider: z.literal('sdk').meta({
      description:
        'Bazaar.Sdk official verification backend (`api.playthebazaar.com`)'
    }),
    platform: headerToken.optional(),
    flavor: headerToken.optional()
  })
  .meta({ id: 'SdkGameClaim' });

const LegacyGhostSessionRequest = LegacyGameClaim.extend({
  attestation: ClientAttestation.optional()
}).meta({ id: 'LegacyGhostSessionRequest' });
const SdkGhostSessionRequest = SdkGameClaim.extend({
  attestation: ClientAttestation.optional()
}).meta({ id: 'SdkGhostSessionRequest' });
export const GhostSessionRequest = z
  .xor([LegacyGhostSessionRequest, SdkGhostSessionRequest])
  .meta({ id: 'GhostSessionRequest' });

export const GhostSessionResponse = z
  .strictObject({
    attested: z.boolean(),
    session_token: z.string().meta({
      description:
        'Stateless HMAC-signed Bearer token (`bppg1.…`) scoped to `account_id` for `GET /ghost-battles`, `GET /ghost-battles/inbox`, and `POST /ghost-battles/resolve`'
    }),
    account_id: identifier,
    expires_at_ms: unixMs
  })
  .meta({ id: 'GhostSessionResponse' });
export type GhostSessionResponse = z.infer<typeof GhostSessionResponse>;

const installationId = z
  .string()
  .min(16)
  .max(64)
  .regex(IDENTIFIER)
  .meta({ description: 'Per-installation opaque device identifier' });
const apnsTokenHex = z
  .string()
  .regex(/^(?:[0-9a-fA-F]{2}){32,128}$/)
  .meta({
    description: 'Even-length hex-encoded APNs device token (32–128 bytes)'
  });
const opaqueLocator = z
  .string()
  .regex(/^[A-Za-z0-9_-]{22}$/)
  .meta({ description: '128-bit unpadded base64url opaque identifier' });

const pushRegistrationFields = {
  installation_id: installationId,
  apns_token: apnsTokenHex,
  revoke_hash: sha256Hex.meta({
    description:
      'Lowercase hex SHA-256 of the device-held revoke secret used with `DELETE /push/register`'
  }),
  replace: z.boolean().optional().meta({
    description:
      'When true, replaces another active installation bound to this account and rotates `generation`'
  })
};

const LegacyPushRegisterRequest = z
  .strictObject({
    ...LegacyGameClaim.shape,
    ...pushRegistrationFields
  })
  .meta({ id: 'LegacyPushRegisterRequest' });

const SdkPushRegisterRequest = z
  .strictObject({
    ...SdkGameClaim.shape,
    ...pushRegistrationFields
  })
  .meta({ id: 'SdkPushRegisterRequest' });

export const PushRegisterRequest = z
  .xor([LegacyPushRegisterRequest, SdkPushRegisterRequest])
  .meta({ id: 'PushRegisterRequest' });

export const PushRegisterResponse = z
  .strictObject({
    generation: opaqueLocator.meta({
      description: 'Active push grant generation bound to this installation'
    }),
    expires_at_ms: unixMs,
    registration_version: z.int().min(1)
  })
  .meta({ id: 'PushRegisterResponse' });
export type PushRegisterResponse = z.infer<typeof PushRegisterResponse>;

const DevicePushRevokeRequest = z
  .strictObject({
    installation_id: installationId,
    generation: opaqueLocator,
    revoke_secret: z.string().min(32).max(128).meta({
      description: 'Plaintext secret whose SHA-256 matches `revoke_hash`'
    })
  })
  .meta({ id: 'DevicePushRevokeRequest' });

export const PushRevokeRequest = z
  .xor([DevicePushRevokeRequest, LegacyGameClaim, SdkGameClaim])
  .meta({ id: 'PushRevokeRequest' });

const ghostPollSlot = z.enum(['android', 'desktop']).optional();

const pushPollRegistrationFields = {
  installation_id: installationId,
  revoke_hash: sha256Hex.meta({
    description:
      'Lowercase hex SHA-256 of the device-held revoke secret used with `DELETE /push/poll/register`'
  }),
  slot: ghostPollSlot.meta({
    description: 'Poll slot to register. Defaults to `android` when omitted.'
  }),
  replace: z.boolean().optional().meta({
    description:
      'When true, replaces another active poll installation bound to this account and slot and rotates `generation`'
  }),
  expected_generation: opaqueLocator.optional().meta({
    description:
      'Optional renewal-only CAS guard; must be omitted or used with `replace` omitted/false so stale renewals fail closed with `409 push_device_conflict`'
  })
};

const LegacyPushPollRegisterRequest = z
  .strictObject({
    ...LegacyGameClaim.shape,
    ...pushPollRegistrationFields
  })
  .meta({ id: 'LegacyPushPollRegisterRequest' });

const SdkPushPollRegisterRequest = z
  .strictObject({
    ...SdkGameClaim.shape,
    ...pushPollRegistrationFields
  })
  .meta({ id: 'SdkPushPollRegisterRequest' });

export const PushPollRegisterRequest = z
  .xor([LegacyPushPollRegisterRequest, SdkPushPollRegisterRequest])
  .meta({ id: 'PushPollRegisterRequest' });

export const PushPollRegisterResponse = z
  .strictObject({
    poll_token: z
      .string()
      .regex(/^bppp1\.[A-Za-z0-9_-]{43}$/)
      .meta({
        description:
          'Case-sensitive read-only Bearer token scoped strictly to `GET /ghost-battles/inbox/poll`'
      }),
    generation: opaqueLocator.meta({
      description: 'Active poll grant generation bound to this installation'
    }),
    registration_version: z.int().min(1),
    expires_at_ms: unixMs,
    poll_interval_seconds: z.int().min(60),
    initial_cursor: z.string().min(1).max(128).meta({
      description:
        'Account- and generation-bound HMAC cursor anchored at the current inbox high-water mark'
    })
  })
  .meta({ id: 'PushPollRegisterResponse' });
export type PushPollRegisterResponse = z.infer<typeof PushPollRegisterResponse>;

const DevicePushPollRevokeRequest = z
  .strictObject({
    installation_id: installationId,
    generation: opaqueLocator.optional().meta({
      description:
        'Optional poll grant generation guard; omit when revoking an interrupted registration whose response was not received'
    }),
    revoke_secret: z.string().min(32).max(128).meta({
      description: 'Plaintext secret whose SHA-256 matches `revoke_hash`'
    })
  })
  .meta({ id: 'DevicePushPollRevokeRequest' });

const revokePollSlot = ghostPollSlot.meta({
  description:
    'Poll slot to revoke. Omitting this field revokes all poll slots for the account.'
});

const LegacyPushPollRevokeRequest = z
  .strictObject({
    ...LegacyGameClaim.shape,
    slot: revokePollSlot
  })
  .meta({ id: 'LegacyPushPollRevokeRequest' });

const SdkPushPollRevokeRequest = z
  .strictObject({
    ...SdkGameClaim.shape,
    slot: revokePollSlot
  })
  .meta({ id: 'SdkPushPollRevokeRequest' });

export const PushPollRevokeRequest = z
  .xor([
    DevicePushPollRevokeRequest,
    LegacyPushPollRevokeRequest,
    SdkPushPollRevokeRequest
  ])
  .meta({ id: 'PushPollRevokeRequest' });

export const GhostPollInboxQuery = z.strictObject({
  after: z.string().min(1).max(128).meta({
    description:
      'Required account- and generation-bound signed poll cursor from `POST /push/poll/register` or the previous poll response'
  })
});

export const GhostPollInboxItem = z
  .strictObject({
    id: opaqueLocator.meta({
      description:
        'Opaque inbox locator passed to `POST /ghost-battles/resolve` once signed into the game'
    }),
    seq: z.int().positive(),
    created_at_ms: unixMs,
    expires_at_ms: unixMs
  })
  .meta({ id: 'GhostPollInboxItem' });

export const GhostPollInboxResponse = z
  .strictObject({
    latest: GhostPollInboxItem.nullable().meta({
      description:
        'Newest unexpired inbox item within the bounded raw-row scan window, or null'
    }),
    next_cursor: z.string().min(1).max(128).meta({
      description:
        'Signed cursor anchored at the last scanned row (or the input `after` cursor when no newer rows existed)'
    }),
    has_more: z.boolean()
  })
  .meta({ id: 'GhostPollInboxResponse' });
export type GhostPollInboxResponse = z.infer<typeof GhostPollInboxResponse>;

export const GhostInboxQuery = z.strictObject({
  after: z.string().min(1).max(128).optional().meta({
    description:
      'Account-bound opaque cursor returned by the previous `GET /ghost-battles/inbox` page'
  }),
  limit: z
    .int()
    .min(1)
    .max(GHOST_INBOX_MAX_LIMIT)
    .optional()
    .meta({ default: GHOST_INBOX_DEFAULT_LIMIT })
});

export const GhostInboxItem = z
  .strictObject({
    id: opaqueLocator.meta({
      description:
        'Opaque inbox locator passed to `POST /ghost-battles/resolve`'
    }),
    created_at_ms: unixMs,
    expires_at_ms: unixMs
  })
  .meta({ id: 'GhostInboxItem' });

export const GhostInboxResponse = z
  .strictObject({
    items: z.array(GhostInboxItem).meta({
      description: 'Unexpired inbox items ordered oldest-first by sequence'
    }),
    next_cursor: z.string().nullable().meta({
      description:
        'Account-bound cursor to pass as `after` on the next poll, or `null` when no cursor exists yet'
    }),
    has_more: z.boolean()
  })
  .meta({ id: 'GhostInboxResponse' });
export type GhostInboxResponse = z.infer<typeof GhostInboxResponse>;

const GhostResolveByLocatorRequest = z
  .strictObject({
    id: opaqueLocator.meta({
      description:
        'Opaque locator from an APNs alert or `GET /ghost-battles/inbox`'
    })
  })
  .meta({ id: 'GhostResolveByLocatorRequest' });

const GhostResolveByCompositeRequest = z
  .strictObject({
    uploader_account_id: identifier,
    battle_id: identifier,
    bundle_id: bundleId
  })
  .meta({ id: 'GhostResolveByCompositeRequest' });

export const GhostResolveRequest = z
  .xor([GhostResolveByLocatorRequest, GhostResolveByCompositeRequest])
  .meta({ id: 'GhostResolveRequest' });

export const GhostResolveResponse = z
  .strictObject({
    battle: GhostBattleSummary
  })
  .meta({ id: 'GhostResolveResponse' });
export type GhostResolveResponse = z.infer<typeof GhostResolveResponse>;

export const reviewRev = z.string().min(1).max(128);

const RunReviewBatchItem = z.strictObject({
  run_id: identifier,
  hero: z.string().min(1).max(128),
  rev: reviewRev.meta({
    description: 'Revision of the review; a later push replaces the row'
  }),
  title: z.string().nullable(),
  badges_json: z.string().meta({ description: 'A JSON array of badge ids' }),
  stored_at_ms: unixMs.meta({
    description:
      'Storage time of the reviewed Bundle; the 15-day retention clock'
  }),
  payload_gz_b64: z.string().meta({
    description: `Padded base64 of the gzip-compressed review JSON, at most ${REVIEW_PAYLOAD_MAX_BYTES} bytes decoded`
  })
});

export const RunReviewBatchRequest = z
  .strictObject({
    reviews: z.array(RunReviewBatchItem).min(1).max(REVIEW_BATCH_MAX_ITEMS)
  })
  .meta({ id: 'RunReviewBatchRequest' });

export type RunReviewBatchRequest = z.infer<typeof RunReviewBatchRequest>;

export const RunReviewBatchResponse = z
  .strictObject({ ok: z.literal(true), upserted: z.int().nonnegative() })
  .meta({ id: 'RunReviewBatchResponse' });
export type RunReviewBatchResponse = z.infer<typeof RunReviewBatchResponse>;

export const RunReviewPendingQuery = z.strictObject({
  rev: reviewRev.meta({
    description:
      'Review revision; Runs with a stored review of this `rev` are skipped'
  }),
  limit: z
    .int()
    .min(1)
    .max(REVIEW_PENDING_MAX_LIMIT)
    .optional()
    .meta({ default: REVIEW_PENDING_DEFAULT_LIMIT }),
  since_ms: queryInteger.optional().meta({
    description:
      'Inclusive stored-time lower bound; raised to server time minus 8 days, which is also the default'
  }),
  after_stored_at_ms: queryInteger.optional().meta({
    description:
      'Keyset cursor, paired with `after_run_id`: `next_cursor.after_stored_at_ms`'
  }),
  after_run_id: identifier.optional().meta({
    description:
      'Keyset cursor, paired with `after_stored_at_ms`: `next_cursor.after_run_id`'
  })
});

const RunReviewPendingCursor = z
  .strictObject({ after_stored_at_ms: unixMs, after_run_id: identifier })
  .nullable()
  .meta({
    id: 'RunReviewPendingCursor',
    description: 'The last scanned Bundle; `null` when `has_more` is false'
  });

export const RunReviewPendingResponse = z
  .strictObject({
    reviews: z
      .array(
        z.strictObject({
          bundle_id: bundleId,
          run_id: identifier,
          stored_at_ms: unixMs,
          hero: z.string().nullable(),
          download_url: download.download_url,
          download_url_expires_at_ms: unixMs
        })
      )
      .meta({ description: 'Sorted by `stored_at_ms DESC, run_id DESC`' }),
    next_cursor: RunReviewPendingCursor,
    has_more: z.boolean()
  })
  .meta({ id: 'RunReviewPendingResponse' });
export type RunReviewPendingResponse = z.infer<typeof RunReviewPendingResponse>;

export const ReviewAchievementsResponse = z
  .strictObject({
    totalReviewed: z.int().min(0),
    titles: z.record(z.string(), z.int().positive()),
    badges: z.record(z.string(), z.int().positive())
  })
  .meta({ id: 'ReviewAchievementsResponse' });
export type ReviewAchievementsResponse = z.infer<
  typeof ReviewAchievementsResponse
>;

export const ReviewShareId = z.string().regex(/^[0-9A-Za-z]{8,16}$/);
// Owner and shared reads expose the same gameplay fields.
const offerRank = z.union([z.literal(1), z.literal(2)]).nullable();
const offer = z.tuple([
  z.string().nullable(),
  z.string().nullable(),
  z.union([z.string(), z.int()]).nullable(),
  offerRank
]);
export const PublicReviewPayload = z.object({
  v: z.int(),
  rev: z.string(),
  s: z.number().nullable(),
  title: z.string().nullable(),
  badges: z.array(z.string()),
  n: z.int().min(0),
  t1: z.int().min(0),
  t2: z.int().min(0),
  hl: z.array(z.int()),
  c: z.array(
    z.object({
      d: z.int(),
      h: z.int(),
      k: z.string(),
      ok: z.int(),
      p: z.int().nullable(),
      r: z.int().nullable(),
      o: z.array(offer),
      wr: z.int().min(0).max(100).optional(),
      dw: z.int().min(-100).max(100).optional(),
      tag: z.string().optional(),
      rk: z.literal(1).optional(),
      pw: z.union([z.literal(0), z.literal(1)]).optional()
    })
  )
});

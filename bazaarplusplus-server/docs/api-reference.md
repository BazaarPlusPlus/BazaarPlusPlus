# BazaarPlusPlus Server V6 API reference

Base URL: `https://mod-api-v6.bazaarplusplus.com`

Mod 6.0 and later use this Worker.

The Worker serves the generated OpenAPI 3.1 document at `/openapi.json` and the interactive [Scalar](https://scalar.com) reference at `/docs` only when `PUBLIC_DOCS_ENABLED=true`. Production disables both by default and returns `404 not_found` for every method. Response bodies are Zod schemas in `src/http/schemas.ts`, which the modules take their types from; each route's operation lives beside its handler in `src/http/routes.ts`. `test/goldens/openapi.json` is the rendered document, reviewed as a diff. This page owns the prose rules the document cannot state.

The Worker exposes exactly these routes:

| Method | Path | Authentication |
|---|---|---|
| `GET` | `/health` | None |
| `POST` | `/bundles` | Optional Ghost session for notifications, per-client rate limited |
| `GET` | `/bundles` | `BUNDLE_SYNC_TOKEN` |
| `POST` | `/attest/challenge` | Public, per-client rate limited |
| `POST` | `/ghost-battles/session` | Official game access token in JSON body; per-client rate limited |
| `GET` | `/ghost-battles` | Ghost session Bearer token; per-client rate limited |
| `GET` | `/ghost-battles/inbox` | Ghost session Bearer token; per-client rate limited |
| `GET` | `/ghost-battles/inbox/poll` | Read-only poll Bearer token (`bppp1.…`); per-client and per-token rate limited |
| `POST` | `/ghost-battles/resolve` | Ghost session Bearer token; per-client rate limited |
| `POST` | `/push/register` | Official game access token in JSON body; per-client rate limited |
| `DELETE` | `/push/register` | Device revoke credentials or official game access token; per-client rate limited |
| `POST` | `/push/poll/register` | Official game access token in JSON body; per-client rate limited |
| `DELETE` | `/push/poll/register` | Device revoke credentials or official game access token; per-client rate limited |
| `GET` | `/bazaardb/bundles` | `BAZAARDB_DELIVERY_TOKEN` |
| `GET` | `/bot/players` | `BOT_STATS_TOKEN` |
| `GET` | `/bot/bundles` | `BOT_STATS_TOKEN` |
| `POST` | `/account/bind` | Bind Code and official game access token in JSON body; per-client rate limited |
| `POST` | `/internal/reviews/batch` | `REVIEW_INGEST_TOKEN` |
| `GET` | `/internal/reviews/pending` | `REVIEW_INGEST_TOKEN` |
| `GET` | `/openapi.json` | None |
| `GET` | `/docs` | None |

There is no Bundle download route. Discovery responses contain an R2 presigned `GET` URL (seven days for Bundle sync, BazaarDB, Bot, and pending reviews; 15 minutes for Ghost Battles), and clients download the complete Bundle directly from the R2 S3 endpoint.

## Common HTTP behavior

JSON responses have these headers (`/docs` sends the same with `Content-Type: text/html; charset=utf-8`):

```http
Content-Type: application/json; charset=utf-8
Cache-Control: no-store
X-Request-Id: <CF-Ray or server UUID>
```

Error responses preserve route-specific headers such as `Allow` and `Retry-After`.

`POST /bundles` and `GET /ghost-battles` each call their own rate-limit binding first, before any other header, query, body, D1, R2, or signing work. Both count one client key: `CF-Connecting-IP` for IPv4, its `/64` prefix for IPv6 (a client can rotate addresses inside its prefix), and the fixed `unknown` key without the header. A denied request returns `429 rate_limited` with `Retry-After: 60`; a limiter failure returns `503 storage_unavailable`. The thresholds and namespace IDs live in `wrangler.toml`.

A known path with an unsupported method returns `405` with the path's methods in `Allow`. An unknown path returns `404 not_found`. No route sends CORS headers or answers `OPTIONS`: every client is a native program, not a browser.

Errors use:

```json
{
  "error": {
    "code": "invalid_query",
    "message": "Diagnostic text",
    "retryable": false,
    "request_id": "request-id",
    "details": { "field": "available_from_ms" }
  }
}
```

`details` is optional. Clients use the status, `code`, and `retryable`; they do not match `message` text.

## Error codes

The machine-readable owner is [`contracts/mod-api-errors.json`](../contracts/mod-api-errors.json). This table is checked against it; server tests exercise each code through the HTTP boundary. Diagnostic log codes and BazaarDB partner API codes are outside this contract.

| Status | Code | Retryable | Meaning |
|---:|---|---|---|
| 400 | `invalid_content_length` | `false` | Invalid header or actual length mismatch |
| 400 | `invalid_content_digest` | `false` | Invalid or unsupported digest field |
| 400 | `invalid_query` | `false` | Missing, repeated, unknown, or invalid query parameter |
| 400 | `invalid_body` | `false` | Missing, malformed, or invalid JSON request body |
| 400 | `invalid_bind_code` | `false` | Bind Code is malformed, unknown, or expired |
| 400 | `invalid_password` | `false` | Password is shorter than 8 or longer than 128 characters |
| 400 | `window_not_settled` | `false` | Bundle window ends after the settle point |
| 401 | `unauthorized` | `false` | Missing or invalid service token, Ghost session token, or web session |
| 401 | `invalid_credentials` | `false` | Email or password is wrong |
| 401 | `game_token_rejected` | `false` | Official game API rejected the game access token |
| 401 | `invalid_verification_code` | `false` | Verification code is invalid, expired, or exceeded max attempts |
| 403 | `insufficient_scope` | `false` | Service token does not grant access to the route |
| 403 | `captcha_failed` | `false` | Turnstile token is missing, invalid, spent, or from another host |
| 403 | `forbidden_origin` | `false` | POST Origin is missing or not allowed for the request host |
| 404 | `not_found` | `false` | Unknown route, or a Run the signed-in account does not own |
| 405 | `method_not_allowed` | `false` | Unsupported method on a known route |
| 409 | `bundle_id_conflict` | `false` | Bundle identity has different bytes |
| 409 | `run_already_bundled` | `false` | Run belongs to another Bundle |
| 409 | `account_mismatch` | `false` | Claimed account differs from the verified one, or the signed-in account or its link changed |
| 409 | `game_account_already_bound` | `false` | Game account is linked to another BPP Account, or this BPP Account is already linked |
| 409 | `email_already_registered` | `false` | A BPP Account already uses this email |
| 409 | `push_device_conflict` | `false` | Another active installation or push token is already registered |
| 410 | `window_expired` | `false` | Bundle window is outside R2 retention |
| 411 | `content_length_required` | `false` | Content-Length header missing |
| 413 | `bundle_too_large` | `false` | Declared or actual size reaches 8 MiB |
| 415 | `unsupported_content_type` | `false` | Wrong Bundle media type |
| 422 | `invalid_bundle` | `false` | Prefix, manifest, layout, or bounds invalid |
| 422 | `unsupported_bundle_version` | `false` | Bundle version not accepted |
| 422 | `unsupported_run_format` | `false` | Run format not accepted |
| 422 | `bundle_digest_mismatch` | `false` | Complete digest mismatch |
| 422 | `segment_digest_mismatch` | `false` | Run or Screenshot digest mismatch |
| 422 | `run_without_battles` | `false` | Bundle has no Battle projection |
| 422 | `bundle_too_old` | `false` | Bundle was created outside R2 retention |
| 429 | `rate_limited` | `true` | Request rate exceeded |
| 500 | `internal_error` | `true` | Unclassified server error or invalid service configuration |
| 502 | `game_api_unavailable` | `true` | Official game API is unavailable or timed out |
| 503 | `storage_unavailable` | `true` | Storage, email delivery, signing, or rate limiter unavailable |
| 503 | `captcha_unavailable` | `true` | Turnstile siteverify is unavailable or timed out |
| 403 | `attestation_required` | `false` | Client attestation required |
| 403 | `attestation_invalid` | `false` | Client attestation rejected |

## Service-token authentication

Protected requests use:

```http
Authorization: Bearer <43-character unpadded base64url token>
```

The configured tokens must be distinct. A missing, malformed, empty, or unknown token returns `401 unauthorized`. A valid token for another service scope returns `403 insufficient_scope`. A missing or malformed `REVIEW_INGEST_TOKEN` disables only the `/internal/reviews/*` routes with `500 internal_error`. A review token shared with another scope disables both affected scopes. A missing `BOT_STATS_TOKEN` disables only its routes. The existing service configuration still requires valid, distinct Bundle Sync and BazaarDB tokens and a distinct, valid Bot token when supplied. Authentication runs before query parsing, D1, R2, or URL signing.

## Bundle V6 wire format

Content type: `application/x-bpp-bundle-v6`. The prefix, segment layout, digests, and manifest rules are in [`contracts/v6/bundle-v6.md`](../contracts/v6/bundle-v6.md); the manifest fields and bounds are in [`manifest.schema.json`](../contracts/v6/manifest.schema.json), with golden vectors under [`contracts/v6/fixtures`](../contracts/v6/fixtures). This Worker rejects every other Bundle version.

Limits:

| Item | Limit |
|---|---:|
| Bundle | 1–8,388,607 bytes |
| Manifest | 1–2,097,152 bytes |
| Run | 1–2,097,151 bytes |
| Screenshot | 1–1,048,576 bytes |
| Run projection | 524,288 UTF-8 bytes |
| Battle projections | 30, with unique IDs inside the Bundle |

## `GET /health`

Pure liveness probe. It does not access D1, R2, secrets, the limiter, or the presigner.

Response `200`:

```json
{
  "status": "ok",
  "server_time_ms": 1785628800000
}
```

## `POST /bundles`

Optional `Authorization: Bearer bppg1.…` enables Ghost notifications only when the session matches the uploader. Missing, expired, invalid or mismatched Ghost session credentials leave storage and retry responses unchanged, except read-only `Authorization: Bearer bppp1.…` poll tokens which are explicitly rejected with `401 unauthorized` before reading the body. Notification failures do not roll back storage.

Only newly inserted summaries qualify. Exclude self, zero UUID, battles at least five days old and timestamps more than five minutes ahead. Keep the highest day, hour, recording time and battle ID per opponent, then take the newest 15 by recording time and descending battle ID. Skip uploader–receiver pairs with an inbox entry in the preceding six hours. Without an active push grant, the entry appears only in the inbox.

Public ingest for one sealed Bundle. `run.player_account_id` is a caller assertion for storage. The D1 Bundle row keeps the terminal `run.projection.run` facts and the Run segment's absolute byte range, so a linked BPP Account's records read straight from it ([ADR 0008](adr/0008-records-from-bundles.md)). The upload is [rate limited per client](#common-http-behavior) before any header or body is read; the mod treats `429` as a temporary outage, keeps the Bundle queued, and retries after `Retry-After`.

The V6 manifest may omit the top-level `environment_integrity` field or set it to `null`. Both leave all three integrity columns null. In Shadow Mode the Worker records the client-reported verdict, findings and Minisign flag. All four verdicts allow uploads and have no effect on uploader verification or Ghost notifications.

```json
{
  "environment_integrity": {
    "schema_version": 1,
    "verdict": "dirty",
    "stage": "action",
    "has_minisign_verification": true,
    "findings": [{ "code": "extra_plugin_file", "detail": "Plugin_2.dll" }]
  }
}
```

- All five fields are required. Use version `1`, a verdict of `clean`, `dirty`, `unverified_build` or `dev_build`, a stage of `startup` or `action`, and a boolean Minisign flag.
- `findings` accepts 0–16 objects. Each requires a `code` from `extra_loader_plugin`, `extra_plugin_file`, `foreign_harmony_owner`, `manifest_missing`, `manifest_invalid`, `manifest_version_mismatch`, `manifest_file_hash_mismatch`, `manifest_signature_invalid`, `launch_record_untrusted`, `dev_build_detected` or `probe_error`.
- Omit `detail`, use `null` or supply 1–64 ASCII characters matching `[A-Za-z0-9._-]+`. D1 omits null details from the findings JSON. Extra fields in either object and malformed values return `422 invalid_bundle` with reason `manifest_schema_invalid`.

Optional `X-BPP-Integrity` is telemetry only. The Worker logs values such as `v1;dirty;extra_plugin_file,probe_error` on ingest and HTTP errors. It ignores values over 128 characters or outside the format `v1;<verdict>` with an optional semicolon and comma-separated lowercase letters/underscore codes. Only the manifest supplies D1 values.

Required headers:

```http
Content-Type: application/x-bpp-bundle-v6
Content-Length: 1234567
Content-Digest: sha-256=:<base64 SHA-256 of complete Bundle>:
```

The digest field contains exactly one RFC 9530 `sha-256` value. The Worker buffers only the prefix and bounded manifest. It rejects inconsistencies between manifest segment lengths and `Content-Length` before accessing storage. It incrementally validates actual length, the complete digest, and both segment digests while streaming one conditional R2 PUT. A manifest/header length conflict returns `422 invalid_bundle`; a body shorter or longer than an otherwise consistent declaration returns `400 invalid_content_length` (or `413 bundle_too_large` at the size limit).

First logical commit returns `201`:

```json
{
  "bundle_id": "01J00000000000000000000001",
  "run_id": "run-id",
  "outcome": "stored"
}
```

An identical stored Bundle returns `200` with `outcome: "duplicate"`.

Uploads are limited to 20 per client per minute. A JSON manifest whose creation date cannot form a four-digit year in the object key returns `422 invalid_bundle` with `details.reason` set to `manifest_schema_invalid`. A creation time or Battle recording time more than 15 minutes ahead of the server returns `422 invalid_bundle` with reason `bundle_in_future` or `battle_in_future`, respectively.

A Bundle whose `run.projection.battles` is empty returns `422 run_without_battles` before any storage access. The Bundle V6 format allows an empty list, but such a Run gives Ghost discovery nothing, and almost all are Runs the player left before the first fight, which would count as zero-win Runs in hero outcome rates.

A Bundle whose `created_at_ms` is more than 8 days before the server receives it returns `422 bundle_too_old` before any storage access. The same 8 days is the R2 retention, so such a Run would already be gone had it arrived on time; accepting it would keep it, and its `bundles/<created day>/` folder, for another 8 days.

Conflicts preserve the first immutable identity:

- same `bundle_id`, different complete digest: `409 bundle_id_conflict`;
- same `run_id`, different `bundle_id`: `409 run_already_bundled`.

Error codes follow the [common error contract](#error-codes).

Stable `invalid_bundle.details.reason` values are `bundle_in_future`, `battle_in_future`, `invalid_prefix`, `manifest_too_large`, `manifest_not_json`, `manifest_schema_invalid`, `too_many_battles`, `projection_too_large`, `run_missing`, `run_too_large`, `screenshot_too_large`, `screenshot_type_unsupported`, `segment_out_of_bounds`, `segment_overlap`, and `undeclared_trailing_bytes`.

## `GET /bundles`

Analyzer enumeration over a fixed, stateless availability window.

```http
GET /bundles?available_from_ms=1785628800000&available_before_ms=1785632400000&limit=200
Authorization: Bearer <BUNDLE_SYNC_TOKEN>
```

Query fields:

| Field | Required | Rules |
|---|---|---|
| `available_from_ms` | Yes | Inclusive, non-negative safe integer, no earlier than server time minus 8 days |
| `available_before_ms` | No | Exclusive; defaults to one fixed `server_now_ms - 60000`; may not be later than that settle point |
| `limit` | No | Default 200; range 1–500 |
| `after_available_at_ms` | As a pair | Last returned availability time, within the same window |
| `after_bundle_id` | As a pair | Last returned Bundle ID |

Parameters may appear only once; unknown parameters are invalid. `available_from_ms` must be less than `available_before_ms`.

Response `200`:

```json
{
  "window": {
    "available_from_ms": 1785628800000,
    "available_before_ms": 1785632400000
  },
  "items": [
    {
      "bundle_id": "01J00000000000000000000001",
      "available_at_ms": 1785629000000,
      "download_url": "https://bazaarplusplus-bundle-v6.<ACCOUNT_ID>.r2.cloudflarestorage.com/bundles/...bundle?X-Amz-Expires=604800&...",
      "download_expires_at_ms": 1786233800000
    }
  ],
  "next_after": {
    "available_at_ms": 1785629000000,
    "bundle_id": "01J00000000000000000000001"
  }
}
```

Items sort by `available_at_ms ASC, bundle_id ASC`. `next_after` is `null` on the final page. The Worker queries `limit + 1` rows but signs only returned rows.

Route errors: `400 invalid_query`, `400 window_not_settled`, `401 unauthorized`, `403 insufficient_scope`, `410 window_expired`, `500 internal_error` (invalid service token configuration), and `503 storage_unavailable`.

## `POST /attest/challenge`

Send an empty body or a JSON object with optional `platform` (header token) and `version` (identifier). The Worker applies the per-IP account limiter before reading up to 4096 bytes. Invalid JSON or fields return 400, oversized input returns 413, and throttling returns 429.

A 200 response contains `challenge_id` (16 random bytes) and `nonce` (32 random bytes), both unpadded base64url, plus `server_time_ms` and `expires_at_ms`. The challenge lasts 60 seconds. Request a fresh one for each attempt, including retries after failed verification.

## `POST /ghost-battles/session`

Exchanges an official game access token for a stateless Ghost discovery session token:

```http
POST /ghost-battles/session
Content-Type: application/json
```

Rate limited per client via `ACCOUNT_RATE_LIMITER` before body parsing or upstream verification. Accepts the same official game account claim shape as `POST /account/bind` without `bind_code` (`{ game_token, game_account_id, auth_provider?, platform?, flavor? }`), supporting both legacy (`enter.playthebazaar.com`) and Bazaar.Sdk (`api.playthebazaar.com`) game tokens.

Both claim formats accept an optional `attestation` object with `provider`, `key_id` (1–128 characters) and `challenge_id`. The server verifies the official account before consuming the challenge. The session request limit is 48 KiB.

- For `ed25519`, include `payload` (up to 4096 characters of unpadded base64url UTF-8 JSON) and `signature` (64 bytes, unpadded base64url). Sign the UTF-8 string `bpp-attest:v1:<payload>` using the encoded payload verbatim. The JSON must contain `v: 1`, the challenge's `challenge_id` and `nonce`, the verified `account_id`, the key's `platform` and `version`, `verdict: "clean"`, integer `issued_at_ms` within five minutes of server time, and `scan_digest` as 64 lowercase hexadecimal characters.
- For `apple_app_attest`, use the Apple key ID. Compute `clientDataHash` as SHA-256 of UTF-8 `bpp-ios-attest:v1:<challenge_id>:<nonce>:<account_id>`. Send `mode: "attest"` with `attestation_object` to register a key once, then `mode: "assert"` with `assertion` and a fresh challenge for each subsequent session. Encode CBOR bytes as base64 or unpadded base64url. The server verifies the App ID, binds the key to one account and requires each signed counter to increase.

Shadow mode issues an unattested session for missing or rejected proofs. Enforcement returns `403 attestation_required` for a missing proof and `403 attestation_invalid` for a rejected proof. Discovery, inbox and resolve reject unattested sessions with `403 attestation_required` under enforcement, including sessions issued before rollout. Discovery then requires authentication even in optional mode. Push and poll routes also reject a presented unattested Ghost session. Polling still requires its dedicated `bppp1` token.

Response `200`:

```json
{
  "attested": false,
  "session_token": "bppg1.<payload>.<signature>",
  "account_id": "account-local",
  "expires_at_ms": 1785671900000
}
```

The session token is signed with HMAC-SHA256 using `ACCOUNT_CODE_SECRET` (domain-separated from Bind Codes and email codes), requires no D1 storage, and stays valid for 12 hours. The official game token is discarded immediately without storage or logging.

Route errors: `400 invalid_body`, `401 game_token_rejected`, `409 account_mismatch`, `429 rate_limited`, `500 internal_error`, `502 game_api_unavailable`, and `503 storage_unavailable`.

## `GET /ghost-battles`

Directional Ghost projection discovery:

```http
GET /ghost-battles?player_account_id=account-id&limit=200
Authorization: Bearer bppg1.<payload>.<signature>
```

The route calls `GHOST_BATTLE_RATE_LIMITER` first, before auth, query parsing, or D1 access; a denied request performs no D1 query or signing. Authentication is controlled by `GHOST_AUTH_MODE`:

- When `Authorization` is present, the Bearer token must be a valid, unexpired `bppg1.` session token from `POST /ghost-battles/session`; any malformed, expired, or invalid header returns `401 unauthorized` regardless of `GHOST_AUTH_MODE`. `player_account_id` is optional when authenticated and defaults to the token's verified account; if provided and different, the route returns `409 account_mismatch`.
- Production runs `GHOST_AUTH_MODE = "required"`: a request without `Authorization` returns `401 unauthorized` before query parsing or D1 access.
- `GHOST_AUTH_MODE = "optional"` is a fallback switch for unauthenticated Mod clients. A request without `Authorization` must then pass the stricter `GHOST_UNAUTH_RATE_LIMITER` and must supply `player_account_id`.
- An unset `GHOST_AUTH_MODE` defaults to `required`. Any unrecognized value fails closed with `500 internal_error`.

`limit` defaults to 200 and accepts 1–200. Parameters may appear only once; unknown parameters are invalid. The server lookback is exactly five days, and presigned R2 download URLs expire after 15 minutes (`900` seconds).

Response `200`:

```json
{
  "battles": [
    {
      "battle_id": "battle-id",
      "bundle_id": "01J00000000000000000000001",
      "recorded_at_ms": 1785628700000,
      "day": 10,
      "hour": 18,
      "result": "win",
      "winner_combatant_id": "combatant-a",
      "is_final_battle": true,
      "player": {
        "account_id": "uploader-account",
        "display_name": "Player",
        "hero_name": "Vanessa",
        "rank": "Gold",
        "rating": 1234
      },
      "opponent": {
        "account_id": "account-id",
        "hero_name": "Pygmalien",
        "level": 12,
        "prestige": 5,
        "victories": 6
      },
      "download_url": "https://bazaarplusplus-bundle-v6.<ACCOUNT_ID>.r2.cloudflarestorage.com/bundles/...bundle?X-Amz-Expires=900&...",
      "download_expires_at_ms": 1785629600000
    }
  ]
}
```

Discovery excludes Battles recorded more than 15 minutes ahead of the server before applying the page limit. Rows sort by `recorded_at_ms DESC, battle_id DESC`. The response is reconstructed from the ordinary summary columns of `ghost_battle_summaries` ([ADR 0003](adr/0003-ghost-summary-columns.md)). `player` is the uploader/challenger and `opponent` is the queried local player; both remain nested objects. `day`, `hour`, and both account IDs are required by Mod import. `winner_combatant_id` is never `null` and remains available for result filtering, and the Mod stores `player.rank` / `player.rating` on imported Ghost battles. `opponent.level`, `opponent.prestige`, and `opponent.victories` are the local player's progress as the challenger fought it, which with `opponent.hero_name` and `day` tells the Mod which of its own Runs the Ghost Battle fought; rows stored before these columns existed return them as JSON null. Nullable fields are emitted as JSON null.

At ingest, a projection is inserted only when its opponent is the uploader or the opponent already exists in `bundle_uploaders`. The uploader is added only as the final write of a successful Bundle D1 batch. Filtered history is never backfilled. Cross-Bundle duplicate `(uploader_account_id, battle_id)` rows keep the first projection.

Route errors: `400 invalid_query`, `401 unauthorized`, `409 account_mismatch`, `429 rate_limited`, `500 internal_error`, and `503 storage_unavailable`. An unknown account returns `200 {"battles":[]}`.

The discovery summary omits both sides’ `hero_id`; `player.level`, `player.prestige`, and `player.victories`; `opponent.display_name`, `opponent.rank`, and `opponent.rating`; and `encounter_id`, `combat_kind`, and `loser_combatant_id`. The upload manifest contract and complete R2 Bundle/Run remain unchanged. Download capabilities are signed at query time using the parent Bundle object key.

## `GET /ghost-battles/inbox`

Incremental cross-platform Ghost Battle inbox cursor read:

```http
GET /ghost-battles/inbox?after=<cursor>&limit=50
Authorization: Bearer bppg1.<payload>.<signature>
```

Rate limited per client via `GHOST_INBOX_RATE_LIMITER` before authentication or D1 access. Always requires a valid, unexpired `bppg1.` Ghost session Bearer token regardless of `GHOST_AUTH_MODE`. `limit` defaults to 50 and accepts 1–100. `after` is the account-bound opaque cursor from the prior page; passing a cursor issued for another account returns `409 account_mismatch`.

Response `200` lists unexpired opaque inbox locators (`id`, `created_at_ms`, `expires_at_ms`) ordered oldest-first by sequence, plus `next_cursor` and `has_more`. This route never signs R2 download URLs.

Route errors: `400 invalid_query`, `401 unauthorized`, `409 account_mismatch`, `429 rate_limited`, `500 internal_error`, and `503 storage_unavailable`.

## `POST /ghost-battles/resolve`

Resolves one Ghost Battle owned by the authenticated player and signs a single short-lived R2 download URL:

```http
POST /ghost-battles/resolve
Authorization: Bearer bppg1.<payload>.<signature>
Content-Type: application/json
```

Rate limited per client via `GHOST_INBOX_RATE_LIMITER` before authentication or D1 access. Always requires a valid `bppg1.` Ghost session Bearer token. Body accepts either `{ "id": "<22-char locator>" }` (from an APNs notification or `GET /ghost-battles/inbox`) or `{ "uploader_account_id", "battle_id", "bundle_id" }` for refreshing an expired download URL on a known battle.

Response `200` returns `{ "battle": GhostBattleSummary }` with one presigned R2 GET URL whose lifetime is capped at 15 minutes (`900` seconds) and the battle's remaining retention window. Unknown, expired, mismatched, or non-owned battles all return `404 not_found`.

Route errors: `400 invalid_body`, `401 unauthorized`, `404 not_found`, `429 rate_limited`, `500 internal_error`, and `503 storage_unavailable`.

## `POST /push/register` and `DELETE /push/register`

Manages the single active iOS APNs push delivery grant per game account. Both routes are rate limited per client via `PUSH_RATE_LIMITER` before parsing or storage access.

- `POST /push/register`: verifies an official game account claim (`{ game_token, game_account_id, auth_provider?, platform?, flavor? }`; default `auth_provider: "legacy"` requires `platform` and `flavor`) together with `{ installation_id, apns_token, revoke_hash, replace? }`. Stores the APNs device token encrypted with AES-256-GCM bound to `(account_id, environment, topic)` and indexed by HMAC-SHA256 for 30 days. Renewing the same `installation_id` preserves `generation` and daily quota. Registering a different active installation for the same account requires `replace: true`, which rotates `generation` and skips pending APNs deliveries queued under the old generation; otherwise returns `409 push_device_conflict`. An active collision on `installation_id` or `apns_token` owned by another account also returns `409 push_device_conflict`. Response `200` returns `{ generation, expires_at_ms, registration_version }`.
- `DELETE /push/register`: accepts either device revoke credentials (`{ installation_id, generation, revoke_secret }`) or an official game account claim. Clears the encrypted APNs token and installation binding, rotates `generation`, skips pending APNs deliveries, preserves same-day quota accounting, and returns `204` with `Cache-Control: no-store` idempotently.

Web account unlink (`POST /api/unlink`), account deletion (`POST /api/account/delete`), and legacy UUID to Bazaar.Sdk `int64` upgrades (`POST /account/bind`) automatically revoke associated push grants in the same D1 batch. Production checks pending APNs deliveries every minute.

## `POST /push/poll/register`, `DELETE /push/poll/register`, and `GET /ghost-battles/inbox/poll`

Manages strictly read-only background inbox poll grants scoped per `(account_id, slot)` where `slot` is `"android"` (default when omitted) or `"desktop"` (used by Android `JobScheduler` and the Desktop installer tray without requiring Firebase/GMS or displacing an iOS APNs push grant or each other).

- `POST /push/poll/register`: rate limited per client via `PUSH_RATE_LIMITER` before parsing. Verifies an official game account claim together with `{ installation_id, revoke_hash, slot?, replace?, expected_generation? }`. Mints a case-sensitive opaque `bppp1.…` Bearer poll token (stored only as SHA-256 `token_hash`, valid for 30 days) and returns `{ poll_token, generation, registration_version, expires_at_ms, poll_interval_seconds, initial_cursor }`. Renewals may pass `expected_generation` (with `replace` omitted or `false`) so a stale renewal fails closed with `409 push_device_conflict` (`details.reason = "stale_renewal"`) instead of recreating a revoked grant; renewing an active same-installation grant within the same `slot` preserves `generation` so the device cursor remains valid. Switching installations within the same `slot` requires `replace: true`, which rotates `generation`. `409 push_device_conflict` distinguishes `details.reason` among `stale_renewal`, `other_device_active`, `installation_in_use` (never bypassed by `replace: true`), and `concurrent_update`. `initial_cursor` is an account- and generation-bound HMAC-SHA256 cursor at the account's current `MAX(seq)` (or `0` when empty), preventing initial-enable backfill floods.
- `DELETE /push/poll/register`: rate limited per client via `PUSH_RATE_LIMITER` before parsing. Accepts either `{ installation_id, revoke_secret, generation? }` (allowing pre-staged revocation of an interrupted registration whose response was not received) or an official game account claim (with optional `slot` to revoke a single platform slot or omit `slot` to revoke all poll slots for the account), deletes the matching poll grant(s), and returns `204` idempotently. Web account unlink/delete and legacy UUID upgrades also delete associated poll grants across all slots in the same D1 batch.
- `GET /ghost-battles/inbox/poll?after=<cursor>`: rate limited by both client IP/prefix and poll token hash via `GHOST_INBOX_RATE_LIMITER` before any D1 read. Accepts only `Authorization: Bearer bppp1.…` (never valid for `POST /bundles`, `GET /ghost-battles`, `GET /ghost-battles/inbox`, `POST /ghost-battles/resolve`, or `game_token` fields; `POST /bundles` explicitly rejects `Bearer bppp1.…` with `401 unauthorized`). Requires the HMAC-signed `after` cursor. Scans a strictly bounded 100-row raw window ordered by `seq ASC`, selects the newest unexpired item in memory, and returns `{ latest: { id, seq, created_at_ms, expires_at_ms } | null, next_cursor, has_more }` with zero D1 writes, zero battle summaries, and zero R2 presigning. An expired-row window may return `latest: null` with `has_more: true` and an advanced `next_cursor`; callers always save `next_cursor`.

## `GET /bazaardb/bundles`

BazaarDB enumeration of Screenshot-bearing Bundles. It is [`GET /bundles`](#get-bundles) with a Screenshot filter: the same query fields, settle point, 8-day lookback, keyset order, and `next_after` cursor. The server keeps no delivery state; the consumer stores its own cursor and resumes from it.

```http
GET /bazaardb/bundles?available_from_ms=1785628800000&available_before_ms=1785632400000&limit=200
Authorization: Bearer <BAZAARDB_DELIVERY_TOKEN>
```

Response `200`:

```json
{
  "window": {
    "available_from_ms": 1785628800000,
    "available_before_ms": 1785632400000
  },
  "items": [
    {
      "bundle_id": "01J00000000000000000000001",
      "available_at_ms": 1785629000000,
      "download_url": "https://bazaarplusplus-bundle-v6.<ACCOUNT_ID>.r2.cloudflarestorage.com/bundles/...bundle?X-Amz-Expires=604800&...",
      "download_expires_at_ms": 1786233800000,
      "run_id": "run-id",
      "content_type": "application/x-bpp-bundle-v6",
      "sha256": "64-lowercase-hex-characters"
    }
  ],
  "next_after": {
    "available_at_ms": 1785629000000,
    "bundle_id": "01J00000000000000000000001"
  }
}
```

`sha256` is the digest of the complete Bundle. Run-only Bundles never appear. Route errors match `GET /bundles`.

## `GET /openapi.json` and `GET /docs`

`/openapi.json` returns the OpenAPI 3.1 document built from the route table, so a route cannot exist undocumented. `/docs` returns an HTML page that loads a pinned `@scalar/api-reference` build from jsDelivr (`SCALAR_SCRIPT` in `src/http/openapi.ts`) and renders `/openapi.json`. Neither touches D1, R2, secrets, the limiter, or the presigner. Query and header schemas in the document describe the handwritten parsers; the parsers own the error semantics above.

## Presigned downloads

All discovery routes use the same signer contract:

- operation: S3 `GetObject` only;
- endpoint: `https://bazaarplusplus-bundle-v6.<ACCOUNT_ID>.r2.cloudflarestorage.com`;
- region: `auto`;
- lifetime: 604,800 seconds (seven days) for Bundle sync, BazaarDB, Bot, and pending review feeds; 900 seconds (15 minutes) for Ghost Battle discovery;
- key: a validated `bundles/<yyyy-mm-dd>/<bundle_id>.bundle` value read from D1.

One response signs each distinct object key once.

The URL is a bearer capability. The Worker never logs the complete URL and does not receive the subsequent download request.

## Retention and maintenance

R2 keeps Bundle objects for 8 days through a lifecycle rule on `bundles/`. D1 keeps Bundle metadata for 15 days from `stored_at_ms`, and with it Ghost projections and Bundle identity deduplication; client timestamps extend neither window. The pruning schedule, batch budget, and boundary rules are in [ADR 0002](adr/0002-d1-retention.md) and [runbook § 7](deployment-runbook.md#7-d1-retention).

A matching retry of `POST /bundles` validates and commits an R2-only object left by a prior D1 failure.

## Encounter-choice reviews

A review describes the encounter choices of one Run: a score, a title, badges, and each hourly choice with the options offered. `POST /internal/reviews/batch` stores reviews; the website reads one through `GET /api/runs/<run_id>/review`.

The body is `{ "reviews": [...] }` with 1–200 items and an 18 MiB total request limit. Each item has exactly `run_id`, `hero`, `rev` (non-empty strings), `title` (string or `null`), `badges_json` (a JSON array of strings, as text), `stored_at_ms` (Unix milliseconds), and `payload_gz_b64`: padded base64 of the gzip-compressed review JSON, at most 65,536 bytes decoded. An unknown field is invalid. One invalid item rejects the whole batch with `400 invalid_body` and `details: { index, field }`. The Worker does not decompress the payload on ingest.

One D1 batch upserts every item by `run_id`, so pushing a Run again (a new `rev`) replaces its row; the response is `{ "ok": true, "upserted": <count> }`. `stored_at_ms` is the storage time of the reviewed Bundle: the scheduled handler deletes reviews after 15 days unless an active Share ID extends their lifetime. The dedicated `REVIEWS_DB` binding points to `bazaarplusplus-run-reviews-db`. The website verifies Record ownership in the primary database before reading a review and caps decompressed JSON at 1 MiB.

Owner and shared reads serve the same gameplay fields of the review JSON: `v`, `rev`, `s` (score or `null`), `title`, `badges`, `n` (scorable choices), `t1` and `t2` (required counts of choices that match the top one or two options), `hl` (highlighted choice indexes) and `c` (hourly choices). Each choice has `d`, `h`, `k`, `ok`, `p`, `r` and `o`, a list of `[templateId, band, winRate, rank]` offers where rank is 1, 2 or `null`. A choice can also have `tag`, `rk`, `pw`, `wr` (the chance to reach 10 wins entering the hour, integer percent 0–100) and `dw` (the change of that chance during the hour, integer percentage points −100 to 100). The Worker drops every other field. A stored review outside this shape returns `500 internal_error`.

`GET /internal/reviews/pending?rev=<rev>` lists the Runs that still need a review of `rev`: finished Bundles (`ended_at_ms` set) uploaded by a game account that a BPP Account links (including a preserved legacy identity), stored at or after `since_ms`, with no `REVIEWS_DB` row for that `run_id` and `rev`. A Run reviewed at an older `rev` is listed again. `since_ms` defaults to, and is raised to, server time minus 8 days (the R2 retention window). `limit` is 1–100 (default 50). Results are sorted by `stored_at_ms DESC, run_id DESC`. Each item has `bundle_id`, `run_id`, `stored_at_ms`, `hero` (string or `null`), `download_url` (a seven-day presigned R2 `GET` URL) and `download_url_expires_at_ms`. Unknown or repeated parameters return `400 invalid_query`.

One request scans at most 2,000 candidate Bundles and 6,000 raw rows, so a page can hold fewer than `limit` items, or none, while `has_more` is `true`. When `has_more` is `true`, `next_cursor` is `{ "after_stored_at_ms", "after_run_id" }` for the last scanned candidate; pass both fields back to continue. Give both cursor fields or neither (`400 invalid_query`). The cursor follows the last scanned candidate, so a caller that skips a Run it could not review continues past it. When `has_more` is `false`, `next_cursor` is `null`. A D1 or signing failure returns retryable `503 storage_unavailable`. The response uses `Cache-Control: no-store`.

An owner can share a review from the website. `POST /api/runs/<run_id>/review/share` takes an empty body, a same-origin `Origin` header and the owner's session cookie. It checks the same completed, eight-day Record window as the private review. Success returns `200 {"shareId":"aB3k9mP2xQ","expiresAtMs":1799467200000}` with `Cache-Control: no-store`. Repeated requests by the same owner return the same ID and deadline. When a newly linked owner mints a share, the old ID stops working at the origin and a new 30-day period begins. After expiry, an eligible owner can mint a new ID. Missing sessions return 401. Ineligible Runs and missing reviews return 404.

Anyone with the site's `/r/<shareId>` link can read `GET /api/reviews/shared/<share_id>` for 30 days from minting. The JSON contains the gameplay fields plus `shareId`, `hero`, `wins`, `losses`, `prestige`, `days`, `storedAtMs` and `expiresAtMs`. The snapshot uses the Bundle's hero (falling back to the review hero), victories, losses, and final prestige. The day comes from the Bundle's indexed final Ghost Battle. Missing counts are JSON null. A later review revision updates the gameplay fields. A successful response is publicly cacheable for up to 300 seconds, capped by remaining link lifetime. Unknown, expired or malformed IDs return 404. The public route accepts 8–16 ASCII alphanumeric characters. Newly minted IDs have 10.

## Bot player queries

`GET /bot/players?name=` resolves an exact, case-sensitive display name among Bundles uploaded since Beijing midnight six days ago. Verified historical UUIDs are grouped under the current game account ID. A name alone does not prove ownership. The name index comes from eligible Ghost projections, so some valid uploaders have no searchable name. At most 20 accounts are returned, with `has_more` indicating ambiguity. The Bot also accepts explicit account IDs and checks their recent Bundles before binding.

Supply exactly one of `name` or `account_id`. `GET /bot/players?account_id=` accepts a non-zero legacy UUID or positive SDK int64 string. It returns the current ID and latest indexed name in the same seven-day window across verified identities, falling back to the linked account’s game username. Without a name it returns an empty list. Both outcomes have `has_more: false`.

`GET /bot/bundles?account_id=` includes verified linked identities. Each item carries the original `uploader_account_id` for Bundle and Run validation. The endpoint pages 100 candidate Bundles at a time, ordered by `(stored_at_ms, bundle_id)`. The first page defaults to Beijing midnight two days ago through server now. Repeat the returned `window.stored_from_ms`, `window.stored_before_ms` and `next_after` fields as `after_stored_at_ms` / `after_bundle_id` to keep subsequent pages fixed. Unknown and duplicate parameters are rejected; requested windows must be within the last seven days plus five minutes for already queued requests. This allowance does not extend the Bot’s Run end-time window.

Stored time is only a candidate filter. A yesterday report still requests uploads through now, so a late upload is included. The Bot decodes `RunFactsV6.EndedAtMs` and applies the final Beijing calendar window; the server never decompresses Runs and stores no bot report aggregates. Each item includes a complete-object SHA-256 and a presigned download URL. Presigned URLs are private bearer capabilities and must not be placed in group replies or report HTML.

`BOT_STATS_TOKEN` is a distinct optional service token. Until configured, Bot routes fail closed; the existing service routes continue to work. A configured Bot token cannot access the analyzer or BazaarDB feeds. Only the Bot applies its binding visibility policy; the token grants trusted per-account access.

## BPP Account routes

A BPP Account is created on bazaarplusplus.com with an email and a password, then linked to a game account from the mod with a Bind Code ([ADR 0007](adr/0007-site-first-accounts.md)). The mod route is rate limited per client via `ACCOUNT_RATE_LIMITER`. Game access tokens are sent in JSON request bodies, verified against hardcoded read-only official endpoints (10s timeout) — `https://enter.playthebazaar.com/api/Accounts/me/summary` for `auth_provider: "legacy"` (default, requiring `platform` and `flavor`) or `https://api.playthebazaar.com/account` for `auth_provider: "sdk"` (Bazaar.Sdk `int64` account IDs, no platform/flavor headers required) — and discarded immediately without storage or logging. A wrong official `id` returns `409 account_mismatch`.

- `POST /account/bind`: body `{ bind_code, game_token, game_account_id, auth_provider?, platform?, flavor? }`. The Worker strips spaces and `-` from `bind_code` and uppercases it; a code that is then not 8 characters of `23456789ABCDEFGHJKLMNPQRSTUVWXYZ` returns `400 invalid_bind_code` before the official API is called. An unknown or expired code also returns `invalid_bind_code`. A game account already linked to another BPP Account (as primary or preserved legacy UUID) returns `409 game_account_already_bound` and leaves the code usable. An existing BPP Account linked to a legacy UUID may upgrade to a verified Bazaar.Sdk `int64` `game_account_id` while retaining its legacy UUID in `bpp_account_game_identities`; otherwise one D1 batch links the game account and deletes the code. The response is `{ user_name, email_masked }`. The mod keeps no link state; the website shows it.

Browser-facing website routes are not exposed on `mod-api-v6.bazaarplusplus.com`; they are served only through the Worker's `WebApi` named entrypoint, which `bazaarplusplus-site` binds under its same-origin `/api/*`. `handleWebApiRequest` in `src/modules/web-account-api.ts` owns their shapes. Every `POST` needs a same-origin `Origin` (else `403 forbidden_origin`). The session is the `__Host-bpp_session` cookie (`HttpOnly; Secure; SameSite=Lax; Path=/`, 30 days); D1 stores only its hash. Passwords are 8–128 characters and stored as PBKDF2-HMAC-SHA256 with 100,000 iterations and a 16-byte salt. Email codes are 6 digits, valid 10 minutes for 5 attempts, at most 5 sends per email per hour across both purposes. A repeat send for the same purpose within 60 seconds returns success without sending another email.

Web JSON bodies require `application/json` and have a 16 KiB limit. Logout, unlink and share creation use the per-client account limiter. Registration confirmation, reset confirmation and account deletion have separate per-email limits. Private payload and review reads share a limit of 60 requests per minute per account. Exceeding a request limit returns `429 rate_limited`.

The three routes that take `turnstile_token` check it with Cloudflare Turnstile siteverify (`TURNSTILE_SECRET_KEY`, 10s timeout, `remoteip` from `CF-Connecting-IP`) after the per-client limiter and before any D1 query, email, or per-email limit. A missing, failed, or spent token, or one solved on a host other than the request's, returns `403 captcha_failed`; a siteverify failure returns `503 captcha_unavailable`; a missing or rejected secret returns `500 internal_error`. Tokens are single-use, so the site resets its widget after every submit.

| Route | Result |
|---|---|
| `POST /api/register/start` `{email, turnstile_token}` | Always `200 {ok:true}`; emails a code only when no account uses the email |
| `POST /api/register/confirm` `{email, code, password}` | Creates the account and signs in: `200 {email}` |
| `POST /api/login` `{email, password, turnstile_token}` | `200 {email}`, or `401 invalid_credentials` for a wrong password or an unknown email. Also limited per normalized email by `LOGIN_EMAIL_RATE_LIMITER` |
| `POST /api/password/reset/start` `{email, turnstile_token}` | Always `200 {ok:true}`; emails a code only when the account exists |
| `POST /api/password/reset/confirm` `{email, code, password}` | Sets the password, ends every session of the account, signs this browser in: `200 {email}` |
| `POST /api/logout` | Ends this session with `200 {ok:true}`. If session deletion fails, the browser cookie is cleared and the server returns `503 storage_unavailable` (optional `expected_email` returns `409 account_mismatch` if another active account is signed in) |
| `GET /api/me` | `{email, game}`; `game` is `null` or `{user_name, linked_at_ms, can_upgrade_sdk}` (`can_upgrade_sdk` is `true` while linked to a legacy UUID eligible to upgrade to a Bazaar.Sdk `int64` ID) |
| `GET /api/runs` | `{runs}`: the linked game account's records (including any preserved legacy UUID identity), newest upload first, at most 1000. A record is a Bundle whose `run.player_account_id` belongs to the linked account, stored within the 8-day R2 window, with a terminal `ended_at_ms` |
| `GET /api/reviews/achievements` | Account rate limited. Credits reviews among the latest 1,000 eligible Records in the linked account’s eight-day window once, then returns the web account’s permanent totals from `account_review_achievements`. Credit survives Record expiry and later review revisions. Returns `{totalReviewed, titles, badges}` with counts keyed by title or badge. An unlinked account or an empty review history returns `{"totalReviewed":0,"titles":{},"badges":{}}`. Requires a session (401), uses `Cache-Control: no-store`, and returns retryable `503 storage_unavailable` on a storage failure |
| `GET /api/runs/<run_id>` | `{run}`, or `404 not_found` unless it is one of those records |
| `GET /api/runs/<run_id>/payload` | The record's Run segment, read by byte range from its Bundle (`404 not_found` once the object is gone), `Content-Type: application/x-bpp-run-v6`, `Cache-Control: private, no-store`, so the bytes never outlive the session in a shared browser |
| `GET /api/runs/<run_id>/review` | The record's encounter-choice review: the gameplay fields plus `runId`, `hero` and `storedAtMs`. `404 not_found` unless the Run is one of those records and has a review. A successful owner read also attempts to credit this Run’s achievements |
| `POST /api/runs/<run_id>/review/share` | Owner mints or reuses a 30-day Share ID, returning `{shareId, expiresAtMs}` |
| `GET /api/reviews/shared/<share_id>` | Public read of the shared gameplay review and Run summary |
| `POST /api/bind-code` | `{code, expires_at_ms}`: a new 8-character Bind Code, valid 10 minutes, replacing the previous one; allowed when unlinked or linked to a legacy UUID awaiting Bazaar.Sdk `int64` upgrade, otherwise `409 game_account_already_bound`. Optional `expected_email` and `expected_linked_at_ms` guard against cross-tab session or link changes (`409 account_mismatch`) |
| `POST /api/unlink` | Deletes the game link, any preserved legacy game identities, and any Bind Code: `200 {ok:true}`. Optional `expected_email` and `expected_linked_at_ms` guard against cross-tab session or link changes (`409 account_mismatch`). The Bundles stay until they expire, as for any player |
| `POST /api/account/delete` `{password}` | Deletes the BPP Account, its sessions, Bind Codes, preserved game identities, and email challenges in primary D1, and clears the cookie (optional `expected_email` returns `409 account_mismatch` on cross-tab session change). A separate `REVIEWS_DB` batch then deletes owned shares, credited achievements and run markers. Cached public responses can remain visible for up to 300 seconds. If this batch fails, the API returns `503 storage_unavailable` and the primary deletion remains committed |

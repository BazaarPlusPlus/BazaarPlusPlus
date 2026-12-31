# BazaarPlusPlus Server V6 deployment runbook

The deployment is Worker `bazaarplusplus-mod-api-v6` at `mod-api-v6.bazaarplusplus.com`, D1 `bazaarplusplus-mod-api-v6-db` built from `migrations-v6/`, D1 `bazaarplusplus-run-reviews-db` built from `migrations-reviews/`, and R2 bucket `bazaarplusplus-bundle-v6`. Mod 6.0 and later upload to it (`ModApiUploadDefaults.ApiBaseUrl`).

These commands create or mutate Cloudflare resources. Run them only with production deployment authorization, from `bazaarplusplus-server/`, using an authenticated Wrangler profile for the account in `wrangler.toml` (`R2_ACCOUNT_ID`). Sections 1–5 are the first deployment, in order.

## 1. Validate the local artifact

```sh
bun install --frozen-lockfile
bun run check
bun run test
bun run wrangler deploy --dry-run
git diff --check
```

## 2. Create isolated storage

```sh
bun run wrangler d1 create bazaarplusplus-mod-api-v6-db --location apac
bun run wrangler r2 bucket create bazaarplusplus-bundle-v6 --location apac
```

`wrangler.toml` holds the `database_id` that `d1 create` printed for each D1 binding (`DB` and `REVIEWS_DB`); if a database is ever recreated, commit the new UUID before deploying. Never point this file at any other database. The dedicated APAC review database (`bazaarplusplus-run-reviews-db`) is already provisioned and mapped to `migrations-reviews/`.

Set the bucket lifecycle:

```sh
bun run wrangler r2 bucket lifecycle add bazaarplusplus-bundle-v6 v6-bundle-retention bundles/ --expire-days 8
bun run wrangler r2 bucket lifecycle list bazaarplusplus-bundle-v6
```

The listing must show the `bundles/` prefix expiring after 8 days, and no rule without a prefix: the analyzer keeps its Data Root under `analyzer-state/` in the same bucket ([ADR 0007](../../docs/adr/0007-one-public-bucket-and-domain.md)). This rule is the only Bundle retention, and it also ends a linked account's Records (server [ADR 0008](adr/0008-records-from-bundles.md)).

Create an R2 S3 API credential scoped to `bazaarplusplus-bundle-v6` with Object Read permission only. Do not grant write, delete, or access to another bucket, and do not reuse a credential scoped to another bucket.

## 3. Configure rate limiting and secrets

`[[ratelimits]].namespace_id` must be a positive integer unique in the account; sharing an ID would merge two limiters' counters. `1001` is already taken in the account. `wrangler.toml` owns each V6 limiter's namespace ID and threshold. The upload limit stays far above one mod's three uploads per 180-second pump tick, so players behind a shared NAT stay under it. `GHOST_UNAUTH_RATE_LIMITER` applies only when `GHOST_AUTH_MODE` is switched to the `"optional"` fallback; production runs `"required"`, which rejects unauthenticated Ghost queries with `401 unauthorized`.

Generate two independent service tokens for V6. They must differ from each other and from every other token:

```sh
openssl rand -base64 32 | tr '+/' '-_' | tr -d '='
openssl rand -base64 32 | tr '+/' '-_' | tr -d '='
```

Each output must be 43 characters. The secrets are written in section 4 after the first deploy creates the Worker. Locally, the V6 R2 Access Key ID goes in the shared configuration that `.dev.vars` is copied from ([development guide](../../docs/development.md)) as `R2_PRESIGN_ACCESS_KEY_ID`. Do not commit any value.

## 4. Apply migrations, deploy, and set secrets

Apply `0013_bundle_uploader_verified.sql` on the primary D1 before deploying the Worker that records upload verification. Existing rows default to 0 and remain visible.

Apply `0014_bundle_environment_integrity.sql` to the primary D1 after 0013 and before deploying the Worker. The upload INSERT requires all three new columns even for legacy clients. Existing rows keep NULL values. Verify a legacy upload leaves `integrity_verdict`, `integrity_reasons` and `integrity_minisign` NULL, then upload a fresh Bundle reporting `dirty` and confirm `201` with the expected verdict, JSON findings and 0/1 flag in D1. Shadow Mode never gates uploads by verdict. A Worker rollback can leave the nullable columns in place.

Apply `0015_ghost_inbox_pair_cooldown_index.sql` to the primary D1 after 0014 and before deploying the Worker. Verify `PRAGMA index_info(idx_ghost_inbox_pair_created)` lists receiver_account_id, uploader_account_id and created_at_ms in that order. The index supports the six-hour cooldown and can remain on rollback.

Before deploying any release that adds migrations, apply pending migrations on both D1 databases from `bazaarplusplus-server/` (`migrations-v6/` on `bazaarplusplus-mod-api-v6-db` and `migrations-reviews/` on `bazaarplusplus-run-reviews-db`), confirm neither database has pending files, then deploy:

```sh
bun run wrangler d1 migrations apply bazaarplusplus-mod-api-v6-db --remote
bun run wrangler d1 migrations list bazaarplusplus-mod-api-v6-db --remote
bun run wrangler d1 migrations apply bazaarplusplus-run-reviews-db --remote
bun run wrangler d1 migrations list bazaarplusplus-run-reviews-db --remote
bun run wrangler deploy
```

`migrations-v6/` owns the primary Bundle, Ghost, and BPP Account schema; `migrations-reviews/` owns the review, share, and permanent achievement tables in `REVIEWS_DB`. The site forwards `/api/*` routes through its `ACCOUNT_API` service binding. Once a numbered migration is applied in production it is frozen; every schema change ships as a new numbered file. Applying migrations before `wrangler deploy` keeps the running Worker safe while letting the newly deployed Worker read and write the new columns immediately.

`wrangler deploy` attaches the custom domain from `[[routes]]` (`custom_domain = true`). The `bazaarplusplus.com` zone must be on this account and `mod-api-v6` must have no existing DNS record; otherwise the deploy fails and names the conflict.

Set the four storage and service secrets on the new Worker without putting them in shell history or repository files:

```sh
bun run wrangler secret put R2_PRESIGN_ACCESS_KEY_ID
bun run wrangler secret put R2_PRESIGN_SECRET_ACCESS_KEY
bun run wrangler secret put BUNDLE_SYNC_TOKEN
bun run wrangler secret put BAZAARDB_DELIVERY_TOKEN
```

Until they are set, signing and protected routes fail closed (`500 internal_error` or `503 storage_unavailable`). Mod 6.0 and later use V6, so players can encounter these errors during this window.

Set `GITHUB_DISPATCH_TOKEN` too: a fine-grained GitHub token for `BazaarPlusPlus/BazaarPlusPlus` only, with Actions read and write ([ADR 0005](adr/0005-workflow-dispatch.md)). Note its expiry date and rotate it before then; an expired token stops the daily report.

```sh
bun run wrangler secret put GITHUB_DISPATCH_TOKEN
```

BPP Accounts and Ghost discovery need `ACCOUNT_CODE_SECRET`, a random value of at least 16 characters after trimming surrounding whitespace. If the previous secret had surrounding whitespace, outstanding codes and sessions signed with that padding will need to be reissued. It signs Bind Codes, email codes, and Ghost session tokens; until it is set, `POST /account/bind`, the website routes that issue or check those codes, `POST /ghost-battles/session`, and authenticated `GET /ghost-battles` fail closed with `500 internal_error`. Rotating it invalidates every outstanding Bind Code, email code, and Ghost session at once. Account emails come from `ACCOUNT_EMAIL_FROM`, which defaults to `noreply@bazaarplusplus.com`.

```sh
bun run wrangler secret put ACCOUNT_CODE_SECRET
```

The Bot query routes need `BOT_STATS_TOKEN`, one more 43-character token generated as in section 3 and distinct from the others. Until it is set, they fail closed and every other route works. Give the same value to the Bot.

```sh
bun run wrangler secret put BOT_STATS_TOKEN
```

Encounter-choice reviews need `REVIEW_INGEST_TOKEN`, one more 43-character token generated as in section 3 and distinct from the others. Until it is set, `POST /internal/reviews/batch` and `GET /internal/reviews/pending` fail closed with `500 internal_error` and every other route works. Give the same value to the job that pulls and pushes reviews.

```sh
bun run wrangler secret put REVIEW_INGEST_TOKEN
```

Verify the custom domain resolves only to `bazaarplusplus-mod-api-v6` and that the Worker has every Cron Trigger from `wrangler.toml`: `*/15 * * * *` runs D1 retention, `0 1 * * *` and `0 12 * * *` dispatch `analyzer.yml`, and `50 1 * * *` dispatches `daily-report.yml`. Allow up to 15 minutes for trigger configuration to propagate.

Set `BPP_BUNDLE_SYNC_TOKEN` in `bazaarplusplus-analyzer/.env` to the Worker's `BUNDLE_SYNC_TOKEN`. The analyzer already uses the V6 base URL. Send BazaarDB the [integration guide](bazaardb-integration.md) and, separately, the V6 delivery token for `GET /bazaardb/bundles`.

## 5. Production smoke test

After deployment, use a generated Bundle from the checked-in V6 contract implementation. Keep production player data out of the smoke test.

1. `GET /health` returns `200`, a request ID, and a safe-integer server time.
2. Upload a Run-only Bundle with `POST /bundles`; expect `201 stored`.
3. Repeat identical bytes; expect `200 duplicate`.
4. Upload a Bundle with another Bundle version; expect it to be rejected without storage.
5. Upload a Screenshot-bearing Bundle; expect `201 stored`.
6. After the 60-second settle lag, list both with the Bundle Sync token. Confirm keyset ordering, `X-Amz-Expires=604800`, and the `bazaarplusplus-bundle-v6` host.
7. Download one URL twice with `GET`; both responses must equal the uploaded bytes.
8. Change the URL object key, use `HEAD`, change `X-Amz-Expires`, and change one signature character. R2 must reject every modified request.
9. Exchange a test game account's official game token for a session with `POST /ghost-battles/session`, then query `GET /ghost-battles` with that Bearer token for a seeded eligible account. Confirm `401 unauthorized` without the token, the five-day projection, `X-Amz-Expires=900`, and direct R2 Bundle download.
10. Exceed the Ghost limit from a controlled test address. Confirm `429`, `Retry-After: 60`, and no D1/presign activity in route logs. An upload burst over the upload limit returns the same `429` before any storage access.
11. List the same window from `GET /bazaardb/bundles` with the BazaarDB token. Only the Screenshot-bearing Bundle appears, with its `run_id` and `sha256`; download it once and compare the digest.
12. Inject a D1 commit failure after a valid R2 PUT, then repeat the original `POST /bundles` and confirm the idempotent retry commits the R2-only object while preserving its R2 upload time.
13. Confirm logs contain no service token, R2 secret, Bundle body, projection JSON, Screenshot bytes, or complete presigned URL.

### Known consequences of a new deployment

- **Empty Ghost pool.** Ghost discovery reads only this D1, which starts empty, and `bundle_uploaders` starts empty. 6.0 players see few Ghost Battles until about five days of 6.0 uploads accumulate.
- **BazaarDB moves.** BazaarDB must page `GET /bazaardb/bundles` on `mod-api-v6.bazaarplusplus.com` with the V6 delivery token, keep its own cursor, and decode Bundle V6. Screenshot-bearing Bundles from 6.0 players are delivered only through V6.

## 6. Post-deploy checks

### 6.1 Log-based alerts (Workers Observability)

The Worker emits one structured JSON line per alertable condition, so each alert is a
Workers Observability query on the `bazaarplusplus-mod-api-v6` Worker (dashboard:
Compute → Workers → Observability → create a query, then attach an alert with a
notification destination).
Suggested starting thresholds; tune against real traffic.

| Alert | Query filter | Suggested threshold |
| --- | --- | --- |
| Server 5xx (storage, presign, unclassified) | `event = "worker.http_error" OR event = "worker.internal_error"` | > 5 in 5 min |
| Presign / storage failure specifically | `event = "worker.http_error" AND code = "storage_unavailable"` | > 5 in 5 min |
| Service token misconfiguration | `event = "worker.http_error" AND code = "invalid_configuration"` | ≥ 1 in 5 min |
| Ingest identity conflicts | invocation logs: request path `/bundles`, method POST, response status 409 | > 10 in 15 min |
| Ghost 429 rate | `event = "ghost.discovery" AND limited = true` | > 100 in 5 min |
| Ingest orphan objects | `event = "bundle.ingest.orphan" OR event = "bundle.orphan.invalid"` | ≥ 1 in 15 min |
| D1 cleanup failure | `event = "d1.retention.failed" OR event = "d1.review_retention.failed"` | ≥ 1 in 15 min |
| Workflow not started | `event = "workflow.dispatch.failed"` | ≥ 1 in 1 day |
| D1 cleanup backlog | `event = "d1.retention" AND has_more = true` | Four consecutive runs |
| D1 cleanup stopped | No successful `d1.retention` event / failed Cron invocations | No success for 45 min |

Classified 4xx responses are intentionally not logged; they are client errors and
would drown the signal.

### 6.2 Latency spans

`bundle.ingest` (stored uploads) and `ghost.discovery` carry the wait of each step in
milliseconds, so a Workers Observability query with `p50`/`p90` of a field, filtered on
the event, shows where a request spends its time. Workers advance the clock only
across I/O, so these spans are waits on the client, R2, D1, or the rate limiter; CPU
work such as digesting or URL signing reads as zero.

| Event | Field | Wait |
| --- | --- | --- |
| `bundle.ingest` | `manifest_ms` | Receiving the prefix and manifest |
| `bundle.ingest` | `inspect_ms` | D1 lookup of an existing Bundle or Run |
| `bundle.ingest` | `body_ms` | Receiving the rest of the body while it streams into R2 |
| `bundle.ingest` | `store_ms` | `body_ms` plus R2 finishing the PUT |
| `bundle.ingest` | `commit_ms` | The D1 commit batch |
| `bundle.ingest` | `total_ms` | Sum of `manifest_ms`, `inspect_ms`, `store_ms`, `commit_ms` |
| `ghost.discovery` | `rate_limit_ms` | The rate limiter call |
| `ghost.discovery` | `query_ms` | The D1 Ghost query |
| `ghost.discovery` | `total_ms` | The handler, excluding route dispatch |

Ad-hoc analysis does not run against the production D1. D1 executes one query at a
time per database, so a 5–15 s scan holds every concurrent upload and turns them into
`503 storage_unavailable`, as on 2026-11-14 and 2026-11-16. Export the database and
query the copy instead.

### 6.3 D1 state checks (external prober)

The oldest retained Bundle can be inspected with this read-only probe from an operator
shell or external monitoring service. The retention Cron reports deletion progress and
remaining backlog through `d1.retention` logs. Use a Cloudflare API token scoped to D1
read for this probe:

```sh
bun run wrangler d1 execute bazaarplusplus-mod-api-v6-db --remote --json --command "SELECT stored_at_ms AS oldest_stored_at_ms FROM bundles INDEXED BY idx_bundles_stored_retention ORDER BY stored_at_ms, bundle_id LIMIT 1"
```

Alert when `oldest_stored_at_ms` remains older than 15 days plus one hour. The server
cannot see BazaarDB's progress; BazaarDB monitors its own cursor lag against the
8-day window. Monitor D1 database size in Cloudflare D1
Metrics and alert at 80% of the database's configured storage limit. Retention limits
the history window; it does not cap the volume uploaded within those 15 days or the
deployment-lifetime `bundle_uploaders` table.

### 6.4 Ecosystem gates

- Verify the analyzer and BazaarDB clients compare the decoded Run identity/version with the Bundle manifest and quarantine mismatches.

## 7. D1 retention

The Worker automatically prunes Bundle metadata after 15 days measured from
`bundles.stored_at_ms`, the server-observed R2 storage time. It uses the scheduled
invocation time as a fixed cutoff and deletes only rows strictly older than that
cutoff. Client creation times do not change the clock.

Each invocation commits up to ten independent transactions of at most 100 parent
Bundles each, oldest first. A Bundle delete cascades to its Ghost projections.
`bundle_uploaders` is deployment-lifetime
trust state and is never deleted. The handler requires only D1, without R2 credentials
or service tokens, and makes no R2 calls. The R2 bucket keeps its separate 8-day rule.
The same handler deletes expired web sessions and Bind Codes, and email codes expired
for 24 hours; it never prunes BPP Accounts.

Preview the first eligible page:

```sh
bun run wrangler d1 execute bazaarplusplus-mod-api-v6-db --remote --json --command "SELECT bundle_id, stored_at_ms FROM bundles INDEXED BY idx_bundles_stored_retention WHERE stored_at_ms < (unixepoch() - 15 * 86400) * 1000 ORDER BY stored_at_ms, bundle_id LIMIT 100"
```

`bun run test` covers the exact cutoff, cascades, interruption recovery, and bounded reads.
A local scheduled invocation can be exercised through Wrangler's
`/cdn-cgi/local/scheduled` endpoint; it is not a public application route.

A successful run logs `deleted_bundles` (parent count) and `has_more`. The configured
budget supports up to 96,000 parent deletions per day when every trigger succeeds;
large initial backlogs can take multiple runs. An error fails the scheduled invocation
and emits `d1.retention.failed`; earlier committed batches remain deleted and the next
invocation continues from the remaining rows. Retries and overlapping invocations
are safe because each bounded selection and delete is one SQL statement.

After primary cleanup commits, the same trigger prunes expired Share IDs and reviews older than 15 days in `REVIEWS_DB`, in up to ten batches of 100 per table. It preserves reviews with an active Share ID through the 30-day share deadline. The permanent achievement counts and credited Run IDs are outside scheduled cleanup. It logs `d1.review_retention` on success. A review database failure logs `d1.review_retention.failed` with the committed review count and fails the invocation. The next trigger resumes at the remaining rows.

Use the backlog, missing-run, and storage alerts above to detect capacity pressure.
Increase the schedule frequency or per-invocation batch count only after measuring
delete duration and API latency. Keep each delete transaction small. To pause pruning,
deploy `crons = []` in the managed Wrangler configuration; already deleted metadata
requires recovery from an available D1 backup rather than a Worker rollback.

## 8. Turnstile for the website account forms

`POST /api/register/start`, `/api/login`, and `/api/password/reset/start` require a Turnstile token ([ADR 0007](adr/0007-site-first-accounts.md)). The site reads the public site key at build time; this Worker holds the secret. Each form renders the widget with its own action (`login`, `register`, `reset`), and this Worker accepts a token only when siteverify reports that action and the request's own host. Do the steps in this order, and ship the site and this Worker together:

1. In the Cloudflare dashboard (Turnstile → Add widget), create one widget in **Managed** mode with the hostnames `bazaarplusplus.com`, `www.bazaarplusplus.com`, and the site's preview host `bazaarplusplus-site-preview.cauyxy.workers.dev`. The preview Worker binds this production Worker, so its tokens are checked with the same secret.
2. Set the widget's secret on this Worker:

   ```sh
   bun run wrangler secret put TURNSTILE_SECRET_KEY
   ```

3. Put the widget's site key in `VITE_TURNSTILE_SITE_KEY` in `.github/workflows/deploy-site.yml`. It is public. Until it is set, that workflow stops before it builds.
4. Deploy this Worker, then run the site workflow for preview and production.

Failure modes: without the secret the three routes return `500 internal_error` (logged as `web_api.http_error`); a site built with Cloudflare's test site key against the real secret gets `403 captcha_failed` for every visitor. Classified 4xx responses are not logged, so after the deploy sign in once on each host to confirm.

## 9. Ghost Push rollout

1. Production already has migration `0011_ghost_inbox_and_push_grants.sql` and secrets `PUSH_TOKEN_SECRET`, `APNS_TEAM_ID`, `APNS_KEY_ID`, and `APNS_PRIVATE_KEY_P8`. Verify these prerequisites and `ACCOUNT_CODE_SECRET` before enabling delivery in another environment.
2. Before deploying the Android background polling routes (`/push/poll/register` and `/ghost-battles/inbox/poll`) and trilingual APNs `loc-key` alerts (`BPP_GHOST_PUSH_TITLE` / `BPP_GHOST_PUSH_BODY`), apply `0012_ghost_poll_grants.sql` on `bazaarplusplus-mod-api-v6-db` (`bun run wrangler d1 migrations apply bazaarplusplus-mod-api-v6-db --remote`, or dispatch `Delivery / Backend` with `target=server` and `apply_migrations=true`). `Delivery / Backend` fails closed before `wrangler deploy` if any remote D1 migration remains unapplied.
3. Deploy with `APNS_PUSH_ENABLED = "true"` and the minute schedule `* * * * *` in both Wrangler and the governance registry. Confirm the production topic and APNs environment, and verify `POST /push/poll/register` with `{}` returns `400 invalid_body` rather than `404` or `500`.
4. Upload a fresh eligible battle with a matching Ghost session. Check `ghost.push.gate` counts and confirm a registered receiver can resolve the notification after dispatch (on iOS via APNs, or on Android via `GET /ghost-battles/inbox/poll`). Without a grant, expect inbox delivery only. Investigate `ghost.push.enqueue_failed` separately from successful uploads.
5. To pause APNs delivery, set `APNS_PUSH_ENABLED = "false"` and redeploy. Inbox creation and Android read-only inbox polling continue.

## Client attestation rollout

1. Apply `0016_client_attestation.sql` to the main D1 database before deploying the Worker. Scheduled auth retention removes expired challenges. Registered App Attest keys persist across sessions.
2. Keep `ATTEST_MODE = "shadow"` during rollout. Missing or empty values select shadow mode. Every other nonempty value enables enforcement, including typos.
3. Configure Ed25519 verification with `bunx wrangler secret put ATTEST_PUBLIC_KEYS`. Supply a JSON map keyed by key ID. Each value contains `public_key` (32 raw bytes encoded as unpadded base64url), `platform`, `version` and a boolean `revoked`. Set `revoked` to true to block new proofs from that key. Existing signed sessions expire after 12 hours. Keep the map out of Wrangler configuration and logs.
4. For Apple App Attest set `APPLE_APP_ATTEST_APP_ID` to the application identifier including the team prefix. Leave `APPLE_APP_ATTEST_ALLOW_DEV` unset in production. Only the literal string `true` also accepts development keys. The verifier trusts the [Apple App Attestation Root CA](https://www.apple.com/certificateauthority/Apple_App_Attestation_Root_CA.pem).
5. Check `attest.verified`, `attest.unattested` and `attest.rejected` counts. Verify registration and subsequent assertions on a production device and confirm supported clients obtain `attested: true` before switching to `enforce`. Existing unattested sessions will need a fresh exchange. To roll back enforcement, redeploy with `shadow` and retain both tables.

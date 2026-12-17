# BazaarPlusPlus Server V6

Cloudflare Worker for the BazaarPlusPlus V6 Bundle pipeline, served at `mod-api-v6.bazaarplusplus.com` to mod 6.0 and later. It receives completed game-run Bundles and makes them discoverable to trusted analyzers, Ghost Battle clients, and BazaarDB. The deployment is fully standalone: its own Worker, D1 databases, R2 bucket, migration lineage, and wire contract.

A Bundle is the immutable unit of upload, storage, and delivery — exactly one Run plus at most one optional Screenshot. Three properties shape everything else:

- **Bounded maintenance.** The only maintenance is a scheduled handler that prunes expired D1 rows in bounded batches ([ADR 0002](docs/adr/0002-d1-retention.md), [runbook § 7](docs/deployment-runbook.md#7-d1-retention)). The other triggers only start the analyzer and the QQ daily report workflows on GitHub ([ADR 0005](docs/adr/0005-workflow-dispatch.md)). Uploader assertions remain deployment-lifetime state.
- **Streaming, not buffering.** Ingest buffers only the fixed prefix and the bounded manifest; Run and Screenshot bytes stream through incremental digest validation into a single conditional R2 PUT and are never decompressed.
- **No download proxy.** Every consumer downloads the same complete Bundle directly from R2 through a presigned `GET` URL ([lifetimes](docs/api-reference.md#presigned-downloads)).

The routes and their authentication are listed in [docs/api-reference.md](docs/api-reference.md), which is the wire contract; the Worker also serves the generated OpenAPI document at `/openapi.json` and its Scalar reference at `/docs`. The binary Bundle format and its golden vectors are [contracts/v6](contracts/v6); runtime boundaries live in [docs/architecture.md](docs/architecture.md); shared domain terms live in [the root glossary](../GLOSSARY.md).

## Architecture

Runtime invariants and retention boundaries are documented in [docs/architecture.md](docs/architecture.md). The design is a small number of deep seams — the route table and its single HTTP exit, Bundle opening, and the atomic Bundle commit — recorded with their owning files in [ADR 0001](docs/adr/0001-deep-module-seams.md). Ghost discovery reads ordinary summary columns plus its parent Bundle's object key ([ADR 0003](docs/adr/0003-ghost-summary-columns.md)).

`test/` mirrors the `src/` layout (`bundle/`, `modules/`), with golden-vector contract tests under `test/contracts/` and route-shell, schema, and root-module tests at the top level. Behavior tests drive the deployed `worker.fetch` and `worker.scheduled` against local D1 and R2. Representative responses are JSON goldens in `test/goldens/`, compared as file snapshots; `test/fixtures/golden.ts` says how to regenerate them, and the diff is the review.

## Development

```sh
bun install --frozen-lockfile
just server::check
just server::test
just server::dev   # Refreshes .dev.vars from the shared configuration first
```

The Worker fails closed without the secrets `src/env.ts` declares. Locally they come from the git-ignored `.dev.vars`, a managed copy of the shared configuration ([development guide](../docs/development.md)). Tests inject their own values and need no `.dev.vars`.

TypeScript checks application and test code in strict mode. `skipLibCheck` stays on
because the test configuration loads both `@cloudflare/workers-types` and
`@types/node`, whose global Web API declarations conflict; application and test
sources are still fully checked.

The `miniflare` override in `package.json` patches Undici in both Wrangler's and
the Worker test pool's dependency trees. The test pool pins an older Miniflare,
so updating only the top-level Wrangler does not fix both paths. Remove the
override when both upstream paths resolve a patched Undici without it, then
rerun the full server checks and tests.

## Production

`src/env.ts` is the sole binding declaration. `wrangler.toml` provisions the D1 databases, the R2 bucket, the rate limiters, and the `send_email` binding. The R2 presign key pair, the service tokens, and the other secrets are set out of band (`.dev.vars` locally, `wrangler secret put` in production; [runbook § 4](docs/deployment-runbook.md#4-apply-migrations-deploy-and-set-secrets)). Service tokens are distinct 32-byte random values encoded as 43-character unpadded base64url strings, and the R2 S3 credential grants Object Read only on the V6 bucket. `TURNSTILE_SECRET_KEY` is the secret of the Turnstile widget that guards the website account forms ([runbook § 8](docs/deployment-runbook.md#8-turnstile-for-the-website-account-forms)); tests inject Cloudflare's always-pass test secret.

Provisioning, migration, lifecycle, deploy, and smoke-test commands are in [docs/deployment-runbook.md](docs/deployment-runbook.md) and require explicit Cloudflare deployment authorization. The primary D1 is built from `migrations-v6/` and `REVIEWS_DB` from `migrations-reviews/`; once production has applied a file it is frozen, and schema changes ship as new files.

## License

Released under the [MIT License](LICENSE).

---
name: governance
description: Check and probe BazaarPlusPlus CDN, contracts, workflows, and operational drift.
disable-model-invocation: true
---

# Governance

Run the static registry gate before changing operational files.

```bash
just governance::check
```

Use the read-only probe for live checks.

```bash
just governance::probe --headers --contracts --freshness
just governance::probe --cloudflare-drift --billing
```

`--headers` sends two consecutive real `GET` requests for each representative CDN tier. Do not replace them with `HEAD`. Cloudflare can report `DYNAMIC` for `HEAD` requests to `/card-art/*`, which gives a false cache result. Add `--strict` when a non-zero exit code is required for header warnings.

`governance/cloudflare-rules.ts` renders the desired Cache Rules, response header transforms, and R2 lifecycle rules from `governance/cdn.json`. Its drift mode is read-only and never applies changes.

Before removing old R2 objects, inspect the reference-aware report with `release/storage/r2-gc.ts --dry-run`.

When adding a CDN prefix, add the entry to `governance/cdn.json`, update its policy tests and any purge or probe URL allowlist, then run the governance and release checks. When adding a contract, update `governance/contracts.json` with valid producer, consumer, schema, and fixture paths. When adding a workflow, register its exact `.github/workflows/*.yml` path in `governance/ops.json` and include explicit permissions and concurrency. Register every new `secrets.*` and `vars.*` reference in the GitHub credential registry. Finish with `just governance::check`, `just commands-check`, and the relevant project tests.

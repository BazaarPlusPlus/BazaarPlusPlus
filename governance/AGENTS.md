# AGENTS.md

Registries for the CDN, cross-project contracts, workflows and credentials. Run `just governance::check` before and after changing one.

## Registering a change

- **CDN prefix:** add it to `cdn.json`, then update its policy tests and any purge or probe URL allowlist.
- **Contract:** update `contracts.json` with valid producer, consumer, schema and fixture paths.
- **Workflow:** register its exact `.github/workflows/*.yml` path in `ops.json`, and give it explicit permissions and concurrency.
- **Credential:** register every new `secrets.*` and `vars.*` reference in the credential registry in `ops.json`.

Finish with `just governance::check`, `just commands-check` and the relevant project tests. A CDN change also needs `just release::check` and `just release::test`.

## Live checks (read-only)

```bash
just governance::probe --headers --contracts --freshness
just with-config release just governance::probe --cloudflare-drift --billing
```

- The second command needs the `release` profile. Without a token, drift is reported as `skipped` and the command still exits 0. Without `CLOUDFLARE_ZONE_ID`, the cache and response header rules are not compared. Report a skipped check as not run, never as passed.
- `--headers` sends two consecutive `GET` requests for each CDN tier. Do not replace them with `HEAD`: Cloudflare can report `DYNAMIC` for `HEAD` on `/card-art/*`, a false cache result. Add `--strict` to exit non-zero on header warnings.
- `cloudflare-rules.ts` renders the desired Cache Rules, response header transforms and R2 lifecycle rules from `cdn.json`. Drift mode never applies changes.
- Before removing old R2 objects, inspect the reference-aware report from `just release::r2-gc --dry-run`.

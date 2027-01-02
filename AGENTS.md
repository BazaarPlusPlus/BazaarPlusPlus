# AGENTS.md

Monorepo with per-project `just` recipes (`just --list`, `just <project>::check`, `just <project>::test`).
Read `governance/AGENTS.md` before changing workflows, secrets, CDN prefixes or cross-project contracts.
Commit only when asked. Keep changes strictly scoped to the request.

## Testing Rules

- Test behavior. Allow source or IL symbol checks only for external game ABI compatibility or explicit architecture bans.
- Derive expectations independently of production code. Use distinct, asymmetric, nonzero fixtures where values could be confused.
- Give gates, parsers, cleaners and signing or crypto code independent oracles. Exercise rejection and verify rollback where applicable.
- Before committing, flip core conditions or remove guards and verify the relevant tests fail. Restore the code.
- A regression test must fail when the fix is reverted. Move engine-hook decisions into pure functions instead of testing null stubs.

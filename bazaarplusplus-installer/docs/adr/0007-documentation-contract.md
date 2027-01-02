# Documentation Contract

## Context

When current behavior, future work, historical material, and architectural rationale sit side by side, an agent must read a document before knowing whether its claims are authoritative.

## Decision

- `AGENTS.md` is the entry map: it links every current topic. `GLOSSARY.md` holds installer vocabulary only.
- Current behavior lives at `docs/*.md` and carries no frontmatter. Decisions live in `docs/adr/` and own rationale and consequences, not current mechanics. Plans are GitHub issues; retired material lives in Git history.
- `bun run docs:check` (`scripts/checks/docs-check.ts`) checks three things: every path cited in backticks in `AGENTS.md`, `GLOSSARY.md`, `README.md`, and `docs/*.md` resolves to a file (ADRs may name retired code); every relative Markdown link in those files and in `docs/adr/` resolves; and `AGENTS.md` links every `docs/*.md` topic. The repo-wide [`docs-hygiene.test.ts`](../../../scripts/workspace/docs-hygiene.test.ts) checks that Markdown cites code by path and symbol, never by line number. Prose being true is not mechanically checkable and is not claimed.

## Rejected Alternatives

- Add `docs/INDEX.md`. It would compete with the entry map and cache metadata owned elsewhere.
- Put all current behavior in `GLOSSARY.md` or `AGENTS.md`. Always-loaded detail raises context cost and weakens topic triggers.
- Archive pruned current documentation. Git retains deleted mechanics without presenting stale claims as current search results.
- Cite line ranges instead of symbols. Unrelated insertions silently retarget a valid range.
- Keep a per-document `last-verified` commit stamp. It taxes every code pull request with a hash refresh, a squash merge makes the stamp unreachable, and it proves nothing about the prose.
- Require `status` and `topic` frontmatter on current documents. Both would only restate the location and the filename.

## Consequences

Agents start with `AGENTS.md`, open only the topic that matches the task, and consult an ADR only when its decision is in question. Re-verifying a changed document is a judgment the author records in the pull request, not a value stored in the file, so a code pull request costs no documentation bookkeeping.

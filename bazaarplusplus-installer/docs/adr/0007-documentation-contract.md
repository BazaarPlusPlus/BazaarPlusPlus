# Documentation Contract

## Context

Current behavior, future work, historical material, and architectural rationale once appeared as peers. Agents had to read documents before knowing whether their claims were authoritative.

## Decision

- `AGENTS.md` is the entry map: it links every current topic. `GLOSSARY.md` holds installer vocabulary only.
- Current behavior lives at `docs/*.md` and carries no frontmatter. Decisions live in `docs/adr/` and own rationale and consequences, not current mechanics. Plans are GitHub issues; retired material lives in Git history.
- `bun run docs:check` (`scripts/checks/docs-check.ts`) checks three things: every path cited in backticks in `AGENTS.md`, `GLOSSARY.md`, `README.md`, and `docs/*.md` resolves to a file (ADRs may name retired code); every relative Markdown link in those files and in `docs/adr/` resolves; and `AGENTS.md` links every `docs/*.md` topic. The repo-wide [`docs-hygiene.test.ts`](../../../scripts/workspace/docs-hygiene.test.ts) checks that Markdown cites code by path and symbol, never by line number. Prose being true is not mechanically checkable and is not claimed.

## Rejected Alternatives

- Keep current documents under `docs/truth/`. The current root already has an unambiguous meaning because every other lifecycle has its own location.
- Add `docs/INDEX.md`. It would compete with the entry map and cache metadata owned elsewhere.
- Put all current behavior in `GLOSSARY.md` or `AGENTS.md`. Always-loaded detail raises context cost and weakens topic triggers.
- Archive pruned current documentation. Git retains deleted mechanics without presenting stale claims as current search results.
- Cite line ranges instead of symbols. Unrelated insertions silently retarget a valid range.
- Keep a per-document `last-verified` commit stamp and its reachability check. It taxed every code pull request with a hash refresh, forced merge commits so a branch-local stamp stayed reachable, and still proved nothing about the prose. It also failed on its own terms: at commit `7e49fc8` on `master`, `docs/install-reset.md` carried a stamp that a squash had already made unreachable, so the docs check reported a red tree over pure bookkeeping while every claim in the document was accurate.
- Require `status` and `topic` frontmatter on current documents. `status: current` was constant, `topic` restated the filename, and topic uniqueness guarded a property no reader consults.

## Consequences

Agents start with `AGENTS.md`, open only the topic that matches the task, and consult an ADR only when its decision is in question. Re-verifying a changed document is a judgment the author records in the pull request, not a value stored in the file, so a code pull request costs no documentation bookkeeping.

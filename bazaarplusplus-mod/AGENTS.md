# AGENTS.md

The mod (`just --list mod`). Read `docs/MEMORY.md` for silent runtime traps, `docs/testing.md` before adding tests, and `docs/README.md` before adding or moving docs.

- Deploy via `just mod::build --deploy` (macOS trampoline repair).
- Core/Storage/ModApi changes also need `just mod::android-build` and `just mod::test-core`.
- Linked worktrees: symlink `bazaarplusplus-mod/game-libs` to the main checkout before `mod::fetch`, `mod::decompile` or `mod::matrix`; builds already borrow it.
- Ground game-behavior root causes in local `decompiled/` (`just mod::decompile <channel>`).

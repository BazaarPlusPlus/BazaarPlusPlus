# AGENTS.md

The mod (`just --list mod`). Read `docs/MEMORY.md` for silent runtime traps.

- Deploy via `just mod::build --deploy` (macOS trampoline repair).
- Core/Storage/ModApi changes also need `just mod::android-build` and `just mod::test-core`.
- Linked worktrees: symlink `bazaarplusplus-mod/game-libs` to main checkout before `mod::fetch`.
- Ground game-behavior root causes in local `decompiled/` (`just mod::decompile <channel>`). Never commit `artifacts/`.

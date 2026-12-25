# BazaarPlusPlus — Durable Memory

Silent runtime and build traps that code and compiler checks cannot show.

## Runtime traps

- MessagePack DTOs in Unity/Mono must keep their whole serialized graph `public`.
- Key entities by template GUID; package cards are `EHiddenTag.Package` via `PackageIdentity.IsPackage` — never display name or `ArtKey`. [`src/BazaarPlusPlus/GameInterop/Cards/PackageIdentity.cs`]
- A retired index or a changed trigger needs an explicit `DROP`; the schema version tracks columns only (ADR-0011). [`src/BazaarPlusPlus.Storage/RunLog/RunLogSchema.cs`]
- `runs.player_account_id` writes via queue: active Runs may read NULL. Completion and abandonment follow queued updates, and the completion event fires on the writer after commit. [`src/BazaarPlusPlus.Storage/RunLog/Replication/QueuedRunLogStore.cs`]
- Categorized degradation events must include the category field in `storm: ["reason_code", ...]`. [`src/BazaarPlusPlus.Core/Logging/BppLogPipeline.cs`]
- Runtime `Card` tags omit static template tags (`DTOUtils.CreateCard` never copies them); use Core's `EffectiveCardTags`. [`src/BazaarPlusPlus.Core/Cards/EffectiveCardTags.cs`]
- Harmony postfixes on `async Task` game methods run at the first `await` suspension — bind pre-state in a **prefix**.
- Programmatic `Button.onClick` can no-op behind `AllowInteraction`; verify the resulting game-state transition.
- `ISetting<T>` has no change event (`PublicizeAll` makes `ConfigEntry<T>.SettingChanged` ambiguous); invalidate config caches by raw-value compare.
- Portrait providers intentionally negative-cache transient load exceptions until restart.
- Call `AssetLoader` via `NativeAssetLoaderInvocation` (`Global` for process-static caches, `Current` for per-scene loads).
- Copy native `BazaarButtonController` at rest (`DefaultImage`, `_originalSprite`, both in `TheBazaarRuntime.dll`).

## Build and test traps

- Register source-shadow scenario capsules in `BppScenarioRunnerProjects` and run via `ScenarioRunner.Tests`. [`Directory.Build.props`]
- Architecture-test file sweeps must start at `src/` and `tests/` (avoid `.claude/worktrees/`).

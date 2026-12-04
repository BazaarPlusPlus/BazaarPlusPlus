# BazaarPlusPlus — Durable Memory

Silent runtime and build traps that code and compiler checks cannot show.

## Runtime traps

- MessagePack DTOs in Unity/Mono must keep their whole serialized graph `public`.
- Key entities by template GUID; package cards are `EHiddenTag.Package` via `PackageIdentity.IsPackage` — never display name or `ArtKey`. [`src/BazaarPlusPlus/GameInterop/Cards/PackageIdentity.cs`]
- Bump `RunLogSchema.LocalDatabaseSchemaVersion` only for column changes, never data repairs; retired indexes or changed triggers need an explicit `DROP`. [`src/BazaarPlusPlus.Storage/RunLog/RunLogSchema.cs`]
- `runs.player_account_id` writes via queue: active Runs may read NULL; only completed/abandoned Runs drain first. [`src/BazaarPlusPlus.Storage/RunLog/Replication/QueuedRunLogStore.cs`]
- Categorized degradation events must include the category field in `storm: ["reason_code", ...]`. [`src/BazaarPlusPlus.Core/Logging/BppLogPipeline.cs`]
- Anchor mod file writes on `BepInEx.Paths.GameRootPath` or `<GameRoot>/BazaarPlusPlusV6/` — never `Application.dataPath` (breaks macOS `.app` `codesign`). [`src/BazaarPlusPlus/Host/BepInExPathProvider.cs`]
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
- Some `*.Tests` directories have no `.csproj` and are absorbed via wildcards in `PureBehavior.Tests` / `RuntimeIntegration.Tests`.

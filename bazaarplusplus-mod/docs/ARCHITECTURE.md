# BazaarPlusPlus Architecture

How the plugin is assembled: startup and teardown order, the layer and assembly boundaries, the seams features share, and where runtime data lives. Per-feature detail is under [architecture/](architecture/); this file holds only what spans features.

Terms are defined in [../GLOSSARY.md](../GLOSSARY.md); why a boundary is where it is, in [adr/](adr/).

## Runtime Shape

`DesktopHostRuntime.Start()` (`src/BazaarPlusPlus/Host/DesktopHostRuntime.cs`; BepInEx's `Plugin` runs it) resolves the build channel (`GameBuildProbe`), creates `DesktopComposition`, installs static facades like `BppLog`, `BppPatchHost`, localization, settings dock rows, supporters, and hotkeys, applies Harmony patches per class, starts feature modules, builds the owner-scoped Mod API session and BazaarDB-link client, then mounts Unity components.

Composition is manual; there is no DI container. `CoreComposition` owns the host-independent half: event bus, settings, run context, `IBppServices`, and feature start/stop through `BppFeatureRegistry` (`src/BazaarPlusPlus.Core/Runtime/CoreComposition.cs`). `DesktopComposition` binds the host's paths, Mono probes, and resolved `GameBuildInfo` into it, then wires feature modules, Unity components through `BppMountableRegistry`, and in-game settings rows through `SettingsDockEntryRegistry` (`src/BazaarPlusPlus/DesktopComposition.cs`). Simple components mount through `ComponentMount<T>`; a bespoke mount exists only where a feature owns additional dependencies or object lifecycles, and `CombatReplayRuntime` is the bootstrap exception because other modules need it before mountables run.

Three ordering facts are load-bearing; each fails silently when reordered:

- **Patches apply per class** via `CreateClassProcessor(type).Patch()`, never `PatchAll()`. One broken game target (a game update, a PTR branch) then degrades only its own feature instead of aborting the whole plugin.
- **Teardown unmounts Unity components, disposes the composition (stopping pure features in reverse registration order), and only then destroys `CombatReplayRuntime`.** That lets Run Logging settle a deferred completion while replay persistence state is still readable.
- **The run-log database is released only after every writer is gone.** Microsoft.Data.Sqlite pools connections, so without an explicit release the native handle, the `-wal`/`-shm` files, and an uncheckpointed WAL all survive the process, and the installer would have to recover the database rather than read it. `SqliteShutdown.ReleaseRunLogDatabase` clears the pool, truncates the WAL, and clears again (`src/BazaarPlusPlus.Storage/Sqlite/SqliteShutdown.cs`). Static teardown then releases native font handles, scopes, and cloned font assets through `NativeGameTypography.Reset()`.

## Game Build Channel And PTR Isolation

`GameBuildInfoResolver` classifies the running client as Online, Ptr, or Unknown from the bundleVersion `-ptr` token plus a corroborating `TheBazaar.Config.ServerOption` type probe (`src/BazaarPlusPlus.Core/Runtime/GameBuildInfo.cs`). A `-staging` version resolves directly to Ptr: staging lacks ServerOption, so its absence cannot establish a production client. Reusing the persisted Ptr category also excludes staging runs after switching back to Online.

Disagreement resolves to **Ptr**, and the asymmetry is the whole reason. Classifying a PTR client as Online silently pollutes the production dataset and cannot be undone, while classifying an Online client as Ptr only pauses its uploads. The channel is injected into the composition, stamped onto recorded runs by `RunLoggingModule`, and `BundleSealCoordinator` excludes PTR runs before a bundle can enter the outbox.

Newer-only combat events and enum members stay behind runtime adapters in `GameInterop/CombatSimulation`, so a Production build lacking them skips only the optional metrics. Premise tests live in `tests/RuntimeIntegration.Tests/GamePremiseCompatibilityTests.cs`.

## Assemblies And Boundaries

Each host ships five BPP assemblies. Dependencies run host → Core → {Storage, ModApi}; shared assemblies carry distinct dependency classes (ADR-0012).

| Assembly | Contents |
|---|---|
| `BazaarPlusPlus.dll` (desktop) / `BazaarPlusPlus.Android.dll` (Android) | game integration, patches, resources, `DesktopComposition` / `AndroidComposition`; Android compiles the Mobile UI, `src/BazaarPlusPlus.Mobile/` |
| `BazaarPlusPlus.Core.dll` | the shared core every host references (directories below) |
| `BazaarPlusPlus.ModApi.dll` | HTTP client, routes, DTOs, MessagePack/gzip helpers for the mod backend |
| `BazaarPlusPlus.Storage.dll` | SQLite schema, repositories, path interfaces, local persistence models |
| `BazaarPlusPlus.Updater.dll` | the loader-stage [self-update](architecture/self-update.md) swap (ADR-0014) |

No shared project references a game, Unity, or loader assembly, so the compiler keeps them host-free; `CoreAssemblyBoundaryTests` checks both Core targets. Shared projects build `netstandard2.1` (desktop; the game's libraries) and `net10.0` (CoreCLR; packages pinned to the game's versions, ADR-0013). Core and ModApi expose `public` APIs; `InternalsVisibleTo` names only tests.

| Core directory | Owns |
|---|---|
| `Cards/`, `Combat/`, `Config/`, `Data/`, `Events/`, `GameAuth/`, `GameState/`, `RunContext/`, `Runtime/`, `Ui/` | card facets, item boards, live cards, combat timeline, settings port, Collection sources, event bus, BPP snapshots, pull probes (`IEncounterStateProbe`, `IRunSnapshotProbe`; consumers never read game globals), run context, `CoreComposition`, touch layout rules |
| `Logging/` | the `BppLog` facade and pipeline, the `IBppLogSink` port, operational health tracking |
| `Localization/` | localization resolution, language and Chinese-mode helpers |
| `Infrastructure/` | Release Manifest client, self-update staging, remote embedded catalogs, portrait composition, atomic and file-backed writes, async load cache, plugin version |
| `Game/` | host-free feature parts in each feature's namespace; game-typed parts stay in the host, behind a Core port if Core calls them |

Core namespaces: `BazaarPlusPlus.Core.*`, `.Infrastructure`, `.Localization`, `.Game.*`.

Inside the desktop host assembly:

| Directory | Owns |
|---|---|
| `Host/` | BepInEx implementations of host ports (settings store, log sink, Data Root path provider) and the Unity mountables |
| `GameInterop/` | adapters over game, Unity, or publicized runtime surfaces |
| `Game/` | feature workflows, UI, user-facing policy, filtering, the upload pump, storage use |
| `Patches/` | Harmony patches, reaching services through `BppPatchHost` rather than constructor injection |
| `Infrastructure/` | UI tokens, `DesktopKit/`, stable panel text |

The main project targets `netstandard2.1`, uses C# 12, and publicizes game assemblies, so `internal` game members are accessible. Remote seed data is declared in `RemoteEmbeddedData.targets` and delegates transport to `build/RemoteEmbeddedDataFetcher`; `BppVersion` in `Directory.Build.props` reads the workspace-root `VERSION`. The shared Payload Inventory generates the MSBuild copy items; production assembly versions are checked from compiled metadata. `just release::prepare <platform>` runs isolated preparation through the [product release coordinator](../../docs/release.md).

Architecture tests ratchet dependency boundaries, shared ownership, and test/build safety contracts over compiled assemblies (`tests/Architecture.Tests/`, ADR-0009). Composition behavior is tested in `tests/CompositionRuntime.Tests/`, compiled by `RuntimeIntegration.Tests`: feature start/stop is fault-isolated, while `BppMountableRegistry.MountAll` deliberately is not.

## Shared Seams

Each is consumed by two or more features; re-implementing one inside a feature is the failure this section prevents.

| Seam | Owner | Consumers |
|---|---|---|
| Overlay panel lifecycle | Core `Game/OverlayPanels/`, host adapters | Collection, History, LiveBuild |
| Native asset loading compatibility | `GameInterop/AssetLoading/` | Card preview, portraits, replay warmers |
| Native card preview | `GameInterop/CardPreview/` | Collection, combat recap |
| Native tooltip suppression | `GameInterop/Tooltips/NativeTooltipSuppression` | replay recording, end-of-run capture |
| Item board planning / native boards | Core `Cards/ItemBoards/`; host `GameInterop/` | History, LiveBuild |
| Day tier resolution | `GameInterop/DayTiers/` | Collection's Day gate, Encounter Preview |
| Hero portraits | `GameInterop/HeroPortraits/` | History, LiveBuild, ghost rows |
| Text rendering | `GameInterop/Fonts/NativeGameTypography` | every BPP surface |
| Remote embedded catalogs | `Infrastructure/RemoteEmbeddedCatalog/` | voice lines, ten-win builds, supporters |
| Atomic payload files | `Infrastructure/` `FileBackedPayloadStore<T>` | combat replay, ghost payloads |
| Deduped async loads | `Infrastructure/` `AsyncLoadCache<TKey,TValue>` | hero and encounter portrait providers |
| Active scene name | `GameInterop/Scenes/ActiveSceneNameCache.cs` | Collection dock button, replay recording button |

`RemoteEmbeddedCatalog<T>` owns cache → embedded → remote loading with feature-supplied freshness: single-flight warm and refresh, per-caller cancellation over shared flights, typed outcomes, atomic cache writes, retry re-arming, monotonic publication, and generation-guarded disposal. A queued cold-start refresh takes ownership atomically when its refresh flight begins, so cancelling the originating warm flight before that handoff prevents the remote operation. Feature observers are serialized against disposal on a separate gate, so `TryGet` never waits for feature-side logging or index rebuilds.

Operational logging is written at the call site: `BppLog.*Event(new BppLogEvent(scope, "dotted.snake.id", storm: [...]), ("name", value, policy)...)`, with the scope taken from the closed `BppLogFeatureScope` set and the id under that scope's prefix. Each line renders as `[BPP][<Scope>] event=<id> name=value ...` in call order; a field's `Short` or `Hash` policy shortens or hashes it at render time, and an attached exception renders as `exception_type=` plus the escaped `exception=` text. `BppLogPipeline` writes a warning once per storm key per window and summarizes the repeats; an error with a storm key merges on its correlation fields and exception type. Debug events compile out of Release (`src/BazaarPlusPlus.Core/Logging/`).

## Data And File Locations

The Data Root sits inside a Steam install, beside a Tempo build, or beside MelonLoader on [Android](architecture/android-host.md). Storage and runtime caches derive their paths from it.

The V6 database uses `user_version` 2. `EnsureInitialized` upgrades version 1 in a single transaction by adding nullable `player_peak_rating` and `final_player_peak_rating` columns. Existing runs retain their ratings and have no recorded peak. Fresh databases start at 2. The mod still rejects V5 databases. Every instant is a Unix-millisecond `*_at_ms` integer; `RunPayloadComposer` copies them unchanged into the V6 Run segment. Beyond run facts, events, battles, snapshots, screenshots, and replay-video metadata it holds `bundle_seal_jobs` and a non-FK `bundle_outbox`; ghost rows carry remote bundle identity, presigned URL and expiry, and replay state (`src/BazaarPlusPlus.Storage/RunLog/RunLogSchema.cs`).

## Event Flow

An in-memory event bus decouples the feature modules registered at startup (`src/BazaarPlusPlus/DesktopComposition.cs` — the `Register` call order is the authoritative roster).

`RunLoggingModule` (Core) is the feature-owned event intake; hosts supply its ports. `Start` creates its replicated/queued store chain and session manager only after composition construction succeeds, subscribes once to run lifecycle, run initialization, PvP, and replay-drained events, then links a matching `PVPCombat` battle to its run. Battles attach to the stable active or deferred run id before the event append and checkpoint. Interrupted runs stay resumable; normal completion owns an active, cancellable deadline for replay persistence and a Ranked Run's rank refresh; `Stop` is a quiescence barrier that forces any deferred completion before unsubscribing and disposing the store. No Run Logging `MonoBehaviour` is mounted. Every time it writes comes from the module's one injected clock, which it hands to `RunLogRecordMapper` and `RunLogSessionManager`. `tests/RunLoggingPipeline.Tests` is its end-to-end anchor: it drives the real bus, queue, and SQLite stores from an empty database and fails unless the schema dump and per-step rows match `src/BazaarPlusPlus.Storage/history-database-v6.schema.sql` (the schema file the installer's tests load) and `tests/RunLoggingPipeline.Tests/fixtures/history-database-v6.rows.json` byte for byte. Regenerate them only with `BPP_UPDATE_GOLDENS=1` and review the diff (`HistoryDatabaseArtifacts`).

PvP battle evidence comes from Core's PvP Battle Capture Window (`PvpBattleCaptureWindow`, [capture](architecture/capture.md)); each host supplies an `IPvpBattleReads` adapter and owns persistence.

## Per-feature detail

Each feature doc ends with its own Gotchas.

| To work on | Read |
|---|---|
| Collection filtering, sorting, the source catalog, grid virtualization | [architecture/collection.md](architecture/collection.md) |
| Opening or closing an overlay panel, HistoryPanel, LiveBuildPanel, item boards | [architecture/panels.md](architecture/panels.md) |
| Encounter Preview, native card previews, tooltip presentation | [architecture/previews.md](architecture/previews.md) |
| Combat replay, video recording, screenshots, bundle sealing, uploads, ghost battles | [architecture/capture.md](architecture/capture.md) |
| Desktop native build freshness, local promotion, and signing | [architecture/native-artifacts.md](architecture/native-artifacts.md) |
| Hotkey bindings and settings dock rows | [architecture/input-and-settings.md](architecture/input-and-settings.md) |
| Fonts, localization, voice subtitles, supporter attribution | [architecture/text.md](architecture/text.md) |
| Android Host; the Mobile UI's tree and host adapters | [architecture/android-host.md](architecture/android-host.md); [Mobile UI](architecture/mobile-ui.md) |
| The V6 bundle wire format | [contracts/run-payload-v6.md](contracts/run-payload-v6.md) |

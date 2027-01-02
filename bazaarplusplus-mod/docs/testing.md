# Test projects

How a test project reaches the code it tests. `scripts/test.ts` owns the lanes (`just mod::test`, `just mod::test-core`), and `tests/Architecture.Tests/BuildAndContracts/TestProjectRegistryTests.cs` holds every project to a registry that runs it.

## Choose a feature directory

- Put Managed-free features in `tests/Core.Tests/` and Desktop Host features in `tests/RuntimeIntegration.Tests/`. Both assemblies run serially because tests replace process-wide log sinks and localization. `tests/Shared/FeatureTestIsolation.cs` flushes pending logs and restores the neutral locale after each case.
- `tests/Core.Net10.Tests/` compiles the same codec, ModApi, Storage and run logging cases as the desktop lane against the package-bound outputs (ADR-0013). Keep the shared cases in the desktop feature directories or `tests/BundleV6Codec.Tests/`.
- A Managed-free project sets `BppRequiresManagedPath=false` and gives Core, Storage and ModApi explicit `SetTargetFramework="TargetFramework=net10.0"` references, including transitive dependencies. The Android host uses the Interop Snapshot and runs only in the Core lane.
- `tests/AndroidHost.Tests/` loads the compiled Android host and calls its own types, never a linked copy of a host source. Interop enums are plain CLR enums, so host code that never calls into the IL2CPP runtime runs in a test process. A test constructs no interop object and invokes no `Il2Cpp*` method; code that does, such as `AndroidReplayMessages.Serialize` or the board captures, is verified on a device. The project copies beside itself only the interop assemblies its tests load; a test that needs another adds that one file.
- `tests/Shared/fixtures/pvp-card-enums.json` is the one table of card enum values both hosts write. `AndroidHost.Tests` holds the interop enums to it and `BundlePipeline.Tests` the Mono enums, so a game update that renumbers an enum on one platform fails a test instead of shipping different numbers in the Run segment.
- Use the public surface of Core. Reach an `internal` type through the `InternalsVisibleTo` list in `src/BazaarPlusPlus.Core/Properties/AssemblyAttributes.cs`; do not make the type public for a test.
- **Link sources with `Compile Include` only** for a Desktop Host file that does not compile without the game assemblies, or for a compile-time stub that replaces a real type (`BppLog`, the internal Updater types that Core also compiles). A project that references Core never also links a Core source (ADR-0012).
- **A test of the desktop binding** (the `netstandard2.1` output bound to the game's files) names no target framework on its reference. The goldens in ADR-0013 run that way.
- One capsule check becomes one `[Fact]` with the same call, so the defaults the check relied on stay under test. A case table becomes `[Theory]` rows that pass only the case name and look the row up, so each row reports on its own (`tests/Core.Tests/BundleSealConvergence/BundleSealFailurePolicyTests.cs`). A sequence over one mutable object stays one test.
- Name the test namespace apart from the Core types under test: `ReleaseManifestClient.Tests` would hide the `ReleaseManifestClient` class.

# AGENTS.md

Read `docs/architecture.md` before changing module boundaries. Keep game facts in `game/game.json`, engine pins in `toolchain.lock.json`, and mod features in the mod project. The iOS host consumes a prebuilt mod through `--mod-dir`.

Keep the shell scene unchanged since Unity derives engine registrations from it. Discard incidental Unity export changes to the source project. Changes to Mono patches require rebuilding host-aot, simulator-aot and device. Never reuse patch numbers.

[TestFlight](README.md#侧载与-testflight) pins `CFBundleShortVersionString` to `6.8.0` and derives `CFBundleVersion` as `<gameBuild>.<modCode>[.<revision>]`.

Run `just ios::check` and `just ios::test`. Verify packaging by building and launching the simulator, then run `just ios::audit-device` after a device build. With the mod installed, check for plugin.initialization.succeeded and no plugin.patches.degraded. Keep game content, signing configuration and logs local.

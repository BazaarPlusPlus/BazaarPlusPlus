---
name: game-adapt
description: Adapt BazaarPlusPlus to a new Steam (online/staging/ptr) or Android game build — fetch or capture snapshots, diagnose breakages in decompiled assemblies, fix both hosts, sync Game Message Schema, and verify.
disable-model-invocation: true
argument-hint: [channel or platform, e.g. staging | online | android]
---

# Adapt to a game update

Ground every adaptation in the locked game assemblies and local decompiled source, fix desktop and Android symmetrically where shared seams moved, and stop only when the compatibility and core suites are green.

`docs/development.md` ([游戏程序集](../../../docs/development.md#游戏程序集)) owns Snapshot Lock rules; `bazaarplusplus-mod/docs/MEMORY.md` owns silent runtime traps. Read both before changing patches or interop code.

## 1. Acquire the target snapshot

Pick the branch that matches the incoming game update:

- **Snapshot Lock already updated (PR or `master`):** fetch the locked snapshot.
  - Desktop: `just with-config release just mod::fetch macos <online|staging|ptr>` (Windows host: `windows`).
  - Android: `just with-config release just mod::fetch android <publisher|play>`.
- **Desktop snapshot not yet captured:** check `just mod::steam-stale <channel>`, capture with `just mod::steam-capture <platform> <channel>` (or `just mod::snapshot` against a mounted Steam branch), then upload with `just mod::publish <platform> <channel>`. Keep Snapshot Lock updates in a lock-only PR per [ADR 0004](../../../docs/adr/0004-snapshot-lock.md).
- **Android Play APK update:** pull `base.apk` and split APKs from a device (`adb shell pm path com.tempogames.thebazaar`), upload via `just with-config release bun release/snapshots/game-libs.ts upload-apks --apk ...`, and dispatch `android-apk-watch.yml` with `-f play_apks=<sha256-list>` ([Android 发布顺序](../../../docs/release.md#android-发布顺序)).

In a linked worktree, symlink `bazaarplusplus-mod/game-libs` to the main checkout before running `fetch`, `decompile`, or `matrix`.

Done when the target snapshot directory prints cleanly and `just mod::lock-check` passes.

## 2. Decompile and locate the breakage

1. Run the compile gate against the target channel to collect exact errors:
   - Desktop channels: `just with-config release just mod::matrix <channel>` (or `just mod::matrix staging ptr`).
   - Android sources: `BppAndroidSource=publisher just mod::android-build` and `BppAndroidSource=play just mod::android-build`.
2. Decompile the target game assemblies so root causes are verified against actual game code, never guessed:
   ```bash
   just mod::decompile <online|staging|ptr>
   ```
   Pass specific DLL names after the channel (or `all`) when the changed symbol lives outside `Assembly-CSharp`.
3. Diff changed signatures, fields, prefab hierarchies, and async/task shapes against the affected `Patches/` and `GameInterop/` adapters. Check [bazaarplusplus-mod/docs/MEMORY.md](../../../bazaarplusplus-mod/docs/MEMORY.md) and the relevant file under `bazaarplusplus-mod/docs/architecture/` for known traps.

Done when every compile error and broken runtime premise is traced to a concrete symbol in the decompiled build.

## 3. Implement dual-host and schema-safe fixes

- **Keep multi-channel compatibility:** when adapting for `staging` or `ptr` while `online` still ships the older API, isolate the branch behind a runtime adapter so `online`, `staging`, and `ptr` all compile and run cleanly (see [Game Build Channel And PTR Isolation](../../../bazaarplusplus-mod/docs/ARCHITECTURE.md#game-build-channel-and-ptr-isolation)).
- **Check the mirror host:** if the changed game API or UI seam is also used by `BazaarPlusPlus.Android` or `BazaarPlusPlus.Mobile`, inspect and update both hosts together (or confirm Android's interop snapshot is unaffected).
- **Add compatibility tests:** encode new game-premise assumptions in `bazaarplusplus-mod/tests/RuntimeIntegration.Tests/` or `AndroidHost.Tests/`, and extract pure decision logic into Core where practical, or test it in `RuntimeIntegration.Tests/PureBehavior/`.
- **Sync `Game Message Schema` when network messages changed:** run `just runs::message-schema`, inspect the diff in `packages/runs/`, and run `just runs::check runs::test`. Keep Snapshot Lock PRs lock-only; merge schema updates in the adaptation PR.

Done when every changed seam has a test covering the new game premise and no untracked `artifacts/` or `decompiled/` files are staged.

## 4. Verify all affected lanes

Run the full relevant loop and fix any red step before finishing:

1. Desktop check & tests:
   ```bash
   just verify mod::check mod::test
   ```
2. Multi-channel desktop compatibility:
   ```bash
   just with-config release just mod::matrix staging ptr
   ```
3. Android build & Core/Host tests (required whenever `Core`, `Storage`, `ModApi`, `Android`, or `Mobile` changed):
   ```bash
   BppAndroidSource=publisher just verify mod::android-build mod::test-core
   BppAndroidSource=play just verify mod::android-build mod::test-core
   ```
4. If `packages/runs/` changed: `just runs::check runs::test`.
5. If any doc or `MEMORY.md` trap was added or retired: `just commands-check`.
6. iOS, when `online` changed: the iOS host runs the same `BazaarPlusPlus.dll` on the Mac game's assemblies, and no lane above covers it. On an Apple Silicon Mac set up per [首次构建](../../../bazaarplusplus-ios/README.md#首次构建), run `just ios::check`, `just ios::test` and a full `just ios::build simulator --mod-dir <dir>` ([替换模组](../../../bazaarplusplus-ios/README.md#替换模组)), then launch it: the log has `plugin.initialization.succeeded` and no `plugin.patches.degraded`. Only then update `testedGameVersion` in `bazaarplusplus-ios/game/game.json`. Without such a Mac, report iOS as not verified.

Done when every command above that applies exits 0 on the final HEAD (and no `artifacts/` files are tracked). Report the channels/sources verified, any skipped preview channel or iOS check with reason, and whether a follow-up `VERSION` release is needed.

---
name: release-ship
description: Run a Product Release end to end — bump VERSION, sync projections, trigger and verify CI builds and Mainland Mirrors, promote to R2, and hand off to /qq-announce.
disable-model-invocation: true
argument-hint: [version and platforms, e.g. 6.7.0 desktop | 6.7.0 android]
---

# Ship a Product Release

Follow the exact release sequence in [docs/release.md](../../../docs/release.md#发布顺序). Do not skip verification gates or advance live manifests (`promote`) without explicit user confirmation.

`docs/release.md` is the single source of truth for invariants, R2 object keys, secret tables, and recovery rules. Check `bun release/cli.ts --help` for exact flags.

## 1. Confirm scope and preconditions

Ask or confirm with the user before mutating anything:
- Target `VERSION` (semver) and platforms (`both` desktop lockstep `macos` + `windows`, single desktop platform, and/or `android`).
- Whether `VERSION` is already bumped and merged on `master`, or needs a release PR first.
- Check secrets readiness:
  ```bash
  just secrets-check
  ```
  Every required secret/variable for the chosen platforms must exist on both local and GitHub before dispatching CI builds.

Done when version, platform set, and secret readiness are confirmed.

## 2. Bump VERSION and pass pre-release checks (if not yet on `master`)

1. Update root `VERSION`, sync projections (`just release::sync`, `just release::check`, `just commands-check`), and run the platform pre-release verification required by [发布顺序](../../../docs/release.md#发布顺序) (or [Android 发布顺序](../../../docs/release.md#android-发布顺序)).
2. Confirm the `VERSION` PR passes the full cloud `CI / Checks` workflow, then wait for the user to merge it to `master`.

Done when `master` holds the target `VERSION` with green `CI / Checks`.

## 3. Build, upload, and mirror Candidate Builds

See [GitHub Actions 发版](../../../docs/release.md#github-actions-发版) and [发布顺序](../../../docs/release.md#发布顺序) for dispatch, native-recorder changes and single-platform recovery.

- Windows uses `.github/workflows/release.yml` by default. Pushing `v<VERSION>` builds Windows only. Manual dispatch defaults to Windows with `gh workflow run release.yml --ref master -f version=<VERSION>`.
- On a local Mac, run `just release::prepare macos`, `just release::build macos`, `just release::upload macos` and `just release::mirror macos` in order. Opt into hosted macOS with `-f platform=macos` or `-f platform=both` for both desktop platforms.
- Dispatch Android explicitly with `-f platform=android`.
- For iOS uploads and versioning, follow [侧载与 TestFlight](../../../bazaarplusplus-ios/README.md#侧载与-testflight).
- Wait for the platform build job(s) and `mainland-mirror` to finish green.

Done when every target platform has an uploaded Candidate Build and a recorded Mainland Mirror for the target `VERSION`.

## 4. Verify Candidate Builds before promotion

Run read-only mirror verification (`just release::verify-mirror --platform <macos|windows|android>`) for every target platform. If any platform is `missing-or-different`, stop and repair the mirror before proceeding.

Done when every target platform reports `verified` (or the user explicitly approves `--without-mainland-mirror`).

## 5. Promote (requires explicit user confirmation)

Show the user the exact version, platforms, commit SHA(s), and mirror check summary, and wait for their explicit yes. Once confirmed, run `just release::promote` (or `--platform <macos|windows|android>`) from a clean checkout at the target `VERSION` per [发布顺序](../../../docs/release.md#发布顺序) and [按平台发布](../../../docs/release.md#按平台发布).

Done when `promote` exits 0 and prints the updated Platform Release Manifest(s).

## 6. Post-promote live verification and announcement handoff

1. Run `just release::verify-mirror --latest` and spot-check all three live CDN manifest paths so stale cache or mod-manifest drift is caught immediately:
   - `https://cdn.bazaarplusplus.com/installer/latest.json`
   - `https://cdn.bazaarplusplus.com/installer/latest/<platformKey>.json`
   - `https://cdn.bazaarplusplus.com/installer/latest/mod/<platformKey>.json`
   Confirm served `version`, `gitCommit`, and download URLs match the promoted release.
2. Hand off to `/qq-announce` (`.agents/skills/qq-announce/SKILL.md`) for QQ group release notes and installer uploads (dry run → test group → release groups).

Done when `verify-mirror --latest` passes, live CDN manifests match the promoted version, and the user is ready for `/qq-announce`.

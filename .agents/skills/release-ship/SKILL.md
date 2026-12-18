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

1. Update root `VERSION`, then project it across all toolchain files and README badges:
   ```bash
   just release::sync
   just release::check
   just commands-check
   ```
2. Verify the release commit cleanly before opening/merging the release PR:
   - Desktop: fetch online snapshot (`just with-config release just mod::fetch macos online`), run `just verify mod::check mod::test mod::test-performance` and `just with-config release just mod::matrix staging ptr`.
   - Android: fetch both sources (`publisher` and `play`), run `BppAndroidSource=publisher just verify mod::android-build mod::test-core` and `BppAndroidSource=play just mod::android-build`.
   - Confirm the `VERSION` PR passes the full cloud `CI / Checks` workflow (changing `VERSION` forces every lane on member PRs).
3. Wait for the user to merge the release PR to `master`.

Done when `master` holds the target `VERSION` with green `CI / Checks`.

## 3. Build, upload, and mirror Candidate Builds

Prefer `.github/workflows/release.yml` over local builds ([GitHub Actions 发版](../../../docs/release.md#github-actions-发版)):

- **Desktop (`both`, `macos`, or `windows`):** push tag `v<VERSION>` (builds both desktop platforms) or dispatch:
  ```bash
  gh workflow run release.yml --ref master -f version=<VERSION> -f platform=<both|macos|windows>
  ```
- **Android:** always dispatch explicitly (tag push builds desktop only):
  ```bash
  gh workflow run release.yml --ref master -f version=<VERSION> -f platform=android
  ```
- Wait for both the platform build job(s) and the `mainland-mirror` job to finish green.
- If a native-recorder input rebuild fails with a `native-recorder-inputs-<platform>` diff artifact, apply the patch, commit it, and re-run that platform (no version bump needed before promotion).
- If one desktop platform succeeded and the other failed (so `mainland-mirror` skipped), mirror the succeeded platform manually on the matching commit (`just release::mirror <platform> --build <sha>`) and re-run only the failed platform.

Done when every target platform has an uploaded Candidate Build and a recorded Mainland Mirror for the target `VERSION`.

## 4. Verify Candidate Builds before promotion

Before running `promote`, run read-only verification on the uploaded candidates and mirrors:

```bash
just release::verify-mirror --platform macos
just release::verify-mirror --platform windows
# For Android:
just release::verify-mirror --platform android
```

Review the output (every target platform should report `verified` with matching size and sha256). If any platform is `missing-or-different`, stop and repair the mirror before proceeding.

Done when every target platform's mirror check is `verified` (or the user explicitly approves `--without-mainland-mirror`).

## 5. Promote (requires explicit user confirmation)

Show the user the exact version, platforms, commit SHA(s), and mirror check summary, and wait for their explicit yes. Once confirmed, run from a clean checkout at the target `VERSION`:

- Both desktop platforms (lockstep, advances `latest.json`):
  ```bash
  just release::promote
  ```
- Single desktop platform:
  ```bash
  just release::promote --platform <macos|windows>
  ```
- Android (never advances `latest.json`):
  ```bash
  just release::promote --platform android
  ```

If `promote` fails midway, re-run the identical command; `promoted.json` locks the chosen candidate and resumes idempotently.

Done when `promote` exits 0 and prints the updated Platform Release Manifest(s) (and `latest.json` when lockstep).

## 6. Post-promote live verification and announcement handoff

1. Re-verify the published manifests and Mainland Mirrors from the public CDN (no credentials):
   ```bash
   just release::verify-mirror --latest
   ```
2. Spot-check the live CDN endpoints so stale cache or manifest drift is caught immediately:
   - `https://cdn.bazaarplusplus.com/installer/latest.json`
   - `https://cdn.bazaarplusplus.com/installer/latest/<platformKey>.json`
   - `https://cdn.bazaarplusplus.com/installer/latest/mod/<platformKey>.json`
   Confirm the served version, `gitCommit`, and download URLs match the promoted release.
3. Hand off to `/qq-announce` (`.agents/skills/qq-announce/SKILL.md`) for QQ group release notes and installer uploads (dry run → test group → release groups).

Done when `verify-mirror --latest` passes, live CDN manifests match the promoted version, and the user is ready for `/qq-announce`.

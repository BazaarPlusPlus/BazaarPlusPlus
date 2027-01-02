---
name: release-ship
description: Run a Product Release end to end — bump VERSION, write the release notes, build and verify candidates and Mainland Mirrors, promote to R2, publish the notes, and hand off to /qq-announce.
disable-model-invocation: true
argument-hint: [version and platforms, e.g. 7.0.0 desktop | 6.9.8 android]
---

# Ship a Product Release

Follow the exact release sequence in [docs/release.md](../../../docs/release.md#发布顺序). Do not skip verification gates, and do not change anything live (`promote`, `publish-announcements --upload`) without explicit user confirmation.

`docs/release.md` is the single source of truth for invariants, R2 object keys, and recovery rules; `release/github-secrets.json` lists every secret. Check `bun release/cli.ts --help` for exact flags.

## 1. Confirm scope and preconditions

Ask or confirm with the user before mutating anything:
- Target `VERSION` (semver) and platforms (`both` desktop lockstep `macos` + `windows`, single desktop platform, and/or `android`).
- The release branch: `master`, or a maintenance branch such as `6.x`. Compare `git show origin/<branch>:VERSION` with the target; a version older than `master`'s ships from its maintenance branch. Every `<branch>` below is this one, and every `just release::*` build, upload, mirror and promote command runs in a checkout of it. Only the notes live on `master`.
- Each platform's live version in `https://cdn.bazaarplusplus.com/installer/latest/<platformKey>.json` (`windows-x86_64`, `darwin-aarch64`, `android-aarch64`) is not newer than the target. A platform only moves forward.
- Whether `VERSION` is already bumped and merged on `<branch>`, or needs a release PR first.
- Check secrets readiness:
  ```bash
  just secrets-check
  ```
  Every required secret/variable for the chosen platforms must exist on both local and GitHub before dispatching CI builds.

Done when version, platform set, release branch, and secret readiness are confirmed.

## 2. Bump VERSION, pass pre-release checks, and write the notes

1. If `<branch>` does not hold the target yet: update root `VERSION`, sync projections (`just release::sync`, `just release::check`, `just commands-check`), and run the platform pre-release verification required by [发布顺序](../../../docs/release.md#发布顺序) (or [Android 发布顺序](../../../docs/release.md#android-发布顺序)). Confirm the `VERSION` PR passes the full cloud `CI / Checks` workflow, then wait for the user to merge it to `<branch>`.
2. Write the release entry in `release/announcements.json` per [Release notes](#release-notes), preview it with `just release::publish-announcements`, and show the user the Chinese and English text.
3. Once they approve the wording, open it as its own PR to `master` and leave it unmerged: a merged entry goes public with the next upload, even before its version is promoted ([更新公告](../../../docs/release.md#更新公告)).

Done when `<branch>` holds the target `VERSION` with green `CI / Checks`, and the approved notes wait in an open PR.

## 3. Build, upload, and mirror Candidate Builds

See [GitHub Actions 发版](../../../docs/release.md#github-actions-发版) and [发布顺序](../../../docs/release.md#发布顺序) for dispatch, native-recorder changes and single-platform recovery.

- Windows uses `.github/workflows/release.yml` by default. Pushing `v<VERSION>` builds Windows only. Manual dispatch defaults to Windows with `gh workflow run release.yml --ref <branch> -f version=<VERSION>`.
- On a local Mac, run `just release::prepare macos`, `just release::build macos`, `just release::upload macos` and `just release::mirror macos` in order. Opt into hosted macOS with `-f platform=macos` or `-f platform=both` for both desktop platforms.
- Dispatch Android explicitly with `-f platform=android`.
- For iOS uploads and versioning, follow [侧载与 TestFlight](../../../bazaarplusplus-ios/README.md#侧载与-testflight).
- Wait for the platform build job(s) and `mainland-mirror` to finish green.

Done when every target platform has an uploaded Candidate Build and a recorded Mainland Mirror for the target `VERSION`.

## 4. Verify Candidate Builds before promotion

Run read-only mirror verification (`just release::verify-mirror --platform <macos|windows|android>`) for every target platform. If any platform is `missing-or-different`, stop and repair the mirror before proceeding.

Done when every target platform reports `verified` (or the user explicitly approves `--without-mainland-mirror`).

## 5. Promote (requires explicit user confirmation)

Show the user the exact version, platforms, commit SHA(s), and mirror check summary, and wait for their explicit yes. Once confirmed, promote from a clean checkout at the target `VERSION` per [发布顺序](../../../docs/release.md#发布顺序) and [按平台发布](../../../docs/release.md#按平台发布):

- Windows and macOS together: `just release::promote`.
- One desktop platform: `just release::promote --platform <macos|windows>`.
- Android, always on its own: `just release::promote --platform android`.

Done when each `promote` exits 0 and prints the updated Platform Release Manifest(s).

## 6. Verify the live manifests

Run `just release::verify-mirror --latest`, then check these under `https://cdn.bazaarplusplus.com/installer/` so stale cache or mod-manifest drift is caught immediately:

- `latest/<platformKey>.json` and `latest/mod/<platformKey>.json` for every promoted platform: `version`, `gitCommit` and download URLs match the promoted release.
- `latest.json`: names the target version only once Windows and macOS are both at it, with `gitCommits` by platform when their commits differ. After an Android-only promotion, or while the other desktop platform is behind, it must be unchanged.

Done when `verify-mirror --latest` passes and every manifest above is as described.

## 7. Publish the notes and hand off

1. Set the entry's `publishedAt` to the promotion date, `platforms` to the platforms now at this version, and `updatedAt` to the current UTC time. Wait for the user to merge the notes PR to `master`.
2. On an up-to-date `master` checkout, run `just release::publish-announcements` and confirm every version in `releases` is live on the platforms it lists. On the user's yes, run it again with `--upload`.
3. Fetch `https://cdn.bazaarplusplus.com/installer/latest/announcements.json` and confirm it equals the local file.
4. Hand off to `/qq-announce`, which the user starts. It sends the same notes and the installers to the QQ groups.

When another platform reaches this version later, add it to `platforms` and repeat this step.

Done when the live feed equals `release/announcements.json` on `master` and the user is ready for `/qq-announce`.

## Release notes

Each entry needs `zh` and `en` for the headline and every item. Copy the shape of an existing entry.

- **User-written bullets:** preserve the Chinese wording. Only place and sort the items, and translate them for `en`. Ask if a category is unclear. Do not add, merge or rewrite anything. Use the supplied headline or leave `headline` out.
- **Agent-drafted notes from commits, PRs or changes:** write concise Chinese about what players can see, use or feel. Omit dependency bumps, refactors, tests, CI, loader versions and architecture jargon. Only claim outcomes supported by the changes.
  - At most 7 items, each one sentence of at most 30 Chinese characters. A small patch may have a single item; never pad.
  - Keep `headline` to one sentence of at most 35 characters, or leave it out.
- Group items under `added`, `fixed` and `improved`. Leave out empty groups.
- For an item that concerns only some platforms, set its `platforms` and do not write a prefix; QQ adds `桌面：`, `安卓：` or `iOS：` itself. An item's `platforms` must be a subset of the entry's.

工程描述 → 玩家公告

- 升级加载器并裁剪冗余 interop，包体由 66 MB 降至 51 MB → `android`：安装包减小 15 MB
- 采用 ASTC 分级、图集去重、关闭移动端 SSAO 并扩充核心 AOT → `ios`：高天数战斗减少闪退与掉帧
- 增量复用本地卡图与附魔缓存，热更无需重解包全部 Unity 资源 → 游戏小更新后，安装器生成卡图更快

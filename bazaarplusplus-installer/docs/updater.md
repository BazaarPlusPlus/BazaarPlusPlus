# Updater

## State Machine

- `runCheck` in `src/features/about/updater.ts` returns Browser Preview state outside Tauri, an available update with its native handle, or current-version state.
- `UpdaterSnapshot` and `createUpdaterMachine` in the same module make checking, availability, download, install, restart readiness, restart, and failure mutually exclusive. Only download carries progress. The plugin reports every downloaded chunk; `Started` and the end of the download publish at once, and chunk progress publishes at most once per `PROGRESS_PUBLISH_INTERVAL_MS`, because each publish re-renders the Shell.
- The native `Update` handle returned by `check` remains alive until `downloadAndInstall`; retry obtains a fresh handle after one is consumed.
- `updaterProblemFromError` in `src/features/about/updaterProblems.ts` converts native errors into stable operation/version parameters plus optional diagnostics. Localized recovery copy is derived separately.

## Presentation

`getUpdaterUiContract` in `src/features/about/updaterPresentation.ts` derives modal priority, dismissal, title, and action from the machine snapshot. Decisions and recovery are dismissible; download, install, and restart work are blocked because the native API exposes no cancellation contract. `ShellUpdateModal` in `src/layouts/ShellUpdateModal.tsx` is the single modal presentation.

Under the zh locale, the modal may also offer the mainland-China mirror page published in the Platform Release Manifest as `downloads[platform].mainlandUrl`. `runCheck` in `src/features/about/updater.ts` reads it from the update's `rawJson`, the manifest the updater already fetched from the endpoints in `src-tauri/tauri.conf.json`, which `checkProductProjections` in workspace `../release/projections.ts` keeps equal to `UPDATER_ENDPOINTS` in workspace `../release/downloads.ts` ([endpoint order and fallback](../../docs/release.md#按平台发布)), through `decodeMainlandDownloadUrl` in workspace `../release/downloads.ts`, choosing the platform with the same `isWindows` host detection the machine injects; a manifest that publishes no address, or a non-https one, offers no link. `offersMainlandMirror` in `getUpdaterUiContract` decides when: for an available update, while its download runs, and after a failed download or install. It is not offered during install or restart, after a restart failure, or after a check failure, where no version is known. Automatic installation remains the primary path: the mirror is a fallback for mainland networks, never the default and never a second release authority.

## Installer And Mod Updates

This updater replaces the installer, and with it the bundled Payload. The mod updates only its own Managed Payload (mod ADR-0014), and Repair keeps a newer one ([ADR-0009](adr/0009-repair-keeps-self-updated-managed-payload.md)), so a release whose non-managed files or history database schema changed requires the updated installer on desktop. Users can obtain it through this updater or download the complete installer manually. Every desktop release includes both a complete installer containing that version’s Payload and a Managed Payload zip. The installer and mod use separate update endpoints published from the same release record; the installer neither checks nor downloads the mod independently. Root [ADR 0001](../../docs/adr/0001-product-release-promotion.md) records the endpoint split.

Updater endpoint, public key, artifact creation, and runtime permissions are configured in `src-tauri/tauri.conf.json` and `src-tauri/capabilities/default.json`; those environment files remain authoritative for their literal values.

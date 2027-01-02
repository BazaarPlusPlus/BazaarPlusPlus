# Legacy Data Roots

## Context

In 6.x the current Data Root is `BazaarPlusPlusV6/` ([root ADR 0006](../../../docs/adr/0006-v6-data-root.md)). In 7.0.0 it changes to `BazaarPlusPlusV7/` ([root ADR 0027](../../../docs/adr/0027-v7-cutover.md)). `BazaarPlusPlusV6/` joins `BazaarPlusPlus/`, `BazaarPlusPlusV4/`, and `BazaarPlusPlusV5/` as a Legacy Root. The mod imports V6 history once at first startup. The installer has no role in that import.

Resetting BazaarPlusPlus data is destructive but distinct from uninstalling the mod. `BundleOutbox/` and the `bundle_outbox` table are the mod's durable upload queue.

Installers 6.0.0 to 6.1.x imported V5 history once as History-Only Runs, sometimes by hard link. 6.2.0 removed the import; the runs it wrote stay History-Only.

## Decision

- Reset, History, cleanup, and the OBS overlay read and write only the current Data Root (`BAZAAR_DATA_DIRECTORY`). History also reads card titles, read-only, from the game's own data cache ([ADR-0010](0010-card-titles-from-the-game-data-cache.md)). Reset never touches a Legacy Root. Uninstall preserves every Data Root.
- Legacy Roots are user-owned. The installer lists those present in the selected game directory with their size, and deletes one only after the user confirms that root. Deletion runs in the native backend through the same path as Reset and returns a typed result. Nothing deletes a Legacy Root automatically.
- Reset availability comes from install state, requires an acknowledged confirmation, blocks dismissal while native work runs, and returns a typed result with the refreshed install state.
- Every destructive data operation (Reset, BepInEx reset, Legacy Root deletion) refuses while the game is running, using a fail-closed check. A check that cannot tell is a refusal.
- `BundleOutbox/` and `bundle_outbox` remain mod-owned: cleanup may read upload status but never deletes outbox files or rows.

## Rejected Alternatives

- Extend Reset to Legacy Roots. Reset targets current data; widening it silently deletes user-owned history.
- Keep Reset always enabled. Availability must reflect the detected target and current operation gates.
- Let installer cleanup reclaim the bundle outbox. That duplicates the mod's queue lifecycle and can remove upload inputs while the mod still owns their retry or retention state.
- Delete from the frontend, or return generic success text. Native code owns running-game refusal and filesystem effects, and callers need removed, empty, blocked, and partial-failure states kept distinct.

## Consequences

Legacy Roots stay on disk until the user removes them. Files the removed V5 import placed by hard link or clone can still be shared with a Legacy Root, so its listed size is only an upper bound on what deleting it reclaims, and the UI does not promise a figure. Outbox retention changes belong to the mod. Current Reset and Legacy Root behavior is specified in [Install And Reset](../install-reset.md) and [History And Storage](../history-storage.md).

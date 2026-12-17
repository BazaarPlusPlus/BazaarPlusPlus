# Tempo Launcher Handoff

## Context

Players can install *The Bazaar* through Steam or through the official Tempo Launcher. An earlier installer supported Tempo by capturing the process the launcher started. That path was later removed, and the installer supported Steam only.

Tempo Launcher 1.0.19 starts the game through its own Play action and manages authentication. When it downloads a game update, it replaces the build folder and restores the bootstrap and BepInEx, but nothing else. On macOS it opens the selected Unity application bundle with the arguments for the player's session. It looks for `TheBazaar.app` and otherwise guesses from the first child directory; once BepInEx is present, that guess selects BepInEx.

## Decision

- Support Tempo installations on Windows and Apple Silicon beside Steam. To launch a Tempo copy, the installer opens Tempo Launcher and the player clicks Play there.
- Install the platform Payload in the selected build folder. On macOS the build folder owns BepInEx and the actual bundle owns the native recorder; the archive's bundle-relative entries resolve at installation time, so Steam and Tempo consume the same macOS Payload.
- Keep the Data Root in the Tempo library beside the build, so a launcher redownload preserves history and staged updates. Install and Repair move a build-local Data Root there.
- Readiness includes the native recorder and, on macOS, the signed trampoline, because a redownload can restore BepInEx while it replaces the game files.
- On macOS, use the in-bundle trampoline from [ADR-0002](0002-macos-launch-trampoline.md). Create a relative `TheBazaar.app` link to the original `TheBazaar_ARM64.app` so the launcher finds the game. Repair verifies the link; uninstall removes it when the official bundle is the only remaining directory. Steam launch options belong to the Steam installation only.

## Rejected Alternatives

- Capture the process Tempo starts, with temporary Payload removal, backup recovery, cancellation, and platform-specific relaunch. This was the earlier path. It was large and fragile relative to its user segment, and its lifecycle was the maintenance burden, so repairing only its fragile parts does not help.
- Stay Steam-only. Tempo users stay outside the product, although the launcher's own Play action and BepInEx restore make a handoff cheap.
- Detect Tempo but block launch. That keeps a half-supported installation path.
- Keep the Data Root inside the build folder. A launcher update replaces the folder and loses history and staged updates.
- On macOS, rely on the launcher's directory guess. With BepInEx present, it selects the wrong directory.

## Consequences

Tempo support depends on launcher behavior observed at 1.0.19: the Play action, the BepInEx restore, and the bundle-name lookup. A launcher change can require a new decision. A game update can remove the native recorder or the macOS bootstrap, and the Install page then offers Repair. Current mechanics are specified in [Install And Reset](../install-reset.md#desktop-launch).

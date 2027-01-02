# ADR-0029: Check runtime integrity before high-trust operations

Status: Accepted

## Context

Extra plugins and runtime patches can pollute uploaded runs. A release version alone cannot tell us whether the installed files match the release or which code has patched the game.

## Decision

Hosts collect evidence. Core evaluates a snapshot and returns a versioned report. Phase 1 uses three probes.

- L1 compares loaded plugin IDs and the plugin directory inventory with host allowlists.
- L3 audits Harmony patch owners against the host allowlist.
- L5 uses Option A for the [managed payload](0014-managed-payload-self-update.md). Check the installed manifest version and each listed file's SHA-256. Verify a sibling `.minisig` when present. Existing installs may lack it, so absence alone is acceptable and the report records whether verification succeeded. Android also requires a normal LaunchRecord for this process and release. On iOS the host distinguishes a signed release bundle from a development build.

Run L1, L3 and L5 once after startup. Immediately before sealing a bundle or evaluating `HighTrustGate`, repeat L1 and L3 with a budget under 1 ms. Merge the result with startup evidence. A clean rescan cannot clear earlier findings.

Foreign code, invalid payloads and untrusted launch records take precedence over development builds. Development builds take precedence over missing or mismatched manifests and probe failures. Only a clean report passes enforcement. Start in `HighTrustGateMode.Shadow`, allowing operations while recording which would be blocked. Keep Shadow as the default until production confirms a 0% false-positive rate on Desktop, Android and iOS.

## Consequences

The Updater preserves the installed manifest’s `.minisig` during a swap. Before repacking on macOS, the installer verifies the signatures of manifest-sealed Mach-O files and leaves their bytes intact. An unsigned manifest establishes local consistency only. Reports carry at most 16 deduplicated findings. Hosts provide only reason codes and basename, plugin GUID or Harmony owner tokens. Never collect local directory paths, OS usernames or machine IDs. Compact headers omit details.

This protects data quality against casual mods. A determined attacker can patch IL or send HTTP directly, so a client report can never serve as standalone cryptographic proof. Privileged writes still require official account verification and server-side validation.

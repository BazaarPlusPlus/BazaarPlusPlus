# Bundle V6 binary contract

All integer fields in the fixed prefix are unsigned, big-endian values. Offsets in the manifest are measured from the first byte after the manifest.

| Offset | Bytes | Field | Value |
|---:|---:|---|---|
| 0 | 8 | magic | ASCII `BPPBNDL6` |
| 8 | 4 | bundle version | `6` as u32 big-endian |
| 12 | 4 | manifest length | UTF-8 JSON byte length as u32 big-endian |

The manifest is followed immediately by exactly one Run segment and zero or one Screenshot segment. The Run has offset `0`. When present, the Screenshot offset equals the Run length. No gaps, overlap, or undeclared trailing bytes are allowed.

The manifest fields and bounds are defined by [`manifest.schema.json`](./manifest.schema.json). Unknown fields are ignored. Duplicate `battle_id` values within one manifest make the Bundle invalid. `Content-Digest` covers the complete prefix, manifest, and segments; each segment digest is the lowercase SHA-256 hex value of that segment alone. Uploads use the media type `application/x-bpp-bundle-v6`.

The optional manifest strings `bundler_version` and `platform` identify the bundler version and platform of the host that sealed the Bundle. Either field may be omitted or set to null.

The mod copies final Run facts into `run.projection.run`. Each field is optional and nullable. The final player’s `prestige` is the same value as RunFacts slot 16. Earlier bundlers may omit it or write an empty object.

As of Patch 21, `final_player_rating` and `final_player_rating_delta` report the hero’s live rating and its change for this Run. `final_player_peak_rating` reports the account’s highest rating across all heroes this season as of the end of the Run. Older bundles can omit the peak.

Every time in a V6 Bundle is a Unix millisecond integer. The manifest carries `created_at_ms`, `recorded_at_ms`, and `captured_at_ms`, `bundle_version: 6`, `run_format_version: 6`, and the Run media type `application/x-bpp-run-v6`. The Run segment is defined by [`run-payload-v6.md`](../../../bazaarplusplus-mod/docs/contracts/run-payload-v6.md).

A V6 reader rejects every other Bundle version (`unsupported_bundle_version` or `invalid_prefix`).

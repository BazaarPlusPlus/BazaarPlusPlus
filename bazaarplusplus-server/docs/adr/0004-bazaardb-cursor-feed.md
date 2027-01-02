# ADR 0004: BazaarDB reads a stateless cursor feed

Status: Accepted
Date: 2026-10-11

## Decision

The server keeps no delivery state for BazaarDB. `GET /bazaardb/bundles` is `GET /bundles` filtered to `has_screenshot = 1`: the same fixed availability window, settle lag, 8-day lookback, keyset order, and `next_after` cursor, authenticated with the BazaarDB service token. Both routes share one collection module, parameterized by feed. The partial index `idx_bundles_screenshot_available` serves the filtered feed, so Run-only Bundles cost no reads.

The upload receipt says nothing about BazaarDB; whether a Bundle appears in the feed follows from its Screenshot bit alone.

## Rejected alternative

A claim/lease/settle queue needs per-Bundle delivery rows, attempt receipts, retry backoff, and claim-time recovery of expired work, all to duplicate state the one consumer can keep as a cursor.

## Consequences

- BazaarDB owns its cursor, retries, and deduplication by `bundle_id`. The server cannot report what BazaarDB accepted or failed.
- A consumer that stops for more than 8 days loses Bundles beyond R2 retention; the route answers `410 window_expired` rather than serving expired objects.

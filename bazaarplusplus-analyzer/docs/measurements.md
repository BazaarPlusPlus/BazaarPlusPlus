# Analyzer operational measurements

Why the collection defaults and resource limits are what they are. Measured in
August 2026 on Apple Silicon against the production Bundle Server; observations
of that workload, not guarantees. Current figures are in each Run Report.

## Collection defaults

A busy Source Hour held roughly 2,400 Bundles. Collection is latency-bound:
going from 4 to 8 concurrent downloads approximately halved its time, and 64
produced no server-side pushback with the HTTP keepalive pool sized to match.
Hence 64 download workers, a 128-Bundle lookahead, and a 21,600-second run
budget.

## Resource limits

| Limit | Observed |
| --- | --- |
| 1 GiB hourly ingest | 0.65 GiB for the whole process on a busy hour of 734,544 rows, flushed in 50,000-row Arrow batches |
| 8 GiB build | Below 1 GiB RSS and about four seconds for five Source Days with 2.79 million Battles |

Busy hours produce 17–22 MiB of Parquet, dominated by Battle Cards. Eight sealed
Source Days, the local retention boundary
([Recovery invariants](architecture.md#recovery-invariants)), take an estimated
3.2 GiB.

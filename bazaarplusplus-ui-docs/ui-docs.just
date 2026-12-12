set shell := ["bash", "-euo", "pipefail", "-c"]
set positional-arguments

check:
    bun run typecheck
    bun run lint
    bun run format:check
    bun run build

test:
    bun run test
    bun run e2e

dev:
    bun run dev

build:
    bun run build

# Refresh the Run and Card Catalog demo snapshots. Optionally pass a local v4 export.
refresh-demo catalog='':
    bun tools/export-run-demo.ts
    bun --conditions=@bpp/source tools/pin-card-art.ts "$1"

fmt:
    bun run format

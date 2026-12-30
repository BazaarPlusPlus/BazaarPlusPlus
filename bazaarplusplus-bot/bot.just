set shell := ["bash", "-euo", "pipefail", "-c"]
set positional-arguments

# Check the Bot's types, lint and formatting.
check:
    bun run check

# Exercise the Bot with local Workers and D1.
test:
    bun run test

# Bundle both Workers locally without deploying.
build:
    bun run build

# Refresh shared credentials and run both Workers locally.
dev:
    bun ../scripts/workspace.ts run bot -- bun run dev

# Render the report images from one player's real Bundles; never sends a QQ message.
preview *args:
    bun test/preview.ts "$@" | bun ../scripts/qqbot/render-preview.ts

# List QQ groups recorded by the Bot in remote D1 and compare with scripts/qqbot/groups.json.
groups:
    bun ../scripts/workspace.ts run qqbot -- bun ../scripts/qqbot/list-groups.ts

# Format Bot sources.
fmt:
    bun run format

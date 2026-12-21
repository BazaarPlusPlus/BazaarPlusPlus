set shell := ["bash", "-euo", "pipefail", "-c"]
set positional-arguments
set working-directory := '..'

check:
    bun governance/check.ts

test:
    bun run test --project tooling governance/

probe *args:
    bun governance/probe.ts "$@"

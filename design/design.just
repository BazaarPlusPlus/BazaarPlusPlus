set shell := ["bash", "-euo", "pipefail", "-c"]
set positional-arguments
set working-directory := '..'

# Project tokens and brand assets into the UI kit, mod, Android App, installer and server.
build:
    bun design/build.ts

# Draw the Desktop Kit's plate PNGs into the mod from design/components/InGameKit/art/material.png.
kit-art:
    bun design/kit-art.ts

# Export the desktop app icon as the Android App's adaptive launcher icon (mipmap-*/ic_launcher_*).
launcher-icon:
    bun design/launcher-icon.ts

# Check committed token projections, brand assets, launcher icon and Desktop Kit plates.
check:
    bun design/build.ts --check
    bun design/launcher-icon.ts --check
    bun design/kit-art.ts --check

# Exercise the design generators in isolation.
test:
    bun run test --project tooling design/

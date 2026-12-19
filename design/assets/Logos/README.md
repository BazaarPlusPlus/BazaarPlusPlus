The BazaarPlusPlus marks. The brand mark is a flat chevron over a gem: two shapes on a 32-unit grid with 45° edges, the same silhouette as the app icon and the macOS menu-bar mark, flattened for UI sizes.

- `bpp-mark.svg`: the brand mark for dark grounds. The chevron is `text-1` (#edebe7) and the gem `accent` (#ee8e1f). Use it in the title bar (20px) and larger on the Install status panel. The site header uses `bazaarplusplus-site/public/bazaarplusplus-icon.webp`.
- `bpp-mark-on-light.svg`: the same mark with the chevron in `bg-selected` (#2c2a27) ink, for light grounds.
- `bpp-mark-favicon.svg`: the brand mark as a browser-tab icon. Its chevron follows the browser's colour scheme: `bg-selected` ink on light, `text-1` on dark. The UI documentation site uses it.
- `bpp-mark-mono-white.svg`: a single white ink (#ffffff) for the macOS menu bar and other one-colour places. It is invisible on light grounds.
- `app-icon.png` is the 1024px desktop icon master. `just design::launcher-icon` uses it to draw the Android App's adaptive icon. The installer bundles its own native icon files.

Kept where the products ship them, not in this folder:

- `bazaarplusplus-site/public/bazaarplusplus-icon.webp`: the app icon (silver chevron, amber "++" gem and BAZAAR++ plate on a dark squircle, 256px), as shipped by the site.
- `bazaarplusplus-site/public/favicon.webp`: the site's browser-tab icon (128px).
- `bazaarplusplus-installer/src-tauri/icons/tray-macos.svg`: the shipped macOS menu-bar mark, a single white ink. `bpp-mark-mono-white.svg` is its flat successor.

## Use

- Give the mark clear space of at least a quarter of its width. Never add a radius, bevel, gradient, glow or outline, and never recolour the gem away from `accent`.
- If an image is unavailable, set "BazaarPlusPlus" in `body-strong`.
- These marks and icons are reserved brand assets excluded from the repository's MIT code license; see [`TRADEMARKS.md`](../../../TRADEMARKS.md).

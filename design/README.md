The BazaarPlusPlus installer and bazaarplusplus.com share one visual language: a modern desktop tool finished to the standard of Linear, Steam and the Discord client. The brand keeps only the BazaarPlusPlus mark, a chevron over a gem; its single accent is the amber of that gem. Everything else is warm near-black, 1px lines and system type.

Scope: the installer app, the website, and the start screen of the Android App (the **Android App** section), plus the colours the mod draws in game (the **In game** section). The OBS stream overlay keeps its own older look and does not use this system.

## Principles

- **One dark theme.** It is used before and after games, often at night. The ground is a warm near-black (`bg-canvas`) and the system does not follow the OS into a light theme.
- **Hierarchy comes from fills, not shadows.** `bg-canvas` → `bg-sidebar` → `bg-panel` → `bg-hover` → `bg-selected` step up in lightness, and panels add only a 1px `line`. `shadow-float` is reserved for floating layers: dialogs, menus, popovers and toasts.
- **No decorative effects.** UI chrome uses no gradients, frosted glass, glows, text shadows or vignettes. These made the old installer feel heavy.
- **Amber is emphasis only.** Use `accent` for the primary button, the selected rail icon, key numbers, links and the focus ring. `success`, `warning` and `danger` only carry status and never decorate.
- **Let the layout do the explaining.** Grouping, alignment and order carry meaning, so text does not have to. Give each thing one label and no secondary line that restates it: no subtitle under a clear title, no hint under a clear field, no description under a self-explanatory row.
- **Everything sits on a shared line.** Each element shares an edge, a centre line or a baseline with its neighbour. Nothing is placed by eye.
- **A status is "dot + word".** Colour is the third signal and never carries meaning alone (see Badge).
- **One implementation per component, one value per decision.** The installer and the site share one spec for each component. Every size, gap, radius and colour comes from a token scale; if a value is not on a scale, it is wrong.

## Content fundamentals

The full standard is the **Voice and writing** section: voice, glossary, capitalisation, punctuation, message patterns and number formats. In short:

- **Chinese first, one language per screen.** Every string ships in `zh` and `en`, key for key. Only proper nouns (The Bazaar, BazaarPlusPlus, BepInEx, Steam, OBS) stay in English inside Chinese. The language toggle names the other language: "EN" / "中文".
- **One word per thing.** 战绩 / History, 对局 / run, 回放 / replay, 本地数据 / local data, 游戏目录 / game directory, 插件 / plugin. Never a synonym.
- **Plain, calm and exact.** Buttons are a verb plus an object (选择游戏目录 / Choose game directory). Progress is "正在…" / "-ing…". A failure says what failed and what to do next. No exclamation marks, no emoji, no slang.
- **Sentence case in English, everywhere,** and never ALL CAPS. Never put an uppercase "eyebrow" label above a heading.
- **Say less.** One label per thing. Add a second line only when the first cannot stand alone; a row titled 本地数据 needs a 删除 button, not a description and a 删除本地数据 button.
- **Say what happens and what is kept.** A destructive confirmation names its target, says what it deletes and what survives, and asks for an explicit acknowledgement.

## Colour

- Put page ground on `bg-canvas`. Put the title bar and icon rail on `bg-sidebar`, and content groups on `bg-panel` framed by `line`.
- Give rows, menu items, rail items and ghost buttons `bg-hover` on hover. The selected rail item, the selected segmented option and the fill of floating layers use `bg-selected`.
- Set primary text in `text-1`, secondary text in `text-2`, and meta, keys and hints in `text-3`. All three hold 4.5:1 on every fill from `bg-canvas` to `bg-selected`, so a row keeps its text colours on hover and selection.
- Use `accent` on `on-accent` labels for the one primary action per view. Tinted emphasis is `accent` text on an `accent-subtle` fill; a selected outline is `accent-line`.
- Every tinted fill is its hue at 14% (`-subtle`) and every tinted border is its hue at 32% (`-line`). A status fill pairs with its own text and border: `success` on `success-subtle` with `success-line`, `warning` on `warning-subtle` with `warning-line`, and `danger-text` on `danger-subtle` with `danger-line`. Keep `danger` itself for icons and dots; as small text on its own tint it falls under 4.5:1.
- Run-outcome pills use `tier-bronze`, `tier-silver`, `accent` (gold), `tier-diamond`, `text-2` (misfortune) and `success` (an active run). Each pill is the tier colour as text on a 14% tint of itself.
- Hero colours (`hero-stelle` … `hero-dragons`, `hero-unknown`) are only for dots and chart series. Several are too dark to stand alone on the chip fill, so a dot always sits beside the hero's code or name in `text-1`.
- Never write a colour literal in a component. Reference the namespaced token: `var(--bpp-accent)`, or Tailwind's additive `bpp-*` utilities (`bg-bpp-panel`, `text-bpp-text-2`, `border-bpp-line`, `rounded-bpp-control`, `text-bpp-body`, `bg-bpp-accent/10`). `just ui::check` rejects hardcoded colour literals, unprefixed root classes, and `*: initial` resets in `packages/ui/styles/`.

## Typography

- Use system UI faces only (`--bpp-font-ui`): -apple-system, Segoe UI Variable Text and the PingFang / Microsoft YaHei / Noto Sans SC fallbacks for Chinese. **Fonts are never loaded from a CDN**, so the app renders on mainland networks. On Windows the installer can download Noto Sans SC in the background and moves it to the front of the stack once it is ready.
- One scale serves the installer and the site: five sizes (13, 14, 15, 18, 24) and two working weights (500, 600) over 400. Text is sized for reading Chinese comfortably at desktop distance: nothing in the product is smaller than 13px, and all running text is 15px.

| Style | Size / line / weight | Use |
|---|---|---|
| `display` | 24 / 1.3 / 600, −0.01em | One page title per page |
| `title` | 18 / 1.4 / 600 | Dialog titles, StatusPanel titles, site section headings |
| `body` | 15 / 1.6 / 400 | All running text, in the installer and on the site |
| `body-medium` | 15 / 1.6 / 500 | Buttons, row and menu titles |
| `body-strong` | 15 / 1.6 / 600 | Panel titles, the product name, primary button label |
| `small` | 14 / 1.5 / 500 | Badges, field and section labels, sm buttons |
| `caption` | 14 / 1.5 / 400 | Descriptions, hints, meta |
| `micro` | 13 / 1.2 / 500 | Rail labels only |
| `code`, `code-small` | 14 and 13, mono | Paths, ports, diagnostics |

- Each style's size is the CSS variable `--bpp-type-<style>` (`font-size: var(--bpp-type-caption)`). `just ui::check` rejects px font sizes, hardcoded colour literals, undefined or unprefixed `var()` references, and unprefixed root classes in `packages/ui/styles/{primitives,game}.css`, as well as `*: initial` resets in `packages/ui/styles/theme.css`.
- Use `--bpp-font-mono` only for paths, addresses, ports and diagnostics that must be checked character by character. Inline `.bpp-mono` is 0.94em.
- Set numbers in tables and stats with tabular figures (`.bpp-tnum`).
- The root stays at 16px so Tailwind's rem scale is standard.

## Spacing, size and radius

- Spacing is a 4px scale (`space-4`, `space-8`, `space-12`, `space-16`, `space-24`) with two half steps (`space-2`, `space-6`) for the insides of controls. Every padding and gap is on it.
- Use `space-6` from an icon to its label, `space-8` between sibling controls, `space-12` inside banners, toasts, notes and rows, and `space-16` inside panels and dialogs and between page sections. The page padding is `space-24` (40px at the foot), and the main column is at most `content-max` (1080px).
- There are two control heights: `control-md` (36px) and `control-sm` (30px). Every button, input, select, title-bar control and close button is one of them. Labels are `badge-height` (24px).
- There are three icon sizes: `icon-sm` (14px) in small controls and badges, `icon-md` (16px) in buttons, banners, toasts and menus, and `icon-lg` (22px) in the rail and StatusPanel marks.
- Radius follows nesting: `r-inner` (4px) inside a control, `r-control` (6px) for anything you click or type into, `r-panel` (8px) for containers, `r-dialog` (12px) for dialogs, and `r-pill` for every 22px label.

## Alignment

- **Edges.** A container has one content edge, its padding: 16px in panels, dialogs and rows, and 12px in banners and toasts. Everything inside starts there, including body text under a dialog header with an icon. A label outside a container (a section title) aligns with the container's outer edge.
- **Start alignment.** Text and controls are start-aligned. Only StatusPanel centres its content.
- **One row height.** Every list row is `row-height` (52px) with its content centred, whether it holds a badge, a 30px button or a value. Rows in neighbouring panels line up.
- **Controls in a line share a centre.** A 24px badge, a 30px button and a line of text in one row are centred on each other. Composite controls are exact multiples: the segmented control is `control-md` (36px) holding `control-sm` (30px) segments.
- **The first line.** When an icon or an action sits beside text that may wrap, it aligns with the first line, not the block. Banners and toasts make their first line `control-sm` high, so icon, text and action share one centre line. A checkbox centres on its label's line.
- **Baselines.** Text of different sizes side by side shares a baseline: a page title and its meta, a product name and its version.
- **Optical edges.** An icon-only ghost button has no visible box, so at a container's edge it pulls out by its inset (8px). Its glyph then lines up with the text and boxed controls on that edge: the dialog close ×, a row's trailing folder button, a toast's close, a back button before a page title.
- **Columns.** Numbers in a column are right-aligned and tabular. Key-value grids share one key column width (148px) across a page.

## Layout

- **Installer shell:** a `titlebar-height` (44px) title bar, a `rail-width` (72px) icon rail and a scrolling main column.
  - On macOS the title bar is the window's overlay title bar. It leaves 78px for the traffic lights (14px in full screen) and the whole bar is a drag region except its controls.
  - On Windows the window is frameless, with in-app window controls on the right (46px wide; close hovers `window-close` with white).
- The rail lists the pages Install, History, Stream and About, with Support and the language toggle at its foot. Each item is a 22px icon over a 13px `micro` label, and the active item is `bg-selected` with an `accent` icon.
- **Site:** a sticky header with the app icon, primary navigation and a language toggle over centred content, built from the same tokens through the generated additive Tailwind bridge (`packages/ui/styles/theme.css`), which the installer and UI docs import too.

## Elevation and borders

- Panels have a 1px `line` border and no shadow. Buttons and floating layers have a 1px `line-strong` border. Inputs and selects have a 1px `line-control` border, because their outline is the only thing that shows the field (3:1 on `bg-canvas` and `bg-panel`).
- Floating layers (menus, popovers, toasts) use `bg-selected` with `line-strong` and `shadow-float`. A dialog card is `bg-panel` + `line-strong` + `shadow-float` + `r-dialog` over the `backdrop` token, with no blur.

## Motion

- Use `--bpp-ease` (cubic-bezier(0.2, 0, 0, 1)) with `--bpp-t-fast` (100ms) for hover, press and colour changes, and `--bpp-t-base` (160ms) for anything entering: routes, dialogs, menus, toasts.
- Route changes are instant, and new content fades in from 0.55 opacity over `--bpp-t-base`. Dialogs and menus enter with opacity plus a scale from 0.98, and toasts slide 4px.
- Busy is always the Loader2 spinner (0.8s linear), and a busy badge dot pulses (1.2s). There are no progress bars, except the Android App launcher's download progress (see **Android App**).
- Respect `prefers-reduced-motion`: interface animations and transitions collapse to 1ms. Animated game art displays a still frame.

## States and focus

- Show focus as `:focus-visible` with a 2px solid `accent` outline at 2px offset (6.9:1 on `bg-panel`). Inputs instead turn their border `accent` with a 3px `accent-subtle` halo.
- Disabled controls, inputs included, drop to 0.45 opacity. A busy button shows a spinner in place of its icon and keeps the width of its wider label.
- Text selection is `accent-line` with `text-1` text.

## Iconography

- Icons are **Lucide**: `lucide-react` in the installer's pages, and hand-copied Lucide paths in the component library's `packages/ui/src/icons.tsx` (the glyphs its components draw) and the site's `icons.tsx` (the rest; see the Icons group). They are drawn as strokes on a 24px grid at stroke 2, with round caps and joins, in `currentColor`.
- Sizes are `icon-sm`, `icon-md` and `icon-lg` (14, 16 and 22px). Nothing else.
- Idle icons are `text-2`. The active rail icon is `accent`, and status icons take their status colour.
- Status icons are Info, TriangleAlert, CircleX and CheckCircle2 in banners; Loader2 for busy; and Inbox / Compass / Alert for empty, not-found and error StatusPanels.
- No emoji and no illustrated icons. The only marks are the brand mark and the app icon (see Logos).

## Logos

- The **brand mark** is a chevron over a gem: flat, two shapes on a 32-unit grid with 45° edges. The chevron is `text-1` and the gem is `accent`. It is the same silhouette as the app icon and the macOS menu-bar mark, flattened for UI sizes.
  - `bpp-mark.svg` is for dark grounds. Use it at 20px beside "BazaarPlusPlus" in `body-strong` in the title bar and larger on the Install status panel. The site header uses its existing `public/bazaarplusplus-icon.webp` app icon beside the product name.
  - `bpp-mark-on-light.svg` swaps the chevron to `bg-selected` ink for light grounds such as documents and store pages.
  - `bpp-mark-mono-white.svg` is a single white ink for the menu bar and other one-colour places.
  - Give the mark clear space of at least a quarter of its width. Never add a radius, bevel, gradient, glow or outline, and never recolour the gem away from `accent`.
- The **app icon** (`bazaarplusplus-icon.webp`, `app-icon.png`: silver chevron, amber "++" gem and a BAZAAR++ plate on a dark squircle) is the desktop app icon, and the Android App's launcher icon too: `design/assets/Logos/app-icon.png` is the source, and `design/launcher-icon.ts` (`just design::launcher-icon`) turns it into the Android adaptive icon. `favicon.webp` is the site's browser-tab icon.
- If an image is unavailable, set "BazaarPlusPlus" in `body-strong`.

## Game objects on the web

A board preserves the ten sockets and each item’s width. Skills sit below it in capture order. Game objects may use the game’s look. The card frame shows its tier. An enchanted item may animate its recorded material over the art. Tier and enchantment names are available in the card’s accessible name, detail and chips. The product supplies observation labels and computes changes between battles.

## Android App

The Android App is a launcher: one screen that shows the game, its status and the next action. It builds it natively from `components/Launcher/` and the tokens: `just design::build` generates its `res/values/bpp_tokens.xml`.

- **The same visual language, sized for touch.** Same colours, type scale and status rules as the desktop. Every tappable thing has a `touch-target` (48) hit area, and type follows the system text size (`sp`).
- **A native mobile page, not a web page.** The cover art runs full bleed under the status bar; a panel at `r-dialog` rises over its bottom edge with the status, the stats, one source row and the primary pinned at the bottom. One floating More button holds the support actions. No app bar, no footer.
- **Android shapes.** Buttons are `r-pill` with a popup menu and Material dialogs; the source row is `r-touch` (12).
- **Layout follows the window size.** Below `pane-breakpoint` (600) the screen is one column; from it the cover stays on top over two equal panes, so a book-style fold falls in the gutter; only a window wider than tall from `cover-pane-breakpoint` (840) puts the cover in the start half and the content in the end half. Accessibility text sizes keep one column. The launcher is portrait only and the game landscape only; a fold only changes the width.
- **Art without effects.** The cover is Steam store art, bundled in the App from `assets/Covers/`: the library hero (the hunter) on a wide cover, the promotional hero capsule on a portrait one, each cropped around its subject and shown as is: no gradient, scrim, logo overlay or shadow. The logo stays clear of the system's areas, so a camera cutout never covers it.
- **One progress bar.** A download with a known size is the one place the system shows a progress bar (`progress-height`).
- **A newer App is a reminder.** A dialog once per version; it never takes an action away.

## In game

The mod's panels sit inside The Bazaar, so they speak the game's language rather than the installer's. One visual language serves the desktop and the Android host; only the layouts differ, except for the desktop Collection's calm palette below.

- **Native art first.** Fonts, button and frame sprites (`Btn_Rct_*`), trophies, rank badges, cards, boards and portraits are the game's own, borrowed at runtime and never redrawn. BPP draws only what no native sprite covers: grounds, scrims, text colour, gold rules and status colour.
- **Those colours are the `ingame-*` tokens**, generated into `InGameTheme.g.cs` for the Desktop UI (`bazaarplusplus-mod/src/BazaarPlusPlus/Infrastructure/UiTokens/`) and for the Mobile UI the Android host compiles (`bazaarplusplus-mod/src/BazaarPlusPlus.Mobile/Ui/`) by `just design::build`. A panel never writes a colour literal; a fraction of a token goes through `InGameTheme.WithAlpha`.
- **Warm brown ground, parchment ink, gold emphasis.** `ingame-backdrop` → `ingame-panel` → `ingame-dialog` are the grounds; `ingame-ink` and `ingame-ink-muted` the text; `ingame-accent` (the game's gold) is the one emphasis colour, as `accent` is in the installer. Status is `ingame-success`, `ingame-failure`, `ingame-warning` and `ingame-pending`, each one value on both hosts. The desktop Collection is the one exception: it is the panel players use most, so it sits on neutral charcoal (`ingame-neutral-ground`, `-surface`, `-chip`, `-rule`, `-ink`, `-ink-muted`) and selects in cool blue (`ingame-select`, `ingame-select-rule`).
- **Shared values, per-host states.** A native-art button's state tints are `ingame-tint-*`: `ingame-tint-rest` and `ingame-tint-rest-hover` for a resting record row, `ingame-tint-quiet-hover` for an unselected tab, `ingame-tint-pressed` and `ingame-tint-disabled`. Supporter names are `ingame-supporter-1` to `-4`, card qualities on a chip `ingame-tier-bronze` to `ingame-tier-legendary`, and a hero badge outside the hero table is `ingame-hero-none` (no hero) or `ingame-hero-unlisted`, with `ingame-hero-ink-dark` text on a light hero colour. Each host decides which state takes which tint; the desktop alone dims a button that still takes input (`ingame-tint-dimmed-hover`).
- **No literals, checked.** The mod's `InGameUiColourTests` and `MobileUiColourTests` fail on a colour constructed or parsed in a covered panel (ADR-0026 in the mod); `just design::build` generates the same colours as inline hex for Core's supporter rich text in `BPPSupporterAttribution.Colors.g.cs`.
- **Two layouts.** The desktop lays panels out for a mouse (the Desktop UI kit's layout groups, `LiveBuildPanelLayout`, `UiTokens/Sizes.cs`); Android lays them out for touch from `TouchChrome` and `TouchMetrics` (48dp targets, 12sp minimum text, ADR-0018 in the mod). A panel looks the same on both and is arranged for its input; the desktop Collection's palette is the one difference.
- **One kit for desktop controls.** The Desktop UI's buttons, segmented controls, chips, fields, list rows and the day strip come from the Desktop Kit, drawn on BPP's own soft rounded plate art with the game's rule and glyphs. Its sizes are `control-*`, `badge-height`, `space-*` and the `ingame-text-*` type sizes, generated into `InGameSizes.g.cs`. `components/InGameKit/` is its spec; panels move to it one at a time.
- `components/InGamePanel/` previews the panels that have not moved yet.

## Exceptions

- **Live documentation.** Interactive previews and source examples live in `bazaarplusplus-ui-docs/` (published at https://ui.bazaarplusplus.com).
- **Page-specific and shell styles** (installer shell chrome, toast, confirm dialog, History run cards and stats, Run detail, Stream; site `.panel` and `HeroBadge`) stay in each product's stylesheet, on the same tokens.
- **Outside this system:** the OBS stream overlay (`src-tauri/resources/stream/`, with its Cinzel font and hero badge SVGs), the mod's native art (it is the game's), and the third-party WeChat Pay and Xiaohongshu marks under `static/support/`.

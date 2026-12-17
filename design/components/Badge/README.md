The one 24px label pill. It shows a status as dot + word, and an outcome tier or a neutral fact without a dot.

Source: `Badge` in `packages/ui/src/Badge.tsx` (`.bpp-badge*`), which the installer and the site both render, and `RunOutcomeBadge` in `packages/ui/src/game/RunOutcomeBadge.tsx` (`.bpp-outcome`). Both share one geometry: `badge-height`, `r-pill`, 8px padding, `small` text (14px, 500).

## Status: dot + word

- Tones: `ok` (success), `warn` (warning), `bad` (danger-text), `busy` (accent, pulsing dot), `accent` (accent, static) and `neutral` (the default tone: text-2 on bg-hover).
- Each tone is its colour as text on its own `-subtle` fill, and every pairing holds 4.5:1.
- Always say the status in words: 已安装 / Installed, 需要重新安装 / Reinstall required, Checking. Never show a dot or a colour alone.

## Outcome tiers: no dot

- `runOutcomeTier(victories, prestige)` selects the tier of a completed Run. `RunOutcomeBadge` renders the product’s label with `data-tier` for `diamond` (tier-diamond), `gold` (accent), `silver` (tier-silver), `bronze` (tier-bronze) and `misfortune` (text-2). `.bpp-outcome[data-state="active"]` (success) marks a run in progress; `RunOutcomeBadge` does not set it, so the installer sets `data-state` on its own `.bpp-outcome` element.
- The pill is the tier colour as text on a 14% tint of itself, so a new tier only sets `--bpp-outcome-tier`. Write the outcome in words, with numbers in tabular figures.

## Neutral facts

Use the neutral tone with `no-dot` for a version, a season or a count.

## The consumer provides

`tone` (or `data-tier`), `dot`, and the word.

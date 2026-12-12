`HeroBadge` shows a hero's emblem or portrait beside a name and an optional value such as a win rate. The site, installer and UI docs use `@bazaarplusplus/ui/game`. The component and its styles live in `packages/ui/src/game/HeroBadge.tsx` and `packages/ui/styles/game.css`.

- Pass the raw hero key as `heroKey` and the localized name as `name`. The key selects artwork from the Card Catalog and a colour from the generated `hero-*` tokens.
- The default emblem falls back to a dot. A missing portrait uses a placeholder. Unknown heroes use `hero-unknown`.
- The emblem uses `badge-height`. The portrait uses `control-sm`.
- `selected` tints the fill, border and trailing value with the hero colour for a portrait and the accent for an emblem. The name stays in `text-1`.

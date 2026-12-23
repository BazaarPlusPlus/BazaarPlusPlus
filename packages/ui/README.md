# @bazaarplusplus/ui

React 19 + Tailwind CSS v4 UI kit and *The Bazaar* game components for BazaarPlusPlus.

Live previews and token tables: <https://ui.bazaarplusplus.com>

## Install

Install the public npm package alongside React 19:

```bash
bun add @bazaarplusplus/ui react@^19 react-dom@^19
# or: npm install @bazaarplusplus/ui react@^19 react-dom@^19
```

## Styles

All component styles live inside `@layer components` and consume `--bpp-*` CSS custom properties, so host styles and Tailwind utilities never collide with library tokens.

### With Tailwind CSS v4

```css
@import 'tailwindcss';
@import '@bazaarplusplus/ui/tokens.css';
@import '@bazaarplusplus/ui/theme.css';
@import '@bazaarplusplus/ui/styles.css';
```

`@bazaarplusplus/ui/theme.css` is **additive**: it registers `bg-bpp-*`, `text-bpp-*`, `border-bpp-*`, `rounded-bpp-*`, `font-bpp-sans`, `font-bpp-mono`, and typography utilities (`text-bpp-body`, `text-bpp-title`, etc.) without resetting Tailwind's default color or font scales (`bg-white`, `text-black`, `bg-blue-500`, etc. remain intact). A typography utility sets only the font size, not the line height.

Or import only what you use:

- `@bazaarplusplus/ui/tokens.css` — `:root` `--bpp-*` CSS custom properties
- `@bazaarplusplus/ui/theme.css` — additive Tailwind CSS v4 `@theme inline` bridge (`bg-bpp-panel`, `text-bpp-text-1`, `rounded-bpp-panel`, `text-bpp-body`, etc.)
- `@bazaarplusplus/ui/primitives.css` — primitive component classes (`Badge`, `Button`, `Dialog`, `Field`, `FilterPill`, `Input`, `PageHeader`, `SegmentedControl`, `Select`, `StatusBanner`, `StatusPanel`)
- `@bazaarplusplus/ui/game.css` — *The Bazaar* game component classes (imports `primitives.css`)
- `@bazaarplusplus/ui/styles.css` — full stylesheet (`tokens.css` + `game.css`)

### Without Tailwind CSS

```css
@import '@bazaarplusplus/ui/tokens.css';
@import '@bazaarplusplus/ui/styles.css';
```

## Usage

### Primitives (`@bazaarplusplus/ui`)

```tsx
import {
  Badge,
  Button,
  Dialog,
  DialogBody,
  DialogCard,
  DialogFooter,
  Field,
  FilterPill,
  Input,
  PageHeader,
  SegmentedControl,
  Select,
  StatusBanner,
  StatusPanel
} from '@bazaarplusplus/ui';

export function Example() {
  return (
    <div className="bg-bpp-panel text-bpp-text-1 rounded-bpp-panel p-4">
      <PageHeader
        title="Example"
        headingLevel={1}
        meta={<Badge tone="accent">Ready</Badge>}
        action={<Button variant="primary">Continue</Button>}
      />
      <Field label="Search">{(id) => <Input id={id} placeholder="Filter cards…" />}</Field>
      <Select aria-label="Tier" defaultValue="Gold">
        <option value="Gold">Gold</option>
        <option value="Diamond">Diamond</option>
      </Select>
      <FilterPill pressed>Active filter</FilterPill>
    </div>
  );
}
```

### Card Catalog data (`@bazaarplusplus/ui/catalog`)

Use `readCatalogIndex(await response.json())` to read a v4 index without loading React. Missing optional maps are empty and invalid asset references are skipped. `readCatalogExport` checks a local export for demo pinning. `readPublishedCatalog` also requires the release sprites and both Encounter Catalog files.

### Game Components (`@bazaarplusplus/ui/game`)

`@bazaarplusplus/ui/game` is a separate entrypoint so apps that only use primitives never bundle game components or WebGL2 Enchantment FX shaders.

```tsx
import {
  Board,
  CardCatalog,
  CardDetail,
  CardTile,
  canonicalHeroId,
  createCardCatalogClient,
  DecisionReplay,
  HEROES,
  heroName,
  publishedCardSource,
  useCardCatalog
} from '@bazaarplusplus/ui/game';

const catalogClient = createCardCatalogClient();

export function BoardExample() {
  return (
    <CardCatalog
      source={publishedCardSource}
      locale="en"
      client={catalogClient}
    >
      {/* Render CardTile, EncounterTile, Board, DayCard, RunReplay, or DecisionReplay */}
    </CardCatalog>
  );
}
```

- Pass `client={createCardCatalogClient({ fetch })}` to isolate caching or provide a custom fetcher.
- `canonicalHeroId` resolves playable heroes in `HEROES`, including `Hero8` and `DRA` for `TheDragons`. `heroDisplayKey` also accepts the neutral `Common` tag. `canonicalHeroKey` gives the lowercase Card Catalog lookup key.
- `heroName(hero, locale)` localizes names in `'en'` and `'zh'` and preserves unknown input. Pass `'playable'` as the third argument to leave neutral tags untouched in History.
- `heroColor(hero)` returns a resolved hex colour for charts and Canvas. `heroColor(hero, 'css')` returns the matching CSS variable reference. `HeroBadge` uses this variable by default and accepts a `color` override.
- Typed asset key catalogs (`GAME_ICON_KEYS`, `CARD_CHROME_KEYS`, `GameIconKey`, `CardChromeKey`) match the card-catalog extractor 1:1 and power `catalog.icon()` and `catalog.chrome()`.
- Use `<HeroBadge name={heroName('Vanessa', 'en')} heroKey="Vanessa" variant="portrait" />` inside the catalog for a hero portrait and label. Set `preloadLocaleText={false}` on a catalog that only displays art and icons.
- Use `<EncounterTile encounter={card(input)} />` (or `EncounterArt`) for encounter and monster identities, and `<MonsterDetail>` / `<EncounterDetail>` with `useEncounterCatalog()` for full monster boards, skills, trainers, merchants, events, and pedestals. `compact` fits a replay row. The catalog prefers a separate background and portrait when present and can render earlier composite art.
- Pass `type: 'EncounterStep'` for choices within an encounter. The catalog also recognizes IDs in `index.encounterSteps`. Older catalogs expose only the static choices in `encounters[].options`, so keep the recorded type for dynamic rewards such as musical notes.
- The Atlas encounter tile uses the tiered doorway. On the board, `RewardController.Setup` sets the square art on `ParentReward_Silver_PV`’s `Icon[ROOT]_PS`. The prefab in `rewards_assets_all` layers a circular mask (`FX_Icon_M._OverlayTexture1`, `FX_CircleDdeform_02_2`) and a particle rim (`FX_BubbleCircleAll_M._MainTex`, `FX_Circle_13` in `textures_fx_assets_all`). The exporter aligns these on a 256×256 canvas as `frame-reward-mask` and `frame-reward`. The UI uses a static ring and falls back to a CSS circle if either texture is unavailable.
- For a completed Run, pass `runOutcomeTier(victories, prestige)` and a localized `label` to `<RunOutcomeBadge>`. Keep active and abandoned states untiered. Use `<RankBadge>` for ranks and `<DayChanges>` for per-day board diff strips.
- `DecisionAction` labels a recorded action. `DecisionHour` renders ordered visits in a list, and `RunStat` shows a labeled value or change. Use the `detail` variant of `RunStat` inside a description list.
- Pass `showAllEnchantments` and `onShowAllEnchantmentsChange` to `<CardDetail>` for SSR-safe controlled state instead of shared `localStorage`.
- `DecisionReplay` and `StreamFrames` accept structural replay types (`ReplayVisit`, `ReplayBattle`, `MessageStreamLike`) with zero runtime dependency on internal parser packages. `DecisionReplay` also supports `annotateStep` (`ReplayStepAnnotation` / `ReplayStepContext`) and `jumpTarget` (`ReplayJumpTarget`), paired with `playbackSteps` for external review jump navigation.

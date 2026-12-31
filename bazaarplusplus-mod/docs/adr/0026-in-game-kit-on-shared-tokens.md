# ADR-0026: One in-game kit per UI system, on shared colour tokens

Status: Accepted

## Context

The mod draws two UI systems inside the game: the Desktop UI in the Desktop Host's `Game/` panels and the Mobile UI in `src/BazaarPlusPlus.Mobile/`, compiled by both the Android host and the Mono host (for iOS; [Mobile UI](../architecture/mobile-ui.md)). Both read the `ingame-*` colour tokens through a generated `InGameTheme` (`../design/README.md`, In game). Before this record the same primitives were written more than once:

- The native `Btn_Rectangle` sprite addresses were listed by History, Ten-Win Builds and the combat status bar, each with its own load, retry and sliced-layer helper. History and Ten-Win Builds each decoded BPP's header art.
- The button state tints (rest, hover, pressed, disabled) were the same colour literals in the desktop and Mobile History buttons. The supporter tier colours were literals on the desktop, hex strings in Core's `BPPSupporterAttribution`, and parsed back from that hex by desktop History.
- The Mobile UI made its invisible tap and scroll surfaces from a literal near-zero alpha black at each site.
- The desktop Collection panel and its UI Toolkit supporter row drew a cool palette of their own from `Colors.cs` in `Infrastructure/UiTokens/`, with glows, a dot field and a four-colour gradient frame on its filter cards.
- History, Ten-Win Builds and Collection each drew their own controls: three button helpers, three close buttons, three supporter credits, and each panel's own section heading, empty state and font sizes. The same control had three paddings, three font sizes and three state rules.

Nothing kept a new literal out, so each panel drifted a little from the tokens. A design review in game settled the look in `../design/components/InGameKit/README.md`. The look then went through three rounds in the Kit Gallery, each judged in game: solid game shapes tinted by a token, the game's own thin button sprites, and BPP's own rounded art. The look will change again, so the kit should not know it.

## Decision

1. **Share values, not state rules.** Every colour a panel draws is an `ingame-*` token, and a fraction of one goes through `InGameTheme.WithAlpha`. A value used by both UI systems is one token, such as the `ingame-tint-*` button state tints. Which state takes which tint stays in each host: the desktop dims a button that still takes input, and the Mobile UI does not. A shared state rule would change one host's look for no shared behaviour (ADR-0003).
2. **Core stays colour-free.** Each host maps its Core enums (status, severity, outcome) to tokens in its own kit, as before. The one exception is Core's rich text for the touch supporter line, which needs hex: `just design::build` generates `BPPSupporterAttribution.MutedHex` and `TierHex` in a partial class from the same tokens. `just design::check` verifies the generated file.
3. **One owner per primitive per UI system.**
   - Desktop: `GameInterop/NativeSkin/DesktopNativeSkin` owns the `Btn_Rectangle` addresses, their one process-wide Global-scope load and its retry, BPP's header art (from the `HistoryHeaderArtwork` constants), and the sliced-layer helper. A caller passes its own pixels-per-unit and inset, because the combat status bar draws a thinner bevel than the panels. `Infrastructure/DesktopKit/` builds the Desktop UI's controls: text in five roles, buttons (primary, secondary, quiet, danger, danger confirm; md and sm), icon buttons, segmented controls, chips, checkboxes, selects, search fields, section headers, list rows, the day strip and floating surfaces. Each takes a role and paints its own states; the consumer places it in its own rects or layout groups. A panel keeps its layout, data, interaction state and lifecycle.
   - Mobile: `UiKit` owns the fills, buttons and `HitArea`, the one invisible raycast surface; `NativeSkin` owns the native art the Android host borrows.
4. **A desktop control draws art slots; each slot has one source.** `DesktopKitArt` names the slots: plates per state, the edge line, the ground, the wash shape, the rule, the glyphs and the run and battle marks. `DesktopNativeSkin` fills a plate or mark slot from a PNG of BPP's own, embedded in the plugin (`Resources/DesktopKit/`), and a rule or glyph slot from a game sprite loaded by address on its own, so a game build without one leaves the rest untouched. A state is its own slot where the kit has one; a tint token only darkens a sprite (a track, a field, a disabled control). A missing sprite falls back per part: a plate to a plain rectangle in a token colour, a rule to a 1 px line, the close and arrow icons to strokes. Changing the look is replacing the PNGs (`design/kit-art.ts` draws them from one material image, and `just design::check` gates them); the kit and its consumers do not change. The `Btn_Rectangle` sprites stay while anything draws them (the combat status bar does).
5. **Sizes are tokens.** `design/build.ts` generates `InGameSizes.g.cs` from the shared `control-*`, `badge-height` and `space-*` tokens and the `ingame-text-*` type sizes, which only the Desktop UI reads; the Mobile UI keeps `TouchMetrics`. The kit's few derived sizes (button side padding, icon strokes) are named constants beside it. `Sizes.cs`, `UiSpacing.cs` and `Radii.cs` in `Infrastructure/UiTokens/` are Collection's sizes: Collection and its supporter row (`BPPSupporterAttributionRow`) are their only readers, and Collection stays on UI Toolkit. No IL rule checks font sizes: a size token is a `const`, which the compiler inlines, so compiled code cannot tell a token from a literal.
6. **Rules over compiled IL (ADR-0009).**
   - (a) The literal `Btn_Rectangle` appears only in `DesktopNativeSkin`, and it must appear there (`InGameUiColourTests`).
   - (b) In the covered namespaces, no method except the generated `InGameTheme` constructs a `Color` or `Color32` or calls `ColorUtility.TryParseHtmlString`. A `static readonly` colour counts, since it is a construction in the static constructor. `Architecture.Tests/InGameColourRule` owns the rule; `InGameUiColourTests` applies it to the Desktop UI, the kit and the Debug-only Kit Gallery, and `AndroidHost.Tests/MobileUiColourTests` to the whole Mobile UI.
7. **Scope.** The rule covers History, Ten-Win Builds, Collection, the combat status bar, supporters, hero badges, `GameInterop/NativeSkin`, `Infrastructure/UiTokens` and `Infrastructure/DesktopKit`. The desktop Collection draws a neutral, cool palette on tokens of its own (`ingame-neutral-*`, `ingame-select`, `ingame-select-rule`) as flat fills, not the kit's plates, because a warm Collection read too yellow for a panel players use this often. Its glows are gone and `Colors.cs` is deleted. The Android Collection uses the warm tokens. Native Adjustments in `Patches/`, Settings, Combat Replay and Screenshots draw their own colours and are outside the kit until a change moves them in.
8. **The kit is inspectable in game.** A Debug-build Main Overlay Panel, the Kit Gallery (`kit-gallery`), draws every control in every state beside native portraits, trophies and rank badges. It has no hotkey; the Walkthrough Control opens it. The Walkthrough Control also takes `shot <name>`: the desktop host captures the game window from inside the game to `<Data Root>/ui-shots/<name>.png`, so `just mod::ui-shots` captures panels without screen-recording permission. The Android host logs the verb as unsupported.

## Why this is not cosmetic unification

[ADR-0003](0003-preserve-behavior-specific-boundaries.md) asks for code evidence, not visual repetition. The shared part here is a value, a runtime resource with one owner, or the mapping from a control's role to those values: the same sprite loaded three times, the same tint typed twice, and colours and controls that had already drifted. The kits own no panel behaviour, no state machine and no lifecycle. Even though the Mono host compiles the Mobile tree for iOS, each UI system keeps its own kit, and only the tokens cross between them.

## Consequences

- A colour changes in `../design/tokens.json` and reaches both UI systems through `just design::build`; a literal in a covered panel fails `just mod::test` or `just mod::test-core`.
- Token bytes round a float literal to the nearest 1/255, so a migrated colour may move by up to half a step.
- A kit change is checked in game: `just mod::ui-shots` captures the Kit Gallery before and after.
- The plates do not depend on the game's build. The rule and the glyphs depend on game sprites addressed by path; the Kit Gallery's diagnostics line counts the loaded sprites and names each missing one with the reason.
- The plate art's colours live in PNGs, outside the in-game colour rule, which reads code. `design/kit-art.ts` fills each plate toward a token's colour by hand; a token change does not move the art.

## Evidence

- Spec: `../design/components/InGameKit/README.md`
- Tokens: `../design/tokens.json` (`ingame-*`), `../design/build.ts` (`buildInGameTheme`, `buildSupporterColors`, `buildInGameSizes`)
- Desktop: `src/BazaarPlusPlus/Infrastructure/UiTokens/InGameTheme.g.cs`, `InGameSizes.g.cs`, `GameInterop/NativeSkin/DesktopNativeSkin.cs` (`DesktopKitArt`, `KitArt`, `RequestKitArt`), `Game/Supporters/Ui/BPPSupporterTierColors.cs`, `GameInterop/Heroes/HeroVisual.cs`, `Game/CollectionPanel/Ui/CollectionPanelView.cs`, `Infrastructure/UiTokens/UiHover.cs`
- Kit: `src/BazaarPlusPlus/Infrastructure/DesktopKit/`, `src/BazaarPlusPlus/Resources/DesktopKit/`, `../design/kit-art.ts`, `../design/components/InGameKit/art/material.png`
- Gallery and captures: `Game/KitGallery/`, `Game/OverlayPanels/DesktopUiShot.cs`, `src/BazaarPlusPlus.Core/Game/OverlayPanels/WalkthroughControl.cs`, `just mod::ui-shots` (`../scripts/dev/desktop-shots.ts`)
- Mobile: `src/BazaarPlusPlus.Mobile/Ui/InGameTheme.g.cs`, `src/BazaarPlusPlus.Mobile/Ui/UiKit.cs` (`HitArea`)
- Rules: `tests/Architecture.Tests/TestSupport/InGameColourRule.cs`, `InGameUiColourTests.cs`, `tests/AndroidHost.Tests/Ui/MobileUiColourTests.cs`

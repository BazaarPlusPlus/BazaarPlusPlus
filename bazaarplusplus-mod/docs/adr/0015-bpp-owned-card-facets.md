# ADR-0015: BPP-owned card facets, mapped by name in each host

Status: Accepted

## Context

ADR-0012 moves into Core only what compiles without game types. Collection and most of History use the game's card enums as their data model, not in passing: `EHero`, `ETier`, `ECardSize`, `ECardType`, `ECardTag`, `EHiddenTag`, and `EEnchantmentType`. The desktop host binds the Mono enums in `BazaarGameShared`. The Android host binds the interop copies in `Il2CppBazaarGameShared`, which have the same member names and values but are different CLR types. Neither type can cross into Core. The game also renamed a member during a transition: one hero is `Hero8` in some builds and `TheDragons` in others (`TheDragonsHeroId`). Issue #367 §2.3 asks for BPP-owned snapshots at the Core boundary.

## Decision

1. Core owns one enum per card property in `src/BazaarPlusPlus.Core/Cards/`: `CardHero`, `CardTier`, `CardSize`, `CardType`, `CardTag`, `CardHiddenTag`, and `CardEnchantment`, plus the two placements a captured PvP card records, `CardSection` and `CardSocket`. Their member names match the game's members, except that the hero is `CardHero.TheDragons` under either game name. `CardFacetOrder` owns the visible tier and size order, the board's socket order, and the player-facing tag order. `CardReferenceTags` owns which reference hidden tag points at which base tag.
2. Each host maps its game enums in one adapter, `DesktopCardFacets` or `AndroidCardFacets`. The adapter instantiates the Core `CardFacetNameMap<TGame, TFacet>` once per enum, and the map pairs members by name, with an alias table for `Hero8`. Neither host writes a per-member table. A game member with no facet maps to nothing: it is dropped from a card's sets, and a card whose type, size, or tier is unmapped is left out of the catalog. Answers that only the game build has, such as whether a hero exists, reach Core through small ports: `isHeroAvailable` for the source catalog and `ICollectionDayTierSource` for the Day gate.
3. All nine facets are closed enums, `CardHiddenTag` included even though it has 98 members. Every Core consumer of hidden tags is itself a closed BPP list (the keyword whitelist, the hidden-tag groups, the reference-tag table, and `Package`), so an open string type would gain nothing and would add a second mapping style. Vocabulary drift is caught by pin tests over both snapshots. `RuntimeIntegration.Tests/CollectionCardProjection` checks the desktop snapshot. `AndroidCardFacetVocabularyTests` reads the Interop Snapshot's metadata. Each fails naming the game member that has no facet.
4. A facet's integer value belongs to BPP. It is never persisted, uploaded, or cast to or from a game value. The persisted form of a facet is its member name, which equals the game's name and, for heroes, the canonical id already stored in SQLite rows and uploads. This decision does not change the wire shape of Bundle V6 or of the Run segment. `RunPayloadV6` keeps the game's integers for card `Type` and `Size` and the game's names for `Tier` and `Tags`. When a writer of those fields moves onto facets, the host adapter converts back to the game's value. Changing that shape is a separate contract change, together with its consumers.

   The PvP battle model (`PvpBattleCardSnapshot`) carries facets, and its stored forms keep names. A `battle_snapshots` document stores each facet's member name; a card the game gave no size (its unnamed value 0) stores `"0"`, reads back with no size, and reaches the Bundle as size 0 (`PvpBattleSnapshotsCodec`, `PvpBattleCardDocument.NoSize`). A Bundle card read back into a Ghost manifest maps its integers through the host's names (`IPvpBattleEvidenceBinding.TryCardEnumName`), with size 0 again a card without a size. Ghost and favorite payload files store every enum of their manifest by member name (`MessagePackGzipCodec`'s `enumsAsNames`), so a file written with integers does not decode.

   Amended 2026-10-25: both hosts capture a PvP card through their adapter's `Captured*` methods ([capture](../architecture/capture.md)), Android's included. A type with no facet fails that board to Missing; a size, section or socket with no facet is null.

5. Item boards (`BppItemBoard`, `BppItemBoardCard`, the slot planner) and the live card snapshot (`LiveCardSnapshot`, `LiveCardSnapshotSet`) live in Core on these facets, with three exceptions for boards:
   - A socket is an `int` position from 0 to 9 on the ten-socket board. It is not a property of a card, so it is not a facet, and it does not mirror the game's enum values. Each host converts it at its boundary. History turns a captured card's `CardSocket` into the index through `CardFacetOrder.SocketRank`.
   - Attributes are an `IReadOnlyDictionary<string, int>` keyed by the game's member name. No Core code reads an attribute: the bag passes from a host's reader to that host's native mapper. A closed facet would only turn each new game attribute into a pin-test failure. Hidden tags are closed (item 3) because Core reads them through closed lists. The one attribute Core sets is the socket effect: `HistoryBoardProjection` raises Heated or Chilled on the items over a socket effect, and the host names that attribute (`IHistoryCardTemplates.SocketEffectAttribute`). A socket-effect field on each card was rejected: it changes two Core types for one rule.
   - A board card whose tier or size has no facet still renders, as Bronze or as one Small socket, because a board shows recorded data. An enchantment without a facet reads as none, and a hero without a facet reads as no hero. The catalog still leaves such a card out (item 2).

## Guardrails

- Do not add `Unknown = 0` or mirror the game's integers in a facet: a zero member leaks into facet availability and the filter rows. Amended 2026-10-24: the combat facets copy the game's values, for the reason ADR-0019 gives in item 3.
- A host adds no switch from game enum to facet. Extend the alias table when the game renames a member, and add the facet member when the pin test names a new game member.
- Core code that needs a game-build answer takes a port; it never reflects on the game's enums.

## Relationship to ADR-0012

This decision adds no new boundary. It supplies the BPP-owned snapshot types that ADR-0012's guardrail requires before game-enum-typed features can move. Collection is the first consumer. History, LiveBuild, and the Android Collection panel reuse the same facets and adapters.

## Evidence

- Facets and the map: `src/BazaarPlusPlus.Core/Cards/`
- Adapters: `src/BazaarPlusPlus/GameInterop/Cards/DesktopCardFacets.cs`, `src/BazaarPlusPlus.Android/GameInterop/Cards/AndroidCardFacets.cs`
- Desktop projection: `CollectionCardVmProjection` in `src/BazaarPlusPlus/Game/CollectionPanel/Data/`
- Map behavior and the Collection core: `tests/Core.Tests/CollectionFilterEngine/`, `tests/Core.Tests/CollectionViewState/` (both exercise Core without a Managed snapshot)
- Vocabulary pins: `tests/RuntimeIntegration.Tests/CollectionCardProjection/`, `tests/AndroidHost.Tests/GameInterop/AndroidCardFacetVocabularyTests.cs`
- Item boards: `src/BazaarPlusPlus.Core/Cards/ItemBoards/`, `src/BazaarPlusPlus.Core/Cards/LiveCards/` (`LiveCardSnapshotRead.cs` places the cards and applies the board fallbacks for both hosts), `src/BazaarPlusPlus.Core/Game/HistoryPanel/Data/HistoryBoardProjection.cs`; tests in `tests/Core.Tests/LiveBuildPanel/`, `tests/Core.Tests/LiveBuildRecommendationCore/`, `tests/RuntimeIntegration.Tests/HistoryPanelPreview/`
- PvP battle model and its stored forms: `src/BazaarPlusPlus.Core/Game/PvpBattles/PvpBattleSnapshotsCodec.cs`; the size-less card through the database and the Bundle in `tests/BundlePipeline.Tests/BattleSnapshotShapeTests.cs`; payload files by name in `tests/Core.Tests/GhostBattleSync/PayloadFacetNameTests.cs`

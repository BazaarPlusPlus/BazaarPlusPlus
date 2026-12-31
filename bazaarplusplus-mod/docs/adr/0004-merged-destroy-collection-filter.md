# ADR-0004: One Destroy chip covers the full destroy-mechanic cluster

Status: Accepted

## Decision

The Collection Panel exposes one `CollectionMechanic.Destroy` flag and one primary-section chip. A card matches when its base template contains any of these facts:

| Surface | Match |
| --- | --- |
| Action | `TActionCardDestroy`, `TActionCardDisable`, `TActionCardRepair`, or `TActionCardTransformDestroyed`, including under `TActionAnd` |
| Trigger | `TTriggerOnBeforeCardDestroyed`, `TTriggerOnCardDestroyed`, `TTriggerOnCardDisabled`, or `TTriggerOnCardPerformedDestruction`, including under `TTriggerOr` |
| Hidden tag | `EHiddenTag.AbsorbDestroy`, mapped into Destroy rather than exposed as a keyword chip |
| Attribute | Positive base `ECardAttributeType.DestroyImmunity` at any supported tier |
| Aura | An active `TAuraActionCardModifyAttribute` adding a positive fixed amount of `DestroyImmunity` |

The projection excludes `TTriggerOnCardRepaired`, abilities spawned by `TActionCardTransformDestroyed`, enchantment-provided facts, text matches, and inactive abilities absent from every tier's `AbilityIds`. Auras must appear in a base tier’s `AuraIds`, even when the card already has Multicast. Product copy stays on the game's native Destroy label; no second “Destroy Related” chip exists.

## Why

Players search for the whole destruction mechanic, not only permanent `TActionCardDestroy` effects. In The Bazaar's `GameData.db`, combat/temporary destruction is modeled as `TActionCardDisable` (and its `TTriggerOnCardDisabled` reaction trigger). Splitting temporary destruction, reactions, repair, replacement, absorb, and immunity into another chip would divide one mental category and make Any/All combinations necessary.

## Guardrails

- Project once at the catalog VM boundary through [`CollectionCardVmProjection.From`](../../src/BazaarPlusPlus/Game/CollectionPanel/Data/CollectionCardVmProjection.cs) and [`CollectionMechanicFacts.Project`](../../src/BazaarPlusPlus/Game/CollectionPanel/Data/CollectionMechanicFacts.cs). Filtering and refreshes consume the cached flag; architecture tests keep effect-graph types off those paths ([tests](../../tests/Architecture.Tests/GameFeatures/CollectionMechanicArchitectureTests.cs)).
- Traverse active actions, triggers, and auras once per card, with base attributes in the tier loop.
- Keep `AbsorbDestroy` off `CollectionKeywordWhitelist.Ordered`; its hidden-tag mapping feeds only the Destroy mechanic.
- Reclassifying `TTriggerOnCardRepaired` or splitting the cluster requires a new product decision.

Executable semantics live in [`Core.Tests/CollectionFilterEngine`](../../tests/Core.Tests/CollectionFilterEngine/CollectionFilterEngineTests.cs).

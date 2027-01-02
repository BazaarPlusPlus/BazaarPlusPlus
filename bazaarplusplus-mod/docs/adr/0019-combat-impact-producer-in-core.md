# ADR-0019: The Combat Impact producer in Core, on a BPP combat timeline

Status: Accepted

## Context

The Combat Impact producer (`CombatImpactProjector`, `PeriodicEffectAttribution`, `CombatImpactTransformLineage`, and the `CombatImpactEntity` it reads) needs the `CombatSim` message, its events and targets, eleven combat enums, and the attribute-modifier value graph. Read as `BazaarGameShared` types, they would tie the producer to the desktop host and its tests to the Managed snapshot.

## Decision

1. Core owns the combat vocabulary in `src/BazaarPlusPlus.Core/Combat/`. Eleven enums mirror the game's member names: `CombatActionType`, `CombatCardAttribute`, `CombatPlayerAttribute`, `Combatant`, `CombatCardStat`, `CombatHealthChange`, `CombatAttributeOperation`, `CombatDamageType`, `CombatListComparison`, `CombatEffectPriority`, and `CombatValueModifierMode`. `CombatTimeline` copies the replay: its frames, the events the producer reads, the health and attribute updates, and the card stats. `CombatValue` and `CombatAttributeModifier` copy the modifier value graph. The value kinds that attribution reads are copied whole. The other reference kinds are copied as `CombatOpaqueReference`, which keeps only the kind, and anything else becomes `CombatUnsupportedValue`. `CombatValueModifier.GetModifiedValue` repeats the game's `TValueModifier` arithmetic.
2. The producer and `CombatImpactEntity` live in Core and read only Core types. The desktop host keeps only adapters. `DesktopCombatTimeline` copies a `CombatSim`. `DesktopCombatFacets` maps the eleven enums through ADR-0015's `CardFacetNameMap`. The entity readers over game templates (`CombatImpactEntitySnapshotReader`, `CombatImpactAttributionRuleReader`, and the other readers in `src/BazaarPlusPlus/Game/PostCombatImpact/Data/`) write Core facets. An event or action with no Core member is dropped from the timeline, as are the game's condition observations (`CombatSimEventEffectTriggered`), which no rule reads. The entity readers stay in the desktop host on purpose. They interpret game template types (abilities, auras, the `ITValue` graph, the catalog), and the Combat Impact Corpus carries their output as BPP data, so no Core test needs them. Revisit when the Android host ports Post-Combat Impact: it must build the same entities from interop templates, so the reader logic moves behind a Core template model then instead of being written twice.
3. Unlike ADR-0015's card facets, the combat facets copy the game's integer values. The producer keys transition claims by `(int)` of an attribute, side by side with `CombatImpactKind` values. It also orders sets and transitions by enum value, and its diagnostics carry attribute integers. Copying the values keeps every claim key and every order the same as the game's, and the Combat Impact goldens depend on them. The values still belong to BPP. No code casts between a combat facet and a game enum, and no value is persisted or sent.
4. Pin tests check names and values. `DesktopCombatFacetVocabularyTests` in `tests/RuntimeIntegration.Tests/CombatImpactAdapter/` checks the Managed snapshot in both directions. `AndroidCombatFacetVocabularyTests` in `tests/AndroidHost.Tests/` checks the Interop Snapshot's metadata in one: every interop member must be a Core member with the same value, but Core may hold members the snapshot lacks, because the Android game updates on its own schedule. The Android host adds its own name map when it ports Post-Combat Impact. The pins cover the configured snapshots only, so `DesktopCombatTimeline` also logs the first miss of each game enum as `post_combat_impact.timeline.unmapped_member` with the member it dropped. `CombatValueModifierParityTests` holds item 1's arithmetic to the game's `TValueModifier` for every mode, both rounding settings, fractions, midpoints and a zero divisor.
5. The Combat Impact acceptance corpus is split by lane, so the Core lane needs no Managed snapshot. The host-lane exporter `tests/CombatImpact.CorpusExport/` turns the committed game payloads into the Combat Impact Corpus, BPP's own format with enums by name (ADR-0015), through the desktop adapters and entity readers. The Core-lane runner `tests/CombatImpact.Corpus/` references no host and projects that corpus. The layers, the goldens and how to regenerate them are in `tests/CombatImpact.Corpus/evidence/README.md`.

## Consequences

- `tests/Core.Tests/PostCombatImpact/` references no host and runs in `mod::test-core`. The tests that decode game MessagePack fixtures or read game templates are in `tests/RuntimeIntegration.Tests/CombatImpactAdapter/`, which tests the compiled host.
- `tests/CombatImpact.Corpus/` runs in `mod::test-core` and, as a scenario capsule, in `mod::test`; only its exporter stays a host lane. The corpus is mod-internal, so it is no cross-project contract.
- A game member Core lacks fails a pin test. Add the Core member with the game's value; do not add a switch to the adapter.

## Relationship to other decisions

ADR-0008 defines what the numbers mean; this record places their producer. It extends ADR-0015 with combat facets and narrows that ADR's guardrail against mirroring the game's integers, for the reason given in item 3. Combat attributes are a closed enum, not the name-keyed bag of ADR-0015 item 5, because the producer reads them.

## Evidence

- Vocabulary and timeline: `src/BazaarPlusPlus.Core/Combat/`
- Producer: `src/BazaarPlusPlus.Core/Game/PostCombatImpact/Data/`
- Desktop adapters: `src/BazaarPlusPlus/GameInterop/CombatSimulation/DesktopCombatTimeline.cs`, `src/BazaarPlusPlus/GameInterop/CombatSimulation/DesktopCombatFacets.cs`
- Tests: `tests/Core.Tests/PostCombatImpact/` (no host), `tests/RuntimeIntegration.Tests/CombatImpactAdapter/`, `tests/AndroidHost.Tests/GameInterop/AndroidCombatFacetVocabularyTests.cs`, the Core-lane corpus runner `tests/CombatImpact.Corpus/`, and the export golden in `tests/ScenarioRunner.Tests/CombatImpactCorpusTests.cs`

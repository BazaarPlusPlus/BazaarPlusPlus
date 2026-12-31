# Run payload V6 contract

The Run segment inside a V6 Bundle uses media type `application/x-bpp-run-v6`. Its bytes are a
gzip stream containing one MessagePack `RunPayloadV6` object. Bundle validation, segment length,
and the compressed-segment SHA-256 are handled before this payload is decompressed.

## Compatibility

- `payload_format_version` is `6` (`RunPayloadV6.PayloadFormatVersion`, MessagePack key `0`).
- The serialized graph is public because it is decoded in the Unity/Mono runtime.
- Every DTO is encoded as a MessagePack array with the numeric keys declared by its `[Key]`
  attributes. Existing keys are immutable. Additive fields must use new trailing keys.
- A decoder must reject a version other than `6`, a non-gzip input, malformed MessagePack, or a
  decompressed payload larger than 64 MiB.
- `RunId` and `PlayerAccountId` must equal the enclosing Bundle manifest before any Battle replay is
  consumed.

## Root object

| Key | Property | Type | Meaning |
|---:|---|---|---|
| 0 | `PayloadFormatVersion` | int | Always `6` |
| 1 | `RunId` | string | Stable local Run identity |
| 2 | `PlayerAccountId` | string | Frozen Run player identity |
| 3 | `Run` | `RunFactsV6` | Final Run facts |
| 4 | `Events` | `RunEventV6[]` | Run events ordered by sequence |
| 5 | `Battles` | `RunBattleV6[]` | Battle facts and optional replay inputs |
| 6 | `ReplayableBattleIds` | string[] | Battles retaining snapshots and all replay phases |
| 7 | `Degradation` | `PayloadDegradationV6` | Deterministic size/input degradation record |
| 8 | `MessageStream` | `RunMessageFrameV6[]` or null | The Run Message Stream; absent before the key existed |

Every time is a Unix millisecond integer (MessagePack int): `RunFactsV6` keys `3` and `4`
(`StartedAtMs`, nullable `EndedAtMs`), `RunEventV6` key `1` (`TimestampMs`), `RunMessageFrameV6`
key `1` (`TimestampMs`), and `BattleFactsV6` key `0` (`RecordedAtMs`).

## Nested objects

`RunFactsV6` records hero, mode, seed, start/end time, terminal status, day/hour, wins/losses,
starting and final rank/rating, rating delta, final economy/build values, build channel, mod
version, the game version the Run started under, and the sealing bundler's provenance. Its keys are
`0..27` in property declaration order. Keys `22` and `23` are the game version, for statistics split
by game patch; keys `24` and `25` are the sealing host's version and platform. Each is `null` when
not recorded, and absent from a payload sealed before the key existed:

- `22` `ServerBuildId`: the `BuildId` the game server sends in its run-initialized message
  (`NetMessageRunInitialized`), as text. It is not the Steam build id or the client version.
- `23` `GameDataEtag`: the ETag of the `GameData.db` the game had loaded, from the manifest the
  game keeps beside that file, without its HTTP quotes: the form `sourceEtag` in
  `release/snapshots/card-art.ts` reads from the public GameData URL. Both Desktop and Android Hosts read it.
- `24` `BundlerVersion`: the mod version that sealed the Bundle (may differ from `ModVersion` when
  the mod updated between starting and sealing the Run).
- `25` `Platform`: the sealing host platform (`desktop`, `android`, or `ios`).
- `26` `PlayerPeakRating` and `27` `FinalPlayerPeakRating` record the account's season peak
  at the start and end of the Run. On Patch 21, keys `11`, `13` and `14` track the played
  hero's live rating and change. The manifest projects key `27` as `final_player_peak_rating`.

Keys `22` and `23` come from the Run's `run_started` event; `RunPayloadComposer` reads them from
the stored events, before the size budget can trim any. Keys `24` and `25` are stamped by
`RunPayloadComposer` at seal time from the sealing host.

`RunEventV6` uses keys `0..3` for sequence, timestamp, kind, and the structured event JSON.
`PayloadJson` does not repeat `run_id`, `seq`, `ts`, or `kind`: the Run root and the event's keys
`0..2` own them, and every consumer reads them from there. The JSON keeps the remaining fields of
the stored event in stored order; the events carry no version of their own, the run format
version (`BundleLimitsV6.RunFormatVersion`) covers them.
`RunPayloadComposer.EventPayloadBody` does the stripping. The Bundle pipeline does not reinterpret it.
A `run_started` or `run_resumed` event also carries `server_build_id` and `game_data_etag`, the
values above as read when that event was written; a field that was not read is omitted. A resumed
Run can carry a newer game version than its `run_started` event, so size-budget event trimming
never drops `run_resumed`, nor the lifecycle events `run_started`, `run_completed` and
`run_abandoned` (`RunPayloadComposer.IsProtectedEvent`).

A `pve_combat_recorded` event carries a lightweight summary extracted from a PvE `NetMessageCombatSim`
(when preceded by a matching `Combat`-state `NetMessageGameSim`) via `PveCombatSummaryBuilder` on both
Desktop and Android hosts: `day`, `hour`, `encounter_id`, `combat_kind` (`Combat`), `winner`, `loser`,
`frame_count`, `duration_ms` (`frame_count * 50`), `opponent_health_thresholds_for_gold`,
`opponent_health_thresholds_for_xp`, `gold_thresholds_hit`, `xp_thresholds_hit`, and optional
`card_stats`. Optional summary fields are omitted from JSON when null or empty:
`player_health_start`/`player_health_end`/`player_health_min` and
`opponent_health_start`/`opponent_health_end`/`opponent_health_min` (tracked from `Attributes[Health]`
`PreviousValue`/`CurrentValue` when a combatant's health changes — which may go negative on overkill —
stepping reconciled intra-frame `Health` adjustments to capture same-frame troughs, with a `>= 0`
floor only when the frame's `CurrentValue` itself was clamped at `0`, and falling back to
frame-boundary values when overheal clamping prevents reconciliation), `player_damage_taken_after_30s` and
`opponent_damage_taken_after_30s` (incoming `Damage`/`Burn`/`Poison`/`Sandstorm` losses on `Health` or
`Shield`, excluding shield removal and `Joy`, across frames with index `>= 600`; emitted including `0`
when combat reaches frame 600 and omitted otherwise), `player_attribute_changes` (final in-combat
values of allowlisted `EPlayerAttributeType` updates: `Gold`, `Experience`, `Income`, `HealthMax`,
`HealthRegen`, `Prestige`, `Level`, `RerollCostModifier`, `Custom_*`), `card_quest_changes` (folded
per `instance_id`/`quest_group_index`/`quest_entry_index` from `CombatSimEventCardQuestUpdated` and
`CombatSimEventCardQuestCompleted`, where `completed` is `true` if at least one completion event fired
during this combat and `progress` is the latest observed `NewProgress`, including repeatable quest
updates after completion), and `card_attribute_changes` (final in-combat values per `instance_id` of
allowlisted `ECardAttributeType` updates: `BuyPrice`, `SellPrice`, `Counter`, `QuestCompletedCount`,
`Tiny`, `Custom_*`, `Quest_*`, with keys deleted by `CombatSimEventCardAttributeDeleted` removed).
Because `CombatSim` attribute updates carry no duration flag, allowlisted attribute maps record final
in-combat values (which may include combat-only modifiers reverted by the closing `NetMessageGameSim`,
while permanent buffs to excluded stats such as `DamageAmount` appear in the closing
`NetMessageGameSim`). Its `seq` sits on the shared timeline between the opening and closing
`NetMessageGameSim` frames.

Rows of kind `stream_message` and `stream_command` are not events: they make up key `8`, below.

`RunBattleV6` uses keys `0..4` for Battle ID, `BattleFactsV6`, `BattleParticipantsV6`, nullable
`BattleCardSnapshotsV6`, and nullable `BattleReplayV6`. A Battle is replayable only when both
nullable fields exist, Spawn, Combat, and Despawn replay byte arrays are non-empty, and snapshots
contain exactly one non-`Missing` set for each of `player_hand`, `player_skills`, `opponent_hand`,
and `opponent_skills`, with no duplicate or extra set. `RunBundleV6Contract` owns this predicate on
both composition and ghost-import paths.

`BattleParticipantV6` carries account/display/hero/rank/rating/level/prestige/victories plus
payload-only income, gold, hand-item count, and skill count. The counts (keys `10` and `11`) are the
number of `Item`-type cards in that side's `*_hand` set and of `Skill`-type cards in its `*_skills`
set, and are `null` when that set is `Missing`. `RunPayloadComposer` counts them before the size
budget runs, so they remain when trimming drops a Battle's snapshots. Manifest projection
normalization is a separate operation and does not copy nullable payload values blindly.

`BattleCardSnapshotsV6` contains the four captured card sets. `BattleCardV6` preserves stable
template and instance identity, type/size/location, display metadata, tags, integer attributes, and
hidden tags. `Size` is the size the card held on the board, not its template's: a Tiny item
(`GLOSSARY.md`) keeps its `TemplateId`, records a `Size` one step below its template's, and carries
`Tiny` = 1 in its attributes. A consumer takes the card's width from `Size`. Key `11`, `HiddenTags`,
is the card's effective `EHiddenTag` member names (runtime, template, and active-enchantment hidden
tags merged and sorted ordinally). It is `null` when not captured (and absent from a payload sealed
before the key existed) and `[]` when captured and empty. Both Desktop and Android Hosts capture it
for board, skill, and stash cards.

`BattleReplayV6` uses keys `0..3` for replay version and the native Spawn, Combat, and Despawn
MessagePack byte sequences. Key `4`, `PlayerAttributes`, is the recording player's attributes as the
combat opened, keyed by the game's `EPlayerAttributeType` member name. The Spawn message carries
only the attributes that changed for that player (the game merges them into its own state), so the
map is the game's live player state with the Spawn message's player changes already applied; a
consumer does not overlay them again. Both Desktop and Android Hosts read it; it is `null` when the
read failed (or on older Android payloads captured before Android parity), and absent from a payload
sealed before the key existed. It does not take part in the replayable predicate.

Key `5`, `PlayerStash`, is the cards in the recording player's stash as the combat opened, as
`BattleCardV6` values read from the live game state like the `player_hand` set. Stash cards can act
in a combat (quest progress, auras) though no board set holds them. They are not a fifth card set:
the replayable predicate requires exactly the four sets, so a shipped mod would treat a fifth as
not replayable. Both Desktop and Android Hosts read it; like key `4`, it is `null` when the read
failed (or on older Android payloads captured before Android parity), absent from a payload sealed
before the key existed, outside the replayable predicate, and trimmed with the replay by the size
budget.

Keys `6` (`PlayerUnlockedHandSockets`) and `7` (`PlayerUnlockedStashSockets`) are 10-bit integer
bitmasks (`bit i` = `Socket_i` unlocked, masked to `0x3FF`) read from the recording player's live
Hand and Stash containers as the combat opened. Both Desktop and Android Hosts read them; each is
`null` when unreadable, absent from a payload sealed before the keys existed, outside the replayable
predicate, and trimmed with the replay by the size budget.

`PayloadDegradationV6` uses keys `0..3` for categories, replay-omitted Battle IDs, omitted event
count, and whether a requested Screenshot was omitted. The size budget drops, in order, the replays
and snapshots of non-projection Battles, the whole Run Message Stream (`message_stream_omitted`),
the replays and snapshots of projected Battles oldest first, snapshots without a replay, and events
oldest first, except the protected `run_started`, `run_resumed`, `run_completed` and
`run_abandoned`. It describes the final immutable payload; it is not a retry state.

## Run Message Stream

Key `8` holds what the game received and sent during the Run, in the order the mod observed it
(ADR-0028): the game's own messages, for following the Run step by step. It is null when nothing
was recorded (a Run before the key existed, or an Android Run from mod 6.4.5 or older), and dropped whole when the segment
is over the size limit (`message_stream_omitted` below). `RunMessageFrameV6` uses keys `0..5`; each
frame sets exactly one of `Message` and `Command`:

| Key | Property | Type | Meaning |
|---:|---|---|---|
| 0 | `Seq` | int | The frame's `run_events` sequence; it orders the frames, and shares its numbers with key `4` |
| 1 | `TimestampMs` | int | When the mod observed the frame; a frame written after the start event can be earlier than it |
| 2 | `Message` | bin or null | One message the client received, serialized as `INetMessage` with the game's `MessagePackConfig.Options`: a `NetMessageGameSim`, `NetMessageGameStateSync`, `NetMessageRunInitialized`, or `NetMessageError`. An aggregate is split into its messages. Read it with the game's types for the Run's `ServerBuildId` |
| 3 | `RespondsToSeq` | int or null | On a message: the `Seq` of the command whose response carried it; null for a message the server sent on its own, or a response the mod could not pair |
| 4 | `Command` | string or null | A command the client sent: the `HttpGameClient` method, such as `SendSelectItem` |
| 5 | `CommandArgsJson` | string or null | On a command: its arguments as a JSON object by parameter name. Instance ids are their text, enums their member name, lists arrays |

A command has no outcome field. A command no message answers failed, was retried, or was never
sent; a retry appears as a second command. The messages alone carry the Run state: a
`NetMessageGameSim` carries only what changed, and a `NetMessageGameStateSync` (after a reconnect)
the whole state.

## Golden

The stable encoded sample is
`tests/BundleV6Codec.Tests/fixtures/run-payload-v6.fixture.b64`. The mod codec test decodes this gzip
fixture and pins its decompressed MessagePack bytes (`BPP_UPDATE_GOLDENS=1` rewrites it); gzip
headers and deflate output can vary by OS/runtime. The analyzer reads the same file and checks its
Run, Battle, card, and quality rows against its
[expected projection](../../../bazaarplusplus-analyzer/tests/fixtures/run-payload-v6.projection.json).
Bundle envelope goldens are owned by the [server contract fixtures](../../../bazaarplusplus-server/contracts/v6/fixtures/);
the mod test project links those files directly.

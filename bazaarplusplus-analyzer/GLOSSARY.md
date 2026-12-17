# BazaarPlusPlus Analyzer

Use these terms for source collection, analysis, and consumer behavior.

## Source collection

**Bundle**:
Defined in [the root glossary](../GLOSSARY.md). The analyzer analyzes its Run: the
associated Battles and card snapshots.

**Source Hour**:
The UTC hour assigned from a Bundle's server-observed availability time.

**Source Day**:
The UTC date composed of all 24 Source Hours for that date.

**Complete Source Day**:
A Source Day sealed from 24 verified Source Hours.

**Source Epoch**:
An optional inclusive UTC date before which Source Days are outside the data
population. Pre-epoch days are not healed, sealed, or analyzed.

**Analysis Window**:
The sequence ending at the latest sealed Complete Source Day and extending
backward through consecutive Complete Source Days, with a minimum of one day
and a maximum of seven days. It never crosses the Source Epoch.

## Runs and segments

**Accepted Run**:
A Run whose hero and final rank are recognized. A Run without a recognized
final rank, together with its associated Battles and card snapshots, is not
part of the analyzed population.

**Segment**:
The `legend` (final rank `Legendary`) or `non_legend` (any other recognized
final rank) subset of Accepted Runs. `all` is their sum; it is derived by
addition rather than stored separately.

**Ten-Win Run**:
A completed Accepted Run with ten victories and non-negative losses, including
both perfect and non-perfect results.

## Battles and builds

**Matchup**:
The decided Battles played by one hero against another hero. A Matchup's
segment is owned by the player's Run, not by the opponent.

**Build Identity**:
A hero plus the sorted multiset of card template identifiers in a completed
final board. Card position, tier, and enchantment are not part of the identity.

**Representative Layout**:
The most frequently observed complete layout among a Build Identity's
Ten-Win Runs.

**Build Corpus**:
The current set of selected Build Identities and their Representative Layouts
used by the Mod for recommendation recall and ranking.

## Operations

**Operational Evidence**:
Local records of pipeline progress and outcomes used by operators to understand
the current Run, the last completed Run, and recent Run history. It is not
consumer data.

**Daily Highlights**:
One Complete Source Day's player count, ten-win run count, runs by hour, each
hero's most frequent final items and skills in Ten-Win Runs, and the day's
records, printed by `bazaarlens highlights` for the QQ daily report. They name
players, so they are never published as consumer data.

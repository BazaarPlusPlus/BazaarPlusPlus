using BazaarPlusPlus.Core.Cards;
using Spawn = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAbilityActionSpec.SpawnCards;
using Trigger = BazaarPlusPlus.Game.RunSkillImpact.RunSkillTriggerSpec;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public sealed partial class RunSkillImpactTracker
{
    private sealed class Candidate(
        RunSkillCardSnapshot source,
        string effect,
        RunSkillSpawnContextSpec context,
        int capacity
    )
    {
        public RunSkillCardSnapshot Source { get; } = source;
        public string Effect { get; } = effect;
        public RunSkillSpawnContextSpec Context { get; } = context;
        public int Remaining { get; set; } = capacity;

        public bool Accepts(RunSkillCardMatchContext card) =>
            Remaining > 0
            && (
                !Context.FixedSingleTemplateId.HasValue
                || Context.FixedSingleTemplateId == card.TemplateId
            )
            && (
                Context.Groups.Count == 0
                || Context.Groups.Any(g => g.FilterCondition.Evaluate(card))
            );
    }

    private static bool Compare(int a, RunSkillComparisonOp op, int b) =>
        op switch
        {
            RunSkillComparisonOp.Equal => a == b,
            RunSkillComparisonOp.NotEqual => a != b,
            RunSkillComparisonOp.LessThan => a < b,
            RunSkillComparisonOp.LessThanOrEqual => a <= b,
            RunSkillComparisonOp.GreaterThan => a > b,
            RunSkillComparisonOp.GreaterThanOrEqual => a >= b,
            _ => false,
        };

    private bool DayMatches(RunDayPrerequisite? rule) =>
        rule == null || Compare(State.Day, rule.Comparison, rule.Day);

    private static bool IsCombatStateName(string? stateName) =>
        string.Equals(stateName, "Combat", StringComparison.OrdinalIgnoreCase)
        || string.Equals(stateName, "PVPCombat", StringComparison.OrdinalIgnoreCase);

    private static string? ResolveAcquisitionTriggerTag(RunSkillTriggerSpec trigger) =>
        trigger switch
        {
            Trigger.CardPurchased => "purchased",
            Trigger.CardSelected => "selected",
            Trigger.Or or => or
                .Children.Select(ResolveAcquisitionTriggerTag)
                .FirstOrDefault(tag => tag != null),
            _ => null,
        };

    private void Spawns(
        RunSkillGameSimInput sim,
        RunSkillCardSnapshot[] prior,
        Dictionary<string, int> changes
    )
    {
        var events = sim.Events;
        var transition = events.OfType<RunSkillStateTransitionedEvent>().LastOrDefault();
        var fightEnded =
            sim.FightEnded
            || sim.LastCombatWinner.HasValue
            || (
                State.LastCombatWasPve.HasValue
                && transition != null
                && !IsCombatStateName(transition.ToState)
            );
        var pve = sim.LastCombatWasPve ?? State.LastCombatWasPve;
        var won = sim.LastCombatWinner ?? State.LastCombatWinner;
        var combatTier = State.LastCombatTier ?? State.EncounterTier ?? sim.EncounterTier;
        if (fightEnded)
        {
            State.LastCombatWinner = null;
            State.LastCombatWasPve = null;
            State.LastCombatTier = null;
        }
        var spawned = events
            .OfType<RunSkillCardSpawnedEvent>()
            .Where(s =>
                s.Owner == RunSkillCardOwner.Player
                && s.Section is RunSkillCardSection.Hand or RunSkillCardSection.Stash
                && s.Type == CardType.Item
            )
            .Select(s => Match(Cards[s.InstanceId]))
            .ToList();
        if (spawned.Count == 0)
            return;

        var acquired = new HashSet<string>();
        foreach (var e in events)
        {
            switch (e)
            {
                case RunSkillCardPurchasedEvent { Owner: RunSkillCardOwner.Player } p:
                    acquired.Add(p.InstanceId);
                    break;

                case RunSkillPlayerSkillEquippedEvent { Owner: RunSkillCardOwner.Player } s:
                    acquired.Add(s.InstanceId);
                    break;
            }
        }
        foreach (var fusion in events.OfType<RunSkillCardFusedEvent>())
        {
            acquired.Remove(fusion.SelectedInstanceId);
            if (
                Cards.TryGetValue(fusion.FusedInstanceId, out var survivor)
                && survivor.Owner == RunSkillCardOwner.Player
            )
                acquired.Add(fusion.FusedInstanceId);
        }
        var encounter = transition?.CurrentEncounterTemplateId ?? State.Encounter;
        var inventoryBefore = prior.Where(Inventory).Select(c => c.InstanceId).ToHashSet();
        var sources = Cards
            .Values.Where(c =>
                OwnedSkill(c)
                || c.Type == CardType.Item && inventoryBefore.Contains(c.InstanceId)
                || c.Type != CardType.Skill && acquired.Contains(c.InstanceId)
            )
            .ToList();
        if (
            transition?.CurrentEncounterTemplateId is Guid selected
            && sources.All(c => c.TemplateId != selected)
            && _templates.GetCardInfo(selected) is { } info
        )
        {
            var step = new RunSkillCardSnapshot(
                selected.ToString(),
                selected,
                info.Type,
                RunSkillCardOwner.None,
                RunSkillCardSection.Other,
                info.StartingTier,
                info.Size
            );
            sources.Add(step);
            acquired.Add(step.InstanceId);
        }
        var candidates = new List<Candidate>();
        var acquisitions =
            new Dictionary<
                (string Source, Guid? Template, RunSkillSpawnCategory Category),
                string
            >();
        foreach (var source in sources)
        {
            var abilities = OwnedSkill(source)
                ? Skill(source)?.GetActiveAbilities(source.Tier)
                : _templates.GetCardInfo(source.TemplateId)?.SpawnAbilities;
            foreach (var ability in abilities ?? [])
            {
                if (
                    ability.WorksIn == RunSkillEffectWorksIn.CombatOnly
                    || !DayMatches(ability.DayPrerequisite)
                )
                    continue;
                if (
                    ability.CardCountPrerequisite is { } count
                    && (
                        Count(count.Section, count.Condition, prior) is not int n
                        || !Compare(n, count.Comparison, count.Amount)
                    )
                )
                    continue;
                var triggers = Triggers(ability.Trigger, source).Distinct().ToArray();
                if (ability.TriggerSourceTierPrerequisite is { } tiers)
                    triggers = triggers
                        .Where(t =>
                            t.Tier.HasValue
                            && tiers.AllowedTiers.Contains(t.Tier.Value) != tiers.IsNot
                        )
                        .ToArray();
                foreach (var action in ability.Actions.OfType<Spawn>().Where(a => a.TargetsPlayer))
                {
                    var context = action.SpawnContext;
                    var groups = context.Groups.Where(g => DayMatches(g.DayPrerequisite)).ToArray();
                    if (context.Groups.Count != 0 && groups.Length == 0)
                        continue;
                    context = (context with { Groups = groups }).Infer(_templates);
                    int Limit(RunSkillValueSpec spec) => (int)(Value(source, spec) ?? 0);
                    var groupTotal =
                        groups.Length > 0 && groups.All(g => g.Limit != null)
                            ? groups.Sum(g => Limit(g.Limit!))
                            : (int?)null;
                    var capacity =
                        context.Limit == null
                            ? groupTotal ?? 1
                            : Math.Min(Limit(context.Limit), groupTotal ?? int.MaxValue);
                    if (capacity <= 0 || triggers.Length == 0)
                        continue;
                    // A purchase and selection can both describe the same acquisition, even when wrapped in Or.
                    var activations = triggers.Length;
                    if (
                        ResolveAcquisitionTriggerTag(ability.Trigger) is { } acquisitionTag
                        && triggers.Any(t => t.Id == source.InstanceId)
                    )
                    {
                        var key = (
                            source.InstanceId,
                            context.FixedSingleTemplateId,
                            context.InferredCategory
                        );
                        if (acquisitions.TryGetValue(key, out var seen) && seen != acquisitionTag)
                            activations--;
                        else
                            acquisitions[key] = acquisitionTag;
                    }
                    if (activations <= 0)
                        continue;
                    if (groups.Length > 1 && groupTotal.HasValue && capacity == groupTotal)
                    {
                        foreach (var g in groups)
                        {
                            var single = new RunSkillSpawnContextSpec(
                                [g],
                                context.SelectionMethod,
                                g.Limit
                            ).Infer(_templates);
                            candidates.Add(
                                new(source, ability.Id, single, Limit(g.Limit!) * activations)
                            );
                        }
                    }
                    else
                        candidates.Add(new(source, ability.Id, context, capacity * activations));
                }
            }
        }
        MatchSpawns(spawned, candidates);

        IEnumerable<(string? Id, CardTier? Tier)> Triggers(
            RunSkillTriggerSpec trigger,
            RunSkillCardSnapshot source
        )
        {
            string self = source.InstanceId;
            switch (trigger)
            {
                case Trigger.Or either:
                    foreach (var child in either.Children)
                    foreach (var match in Triggers(child, source))
                        yield return match;
                    break;
                case Trigger.CardSelected when acquired.Contains(self):
                    yield return (self, source.Tier);
                    break;
                case Trigger.CardPurchased buy:
                    foreach (var id in acquired)
                        if ((!buy.TargetSelfOnly || id == self) && (!buy.ExcludeSelf || id != self))
                        {
                            var c = id == self ? source : Cards.GetValueOrDefault(id);
                            if (c != null && (buy.SubjectCondition?.Evaluate(Match(c)) ?? true))
                                yield return (id, c.Tier);
                        }
                    break;
                case Trigger.CardSold sale:
                    foreach (var sold in events.OfType<RunSkillCardSoldEvent>())
                        if (
                            (!sale.ExcludeSelf || sold.InstanceId != self)
                            && Cards.TryGetValue(sold.InstanceId, out var card)
                            && (sale.SubjectCondition?.Evaluate(Match(card)) ?? true)
                        )
                            yield return (sold.InstanceId, card.Tier);
                    break;
                case Trigger.CardUpgraded up:
                    foreach (var e in events)
                    {
                        var id = e switch
                        {
                            RunSkillCardUpgradedEvent u => u.InstanceId,
                            RunSkillCardFusedEvent f when !up.ExcludeFusion => f.FusedInstanceId,
                            _ => null,
                        };
                        if (id != null && (!up.TargetSelfOnly || id == self))
                            yield return (id, Cards.GetValueOrDefault(id)?.Tier);
                    }
                    break;
                case Trigger.DayStarted when events.Any(e => e is RunSkillRunDayChangedEvent):
                case Trigger.HourStarted when events.Any(e => e is RunSkillRunHourChangedEvent):
                    yield return (null, null);
                    break;
                case Trigger.PlayerAttributeChanged change
                    when change.TargetSelf
                        && changes.TryGetValue(change.AttributeType, out var diff)
                        && diff != 0:
                    if (
                        change.ChangeType == null
                        || string.Equals(
                            change.ChangeType,
                            "Any",
                            StringComparison.OrdinalIgnoreCase
                        )
                        || (
                            diff > 0
                                ? change.ChangeType is "Gain" or "Increase" or "Increased"
                                : change.ChangeType is "Loss" or "Decrease" or "Decreased"
                        )
                    )
                        yield return (null, null);
                    break;
                case Trigger.FightEnded fight when fightEnded:
                    if (
                        (
                            fight.CombatType == null
                            || pve.HasValue && fight.CombatType == (pve.Value ? "PVE" : "PVP")
                        )
                        && (
                            fight.CombatOutcome == null
                            || won.HasValue && fight.CombatOutcome == (won.Value ? "Win" : "Loss")
                        )
                    )
                        yield return (null, combatTier);
                    break;
                case Trigger.EncounterSelected when transition != null:
                case Trigger.EncounterCardsDealt when events.Any(e => e is RunSkillCardDealtEvent):
                    var condition = trigger is Trigger.EncounterSelected sel
                        ? sel.EncounterCondition
                        : ((Trigger.EncounterCardsDealt)trigger).EncounterCondition;
                    if (encounter.HasValue && _templates.GetCardInfo(encounter.Value) is { } info)
                    {
                        var ctx = new RunSkillCardMatchContext(
                            info.TemplateId,
                            info.Type,
                            info.Size,
                            info.StartingTier,
                            info.Tags,
                            info.HiddenTags,
                            info.Heroes
                        );
                        if (condition?.Evaluate(ctx) ?? true)
                            yield return (null, ctx.Tier);
                    }
                    else if (condition == null)
                        yield return (null, null);
                    break;
            }
        }
    }

    private void MatchSpawns(List<RunSkillCardMatchContext> spawns, List<Candidate> candidates)
    {
        // Consume forced edges first. Removing a full source can force another edge.
        while (spawns.Count > 0)
        {
            var edges = spawns.Select(s => candidates.Where(c => c.Accepts(s)).ToArray()).ToArray();
            int forced = Array.FindIndex(edges, e => e.Length <= 1);
            if (forced >= 0)
            {
                if (edges[forced].Length == 1)
                    Claim(edges[forced][0], 1);
                spawns.RemoveAt(forced);
                continue;
            }
            var component = new HashSet<Candidate>(edges[0]);
            int size;
            do
            {
                size = component.Count;
                foreach (var edge in edges)
                    if (edge.Any(component.Contains))
                        component.UnionWith(edge);
            } while (component.Count > size);
            var indices = Enumerable
                .Range(0, edges.Length)
                .Where(i => edges[i].Any(component.Contains))
                .ToArray();
            // For a saturated, interchangeable component the per-source totals are
            // invariant under every assignment. Never choose an arbitrary partial match.
            if (
                component
                    .Select(c =>
                        (
                            c.Source.InstanceId,
                            c.Context.InferredCategory,
                            c.Context.FixedSingleTemplateId
                        )
                    )
                    .Distinct()
                    .Count() == 1
                && indices.All(i => edges[i].Length == component.Count)
            )
            {
                // Multiple effects on one source have the same visible bucket. Only their combined amount is known.
                var total = Math.Min(indices.Length, component.Sum(c => c.Remaining));
                Claim(
                    component.First(),
                    total,
                    string.Join(
                        ",",
                        component
                            .Select(c => c.Effect)
                            .Distinct()
                            .OrderBy(id => id, StringComparer.Ordinal)
                    )
                );
            }
            else if (
                indices.Length == component.Sum(c => c.Remaining)
                && indices.All(i => edges[i].Length == component.Count)
                && (
                    indices.All(i => spawns[i].TemplateId == spawns[0].TemplateId)
                    || component.Select(c => c.Context.InferredCategory).Distinct().Count() == 1
                )
            )
            {
                foreach (var candidate in component)
                    Claim(candidate, candidate.Remaining);
            }
            else
                Reject(
                    RunSkillImpactIssue.SpawnCollisionAmbiguous,
                    component.Select(c => c.Source.InstanceId),
                    indices.Length
                );
            foreach (var i in indices.Reverse())
                spawns.RemoveAt(i);
        }
        void Claim(Candidate candidate, int amount, string? combinedEffects = null)
        {
            if (combinedEffects == null)
                candidate.Remaining -= amount;
            if (!OwnedSkill(candidate.Source))
                return;
            var context = candidate.Context;
            var id = context.FixedSingleTemplateId;
            Credit(
                new(
                    RunSkillImpactKind.Spawn,
                    amount,
                    candidate.Source.InstanceId,
                    combinedEffects ?? candidate.Effect,
                    _message,
                    Category: context.InferredCategory,
                    TemplateId: id,
                    EnglishTitle: id.HasValue
                        ? _templates.GetCardInfo(id.Value)?.EnglishTitle
                        : null
                )
            );
        }
    }
}

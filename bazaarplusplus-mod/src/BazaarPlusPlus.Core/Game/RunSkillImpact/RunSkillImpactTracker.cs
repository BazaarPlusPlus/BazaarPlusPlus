using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public sealed partial class RunSkillImpactTracker(
    IRunSkillTemplateProvider templates,
    RunSkillImpactPersistedState? restored = null
)
{
    private readonly IRunSkillTemplateProvider _templates = templates;
    public RunSkillImpactPersistedState State { get; } = restored ?? new();
    private Dictionary<string, RunSkillCardSnapshot> Cards => State.Cards;
    private string? _message;
    private readonly Dictionary<string, int> _combatStart = new();
    private readonly Dictionary<string, int> _combatChanges = new();

    public RunSkillImpactRecord? TryGetRecord(string id) =>
        State.Ledger.TryGetValue(id, out var entries) ? new(entries.ToArray()) : null;

    private void Credit(RunSkillImpactEntry entry)
    {
        if (entry.Amount <= 0)
            return;
        if (!State.Ledger.TryGetValue(entry.SourceId, out var list))
            State.Ledger[entry.SourceId] = list = [];
        list.Add(entry);
    }

    private static bool OwnedSkill(RunSkillCardSnapshot card) =>
        card.Type == CardType.Skill
        && card.Owner == RunSkillCardOwner.Player
        && card.IsEquipped
        && card.Section != RunSkillCardSection.SelectionSet;

    private static bool Inventory(RunSkillCardSnapshot card) =>
        card.Owner == RunSkillCardOwner.Player
        && card.Section is RunSkillCardSection.Hand or RunSkillCardSection.Stash;

    private RunSkillTemplate? Skill(RunSkillCardSnapshot card) =>
        OwnedSkill(card) ? _templates.GetSkillTemplate(card.TemplateId) : null;

    private RunSkillAbilitySpec? Ability(string? source, string effect, bool combat = false)
    {
        if (source == null || !Cards.TryGetValue(source, out var card))
            return null;
        return Skill(card)
            ?.GetActiveAbilities(card.Tier)
            .FirstOrDefault(a =>
                a.Id == effect
                && a.WorksIn
                    != (
                        combat
                            ? RunSkillEffectWorksIn.OutOfCombatOnly
                            : RunSkillEffectWorksIn.CombatOnly
                    )
            );
    }

    private RunSkillCardMatchContext Match(RunSkillCardSnapshot card)
    {
        var info = _templates.GetCardInfo(card.TemplateId);
        var tags = new EffectiveCardTags(card.Tags, info?.Tags, null, null, null, null);
        return new(
            card.TemplateId,
            card.Type,
            card.Size,
            card.Tier,
            tags.Tags ?? [],
            (card.HiddenTags ?? []).Union(info?.HiddenTags ?? []).ToArray(),
            info?.Heroes ?? []
        );
    }

    private int? Count(
        RunSkillSectionScope section,
        RunSkillCardCondition? condition,
        IEnumerable<RunSkillCardSnapshot> cards
    )
    {
        if (section == RunSkillSectionScope.Other || condition is RunSkillCardCondition.Unsupported)
            return null;
        return cards.Count(c =>
            (
                section switch
                {
                    RunSkillSectionScope.SelectionSet => c.Section
                        == RunSkillCardSection.SelectionSet,
                    RunSkillSectionScope.SelfHandAndStash => Inventory(c),
                    RunSkillSectionScope.SelfStash => Inventory(c)
                        && c.Section == RunSkillCardSection.Stash,
                    RunSkillSectionScope.SelfSkills => OwnedSkill(c),
                    RunSkillSectionScope.SelfBoard => (
                        Inventory(c) && c.Section == RunSkillCardSection.Hand
                    ) || OwnedSkill(c),
                    _ => Inventory(c) && c.Section == RunSkillCardSection.Hand,
                }
            ) && (condition == null || condition.Evaluate(Match(c)))
        );
    }

    private double? Value(
        RunSkillCardSnapshot source,
        RunSkillValueSpec spec,
        IEnumerable<RunSkillCardSnapshot>? cardsOverride = null
    ) =>
        spec.Evaluate(
            name =>
                source.Attributes?.TryGetValue(name, out var n) == true
                    ? n
                    : _templates
                        .GetSkillTemplate(source.TemplateId)
                        ?.GetTierAttribute(name, source.Tier),
            (section, condition) => Count(section, condition, cardsOverride ?? Cards.Values)
        );

    public void ObserveGameStateSync(RunSkillGameStateSyncInput sync)
    {
        Cards.Clear();
        State.PlayerAttributes.Clear();
        State.BaseBuyPrices.Clear();
        State.ActiveAuraTargets.Clear();
        foreach (var pair in sync.PlayerAttributes)
            State.PlayerAttributes[pair.Key] = pair.Value;
        foreach (var card in sync.Cards)
        {
            Cards[card.InstanceId] = card;
            RememberPrice(card);
        }
        foreach (
            var id in State
                .CardDiscountEffects.Keys.Where(id => !State.BaseBuyPrices.ContainsKey(id))
                .ToArray()
        )
            State.CardDiscountEffects.Remove(id);
        State.Day = sync.Day;
        State.Hour = sync.Hour;
        SetEncounter(sync.CurrentEncounterTemplateId, sync.EncounterTier, sync.RerollRules);
        State.RerollsRemaining = sync.RerollsRemaining;
        State.EncounterRerollsUsed =
            sync.EncounterRerollsUsed
            ?? Math.Max(
                0,
                State.CurrentEncounterRerollRules?.TotalAllowedRerolls - sync.RerollsRemaining ?? 0
            );
        State.CurrentDisplayedRerollCost = sync.DisplayedRerollCost;
        State.CurrentSelectionIsFree = sync.SelectionIsFree;
        if (sync.ActiveAuras != null)
            ApplyAuras(sync.ActiveAuras);
        else
            ReconcileAuras();
    }

    private void SetEncounter(Guid? id, CardTier? tier, RunRerollRules? rules)
    {
        State.Encounter = id;
        var info = id.HasValue ? _templates.GetCardInfo(id.Value) : null;
        State.EncounterTier = tier ?? info?.StartingTier;
        State.CurrentEncounterRerollRules = rules ?? info?.EncounterRerollRules;
        State.CurrentSelectionIsFree = false;
        State.RerollsRemaining = null;
        State.EncounterRerollsUsed = 0;
        State.CurrentDisplayedRerollCost = null;
    }

    public void ObserveCombatSim(RunSkillCombatSimInput combat)
    {
        _message = combat.MessageId;
        State.LastCombatWasPve = combat.IsPve;
        State.LastCombatWinner = combat.PlayerWon;
        State.LastCombatTier = combat.EncounterTier ?? State.EncounterTier;
        for (var i = 0; i < combat.Frames.Count; i++)
        {
            var frame = combat.Frames[i];
            // Permanent can only credit effects targeting the player. Aura and attribute
            // updates are frame-local evidence, never carried to the next frame.
            if (frame.EffectExecutions.Count == 0)
                continue;
            _combatStart.Clear();
            _combatChanges.Clear();
            for (var j = 0; j < frame.PlayerAttributeUpdates.Count; j++)
            {
                var update = frame.PlayerAttributeUpdates[j];
                _combatStart.TryAdd(update.AttributeType, update.PreviousValue);
                _combatChanges[update.AttributeType] =
                    update.CurrentValue - _combatStart[update.AttributeType];
            }
            Permanent(frame.EffectExecutions, frame.AuraExecutions ?? [], _combatChanges, true);
        }
    }

    public void ObserveGameSim(RunSkillGameSimInput sim)
    {
        _message = sim.MessageId;
        var events = sim.Events;
        var changes = new Dictionary<string, int>();
        if (sim.PlayerAttributes != null)
            foreach (var pair in sim.PlayerAttributes)
                if (State.PlayerAttributes.TryGetValue(pair.Key, out var before))
                    changes[pair.Key] = pair.Value - before;
        var reroll = IsReroll(sim);
        var prior = events.Any(e =>
            e is RunSkillCardSpawnedEvent or RunSkillPlayerIncomeGainedEvent
        )
            ? Cards.Values.ToArray()
            : Array.Empty<RunSkillCardSnapshot>();
        foreach (var e in events)
        {
            switch (e)
            {
                case RunSkillCardSpawnedEvent s:
                    AddCard(s.InstanceId, s.TemplateId, s.Type, s.Owner, s.Section);
                    break;
                case RunSkillCardDealtEvent d:
                    AddCard(
                        d.InstanceId,
                        d.TemplateId,
                        d.Type,
                        RunSkillCardOwner.None,
                        RunSkillCardSection.SelectionSet
                    );
                    break;
                case RunSkillRunDayChangedEvent d:
                    State.Day = d.NewDay;
                    break;
                case RunSkillRunHourChangedEvent h:
                    State.Hour = h.NewHour;
                    break;
            }
        }
        foreach (var e in events)
        {
            switch (e)
            {
                case RunSkillCardPurchasedEvent p when Cards.TryGetValue(p.InstanceId, out var c):
                    Cards[p.InstanceId] = c with { Owner = p.Owner, Section = p.Section };
                    break;
                case RunSkillPlayerSkillEquippedEvent p
                    when Cards.TryGetValue(p.InstanceId, out var c):
                    Cards[p.InstanceId] = c with
                    {
                        Owner = p.Owner,
                        Section = RunSkillCardSection.Other,
                        IsEquipped = true,
                    };
                    break;
                case RunSkillCardMovedEvent m when Cards.TryGetValue(m.InstanceId, out var c):
                    Cards[m.InstanceId] = c with { Owner = m.Owner, Section = m.ToSection };
                    break;
                case RunSkillCardUpgradedEvent u when Cards.TryGetValue(u.InstanceId, out var c):
                    Cards[u.InstanceId] = c with { Tier = u.NewTier };
                    break;
                case RunSkillCardFusedEvent f:
                    Fuse(f);
                    break;
            }
        }
        foreach (var update in sim.Cards ?? [])
            UpdateCard(update);
        foreach (var deal in events.OfType<RunSkillCardDealtEvent>())
            if (Cards.TryGetValue(deal.InstanceId, out var dealt))
                RememberPrice(dealt with { Section = RunSkillCardSection.SelectionSet });

        var effects = events.OfType<RunSkillEffectExecutedEvent>().ToArray();
        var auras = events.OfType<RunSkillEffectAuraExecutedEvent>().ToArray();
        var spentGold =
            events
                .OfType<RunSkillCardPurchasedEvent>()
                .Any(p => p.Owner == RunSkillCardOwner.Player && p.BuyPrice > 0)
            || reroll && State.CurrentDisplayedRerollCost > 0;
        Permanent(effects, auras, changes, false, spentGold);
        Upgrades(effects, events.OfType<RunSkillCardUpgradedEvent>().ToArray());
        Spawns(sim, prior, changes);
        // A transaction can remove its own aura. Include both sides as evidence until settlement.
        var coverage = new HashSet<RunSkillAuraTarget>(State.ActiveAuraTargets);
        ApplyAuras(auras, coverage);
        SettleGold(sim, effects, coverage, reroll, changes, prior);

        if (sim.PlayerAttributes != null)
            foreach (var pair in sim.PlayerAttributes)
                State.PlayerAttributes[pair.Key] = pair.Value;
        foreach (var e in events)
        {
            switch (e)
            {
                case RunSkillCardPurchasedEvent p:
                    ForgetPrice(p.InstanceId);
                    break;
                case RunSkillCardSoldEvent s:
                    RemoveCard(s.InstanceId);
                    break;
                case RunSkillCardDisposedEvent d:
                    RemoveCard(d.InstanceId);
                    break;
                case RunSkillCardFusedEvent f when f.SelectedInstanceId != f.FusedInstanceId:
                    RemoveCard(f.SelectedInstanceId);
                    break;
                case RunSkillStateTransitionedEvent t:
                    SetEncounter(t.CurrentEncounterTemplateId, sim.EncounterTier, sim.RerollRules);
                    break;
            }
        }
        State.CurrentEncounterRerollRules = sim.RerollRules ?? State.CurrentEncounterRerollRules;
        State.EncounterTier = sim.EncounterTier ?? State.EncounterTier;
        State.RerollsRemaining =
            sim.RerollsRemaining ?? (reroll ? State.RerollsRemaining - 1 : State.RerollsRemaining);
        State.CurrentSelectionIsFree = sim.SelectionIsFree ?? State.CurrentSelectionIsFree;
        State.CurrentDisplayedRerollCost =
            events.OfType<RunSkillRerollCostChangedEvent>().LastOrDefault()?.NewCost
            ?? sim.DisplayedRerollCost
            ?? State.CurrentDisplayedRerollCost;
    }

    private void AddCard(
        string id,
        Guid template,
        CardType type,
        RunSkillCardOwner owner,
        RunSkillCardSection section
    )
    {
        var info = _templates.GetCardInfo(template);
        Cards[id] = new(
            id,
            template,
            type,
            owner,
            section,
            info?.StartingTier
                ?? (
                    type == CardType.Skill
                        ? _templates.GetSkillTemplate(template)?.StartingTier
                        : null
                )
                ?? CardTier.Bronze,
            info?.Size ?? CardSize.Small
        );
    }

    private void UpdateCard(RunSkillCardUpdate update)
    {
        if (!Cards.TryGetValue(update.InstanceId, out var card))
            return;
        var attributes = card.Attributes;
        if (update.Attributes != null)
        {
            var values =
                attributes == null
                    ? new Dictionary<string, int>()
                    : new Dictionary<string, int>(attributes);
            foreach (var delta in update.Attributes)
                if (delta.Kind == RunSkillAttributeDeltaKind.Delete)
                    values.Remove(delta.AttributeName);
                else
                    values[delta.AttributeName] = delta.Value;
            attributes = values;
        }
        Cards[card.InstanceId] = card with
        {
            Attributes = attributes,
            Tier = update.Tier ?? card.Tier,
            Size = update.Size ?? card.Size,
            Tags = update.Tags ?? card.Tags,
            HiddenTags = update.HiddenTags ?? card.HiddenTags,
            Owner = update.Owner ?? card.Owner,
            Section = update.Section ?? card.Section,
        };
    }

    private void Fuse(RunSkillCardFusedEvent f)
    {
        var survivor = f.FusedInstanceId;
        if (
            !Cards.TryGetValue(survivor, out var card)
            && !Cards.TryGetValue(f.SelectedInstanceId, out card)
        )
            return;
        Cards[survivor] = card with { InstanceId = survivor, Tier = f.NewTier };
        if (survivor == f.SelectedInstanceId)
            return;
        if (Cards.TryGetValue(f.SelectedInstanceId, out var selected))
            Cards[f.SelectedInstanceId] = selected with { IsEquipped = false };
        if (!State.Ledger.Remove(f.SelectedInstanceId, out var prior))
            return;
        if (!State.Ledger.TryGetValue(survivor, out var ledger))
            State.Ledger[survivor] = ledger = [];
        ledger.AddRange(prior);
    }

    private void ForgetPrice(string id)
    {
        State.BaseBuyPrices.Remove(id);
        State.CardDiscountEffects.Remove(id);
    }

    private void RemoveCard(string id)
    {
        Cards.Remove(id);
        ForgetPrice(id);
        State.ActiveAuraTargets.RemoveWhere(t => t.TargetId == id || t.SourceId == id);
    }
}

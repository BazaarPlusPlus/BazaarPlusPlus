using BazaarPlusPlus.Core.Cards;
using Aura = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAuraActionSpec;
using Kind = BazaarPlusPlus.Game.RunSkillImpact.RunSkillImpactKind;
using Op = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAttributeOp;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public sealed partial class RunSkillImpactTracker
{
    private void RememberPrice(RunSkillCardSnapshot card)
    {
        if (
            card.Type == CardType.Item
            && card.Section == RunSkillCardSection.SelectionSet
            && _templates
                .GetCardInfo(card.TemplateId)
                ?.ResolveBaseBuyPrice(card.Tier, card.Size, _templates.GetStandardItemBuyPrice)
                is int price
        )
            State.BaseBuyPrices[card.InstanceId] = price;
    }

    private void ApplyAuras(
        IEnumerable<RunSkillEffectAuraExecutedEvent> events,
        HashSet<RunSkillAuraTarget>? coverage = null
    )
    {
        foreach (var e in events)
        {
            if (e.SourceInstanceId == null)
                continue;
            foreach (var target in e.AppliedTo)
            {
                var link = new RunSkillAuraTarget(
                    e.SourceInstanceId,
                    e.EffectId,
                    target.InstanceId
                );
                State.ActiveAuraTargets.Add(link);
                coverage?.Add(link);
            }
            foreach (var target in e.RemovedFrom)
            {
                var link = new RunSkillAuraTarget(
                    e.SourceInstanceId,
                    e.EffectId,
                    target.InstanceId
                );
                State.ActiveAuraTargets.Remove(link);
                coverage?.Add(link);
            }
        }
    }

    private IEnumerable<(RunSkillCardSnapshot Skill, RunSkillAuraSpec Aura)> Auras()
    {
        foreach (var card in Cards.Values.Where(OwnedSkill))
        foreach (var aura in Skill(card)?.GetActiveAuras(card.Tier) ?? [])
            if (aura.WorksIn != RunSkillEffectWorksIn.CombatOnly)
                yield return (card, aura);
    }

    private void ReconcileAuras()
    {
        foreach (var (source, aura) in Auras())
        {
            switch (aura.Action)
            {
                case Aura.IncomeAura { TargetsPlayer: true }:
                case Aura.RerollCostAura { TargetsPlayer: true }:
                    State.ActiveAuraTargets.Add(new(source.InstanceId, aura.Id, null));
                    break;
                case Aura.SellPriceAura sell:
                    Cover(Cards.Values.Where(Inventory), sell.TargetCondition);
                    break;
                case Aura.BuyPriceAura buy:
                    var freeAura =
                        buy.Operation == Op.Multiply
                        && buy.Value is RunSkillValueSpec.Fixed { Value: 0 };
                    Cover(
                        Cards.Values.Where(c =>
                            c.Section == RunSkillCardSection.SelectionSet
                            && (
                                !freeAura
                                || (
                                    c.Attributes?.TryGetValue("BuyPrice", out var livePrice) == true
                                    && livePrice == 0
                                )
                            )
                        ),
                        buy.TargetCondition
                    );
                    break;
            }
            void Cover(IEnumerable<RunSkillCardSnapshot> targets, RunSkillCardCondition? condition)
            {
                foreach (var c in targets)
                    if (c.Type == CardType.Item && (condition?.Evaluate(Match(c)) ?? true))
                        State.ActiveAuraTargets.Add(new(source.InstanceId, aura.Id, c.InstanceId));
            }
        }
    }

    private bool IsReroll(RunSkillGameSimInput sim)
    {
        if (sim.IsRerollCommandResponse)
            return true;
        if (
            State.Encounter == null && State.CurrentEncounterRerollRules == null
            || sim.Events.Any(e =>
                e
                    is RunSkillStateTransitionedEvent
                        or RunSkillCardPurchasedEvent
                        or RunSkillCardSoldEvent
                        or RunSkillCardFusedEvent
            )
        )
            return false;
        return sim.RerollsRemaining < State.RerollsRemaining
            || sim.Events.Any(e => e is RunSkillCardDealtEvent)
                && sim.Events.Any(e =>
                    e is RunSkillRerollCostChangedEvent
                    || e is RunSkillCardDisposedEvent d
                        && Cards.GetValueOrDefault(d.InstanceId)?.Section
                            == RunSkillCardSection.SelectionSet
                );
    }

    private void SettleGold(
        RunSkillGameSimInput sim,
        RunSkillEffectExecutedEvent[] effects,
        HashSet<RunSkillAuraTarget> coverage,
        bool reroll,
        Dictionary<string, int> changes,
        RunSkillCardSnapshot[] prior
    )
    {
        foreach (var e in effects)
        {
            if (
                e.TargetCardInstanceId is not { } target
                || Ability(e.SourceInstanceId, e.EffectId) is not { } ability
            )
                continue;
            foreach (
                var modify in ability.Actions.OfType<RunSkillAbilityActionSpec.CardBuyPriceModify>()
            )
            {
                if (Value(Cards[e.SourceInstanceId!], modify.Value) is not double value)
                    continue;
                if (!State.CardDiscountEffects.TryGetValue(target, out var list))
                    State.CardDiscountEffects[target] = list = [];
                list.Add(new(e.SourceInstanceId!, e.EffectId, modify.Operation, value));
            }
        }
        if (
            !reroll
            && !sim.Events.Any(e =>
                e
                    is RunSkillPlayerIncomeGainedEvent
                        or RunSkillCardSoldEvent
                        or RunSkillCardPurchasedEvent
            )
        )
            return;
        var auras = Auras().ToArray();
        foreach (var e in sim.Events)
        {
            switch (e)
            {
                case RunSkillPlayerIncomeGainedEvent income:
                    Allocate(Kind.Income, income.Amount, Collect(Kind.Income, null), null);
                    break;
                case RunSkillCardSoldEvent sold:
                    Allocate(
                        Kind.Sell,
                        sold.SellPrice,
                        Collect(Kind.Sell, sold.InstanceId),
                        sold.InstanceId
                    );
                    break;
                case RunSkillCardPurchasedEvent p
                    when p.Owner == RunSkillCardOwner.Player
                        && !State.CurrentSelectionIsFree
                        && sim.SelectionIsFree != true:
                    if (
                        State.BaseBuyPrices.TryGetValue(p.InstanceId, out var price)
                        && price > p.BuyPrice
                    )
                    {
                        var discounts = Collect(Kind.Purchase, p.InstanceId);
                        if (State.CardDiscountEffects.TryGetValue(p.InstanceId, out var applied))
                            discounts.AddRange(applied);
                        Purchase(p.InstanceId, price, p.BuyPrice, discounts);
                    }
                    break;
            }
        }
        if (reroll)
        {
            var rules = State.CurrentEncounterRerollRules ?? sim.RerollRules;
            var modifiers = Collect(Kind.Reroll, null);
            int? paidCost =
                State.CurrentDisplayedRerollCost
                ?? (
                    changes.TryGetValue("Gold", out var goldDelta) && goldDelta <= 0
                        ? -goldDelta
                        : (int?)null
                );
            if (paidCost is int paid)
            {
                int basis =
                    rules?.StartingCost is int start
                        ? Math.Min(
                            rules.CostMax ?? int.MaxValue,
                            start + State.EncounterRerollsUsed * (rules.CostIncrease ?? 0)
                        )
                    : paid > 0 ? paid + modifiers.Sum(d => (int)d.Value)
                    : 0;
                Allocate(Kind.Reroll, Math.Max(0, basis - paid), modifiers, null);
            }
            State.EncounterRerollsUsed++;
        }

        List<RunSkillDiscount> Collect(Kind kind, string? target)
        {
            var result = new List<RunSkillDiscount>();
            foreach (var (source, aura) in auras)
            {
                var covered = coverage.Contains(new(source.InstanceId, aura.Id, target));
                var (op, spec) = (kind, aura.Action) switch
                {
                    (Kind.Income, Aura.IncomeAura { TargetsPlayer: true } a) => (Op.Add, a.Value),
                    (Kind.Sell, Aura.SellPriceAura { Operation: Op.Add } a) => (Op.Add, a.Value),
                    (Kind.Reroll, Aura.RerollCostAura { TargetsPlayer: true } a) => (
                        Op.Add,
                        a.Value
                    ),
                    (Kind.Purchase, Aura.BuyPriceAura a) => (a.Operation, a.Value),
                    _ => (Op.Other, (RunSkillValueSpec?)null),
                };
                if (
                    spec == null
                    || (
                        kind == Kind.Income && prior.Length > 0
                            ? Value(source, spec, prior)
                            : Value(source, spec)
                    )
                        is not double n
                )
                    continue;
                if (
                    !covered
                    && !(
                        kind == Kind.Purchase
                        && op == Op.Multiply
                        && n == 0
                        && effects.Any(e =>
                            e.SourceInstanceId == source.InstanceId
                            && (
                                e.TargetCardInstanceId == null
                                || e.TargetCardInstanceId == target
                                || e.TargetCardInstanceId == source.InstanceId
                            )
                        )
                    )
                )
                    continue;
                result.Add(
                    new(source.InstanceId, aura.Id, op, kind == Kind.Reroll ? Math.Abs(n) : n)
                );
            }
            return result;
        }
    }

    private void Allocate(
        Kind kind,
        int available,
        List<RunSkillDiscount> modifiers,
        string? target
    )
    {
        modifiers.RemoveAll(d => d.Value < 1);
        if (available <= 0 || modifiers.Count == 0)
            return;
        if (modifiers.Count > 1 && modifiers.Sum(d => (int)d.Value) > available)
        {
            Reject(
                RunSkillImpactIssue.GoldAmbiguous,
                modifiers.Select(d => d.SourceId),
                available,
                kind.ToString()
            );
            return;
        }
        foreach (var d in modifiers)
            Credit(
                new(
                    kind,
                    Math.Min(available, (int)d.Value),
                    d.SourceId,
                    d.EffectId,
                    _message,
                    TargetId: target
                )
            );
    }

    private void Purchase(string target, int price, int paid, List<RunSkillDiscount> discounts)
    {
        var subtract = discounts.Where(d => d.Operation == Op.Subtract && d.Value > 0).ToArray();
        var multiply = discounts
            .Where(d => d.Operation == Op.Multiply && d.Value is > 0 and < 1)
            .OrderBy(d => d.SourceId, StringComparer.Ordinal)
            .ToArray();
        var free = discounts
            .Where(d => d.Operation == Op.Multiply && d.Value == 0 && paid == 0)
            .ToArray();
        paid = Math.Max(0, paid);
        if (subtract.Length > 1 && subtract.Sum(d => (int)d.Value) > price - paid)
        {
            Reject(
                RunSkillImpactIssue.GoldAmbiguous,
                subtract.Select(d => d.SourceId),
                price - paid,
                Kind.Purchase.ToString()
            );
            return;
        }
        foreach (var d in subtract)
            Step(d, price - (int)d.Value);
        foreach (var d in multiply)
        {
            var exact = price * d.Value;
            var next =
                multiply.Length == 1 && free.Length == 0 && Math.Abs(paid - exact) <= 1
                    ? paid
                    : (int)Math.Round(exact, MidpointRounding.ToEven);
            Step(d, next);
        }
        if (free.Length == 1)
            Step(free[0], 0);
        else if (free.Length > 1 && price > 0)
            Reject(
                RunSkillImpactIssue.GoldAmbiguous,
                free.Select(d => d.SourceId),
                price,
                Kind.Purchase.ToString()
            );

        void Step(RunSkillDiscount discount, int next)
        {
            next = Math.Max(paid, Math.Min(price, next));
            Credit(
                new(
                    Kind.Purchase,
                    price - next,
                    discount.SourceId,
                    discount.EffectId,
                    _message,
                    TargetId: target
                )
            );
            price = next;
        }
    }
}

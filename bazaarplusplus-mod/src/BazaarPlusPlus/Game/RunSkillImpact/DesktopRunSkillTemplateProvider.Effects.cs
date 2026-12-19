#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect;
using BazaarGameShared.Domain.Effect.Actions;
using BazaarGameShared.Domain.Effect.AuraActions;
using BazaarGameShared.Domain.Effect.Trigger;
using BazaarGameShared.Domain.Prerequisites;
using BazaarGameShared.Domain.Prerequisites.Conditionals;
using BazaarGameShared.Domain.Spawning.SpawningContexts;
using BazaarGameShared.Domain.Targeting;
using ActionSpec = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAbilityActionSpec;
using AuraSpec = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAuraActionSpec;
using Facets = BazaarPlusPlus.GameInterop.Cards.DesktopCardFacets;
using TriggerSpec = BazaarPlusPlus.Game.RunSkillImpact.RunSkillTriggerSpec;

namespace BazaarPlusPlus.Game.RunSkillImpact;

internal sealed partial class DesktopRunSkillTemplateProvider
{
    private static RunSkillEffectWorksIn WorksIn(EEffectWorksIn scope) =>
        scope switch
        {
            EEffectWorksIn.CombatOnly => RunSkillEffectWorksIn.CombatOnly,
            EEffectWorksIn.OutOfCombatOnly => RunSkillEffectWorksIn.OutOfCombatOnly,
            _ => RunSkillEffectWorksIn.Anywhere,
        };

    private static RunSkillAttributeOp Operation(EAttributeModifierOperation operation) =>
        operation switch
        {
            EAttributeModifierOperation.Add => RunSkillAttributeOp.Add,
            EAttributeModifierOperation.Subtract => RunSkillAttributeOp.Subtract,
            EAttributeModifierOperation.Multiply => RunSkillAttributeOp.Multiply,
            EAttributeModifierOperation.AdditiveMultiply => RunSkillAttributeOp.AdditiveMultiply,
            _ => RunSkillAttributeOp.Other,
        };

    private static bool TargetsPlayer(TTargetPlayerBase target) =>
        target
            is TTargetPlayerAbsolute { TargetMode: ETargetPlayerAbsoluteTargetMode.Player }
                or TTargetPlayerRelative { TargetMode: ETargetPlayerRelativeTargetMode.Self }
                or TTargetPlayer
                {
                    TargetMode: ETargetPlayerTargetMode.Self
                        or ETargetPlayerTargetMode.AbsolutePlayer
                        or ETargetPlayerTargetMode.Both
                };

    private static RunSkillAbilitySpec Ability(TCardAbility ability)
    {
        RunTriggerSourceTierPrerequisite? tier = null;
        RunSkillCardCountPrerequisite? count = null;
        foreach (var prerequisite in ability.Prerequisites ?? [])
        {
            switch (prerequisite)
            {
                case TPrerequisiteCardCount
                {
                    Subject: TTargetCardTriggerSource { Conditions: TCardConditionalTier t }
                }:
                    tier = new(Facets.Tier.ToFacetSet(t.Tiers), t.IsNot);
                    break;
                case TPrerequisiteCardCount { Subject: TTargetCardSection section } p
                    when TryComparison(p.Comparison) is { } comparison:
                    count = new(
                        Section(section),
                        Condition(section.Conditions),
                        comparison,
                        p.Amount
                    );
                    break;
            }
        }
        return new(
            ability.Id,
            WorksIn(ability.WorksIn),
            Trigger(ability.Trigger),
            Flatten(ability.Action).Select(ProjectAction).ToArray(),
            Day(ability.Prerequisites),
            tier,
            count
        );
    }

    private static RunDayPrerequisite? Day(List<ITPrerequisite>? prerequisites)
    {
        foreach (var p in prerequisites ?? [])
            if (
                p is TPrerequisiteRun { Conditions: TRunConditionalCurrentDay day }
                && TryComparison(day.ComparisonOperator) is { } comparison
            )
                return new(comparison, (int)day.CurrentDay);
        return null;
    }

    private static RunSkillComparisonOp? TryComparison(EComparisonOperator op) =>
        op switch
        {
            EComparisonOperator.Equal => RunSkillComparisonOp.Equal,
            EComparisonOperator.NotEqual => RunSkillComparisonOp.NotEqual,
            EComparisonOperator.GreaterThan => RunSkillComparisonOp.GreaterThan,
            EComparisonOperator.LessThan => RunSkillComparisonOp.LessThan,
            EComparisonOperator.GreaterThanOrEqual => RunSkillComparisonOp.GreaterThanOrEqual,
            EComparisonOperator.LessThanOrEqual => RunSkillComparisonOp.LessThanOrEqual,
            _ => null,
        };

    private static bool ExcludesSelf(TTargetCardBase subject) =>
        subject
            is TTargetCardSection { ExcludeSelf: true }
                or TTargetCardTriggerSource { ExcludeSelf: true };

    private static TriggerSpec Trigger(TTriggerBase trigger) =>
        trigger switch
        {
            TTriggerOr t => new TriggerSpec.Or(t.Triggers.Select(Trigger).ToArray()),
            TTriggerOnCardPurchased t => new TriggerSpec.CardPurchased(
                Condition(t.Subject.Conditions),
                t.Subject is TTargetCardSelf,
                ExcludesSelf(t.Subject)
            ),
            TTriggerOnCardSold t => new TriggerSpec.CardSold(
                Condition(t.Subject.Conditions),
                ExcludesSelf(t.Subject)
            ),
            TTriggerOnCardSelected => new TriggerSpec.CardSelected(),
            TTriggerOnCardUpgraded t => new TriggerSpec.CardUpgraded(
                t.Subject is TTargetCardSelf,
                t.ExcludeFusion
            ),
            TTriggerOnDayStarted => new TriggerSpec.DayStarted(),
            TTriggerOnHourStarted => new TriggerSpec.HourStarted(),
            TTriggerOnEncounterSelected t => new TriggerSpec.EncounterSelected(
                Condition(t.Conditions)
            ),
            TTriggerOnEncounterCardsDealt t => new TriggerSpec.EncounterCardsDealt(
                Condition(t.Conditions)
            ),
            TTriggerOnFightEnded t => new TriggerSpec.FightEnded(
                t.CombatType?.ToString(),
                t.CombatOutcome == EVictoryCondition.Lose ? "Loss" : t.CombatOutcome?.ToString()
            ),
            TTriggerOnFightStarted t => new TriggerSpec.FightStarted(t.CombatType?.ToString()),
            TTriggerOnPlayerAttributeChanged t => new TriggerSpec.PlayerAttributeChanged(
                t.AttributeType.ToString(),
                t.ChangeType.ToString(),
                TargetsPlayer(t.Subject)
            ),
            TTriggerOnCardQuestCompleted t => new TriggerSpec.CardQuestCompleted(
                t.Subject is TTargetCardSection section
                    && Section(section) == RunSkillSectionScope.SelfHandAndStash
            ),
            _ => new TriggerSpec.Other(),
        };

    private static IEnumerable<ITAction> Flatten(ITAction action)
    {
        if (action is TActionAnd group)
        {
            foreach (var child in group.Actions)
            foreach (var leaf in Flatten(child))
                yield return leaf;
        }
        else
            yield return action;
    }

    private static ActionSpec ProjectAction(ITAction action) =>
        action switch
        {
            TActionPlayerModifyAttribute { Duration: null } a =>
                new ActionSpec.PermanentPlayerAttributeModify(
                    a.AttributeType.ToString(),
                    Operation(a.Operation),
                    Value(a.Value),
                    TargetsPlayer(a.Target)
                ),
            TActionGameSpawnCards { SpawnContext: TSpawnContextQuery query } a =>
                new ActionSpec.SpawnCards(Spawn(query), TargetsPlayer(a.TargetPlayer)),
            TActionCardUpgrade a => new ActionSpec.CardUpgrade(OptionalValue(a.TargetCount)),
            TActionCardModifyAttribute
            {
                Duration: null,
                AttributeType: ECardAttributeType.BuyPrice
            } a => new ActionSpec.CardBuyPriceModify(Operation(a.Operation), Value(a.Value)),
            _ => new ActionSpec.Other(),
        };

    private static RunSkillAuraSpec Aura(TCardAura aura) =>
        new(
            aura.Id,
            WorksIn(aura.WorksIn),
            aura.Action switch
            {
                TAuraActionPlayerModifyAttribute { AttributeType: EPlayerAttributeType.Income } a =>
                    new AuraSpec.IncomeAura(Value(a.Value), TargetsPlayer(a.Target)),
                TAuraActionPlayerModifyAttribute
                {
                    AttributeType: EPlayerAttributeType.RerollCostModifier
                } a => new AuraSpec.RerollCostAura(Value(a.Value), TargetsPlayer(a.Target)),
                TAuraActionCardModifyAttribute { AttributeType: ECardAttributeType.SellPrice } a =>
                    new AuraSpec.SellPriceAura(
                        Operation(a.Operation),
                        Value(a.Value),
                        Condition((a.Target as TTargetCardSection)?.Conditions)
                    ),
                TAuraActionCardModifyAttribute { AttributeType: ECardAttributeType.BuyPrice } a =>
                    new AuraSpec.BuyPriceAura(
                        Operation(a.Operation),
                        Value(a.Value),
                        Condition((a.Target as TTargetCardSection)?.Conditions)
                    ),
                _ => new AuraSpec.Other(),
            }
        );
}

#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Prerequisites.Conditionals;
using BazaarGameShared.Domain.Spawning.SpawnFilters;
using BazaarGameShared.Domain.Spawning.SpawnFilters.Constraints;
using BazaarGameShared.Domain.Spawning.SpawningContexts;
using BazaarGameShared.Domain.Targeting;
using BazaarGameShared.Domain.Values;
using BazaarGameShared.Domain.Values.ReferenceValues;
using CardCondition = BazaarPlusPlus.Game.RunSkillImpact.RunSkillCardCondition;
using Facets = BazaarPlusPlus.GameInterop.Cards.DesktopCardFacets;
using NativeSection = BazaarGameShared.Domain.Targeting.ETargetCardSectionTargetSection;

namespace BazaarPlusPlus.Game.RunSkillImpact;

internal sealed partial class DesktopRunSkillTemplateProvider
{
    private static RunSkillSectionScope Section(TTargetCardSection section) =>
        section.TargetSection switch
        {
            NativeSection.AbsolutePlayerSkills or NativeSection.SelfSkills =>
                RunSkillSectionScope.SelfSkills,
            NativeSection.SelfBoard => RunSkillSectionScope.SelfBoard,
            NativeSection.SelfHandAndStash or NativeSection.AbsolutePlayerHandAndStash =>
                RunSkillSectionScope.SelfHandAndStash,
            NativeSection.SelfHand or NativeSection.AbsolutePlayerHand =>
                RunSkillSectionScope.SelfHand,
            NativeSection.SelfStash or NativeSection.AbsolutePlayerStash =>
                RunSkillSectionScope.SelfStash,
            NativeSection.SelectionSet => RunSkillSectionScope.SelectionSet,
            _ => RunSkillSectionScope.Other,
        };

    private static RunSkillValueSpec? OptionalValue(ITValue? value) =>
        value == null ? null : Value(value);

    private static RunSkillValueSpec Value(ITValue value)
    {
        if (value is TFixedValue number)
            return new RunSkillValueSpec.Fixed(number.Value);
        RunSkillValueModifier? modifier = null;
        if (value is TReferenceValueBase { Modifier: { } m })
        {
            if (m.Value is not TFixedValue operand)
                return new RunSkillValueSpec.Unsupported();
            RunSkillValueModifierMode mode;
            switch (m.ModifyMode)
            {
                case EValueModifierMode.Add:
                    mode = RunSkillValueModifierMode.Add;
                    break;
                case EValueModifierMode.Subtract:
                    mode = RunSkillValueModifierMode.Subtract;
                    break;
                case EValueModifierMode.Multiply:
                    mode = RunSkillValueModifierMode.Multiply;
                    break;
                case EValueModifierMode.Divide:
                    mode = RunSkillValueModifierMode.Divide;
                    break;
                default:
                    return new RunSkillValueSpec.Unsupported();
            }
            modifier = new(mode, operand.Value, m.ShouldRound);
        }
        return value switch
        {
            TReferenceValueCardAttribute { Target: TTargetCardSelf } a =>
                new RunSkillValueSpec.SelfCardAttribute(a.AttributeType.ToString(), modifier),
            TReferenceValueCardAttributeUnscaled { Target: TTargetCardSelf } a =>
                new RunSkillValueSpec.SelfCardAttribute(a.AttributeType.ToString(), modifier),
            TReferenceValueAttributeChange => new RunSkillValueSpec.AttributeChange(modifier),
            TReferenceValueCardCount { Target: TTargetCardSection target } =>
                new RunSkillValueSpec.SectionCardCount(
                    Section(target),
                    Condition(target.Conditions),
                    modifier
                ),
            _ => new RunSkillValueSpec.Unsupported(),
        };
    }

    private static RunSkillListOperator ListOperator(EListComparisonOperator op) =>
        op switch
        {
            EListComparisonOperator.All => RunSkillListOperator.All,
            EListComparisonOperator.None => RunSkillListOperator.None,
            _ => RunSkillListOperator.Any,
        };

    private static CardCondition? Condition(ITCardConditional? condition) =>
        condition switch
        {
            null => null,
            TCardConditionalAnd c => new CardCondition.And(
                c.Conditions.Select(child => Condition(child)!).ToArray()
            ),
            TCardConditionalOr c => new CardCondition.Or(
                c.Conditions.Select(child => Condition(child)!).ToArray()
            ),
            TCardConditionalType c => new CardCondition.CardType(
                [Facets.CapturedType(c.CardType)],
                c.IsNot
            ),
            TCardConditionalId c => new CardCondition.TemplateId([c.Id], c.IsNot),
            TCardConditionalTier c => new CardCondition.Tier(
                Facets.Tier.ToFacetSet(c.Tiers),
                c.IsNot
            ),
            TCardConditionalSize c => new CardCondition.Size(
                Facets.Size.ToFacetSet(c.Sizes),
                c.IsNot
            ),
            TCardConditionalHero c => new CardCondition.Hero(
                Facets.Hero.ToFacetSet(c.Heroes),
                ListOperator(c.Operator)
            ),
            TCardConditionalTag c => new CardCondition.Tag(
                Facets.Tag.ToFacetSet(c.Tags),
                ListOperator(c.Operator)
            ),
            TCardConditionalHiddenTag c => new CardCondition.HiddenTag(
                c.Tags.Select(t => t.ToString()).ToArray(),
                ListOperator(c.Operator)
            ),
            _ => new CardCondition.Unsupported(),
        };

    private static RunSkillSpawnContextSpec Spawn(TSpawnContextQuery query) =>
        new(
            query
                .Groups.Select(group => new RunSkillSpawnGroupSpec(
                    new CardCondition.And(group.Filters.Select(Filter).ToArray()),
                    OptionalValue(group.Limit),
                    Day(group.Prerequisites)
                ))
                .ToArray(),
            query.SelectionMethod.ToString(),
            OptionalValue(query.Limit)
        );

    private static CardCondition Filter(ITSpawnFilter filter) =>
        filter switch
        {
            TSpawnFilterIdList ids => new CardCondition.TemplateId(ids.Ids.ToArray()),
            TSpawnFilterQuery query => Constraint(query.Constraints),
            _ => new CardCondition.Unsupported(),
        };

    private static CardCondition Constraint(IConstraint constraint) =>
        constraint switch
        {
            ConstraintAnd c => new CardCondition.And(c.Constraints.Select(Constraint).ToArray()),
            ConstraintOr c => new CardCondition.Or(c.Constraints.Select(Constraint).ToArray()),
            ConstraintCardType c => new CardCondition.CardType(
                Facets.Type.ToFacetSet(c.Types),
                c.IsNot
            ),
            ConstraintId c => new CardCondition.TemplateId(c.Ids.ToArray(), c.IsNot),
            ConstraintTier c => new CardCondition.Tier(Facets.Tier.ToFacetSet(c.Tiers), c.IsNot),
            ConstraintSize c => new CardCondition.Size(Facets.Size.ToFacetSet(c.Sizes), c.IsNot),
            ConstraintHero c => new CardCondition.Hero(
                Facets.Hero.ToFacetSet(c.Heroes),
                RunSkillListOperator.Any,
                c.IsNot
            ),
            ConstraintTag c => new CardCondition.Tag(
                Facets.Tag.ToFacetSet(c.Tags),
                c.IsNot ? RunSkillListOperator.None : RunSkillListOperator.Any
            ),
            ConstraintHiddenTag c => new CardCondition.HiddenTag(
                c.HiddenTags.Select(t => t.ToString()).ToArray(),
                IsNot: c.IsNot
            ),
            _ => new CardCondition.Unsupported(),
        };
}

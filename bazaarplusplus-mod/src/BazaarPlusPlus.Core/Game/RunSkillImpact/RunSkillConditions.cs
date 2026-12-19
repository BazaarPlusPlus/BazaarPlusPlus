using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public sealed record RunSkillCardMatchContext(
    Guid TemplateId,
    CardType Type,
    CardSize Size,
    CardTier Tier,
    IReadOnlyCollection<CardTag> Tags,
    IReadOnlyCollection<string> HiddenTags,
    IReadOnlyCollection<CardHero> Heroes
);

public abstract record RunSkillCardCondition
{
    public sealed record Any : RunSkillCardCondition;

    public sealed record Unsupported : RunSkillCardCondition;

    public sealed record And(IReadOnlyList<RunSkillCardCondition> Children) : RunSkillCardCondition;

    public sealed record Or(IReadOnlyList<RunSkillCardCondition> Children) : RunSkillCardCondition;

    public sealed record CardType(
        IReadOnlyCollection<Core.Cards.CardType> Types,
        bool IsNot = false
    ) : RunSkillCardCondition;

    public sealed record Tag(
        IReadOnlyCollection<CardTag> Tags,
        RunSkillListOperator Operator = RunSkillListOperator.Any
    ) : RunSkillCardCondition;

    public sealed record HiddenTag(
        IReadOnlyCollection<string> HiddenTags,
        RunSkillListOperator Operator = RunSkillListOperator.Any,
        bool IsNot = false
    ) : RunSkillCardCondition;

    public sealed record Size(IReadOnlyCollection<CardSize> Sizes, bool IsNot = false)
        : RunSkillCardCondition;

    public sealed record Tier(IReadOnlyCollection<CardTier> Tiers, bool IsNot = false)
        : RunSkillCardCondition;

    public sealed record Hero(
        IReadOnlyCollection<CardHero> Heroes,
        RunSkillListOperator Operator,
        bool IsNot = false
    ) : RunSkillCardCondition;

    public sealed record TemplateId(IReadOnlyCollection<Guid> Ids, bool IsNot = false)
        : RunSkillCardCondition;

    public bool Evaluate(RunSkillCardMatchContext card) =>
        this switch
        {
            Any => true,
            And a => a.Children.All(c => c.Evaluate(card)),
            Or o => o.Children.Any(c => c.Evaluate(card)),
            CardType t => t.Types.Contains(card.Type) != t.IsNot,
            Tag t => Matches(t.Tags, card.Tags, t.Operator),
            HiddenTag t => Matches(t.HiddenTags, card.HiddenTags, t.Operator) != t.IsNot,
            Size s => s.Sizes.Contains(card.Size) != s.IsNot,
            Tier t => t.Tiers.Contains(card.Tier) != t.IsNot,
            Hero h => Matches(h.Heroes, card.Heroes, h.Operator) != h.IsNot,
            TemplateId t => t.Ids.Contains(card.TemplateId) != t.IsNot,
            _ => false,
        };

    private static bool Matches<T>(
        IReadOnlyCollection<T> requested,
        IReadOnlyCollection<T> actual,
        RunSkillListOperator op
    ) =>
        op switch
        {
            RunSkillListOperator.All => requested.All(actual.Contains),
            RunSkillListOperator.None => !requested.Any(actual.Contains),
            _ => requested.Any(actual.Contains),
        };
}

public sealed record RunSkillValueModifier(
    RunSkillValueModifierMode Mode,
    double Operand,
    bool ShouldRound = false
)
{
    public double? Apply(double value)
    {
        double? result = Mode switch
        {
            RunSkillValueModifierMode.Add => value + Operand,
            RunSkillValueModifierMode.Subtract => value - Operand,
            RunSkillValueModifierMode.Multiply => value * Operand,
            RunSkillValueModifierMode.Divide when Operand != 0 => value / Operand,
            _ => null,
        };
        return ShouldRound && result.HasValue
            ? Math.Round(result.Value, MidpointRounding.ToEven)
            : result;
    }
}

public abstract record RunSkillValueSpec
{
    public sealed record Fixed(double Value) : RunSkillValueSpec;

    public sealed record SelfCardAttribute(
        string AttributeName,
        RunSkillValueModifier? Modifier = null
    ) : RunSkillValueSpec;

    public sealed record AttributeChange(RunSkillValueModifier? Modifier = null)
        : RunSkillValueSpec;

    public sealed record SectionCardCount(
        RunSkillSectionScope Section,
        RunSkillCardCondition? Condition,
        RunSkillValueModifier? Modifier = null
    ) : RunSkillValueSpec;

    public sealed record Unsupported : RunSkillValueSpec;

    public double? Evaluate(
        Func<string, int?> attribute,
        Func<RunSkillSectionScope, RunSkillCardCondition?, int?> count,
        int? change = null
    ) =>
        this switch
        {
            Fixed f => f.Value,
            SelfCardAttribute a => Apply(attribute(a.AttributeName), a.Modifier),
            AttributeChange a => Apply(change, a.Modifier),
            SectionCardCount c => Apply(count(c.Section, c.Condition), c.Modifier),
            _ => null,
        };

    private static double? Apply(int? value, RunSkillValueModifier? modifier) =>
        modifier == null || !value.HasValue ? value : modifier.Apply(value.Value);
}

public enum RunSkillSpawnCategory
{
    FixedTemplate,
    Loot,
    Potion,
    Package,
    RageItem,
    SmallItem,
    GenericItem,
}

public sealed record RunSkillSpawnGroupSpec(
    RunSkillCardCondition FilterCondition,
    RunSkillValueSpec? Limit = null,
    RunDayPrerequisite? DayPrerequisite = null
);

public sealed record RunSkillSpawnContextSpec(
    IReadOnlyList<RunSkillSpawnGroupSpec> Groups,
    string SelectionMethod,
    RunSkillValueSpec? Limit = null,
    Guid? FixedSingleTemplateId = null,
    RunSkillSpawnCategory InferredCategory = RunSkillSpawnCategory.GenericItem
)
{
    public RunSkillSpawnContextSpec Infer(IRunSkillTemplateProvider templates)
    {
        if (FixedSingleTemplateId.HasValue)
            return this with { InferredCategory = RunSkillSpawnCategory.FixedTemplate };
        var types = Groups.Select(g => Classify(g.FilterCondition, templates)).Distinct().ToArray();
        return types.Length == 1 && types[0].Category != RunSkillSpawnCategory.GenericItem
            ? this with
            {
                FixedSingleTemplateId = types[0].Id,
                InferredCategory = types[0].Category,
            }
            : this;
    }

    private static (RunSkillSpawnCategory Category, Guid? Id) Classify(
        RunSkillCardCondition condition,
        IRunSkillTemplateProvider templates
    )
    {
        switch (condition)
        {
            case RunSkillCardCondition.And a:
                return a
                    .Children.Select(c => Classify(c, templates))
                    .OrderBy(v => v.Category)
                    .DefaultIfEmpty((RunSkillSpawnCategory.GenericItem, (Guid?)null))
                    .First();
            case RunSkillCardCondition.Or o:
                var kinds = o.Children.Select(c => Classify(c, templates)).Distinct().ToArray();
                if (kinds.Length == 1)
                    return kinds[0];
                break;
            case RunSkillCardCondition.TemplateId { IsNot: false } id:
                if (id.Ids.Count == 1)
                    return (RunSkillSpawnCategory.FixedTemplate, id.Ids.First());
                if (
                    id.Ids.Count > 0
                    && id.Ids.All(i =>
                        templates.GetCardInfo(i)?.HiddenTags.Contains("Package") == true
                    )
                )
                    return (RunSkillSpawnCategory.Package, null);
                break;
            case RunSkillCardCondition.Tag tag
                when tag.Operator != RunSkillListOperator.None
                    && (tag.Tags.Count == 1 || tag.Operator == RunSkillListOperator.All):
                if (tag.Tags.Contains(CardTag.Loot))
                    return (RunSkillSpawnCategory.Loot, null);
                if (tag.Tags.Contains(CardTag.Potion))
                    return (RunSkillSpawnCategory.Potion, null);
                break;
            case RunSkillCardCondition.HiddenTag { IsNot: false } hidden
                when hidden.Operator != RunSkillListOperator.None:
                if (
                    hidden.HiddenTags.Contains("Package")
                    && (hidden.HiddenTags.Count == 1 || hidden.Operator == RunSkillListOperator.All)
                )
                    return (RunSkillSpawnCategory.Package, null);
                if (
                    hidden.HiddenTags.Count > 0
                    && hidden.HiddenTags.All(t => t is "Rage" or "RageReference")
                )
                    return (RunSkillSpawnCategory.RageItem, null);
                break;
            case RunSkillCardCondition.Size { IsNot: false, Sizes.Count: 1 } size
                when size.Sizes.Contains(CardSize.Small):
                return (RunSkillSpawnCategory.SmallItem, null);
        }
        return (RunSkillSpawnCategory.GenericItem, null);
    }
}

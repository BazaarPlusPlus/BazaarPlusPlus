using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public interface IRunSkillTemplateProvider
{
    RunSkillTemplate? GetSkillTemplate(Guid templateId);
    RunCardCatalogInfo? GetCardInfo(Guid templateId);
    int? GetStandardItemBuyPrice(CardSize size, CardTier tier);
}

public enum RunSkillEffectWorksIn
{
    Anywhere,
    OutOfCombatOnly,
    CombatOnly,
}

public enum RunSkillAttributeOp
{
    Add,
    Subtract,
    Multiply,
    AdditiveMultiply,
    Other,
}

public enum RunSkillValueModifierMode
{
    Add,
    Subtract,
    Multiply,
    Divide,
}

public enum RunSkillListOperator
{
    Any,
    All,
    None,
}

public enum RunSkillComparisonOp
{
    Equal,
    NotEqual,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,
}

public enum RunSkillSectionScope
{
    SelfHand,
    SelfStash,
    SelfHandAndStash,
    SelfSkills,
    SelfBoard,
    SelectionSet,
    Other,
}

public sealed record RunSkillTierData(
    IReadOnlyList<string> AbilityIds,
    IReadOnlyList<string> AuraIds,
    IReadOnlyDictionary<string, int> Attributes
);

public sealed record RunSkillTemplate(
    Guid TemplateId,
    CardTier StartingTier,
    IReadOnlyDictionary<CardTier, RunSkillTierData> Tiers,
    IReadOnlyDictionary<string, RunSkillAbilitySpec> Abilities,
    IReadOnlyDictionary<string, RunSkillAuraSpec> Auras
)
{
    public RunSkillTierData? TryGetTierData(CardTier tier) =>
        Tiers.GetValueOrDefault(tier)
        ?? (tier == CardTier.Legendary ? Tiers.GetValueOrDefault(CardTier.Diamond) : null);

    public int? GetTierAttribute(string attrName, CardTier tier)
    {
        for (; tier >= StartingTier; tier--)
            if (TryGetTierData(tier)?.Attributes.TryGetValue(attrName, out var n) == true)
                return n;
        return null;
    }

    public IEnumerable<RunSkillAbilitySpec> GetActiveAbilities(CardTier tier) =>
        (TryGetTierData(tier)?.AbilityIds ?? [])
            .Where(Abilities.ContainsKey)
            .Select(id => Abilities[id]);

    public IEnumerable<RunSkillAuraSpec> GetActiveAuras(CardTier tier) =>
        (TryGetTierData(tier)?.AuraIds ?? []).Where(Auras.ContainsKey).Select(id => Auras[id]);
}

public sealed record RunRerollRules(
    int? TotalAllowedRerolls,
    int? CostIncrease,
    int? StartingCost,
    int? CostMax
);

public sealed record RunCardCatalogInfo(
    Guid TemplateId,
    CardType Type,
    CardSize Size,
    CardTier StartingTier,
    IReadOnlyCollection<CardTag> Tags,
    IReadOnlyCollection<string> HiddenTags,
    IReadOnlyCollection<CardHero> Heroes,
    IReadOnlyDictionary<CardTier, int>? ExplicitBuyPrices = null,
    IReadOnlyList<RunSkillAbilitySpec>? SpawnAbilities = null,
    RunRerollRules? EncounterRerollRules = null,
    string? EnglishTitle = null
)
{
    public int? ResolveBaseBuyPrice(
        CardTier tier,
        CardSize runtimeSize,
        Func<CardSize, CardTier, int?> standardLookup
    )
    {
        for (var t = tier; t >= StartingTier; t--)
            if (ExplicitBuyPrices?.TryGetValue(t, out var price) == true)
                return price;
        return standardLookup(runtimeSize, tier) ?? FallbackStandardBuyPrice(runtimeSize, tier);
    }

    private static int? FallbackStandardBuyPrice(CardSize size, CardTier tier) =>
        (size, tier) switch
        {
            (CardSize.Small, CardTier.Bronze) => 2,
            (CardSize.Small, CardTier.Silver) => 4,
            (CardSize.Small, CardTier.Gold) => 8,
            (CardSize.Small, CardTier.Diamond) => 16,
            (CardSize.Small, CardTier.Legendary) => 24,
            (CardSize.Medium, CardTier.Bronze) => 4,
            (CardSize.Medium, CardTier.Silver) => 8,
            (CardSize.Medium, CardTier.Gold) => 16,
            (CardSize.Medium, CardTier.Diamond) => 32,
            (CardSize.Medium, CardTier.Legendary) => 48,
            (CardSize.Large, CardTier.Bronze) => 6,
            (CardSize.Large, CardTier.Silver) => 12,
            (CardSize.Large, CardTier.Gold) => 24,
            (CardSize.Large, CardTier.Diamond) => 48,
            (CardSize.Large, CardTier.Legendary) => 64,
            _ => null,
        };
}

public abstract record RunSkillTriggerSpec
{
    public sealed record Or(IReadOnlyList<RunSkillTriggerSpec> Children) : RunSkillTriggerSpec;

    public sealed record CardPurchased(
        RunSkillCardCondition? SubjectCondition = null,
        bool TargetSelfOnly = false,
        bool ExcludeSelf = false
    ) : RunSkillTriggerSpec;

    public sealed record CardSold(
        RunSkillCardCondition? SubjectCondition = null,
        bool ExcludeSelf = false
    ) : RunSkillTriggerSpec;

    public sealed record CardSelected : RunSkillTriggerSpec;

    public sealed record CardUpgraded(bool TargetSelfOnly, bool ExcludeFusion)
        : RunSkillTriggerSpec;

    public sealed record DayStarted : RunSkillTriggerSpec;

    public sealed record HourStarted : RunSkillTriggerSpec;

    public sealed record EncounterSelected(RunSkillCardCondition? EncounterCondition)
        : RunSkillTriggerSpec;

    public sealed record EncounterCardsDealt(RunSkillCardCondition? EncounterCondition)
        : RunSkillTriggerSpec;

    public sealed record FightEnded(string? CombatType, string? CombatOutcome)
        : RunSkillTriggerSpec;

    public sealed record FightStarted(string? CombatType) : RunSkillTriggerSpec;

    public sealed record PlayerAttributeChanged(
        string AttributeType,
        string? ChangeType,
        bool TargetSelf
    ) : RunSkillTriggerSpec;

    public sealed record CardQuestCompleted(bool TargetSelfHandAndStash) : RunSkillTriggerSpec;

    public sealed record Other : RunSkillTriggerSpec;
}

public sealed record RunDayPrerequisite(RunSkillComparisonOp Comparison, int Day);

public sealed record RunTriggerSourceTierPrerequisite(
    IReadOnlyCollection<CardTier> AllowedTiers,
    bool IsNot
);

public sealed record RunSkillCardCountPrerequisite(
    RunSkillSectionScope Section,
    RunSkillCardCondition? Condition,
    RunSkillComparisonOp Comparison,
    int Amount
);

public sealed record RunSkillAbilitySpec(
    string Id,
    RunSkillEffectWorksIn WorksIn,
    RunSkillTriggerSpec Trigger,
    IReadOnlyList<RunSkillAbilityActionSpec> Actions,
    RunDayPrerequisite? DayPrerequisite = null,
    RunTriggerSourceTierPrerequisite? TriggerSourceTierPrerequisite = null,
    RunSkillCardCountPrerequisite? CardCountPrerequisite = null
);

public abstract record RunSkillAbilityActionSpec
{
    // Project only actions without a duration into the permanent variants.
    public sealed record PermanentPlayerAttributeModify(
        string AttributeType,
        RunSkillAttributeOp Operation,
        RunSkillValueSpec Value,
        bool TargetsPlayer
    ) : RunSkillAbilityActionSpec;

    public sealed record SpawnCards(RunSkillSpawnContextSpec SpawnContext, bool TargetsPlayer)
        : RunSkillAbilityActionSpec;

    public sealed record CardUpgrade(RunSkillValueSpec? TargetCount) : RunSkillAbilityActionSpec;

    public sealed record CardBuyPriceModify(RunSkillAttributeOp Operation, RunSkillValueSpec Value)
        : RunSkillAbilityActionSpec;

    public sealed record Other : RunSkillAbilityActionSpec;
}

public sealed record RunSkillAuraSpec(
    string Id,
    RunSkillEffectWorksIn WorksIn,
    RunSkillAuraActionSpec Action
);

public abstract record RunSkillAuraActionSpec
{
    public sealed record IncomeAura(RunSkillValueSpec Value, bool TargetsPlayer)
        : RunSkillAuraActionSpec;

    public sealed record RerollCostAura(RunSkillValueSpec Value, bool TargetsPlayer)
        : RunSkillAuraActionSpec;

    public sealed record SellPriceAura(
        RunSkillAttributeOp Operation,
        RunSkillValueSpec Value,
        RunSkillCardCondition? TargetCondition = null
    ) : RunSkillAuraActionSpec;

    public sealed record BuyPriceAura(
        RunSkillAttributeOp Operation,
        RunSkillValueSpec Value,
        RunSkillCardCondition? TargetCondition = null
    ) : RunSkillAuraActionSpec;

    public sealed record Other : RunSkillAuraActionSpec;
}

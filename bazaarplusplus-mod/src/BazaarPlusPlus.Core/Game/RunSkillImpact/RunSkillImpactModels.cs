using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public enum RunSkillImpactKind
{
    PermanentAttribute,
    Spawn,
    Upgrade,
    Income,
    Sell,
    Reroll,
    Purchase,
}

public sealed record RunSkillImpactEntry(
    RunSkillImpactKind Kind,
    int Amount,
    string SourceId,
    string EffectId,
    string? MessageId,
    string? Attribute = null,
    RunSkillSpawnCategory? Category = null,
    Guid? TemplateId = null,
    string? EnglishTitle = null,
    string? TargetId = null
);

public sealed record RunSkillImpactRecord(IReadOnlyList<RunSkillImpactEntry> Entries)
{
    public bool HasImpact => Entries.Any(e => e.Amount > 0);

    public int Total(RunSkillImpactKind kind, string? attribute = null) =>
        Entries
            .Where(e => e.Kind == kind && (attribute == null || attribute == e.Attribute))
            .Sum(e => e.Amount);

    public int UpgradedCount => Total(RunSkillImpactKind.Upgrade);
    public int SpawnedCount => Total(RunSkillImpactKind.Spawn);
    public int ExtraIncomeGold => Total(RunSkillImpactKind.Income);
    public int ExtraSellGold => Total(RunSkillImpactKind.Sell);
    public int SavedRerollGold => Total(RunSkillImpactKind.Reroll);
    public int SavedPurchaseGold => Total(RunSkillImpactKind.Purchase);
}

public sealed record RunSkillAuraTarget(string SourceId, string EffectId, string? TargetId);

public sealed record RunSkillDiscount(
    string SourceId,
    string EffectId,
    RunSkillAttributeOp Operation,
    double Value
);

public sealed class RunSkillImpactPersistedState
{
    public Dictionary<string, List<RunSkillImpactEntry>> Ledger { get; private set; } = new();
    public Dictionary<string, RunSkillCardSnapshot> Cards { get; private set; } = new();
    public Dictionary<string, int> PlayerAttributes { get; private set; } = new();
    public HashSet<RunSkillAuraTarget> ActiveAuraTargets { get; private set; } = [];
    public Dictionary<string, int> BaseBuyPrices { get; private set; } = new();
    public Dictionary<string, List<RunSkillDiscount>> CardDiscountEffects { get; private set; } =
        new();
    public List<string> MessageIds { get; private set; } = [];
    public int Day { get; set; } = 1;
    public int Hour { get; set; }
    public Guid? Encounter { get; set; }
    public CardTier? EncounterTier { get; set; }
    public RunRerollRules? CurrentEncounterRerollRules { get; set; }
    public int EncounterRerollsUsed { get; set; }
    public int? RerollsRemaining { get; set; }
    public int? CurrentDisplayedRerollCost { get; set; }
    public bool CurrentSelectionIsFree { get; set; }
    public bool? LastCombatWasPve { get; set; }
    public bool? LastCombatWinner { get; set; }
    public CardTier? LastCombatTier { get; set; }

    internal RunSkillImpactPersistedState Snapshot()
    {
        var copy = (RunSkillImpactPersistedState)MemberwiseClone();
        copy.Ledger = Ledger.ToDictionary(p => p.Key, p => new List<RunSkillImpactEntry>(p.Value));
        copy.Cards = Cards.ToDictionary(
            p => p.Key,
            p =>
                p.Value with
                {
                    Attributes = p.Value.Attributes?.ToDictionary(a => a.Key, a => a.Value),
                    Tags = p.Value.Tags?.ToArray(),
                    HiddenTags = p.Value.HiddenTags?.ToArray(),
                }
        );
        copy.PlayerAttributes = new(PlayerAttributes);
        copy.ActiveAuraTargets = new(ActiveAuraTargets);
        copy.BaseBuyPrices = new(BaseBuyPrices);
        copy.CardDiscountEffects = CardDiscountEffects.ToDictionary(
            p => p.Key,
            p => new List<RunSkillDiscount>(p.Value)
        );
        copy.MessageIds = new(MessageIds);
        return copy;
    }
}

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

public enum RunSkillImpactIssue
{
    AttributeAmbiguous,
    AttributePolluted,
    MissingValue,
    SpawnCollisionAmbiguous,
    UpgradeAmbiguous,
    GoldAmbiguous,
}

public sealed record RunSkillImpactDiagnostic(
    RunSkillImpactIssue Issue,
    string? MessageId,
    string? Attribute,
    int? Residual,
    IReadOnlyList<string> SourceIds
);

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
    public Dictionary<string, List<RunSkillImpactEntry>> Ledger { get; } = new();
    public List<RunSkillImpactDiagnostic> Diagnostics { get; } = [];
    public Dictionary<string, RunSkillCardSnapshot> Cards { get; } = new();
    public Dictionary<string, int> PlayerAttributes { get; } = new();
    public HashSet<RunSkillAuraTarget> ActiveAuraTargets { get; } = [];
    public Dictionary<string, int> BaseBuyPrices { get; } = new();
    public Dictionary<string, List<RunSkillDiscount>> CardDiscountEffects { get; } = new();
    public List<string> MessageIds { get; } = [];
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
}

using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public enum RunSkillCardOwner
{
    None,
    Player,
    Opponent,
}

public enum RunSkillCardSection
{
    None,
    Hand,
    Stash,
    SelectionSet,
    Other,
}

public enum RunSkillAttributeDeltaKind
{
    Update,
    Delete,
}

public sealed record RunSkillCardAttributeDelta(
    string AttributeName,
    RunSkillAttributeDeltaKind Kind,
    int Value
);

public sealed record RunSkillCardSnapshot(
    string InstanceId,
    Guid TemplateId,
    CardType Type,
    RunSkillCardOwner Owner,
    RunSkillCardSection Section,
    CardTier Tier,
    CardSize Size,
    IReadOnlyDictionary<string, int>? Attributes = null,
    IReadOnlyCollection<CardTag>? Tags = null,
    IReadOnlyCollection<string>? HiddenTags = null,
    bool IsEquipped = true
);

public sealed record RunSkillCardUpdate(
    string InstanceId,
    CardTier? Tier = null,
    CardSize? Size = null,
    IReadOnlyList<RunSkillCardAttributeDelta>? Attributes = null,
    IReadOnlyCollection<CardTag>? Tags = null,
    IReadOnlyCollection<string>? HiddenTags = null,
    RunSkillCardOwner? Owner = null,
    RunSkillCardSection? Section = null
);

public abstract record RunSkillGameSimEvent;

public sealed record RunSkillCardSpawnedEvent(
    string InstanceId,
    Guid TemplateId,
    CardType Type,
    RunSkillCardOwner Owner,
    RunSkillCardSection Section
) : RunSkillGameSimEvent;

public sealed record RunSkillCardDealtEvent(string InstanceId, Guid TemplateId, CardType Type)
    : RunSkillGameSimEvent;

public sealed record RunSkillCardPurchasedEvent(
    string InstanceId,
    int BuyPrice,
    RunSkillCardOwner Owner,
    RunSkillCardSection Section
) : RunSkillGameSimEvent;

public sealed record RunSkillCardSoldEvent(string InstanceId, int SellPrice) : RunSkillGameSimEvent;

// Selected is consumed. Fused is the surviving instance.
public sealed record RunSkillCardFusedEvent(
    string SelectedInstanceId,
    string FusedInstanceId,
    CardTier NewTier
) : RunSkillGameSimEvent;

public sealed record RunSkillCardUpgradedEvent(string InstanceId, CardTier NewTier)
    : RunSkillGameSimEvent;

public sealed record RunSkillCardMovedEvent(
    string InstanceId,
    RunSkillCardOwner Owner,
    RunSkillCardSection ToSection
) : RunSkillGameSimEvent;

public sealed record RunSkillCardDisposedEvent(string InstanceId) : RunSkillGameSimEvent;

public sealed record RunSkillPlayerSkillEquippedEvent(string InstanceId, RunSkillCardOwner Owner)
    : RunSkillGameSimEvent;

// AttributeType disambiguates unrelated writers when the host can resolve the action.
public sealed record RunSkillEffectExecutedEvent(
    string EffectId,
    string ActionType,
    string? SourceInstanceId,
    string? TriggerSourceInstanceId,
    bool TargetIsPlayer,
    string? TargetCardInstanceId,
    string? AttributeType = null
) : RunSkillGameSimEvent;

public sealed record RunSkillEffectTarget(string? InstanceId)
{
    public static RunSkillEffectTarget Player { get; } = new((string?)null);

    public static RunSkillEffectTarget Card(string instanceId) => new(instanceId);
}

public sealed record RunSkillEffectAuraExecutedEvent(
    string EffectId,
    string? SourceInstanceId,
    IReadOnlyList<RunSkillEffectTarget> AppliedTo,
    IReadOnlyList<RunSkillEffectTarget> RemovedFrom,
    string? AttributeType = null
) : RunSkillGameSimEvent;

public sealed record RunSkillPlayerIncomeGainedEvent(int Amount) : RunSkillGameSimEvent;

public sealed record RunSkillRunDayChangedEvent(int NewDay) : RunSkillGameSimEvent;

public sealed record RunSkillRunHourChangedEvent(int NewHour) : RunSkillGameSimEvent;

public sealed record RunSkillRerollCostChangedEvent(int NewCost) : RunSkillGameSimEvent;

public sealed record RunSkillStateTransitionedEvent(
    string ToState,
    Guid? CurrentEncounterTemplateId
) : RunSkillGameSimEvent;

// ActiveAuras is authoritative when supplied. A missing list asks Core to rebuild coverage from the graph.
public sealed record RunSkillGameStateSyncInput(
    IReadOnlyList<RunSkillCardSnapshot> Cards,
    IReadOnlyDictionary<string, int> PlayerAttributes,
    string? MessageId = null,
    int Day = 1,
    int Hour = 0,
    Guid? CurrentEncounterTemplateId = null,
    RunRerollRules? RerollRules = null,
    int? RerollsRemaining = null,
    int? DisplayedRerollCost = null,
    bool SelectionIsFree = false,
    IReadOnlyList<RunSkillEffectAuraExecutedEvent>? ActiveAuras = null,
    int? EncounterRerollsUsed = null,
    CardTier? EncounterTier = null
);

// PlayerAttributes contains absolute values for changed attributes. LastCombatWinner is true for a local win.
public sealed record RunSkillGameSimInput(
    IReadOnlyList<RunSkillGameSimEvent> Events,
    string? MessageId = null,
    IReadOnlyList<RunSkillCardUpdate>? Cards = null,
    IReadOnlyDictionary<string, int>? PlayerAttributes = null,
    bool IsRerollCommandResponse = false,
    int? RerollsRemaining = null,
    bool? SelectionIsFree = null,
    RunRerollRules? RerollRules = null,
    bool FightEnded = false,
    CardTier? EncounterTier = null,
    bool? LastCombatWasPve = null,
    bool? LastCombatWinner = null,
    int? DisplayedRerollCost = null
);

public sealed record RunSkillPlayerAttributeUpdate(
    string AttributeType,
    int PreviousValue,
    int CurrentValue
);

public sealed record RunSkillCombatSimFrame(
    IReadOnlyList<RunSkillPlayerAttributeUpdate> PlayerAttributeUpdates,
    IReadOnlyList<RunSkillEffectExecutedEvent> EffectExecutions,
    IReadOnlyList<RunSkillEffectAuraExecutedEvent>? AuraExecutions = null
);

public sealed record RunSkillCombatSimInput(
    IReadOnlyList<RunSkillCombatSimFrame> Frames,
    bool IsPve,
    bool? PlayerWon,
    string? MessageId = null,
    CardTier? EncounterTier = null
);

#nullable enable
using System.Collections.Concurrent;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Core;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect;
using BazaarGameShared.Domain.Runs;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarGameShared.Infra.Messages.Shared;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Localization;
using TheBazaar;
using TheBazaar.UI.Tooltips;
using Facets = BazaarPlusPlus.GameInterop.Cards.DesktopCardFacets;

namespace BazaarPlusPlus.Game.RunSkillImpact;

internal sealed class DesktopRunSkillImpactFeed(
    RunSkillImpactModule module,
    DesktopRunSkillTemplateProvider templates,
    BppSettings config,
    IRunContext runContext
)
{
    private static readonly ConcurrentDictionary<EPlayerAttributeType, string> AttributeNames =
        new();
    private static readonly ConcurrentDictionary<EActionCommandType, string> ActionNames = new();

    private readonly Dictionary<string, Guid> _instanceTemplates = new();
    private bool? _lastEnteredCombatWasPve;
    private CardTier? _lastEncounterTier;

    public void ObserveReceivedMessage(INetMessage message, bool isRerollCommandResponse)
    {
        if (CombatReplayRuntime.Instance?.IsSavedReplayPlaybackActive == true)
            return;
        if (message is NetMessageRunInitialized)
        {
            Reset();
            return;
        }
        if (!config.EnableRunSkillImpactConfig.Value && ShouldSkipCollectionWhenDisabled())
            return;
        switch (message)
        {
            case NetMessageGameStateSync { Data: { } snapshot } sync:
                module.ObserveGameStateSync(ProjectSnapshot(snapshot, sync.MessageId));
                break;
            case NetMessageGameSim { Data: { } sim } game:
                module.ObserveGameSim(ProjectGameSim(sim, game.MessageId, isRerollCommandResponse));
                break;
            case NetMessageCombatSim { Data: { } combat } battle:
                module.ObserveCombatSim(ProjectCombat(combat, battle.MessageId));
                break;
        }
    }

    private static bool ShouldSkipCollectionWhenDisabled() =>
        HostPlatformKey.IsIos || TouchPlatform.IsMobile;

    public string? TryResolveTooltipText(CardTooltipController controller)
    {
        if (
            !config.EnableRunSkillImpactConfig.Value
            || !runContext.IsInGameRun
            || CombatReplayRuntime.Instance?.IsSavedReplayPlaybackActive == true
            || AppState.CurrentState is ReplayState
            || controller._currentCard is not SkillCard { Type: ECardType.Skill } skill
            || string.IsNullOrEmpty(skill.InstanceId.Value)
            || Data.Run?.Player?.Skills?.Any(s => s.InstanceId == skill.InstanceId) != true
        )
            return null;
        return module.TryFormatSkillTooltip(
            skill.InstanceId.Value,
            L.CurrentLanguageCode,
            L.CurrentMode,
            templates.TryGetLocalizedCardTitle
        );
    }

    private void Reset()
    {
        _instanceTemplates.Clear();
        _lastEnteredCombatWasPve = null;
        _lastEncounterTier = null;
    }

    private static RunSkillCardOwner Owner(ECombatantId? owner) =>
        owner switch
        {
            ECombatantId.Player => RunSkillCardOwner.Player,
            ECombatantId.Opponent => RunSkillCardOwner.Opponent,
            _ => RunSkillCardOwner.None,
        };

    private static RunSkillCardSection Section(EInventorySection? section) =>
        section switch
        {
            EInventorySection.Hand => RunSkillCardSection.Hand,
            EInventorySection.Stash => RunSkillCardSection.Stash,
            null => RunSkillCardSection.None,
            _ => RunSkillCardSection.Other,
        };

    private static Guid? TemplateId(string? id) => Guid.TryParse(id, out var guid) ? guid : null;

    private CardTier? ObserveEncounter(ERunState? state, Guid? encounter, CardTier? tier)
    {
        if (encounter is Guid id)
            tier ??= LiveTier(id) ?? templates.GetCardInfo(id)?.StartingTier;
        if (state is ERunState.Combat or ERunState.PVPCombat)
        {
            _lastEnteredCombatWasPve = state == ERunState.Combat;
            _lastEncounterTier = tier;
        }
        return tier;
    }

    private static CardTier? LiveTier(Guid id)
    {
        if (Data.Entities is not { } entities)
            return null;
        foreach (var entity in entities.Values)
            if (entity?.TemplateId == id)
                return Facets.CapturedTier(entity.Tier);
        return null;
    }

    internal RunSkillGameStateSyncInput ProjectSnapshot(
        GameStateSnapshotDTO snapshot,
        string messageId
    )
    {
        Reset();
        var state = snapshot.CurrentState;
        var encounter = TemplateId(state?.CurrentEncounterId);
        CardTier? encounterTier = null;
        var cards = new List<RunSkillCardSnapshot>(snapshot.Cards.Count);
        foreach (var card in snapshot.Cards)
        {
            _instanceTemplates[card.InstanceId] = card.TemplateId;
            if (card.TemplateId == encounter)
                encounterTier = Facets.CapturedTier(card.Tier);
            cards.Add(
                new(
                    card.InstanceId,
                    card.TemplateId,
                    Facets.CapturedType(card.Type),
                    Owner(card.Owner),
                    state?.SelectionSet?.Contains(card.InstanceId) == true
                        ? RunSkillCardSection.SelectionSet
                        : Section(card.Section),
                    Facets.CapturedTier(card.Tier),
                    Facets.CapturedSize(card.Size) ?? CardSize.Small,
                    card.Attributes.ToDictionary(a => a.Key.ToString(), a => a.Value),
                    Facets.Tag.ToFacetSet(card.Tags),
                    card.HiddenTags.Select(t => t.ToString()).ToArray(),
                    IsEquipped: card.Type == ECardType.Skill
                        && card.Owner == ECombatantId.Player
                        && !card.Section.HasValue
                )
            );
        }
        return new(
            cards,
            snapshot.Player.Attributes.ToDictionary(a => a.Key.ToString(), a => a.Value),
            messageId,
            (int)snapshot.Run.Day,
            (int)snapshot.Run.Hour,
            encounter,
            DesktopRunSkillTemplateProvider.Rules(state?.SelectionContextRules?.RerollRules),
            (int?)state?.RerollsRemaining,
            (int?)state?.RerollCost,
            state?.SelectionContextRules?.SelectionIsFree == true,
            EncounterTier: ObserveEncounter(state?.StateName, encounter, encounterTier)
        );
    }

    internal RunSkillGameSimInput ProjectGameSim(GameSim sim, string messageId, bool isReroll)
    {
        // The dispatch tap runs before Data.Entities is updated. Index the entire batch first,
        // including items whose effects can write a different attribute in the same message.
        var rawEvents = sim.Events ?? [];
        foreach (var e in rawEvents)
        {
            switch (e)
            {
                case GameSimEventCardSpawned s when TemplateId(s.TemplateId) is Guid spawnTemplate:
                    _instanceTemplates[s.InstanceId] = spawnTemplate;
                    break;
                case GameSimEventCardDealt d when TemplateId(d.TemplateId) is Guid dealtTemplate:
                    _instanceTemplates[d.InstanceId] = dealtTemplate;
                    break;
            }
        }
        var events = rawEvents.Select(ProjectEvent).OfType<RunSkillGameSimEvent>().ToArray();
        var state = sim.CurrentState;
        var transition = rawEvents.OfType<GameSimEventStateTransitioned>().LastOrDefault();
        var encounter = TemplateId(state?.CurrentEncounterId ?? transition?.CurrentEncounterId);
        var rawCards = sim.Cards;
        var cards = new List<RunSkillCardUpdate>(rawCards?.Count ?? 0);
        CardTier? tier = null;
        if (rawCards != null)
            foreach (var pair in rawCards)
            {
                var update = pair.Value;
                var id = string.IsNullOrEmpty(update.InstanceId) ? pair.Key : update.InstanceId;
                var cardTier = update.Tier is ETier t ? Facets.CapturedTier(t) : (CardTier?)null;
                if (
                    encounter.HasValue
                    && _instanceTemplates.TryGetValue(id, out var template)
                    && template == encounter
                )
                    tier = cardTier;
                cards.Add(
                    new(
                        id,
                        cardTier,
                        Facets.CapturedSize(update.Size),
                        update
                            .Attributes?.Select(a => new RunSkillCardAttributeDelta(
                                a.Key.ToString(),
                                a.Value.DeltaType == EAttributeDeltaType.Delete
                                    ? RunSkillAttributeDeltaKind.Delete
                                    : RunSkillAttributeDeltaKind.Update,
                                a.Value.Value
                            ))
                            .ToArray(),
                        update.Tags == null ? null : Facets.Tag.ToFacetSet(update.Tags),
                        update.HiddenTags?.Select(t => t.ToString()).ToArray(),
                        update.Placement == null ? null : Owner(update.Placement.Owner),
                        state?.SelectionSet?.Contains(id) == true ? RunSkillCardSection.SelectionSet
                            : update.Placement == null ? null
                            : Section(update.Placement.Section)
                    )
                );
            }
        return new(
            events,
            messageId,
            cards,
            sim.Player?.Attributes?.ToDictionary(a => a.Key.ToString(), a => a.Value),
            isReroll,
            (int?)state?.RerollsRemaining,
            state?.SelectionContextRules?.SelectionIsFree,
            DesktopRunSkillTemplateProvider.Rules(state?.SelectionContextRules?.RerollRules),
            EncounterTier: ObserveEncounter(
                state?.StateName ?? transition?.ToState,
                encounter,
                tier
            ),
            DisplayedRerollCost: (int?)state?.RerollCost
        );
    }

    private RunSkillGameSimEvent? ProjectEvent(IGameSimEvent e) =>
        e switch
        {
            GameSimEventCardSpawned s => TemplateId(s.TemplateId) is Guid spawnTemplate
                ? new RunSkillCardSpawnedEvent(
                    s.InstanceId,
                    spawnTemplate,
                    Facets.CapturedType(s.Type),
                    Owner(s.CombatantId),
                    Section(s.Section)
                )
                : null,
            GameSimEventCardDealt d => TemplateId(d.TemplateId) is Guid dealtTemplate
                ? new RunSkillCardDealtEvent(
                    d.InstanceId,
                    dealtTemplate,
                    Facets.CapturedType(d.Type)
                )
                : null,
            GameSimEventCardPurchased p => new RunSkillCardPurchasedEvent(
                p.InstanceId,
                (int)p.BuyPrice,
                Owner(p.CombatantId),
                Section(p.Section)
            ),
            GameSimEventCardSold s => new RunSkillCardSoldEvent(s.InstanceId, (int)s.SellPrice),
            GameSimEventCardFused f => new RunSkillCardFusedEvent(
                f.SelectedInstanceId,
                f.FusedInstanceId,
                Facets.CapturedTier(f.NewTier)
            ),
            GameSimEventCardUpgraded u => new RunSkillCardUpgradedEvent(
                u.InstanceId,
                Facets.CapturedTier(u.NewTier)
            ),
            GameSimEventCardMoved m => new RunSkillCardMovedEvent(
                m.InstanceId,
                Owner(m.Owner),
                Section(m.ToInventory)
            ),
            GameSimEventCardDisposed d => new RunSkillCardDisposedEvent(d.InstanceId),
            GameSimEventPlayerSkillEquipped s => new RunSkillPlayerSkillEquippedEvent(
                s.InstanceId,
                Owner(s.Owner)
            ),
            GameSimEventEffectExecuted a => Effect(
                a.EffectId,
                a.ActionType,
                a.Source,
                a.TriggerSource,
                a.Target
            ),
            GameSimEventEffectAuraExecuted a => Aura(
                a.EffectId,
                a.Source,
                a.AppliedTo,
                a.RemovedFrom
            ),
            GameSimEventPlayerIncomeGained i => new RunSkillPlayerIncomeGainedEvent((int)i.Amount),
            GameSimEventRunDayChanged d => new RunSkillRunDayChangedEvent((int)d.NewDay),
            GameSimEventRunHourChanged h => new RunSkillRunHourChangedEvent((int)h.NewHour),
            GameSimEventRunRerollCostChanged r => new RunSkillRerollCostChangedEvent(
                (int)r.NewCost
            ),
            GameSimEventStateTransitioned t => new RunSkillStateTransitionedEvent(
                t.ToState.ToString(),
                TemplateId(t.CurrentEncounterId)
            ),
            _ => null,
        };

    internal RunSkillCombatSimInput ProjectCombat(CombatSim combat, string messageId)
    {
        var rawFrames = combat.Frames;
        RunSkillCombatSimFrame[] projectedFrames;
        if (rawFrames == null || rawFrames.Count == 0)
        {
            projectedFrames = Array.Empty<RunSkillCombatSimFrame>();
        }
        else
        {
            var nonNullCount = 0;
            for (var i = 0; i < rawFrames.Count; i++)
            {
                if (rawFrames[i] != null)
                    nonNullCount++;
            }

            if (nonNullCount == 0)
            {
                projectedFrames = Array.Empty<RunSkillCombatSimFrame>();
            }
            else
            {
                projectedFrames = new RunSkillCombatSimFrame[nonNullCount];
                var write = 0;
                for (var i = 0; i < rawFrames.Count; i++)
                {
                    if (rawFrames[i] is { } frame)
                        projectedFrames[write++] = ProjectFrame(frame);
                }
            }
        }

        return new(
            projectedFrames,
            _lastEnteredCombatWasPve ?? true,
            combat.Winner switch
            {
                ECombatantId.Player => true,
                ECombatantId.Opponent => false,
                _ => null,
            },
            messageId,
            _lastEncounterTier
        );
    }

    private static readonly RunSkillCombatSimFrame EmptyFrame = new([], [], []);

    private RunSkillCombatSimFrame ProjectFrame(CombatSimFrame frame)
    {
        List<RunSkillEffectExecutedEvent>? effects = null;
        List<RunSkillEffectAuraExecutedEvent>? auras = null;
        if (frame.Events is { Count: > 0 } rawEvents)
        {
            for (var i = 0; i < rawEvents.Count; i++)
            {
                switch (rawEvents[i])
                {
                    case CombatSimEventEffectExecuted a:
                        (effects ??= new List<RunSkillEffectExecutedEvent>()).Add(
                            Effect(a.EffectId, a.ActionType, a.Source, a.TriggerSource, a.Target)
                        );
                        break;
                    case CombatSimEventEffectAuraExecuted a:
                        (auras ??= new List<RunSkillEffectAuraExecutedEvent>()).Add(
                            Aura(a.EffectId, a.Source, a.AppliedTo, a.RemovedFrom)
                        );
                        break;
                }
            }
        }

        RunSkillPlayerAttributeUpdate[] playerUpdates;
        var rawAttributes = frame.PlayerUpdates?.Attributes;
        if (rawAttributes == null || rawAttributes.Count == 0)
        {
            playerUpdates = Array.Empty<RunSkillPlayerAttributeUpdate>();
        }
        else
        {
            playerUpdates = new RunSkillPlayerAttributeUpdate[rawAttributes.Count];
            var index = 0;
            foreach (var update in rawAttributes.Values)
            {
                playerUpdates[index++] = new RunSkillPlayerAttributeUpdate(
                    AttributeName(update.AttributeType),
                    update.PreviousValue,
                    update.CurrentValue
                );
            }
        }

        if (playerUpdates.Length == 0 && effects == null && auras == null)
            return EmptyFrame;
        return new(
            playerUpdates,
            (IReadOnlyList<RunSkillEffectExecutedEvent>?)effects
                ?? Array.Empty<RunSkillEffectExecutedEvent>(),
            (IReadOnlyList<RunSkillEffectAuraExecutedEvent>?)auras
                ?? Array.Empty<RunSkillEffectAuraExecutedEvent>()
        );
    }

    private static string AttributeName(EPlayerAttributeType attributeType) =>
        AttributeNames.GetOrAdd(attributeType, static value => value.ToString());

    private static string ActionName(EActionCommandType actionType) =>
        ActionNames.GetOrAdd(actionType, static value => value.ToString());

    private Guid? SourceTemplate(InstanceId? source)
    {
        if (source is not { Value: { Length: > 0 } id } instance)
            return null;
        if (_instanceTemplates.TryGetValue(id, out var template))
            return template;
        if (Data.Entities is { } entities && entities.TryGetValue(instance, out var card))
            return _instanceTemplates[id] = card.TemplateId;
        return null;
    }

    private RunSkillEffectExecutedEvent Effect(
        string effect,
        EActionCommandType action,
        InstanceId? source,
        InstanceId? trigger,
        IEffectTarget? target
    ) =>
        new(
            effect,
            ActionName(action),
            source?.Value,
            trigger?.Value,
            target is EffectTargetPlayer { Target: ECombatantId.Player },
            (target as EffectTargetCard)?.Target.Value,
            SourceTemplate(source) is Guid id
                ? templates.ResolveEffectAttributeType(id, effect, action)
                : null
        );

    private RunSkillEffectAuraExecutedEvent Aura(
        string effect,
        InstanceId? source,
        HashSet<IEffectTarget>? applied,
        HashSet<IEffectTarget>? removed
    ) =>
        new(
            effect,
            source?.Value,
            Targets(applied),
            Targets(removed),
            SourceTemplate(source) is Guid id
                ? templates.ResolveAuraAttributeType(id, effect)
                : null
        );

    private static IReadOnlyList<RunSkillEffectTarget> Targets(HashSet<IEffectTarget>? targets)
    {
        if (targets == null || targets.Count == 0)
            return [];
        var result = new List<RunSkillEffectTarget>(targets.Count);
        foreach (var target in targets)
            if (target is EffectTargetPlayer { Target: ECombatantId.Player })
                result.Add(RunSkillEffectTarget.Player);
            else if (target is EffectTargetCard card)
                result.Add(RunSkillEffectTarget.Card(card.Target.Value));
        return result;
    }
}

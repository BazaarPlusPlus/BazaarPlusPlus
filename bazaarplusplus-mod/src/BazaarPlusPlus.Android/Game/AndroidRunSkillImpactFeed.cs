using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.RunSkillImpact;
using BazaarPlusPlus.Infrastructure;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppBazaarGameShared.Domain.Core;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.Domain.Effect;
using Il2CppBazaarGameShared.Domain.Runs;
using Il2CppBazaarGameShared.Infra.Messages;
using Il2CppBazaarGameShared.Infra.Messages.CombatSimEvents;
using Il2CppBazaarGameShared.Infra.Messages.GameSimEvents;
using Il2CppBazaarGameShared.Infra.Messages.Shared;
using Il2CppInterop.Runtime;
using Il2CppTheBazaar;
using static BazaarPlusPlus.Android.Game.AndroidRunSkillTemplateProvider;
using Native = Il2CppSystem.Collections.Generic;
using Owner = BazaarPlusPlus.Game.RunSkillImpact.RunSkillCardOwner;
using Section = BazaarPlusPlus.Game.RunSkillImpact.RunSkillCardSection;

namespace BazaarPlusPlus.Android.Game;

// Project synchronously. Even messages queued by Core before run initialization hold no proxies.
internal sealed class AndroidRunSkillImpactFeed(
    RunSkillImpactModule module,
    AndroidRunSkillTemplateProvider templates,
    BppSettings config
)
{
    private readonly Dictionary<string, Guid> _instanceTemplates = new(StringComparer.Ordinal);
    private bool? _lastEnteredCombatWasPve;
    private CardTier? _lastEncounterTier;

    public void ObserveMessage(INetMessage message, bool isRerollCommandResponse)
    {
        if (AndroidReplayGuard.IsActive)
            return;
        var type = IL2CPP.il2cpp_object_get_class(message.Pointer);
        if (type == Il2CppClassPointerStore<NetMessageRunInitialized>.NativeClassPtr)
        {
            Reset();
            return;
        }
        if (!config.EnableRunSkillImpactConfig.Value)
            return;
        if (
            type == Il2CppClassPointerStore<NetMessageGameStateSync>.NativeClassPtr
            && message.TryCast<NetMessageGameStateSync>() is { } sync
            && sync.Data != null
        )
            Sync(sync.Data, sync.MessageId);
        else if (
            type == Il2CppClassPointerStore<NetMessageGameSim>.NativeClassPtr
            && message.TryCast<NetMessageGameSim>() is { } sim
            && sim.Data != null
        )
            Game(sim.Data, sim.MessageId, isRerollCommandResponse);
        else if (
            type == Il2CppClassPointerStore<NetMessageCombatSim>.NativeClassPtr
            && message.TryCast<NetMessageCombatSim>() is { } combat
            && combat.Data != null
        )
            Combat(combat.Data, combat.MessageId);
    }

    private void Reset()
    {
        _instanceTemplates.Clear();
        _lastEnteredCombatWasPve = null;
        _lastEncounterTier = null;
    }

    private void Sync(GameStateSnapshotDTO sync, string messageId)
    {
        Reset();
        var state = sync.CurrentState;
        var rules = state?.SelectionContextRules;
        var selection = state?.SelectionSet;
        var encounter = Encounter(state?.CurrentEncounterId);
        CardTier? encounterTier = null;
        var cards = new List<RunSkillCardSnapshot>();
        if (sync.Cards != null)
            foreach (var card in sync.Cards)
            {
                var id = card.InstanceId;
                if (!Guid.TryParse(card.TemplateId.ToString(), out var template))
                    continue;
                _instanceTemplates[id] = template;
                var cardTier = Tier(card.Tier);
                if (encounter.HasValue && template == encounter.Value)
                    encounterTier = cardTier;
                var owner = CardOwner(AndroidGameIds.Unboxed(() => card.Owner));
                var rawSection = AndroidGameIds.Unboxed(() => card.Section);
                var section =
                    selection?.Contains(id) == true
                        ? Section.SelectionSet
                        : CardSection(rawSection);
                cards.Add(
                    new(
                        id,
                        template,
                        AndroidCardFacets.CapturedType(card.Type),
                        owner,
                        section,
                        cardTier,
                        AndroidCardFacets.CapturedSize(card.Size) ?? CardSize.Small,
                        Attributes(card.Attributes),
                        Facets(card.Tags, AndroidCardFacets.Tag),
                        Set(card.HiddenTags, x => x.ToString()),
                        IsEquipped: card.Type == ECardType.Skill
                            && owner == Owner.Player
                            && rawSection == null
                            && section != Section.SelectionSet
                    )
                );
            }
        encounter ??= Encounter(state?.CurrentEncounterId);
        _lastEncounterTier = EncounterTier(encounter, encounterTier);
        _lastEnteredCombatWasPve = CombatMode(state?.StateName);
        module.ObserveGameStateSync(
            new(
                cards,
                Attributes(sync.Player?.Attributes),
                messageId,
                (int)(sync.Run?.Day ?? 1),
                (int)(sync.Run?.Hour ?? 0),
                encounter,
                Rerolls(rules?.RerollRules),
                state == null ? null : (int?)AndroidGameIds.Unboxed(() => state.RerollsRemaining),
                state == null ? null : (int?)AndroidGameIds.Unboxed(() => state.RerollCost),
                rules?.SelectionIsFree ?? false,
                EncounterTier: _lastEncounterTier
            )
        );
    }

    private void Game(GameSim sim, string messageId, bool reroll)
    {
        // The dispatch tap runs before Data.Entities is updated. Index spawns/deals first so
        // earlier effect events in the same message resolve non-skill writer attributes accurately.
        if (sim.Events != null)
            foreach (var e in sim.Events)
            {
                if (e == null)
                    continue;
                if (
                    e.TryCast<GameSimEventCardSpawned>() is { } spawn
                    && Guid.TryParse(spawn.TemplateId, out var spawnTemplate)
                )
                    _instanceTemplates[spawn.InstanceId] = spawnTemplate;
                else if (
                    e.TryCast<GameSimEventCardDealt>() is { } deal
                    && Guid.TryParse(deal.TemplateId, out var dealTemplate)
                )
                    _instanceTemplates[deal.InstanceId] = dealTemplate;
            }

        var events = new List<RunSkillGameSimEvent>();
        if (sim.Events != null)
            foreach (var e in sim.Events)
                if (e != null && Project(e) is { } projected)
                    events.Add(projected);

        var state = sim.CurrentState;
        var rules = state?.SelectionContextRules;
        var transition = events.OfType<RunSkillStateTransitionedEvent>().LastOrDefault();
        var encounter =
            Encounter(state?.CurrentEncounterId) ?? transition?.CurrentEncounterTemplateId;
        var updates = Updates(sim.Cards, state?.SelectionSet, encounter, out var encounterTier);
        var tier = EncounterTier(encounter, encounterTier);
        var combat = CombatMode(state?.StateName, transition?.ToState);
        var ended =
            _lastEnteredCombatWasPve != null
            && combat == null
            && (state != null || transition != null);
        module.ObserveGameSim(
            new(
                events,
                messageId,
                updates,
                Attributes(sim.Player?.Attributes),
                reroll,
                state == null ? null : (int?)AndroidGameIds.Unboxed(() => state.RerollsRemaining),
                rules?.SelectionIsFree,
                Rerolls(rules?.RerollRules),
                FightEnded: ended,
                EncounterTier: tier,
                LastCombatWasPve: ended ? _lastEnteredCombatWasPve : null,
                DisplayedRerollCost: state == null
                    ? null
                    : (int?)AndroidGameIds.Unboxed(() => state.RerollCost)
            )
        );
        if (state != null || transition != null)
        {
            _lastEnteredCombatWasPve = combat;
            _lastEncounterTier = tier;
        }
        foreach (var e in events)
        {
            switch (e)
            {
                case RunSkillCardDisposedEvent disposed:
                    _instanceTemplates.Remove(disposed.InstanceId);
                    break;
                case RunSkillCardSoldEvent sold:
                    _instanceTemplates.Remove(sold.InstanceId);
                    break;
                case RunSkillCardFusedEvent fused
                    when fused.SelectedInstanceId != fused.FusedInstanceId:
                    if (_instanceTemplates.Remove(fused.SelectedInstanceId, out var template))
                        _instanceTemplates.TryAdd(fused.FusedInstanceId, template);
                    break;
            }
        }
    }

    private List<RunSkillCardUpdate> Updates(
        Native.Dictionary<string, SimUpdateCard>? cards,
        Native.List<string>? selection,
        Guid? encounter,
        out CardTier? encounterTier
    )
    {
        encounterTier = null;
        var updates = new List<RunSkillCardUpdate>();
        if (cards == null)
            return updates;
        foreach (var pair in cards)
        {
            var update = pair.Value;
            if (update == null)
                continue;
            var id = string.IsNullOrEmpty(update.InstanceId) ? pair.Key : update.InstanceId;
            var placement = update.Placement;
            var owner = placement == null ? null : AndroidGameIds.Unboxed(() => placement.Owner);
            var section =
                placement == null ? null : AndroidGameIds.Unboxed(() => placement.Section);
            var tier = AndroidGameIds.Unboxed(() => update.Tier);
            var cardTier = tier == null ? (CardTier?)null : Tier(tier.Value);
            if (
                encounter.HasValue
                && _instanceTemplates.TryGetValue(id, out var template)
                && template == encounter.Value
            )
                encounterTier = cardTier;
            var changes = new List<RunSkillCardAttributeDelta>();
            if (update.Attributes != null)
                foreach (var attr in update.Attributes)
                {
                    var delta = attr.Value;
                    changes.Add(
                        new(
                            EnumNames.Get(attr.Key),
                            delta.DeltaType == EAttributeDeltaType.Delete
                                ? RunSkillAttributeDeltaKind.Delete
                                : RunSkillAttributeDeltaKind.Update,
                            delta.Value
                        )
                    );
                }
            updates.Add(
                new(
                    id,
                    cardTier,
                    AndroidCardFacets.CapturedSize(AndroidGameIds.Unboxed(() => update.Size)),
                    changes.Count == 0 ? null : changes,
                    update.Tags == null ? null : Facets(update.Tags, AndroidCardFacets.Tag),
                    update.HiddenTags == null ? null : Set(update.HiddenTags, x => x.ToString()),
                    owner == null ? null : CardOwner(owner),
                    selection?.Contains(id) == true ? Section.SelectionSet
                        : placement == null ? null
                        : CardSection(section)
                )
            );
        }
        return updates;
    }

    private RunSkillGameSimEvent? Project(IGameSimEvent e)
    {
        if (e.TryCast<GameSimEventCardSpawned>() is { } spawn)
        {
            if (!Guid.TryParse(spawn.TemplateId, out var template))
                return null;
            _instanceTemplates[spawn.InstanceId] = template;
            return new RunSkillCardSpawnedEvent(
                spawn.InstanceId,
                template,
                AndroidCardFacets.CapturedType(spawn.Type),
                CardOwner(spawn.CombatantId),
                CardSection(AndroidGameIds.Unboxed(() => spawn.Section))
            );
        }
        if (e.TryCast<GameSimEventCardDealt>() is { } deal)
        {
            if (!Guid.TryParse(deal.TemplateId, out var template))
                return null;
            _instanceTemplates[deal.InstanceId] = template;
            return new RunSkillCardDealtEvent(
                deal.InstanceId,
                template,
                AndroidCardFacets.CapturedType(deal.Type)
            );
        }
        if (e.TryCast<GameSimEventCardPurchased>() is { } buy)
            return new RunSkillCardPurchasedEvent(
                buy.InstanceId,
                (int)buy.BuyPrice,
                CardOwner(AndroidGameIds.Unboxed(() => buy.CombatantId)),
                CardSection(AndroidGameIds.Unboxed(() => buy.Section))
            );
        if (e.TryCast<GameSimEventCardSold>() is { } sale)
            return new RunSkillCardSoldEvent(sale.InstanceId, (int)sale.SellPrice);
        if (e.TryCast<GameSimEventCardFused>() is { } fused)
            return new RunSkillCardFusedEvent(
                fused.SelectedInstanceId,
                fused.FusedInstanceId,
                Tier(fused.NewTier)
            );
        if (e.TryCast<GameSimEventCardUpgraded>() is { } upgrade)
            return new RunSkillCardUpgradedEvent(upgrade.InstanceId, Tier(upgrade.NewTier));
        if (e.TryCast<GameSimEventCardMoved>() is { } move)
            return new RunSkillCardMovedEvent(
                move.InstanceId,
                CardOwner(move.Owner),
                CardSection(move.ToInventory)
            );
        if (e.TryCast<GameSimEventCardDisposed>() is { } disposed)
            return new RunSkillCardDisposedEvent(disposed.InstanceId);
        if (e.TryCast<GameSimEventPlayerSkillEquipped>() is { } skill)
            return new RunSkillPlayerSkillEquippedEvent(skill.InstanceId, CardOwner(skill.Owner));
        if (e.TryCast<GameSimEventEffectExecuted>() is { } effect)
            return Effect(
                effect.EffectId,
                effect.ActionType,
                Source(() => effect.Source),
                Source(() => effect.TriggerSource),
                effect.Target
            );
        if (e.TryCast<GameSimEventEffectAuraExecuted>() is { } aura)
            return Aura(aura.EffectId, Source(() => aura.Source), aura.AppliedTo, aura.RemovedFrom);
        if (e.TryCast<GameSimEventPlayerIncomeGained>() is { } income)
            return new RunSkillPlayerIncomeGainedEvent((int)income.Amount);
        if (e.TryCast<GameSimEventRunDayChanged>() is { } day)
            return new RunSkillRunDayChangedEvent((int)day.NewDay);
        if (e.TryCast<GameSimEventRunHourChanged>() is { } hour)
            return new RunSkillRunHourChangedEvent((int)hour.NewHour);
        if (e.TryCast<GameSimEventRunRerollCostChanged>() is { } cost)
            return new RunSkillRerollCostChangedEvent((int)cost.NewCost);
        if (e.TryCast<GameSimEventStateTransitioned>() is { } transition)
            return new RunSkillStateTransitionedEvent(
                transition.ToState.ToString(),
                Encounter(transition.CurrentEncounterId)
            );
        return null;
    }

    private void Combat(CombatSim combat, string messageId)
    {
        var effectClass = Il2CppClassPointerStore<CombatSimEventEffectExecuted>.NativeClassPtr;
        var auraClass = Il2CppClassPointerStore<CombatSimEventEffectAuraExecuted>.NativeClassPtr;
        var frames = new List<RunSkillCombatSimFrame>();
        if (combat.Frames != null)
            foreach (var frame in combat.Frames)
            {
                if (frame == null)
                    continue;
                List<RunSkillPlayerAttributeUpdate>? updates = null;
                List<RunSkillEffectExecutedEvent>? effects = null;
                List<RunSkillEffectAuraExecutedEvent>? auras = null;
                if (frame.Events is { } events)
                    for (var index = 0; index < events.Count; index++)
                    {
                        var e = events[index];
                        if (e == null)
                            continue;
                        var type = IL2CPP.il2cpp_object_get_class(e.Pointer);
                        if (
                            type == effectClass
                            && e.TryCast<CombatSimEventEffectExecuted>() is { } effect
                        )
                            (effects ??= new()).Add(
                                Effect(
                                    effect.EffectId,
                                    effect.ActionType,
                                    Source(() => effect.Source),
                                    Source(() => effect.TriggerSource),
                                    effect.Target
                                )
                            );
                        else if (
                            type == auraClass
                            && e.TryCast<CombatSimEventEffectAuraExecuted>() is { } aura
                        )
                            (auras ??= new()).Add(
                                Aura(
                                    aura.EffectId,
                                    Source(() => aura.Source),
                                    aura.AppliedTo,
                                    aura.RemovedFrom
                                )
                            );
                    }
                if (effects == null)
                    continue;
                if (frame.PlayerUpdates?.Attributes is { } attributes)
                    foreach (var pair in attributes)
                    {
                        var a = pair.Value;
                        if (a != null)
                            (updates ??= new()).Add(
                                new(EnumNames.Get(a.AttributeType), a.PreviousValue, a.CurrentValue)
                            );
                    }
                frames.Add(
                    new(updates ?? (IReadOnlyList<RunSkillPlayerAttributeUpdate>)[], effects, auras)
                );
            }
        module.ObserveCombatSim(
            new(
                frames,
                _lastEnteredCombatWasPve == true,
                combat.Winner switch
                {
                    ECombatantId.Player => true,
                    ECombatantId.Opponent => false,
                    _ => null,
                },
                messageId,
                _lastEncounterTier
            )
        );
    }

    private RunSkillEffectExecutedEvent Effect(
        string id,
        EActionCommandType action,
        string? source,
        string? trigger,
        IEffectTarget? target
    ) =>
        new(
            id,
            EnumNames.Get(action),
            source,
            trigger,
            target?.TryCast<EffectTargetPlayer>()?.Target == ECombatantId.Player,
            target?.TryCast<EffectTargetCard>()?.Target?.Value,
            Template(source) is Guid template
                ? templates.ResolveEffectAttributeType(template, id, action)
                : null
        );

    private RunSkillEffectAuraExecutedEvent Aura(
        string id,
        string? source,
        Native.HashSet<IEffectTarget>? applied,
        Native.HashSet<IEffectTarget>? removed
    ) =>
        new(
            id,
            source,
            Targets(applied),
            Targets(removed),
            Template(source) is Guid template
                ? templates.ResolveAuraAttributeType(template, id)
                : null
        );

    private static List<RunSkillEffectTarget> Targets(Native.HashSet<IEffectTarget>? targets)
    {
        var result = new List<RunSkillEffectTarget>();
        if (targets != null)
            foreach (var target in targets)
                if (target?.TryCast<EffectTargetPlayer>()?.Target == ECombatantId.Player)
                    result.Add(RunSkillEffectTarget.Player);
                else if (target?.TryCast<EffectTargetCard>()?.Target?.Value is { } card)
                    result.Add(RunSkillEffectTarget.Card(card));
        return result;
    }

    // InstanceId contains a string and interop emits it as a class, so it cannot use
    // Unboxed<T>'s unmanaged read. A present nullable is the boxed InstanceId itself.
    private static string? Source(Func<Il2CppSystem.Nullable<InstanceId>> read)
    {
        try
        {
            return read()?.TryCast<InstanceId>()?.Value;
        }
        catch (NullReferenceException)
        {
            return null;
        }
    }

    private Guid? Template(string? id)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        if (_instanceTemplates.TryGetValue(id, out var template))
            return template;
        var card = ExistingCard(id);
        if (card != null && Guid.TryParse(card.TemplateId.ToString(), out var parsed))
            return _instanceTemplates[id] = parsed;
        return null;
    }

    // InstanceId is emitted as a class proxy for a native struct, so passing it to an IL2CPP
    // generic dictionary lookup can crash on a cache miss. Keep the lookup inside the game.
    private static Card? ExistingCard(string id)
    {
        try
        {
            if (Data.Entities == null)
                return null;
            return Data.ContainsCard(id) ? Data.GetCard(id) : null;
        }
        catch
        {
            return null;
        }
    }

    private Guid? Encounter(string? id) =>
        Guid.TryParse(id, out var template) ? template : Template(id);

    private CardTier? EncounterTier(Guid? id, CardTier? liveTier = null) =>
        id is Guid template
            ? liveTier ?? LiveTier(template) ?? templates.GetCardInfo(template)?.StartingTier
            : null;

    private static CardTier? LiveTier(Guid id)
    {
        if (Data.Entities is not { } entities)
            return null;
        foreach (var entity in entities.Values)
            if (
                entity != null
                && Guid.TryParse(entity.TemplateId.ToString(), out var template)
                && template == id
            )
                return Tier(entity.Tier);
        return null;
    }

    internal static bool? CombatMode(ERunState? state, string? transition = null) =>
        (state?.ToString() ?? transition) switch
        {
            nameof(ERunState.Combat) => true,
            nameof(ERunState.PVPCombat) => false,
            _ => null,
        };

    private static Owner CardOwner(ECombatantId? owner) =>
        owner switch
        {
            ECombatantId.Player => Owner.Player,
            ECombatantId.Opponent => Owner.Opponent,
            _ => Owner.None,
        };

    private static Section CardSection(EInventorySection? section) =>
        section switch
        {
            EInventorySection.Hand => Section.Hand,
            EInventorySection.Stash => Section.Stash,
            _ => Section.None,
        };
}

using System.Diagnostics.CodeAnalysis;
using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.CombatReplay.Bootstrap;
using BazaarPlusPlus.Android.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using Il2Cpp;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.Domain.Players;
using Il2CppBazaarGameShared.Domain.Runs;
using Il2CppBazaarGameShared.Infra.Messages;
using Il2CppBazaarGameShared.Infra.Messages.GameSimEvents;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;
using Il2CppTheBazaar.Game.Cards;
using Il2CppTheBazaar.Inputs.Navigation;
using UnityEngine;
using Cards = Il2CppSystem.Collections.Generic.List<Il2CppBazaarGameClient.Domain.Models.Cards.Card>;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayHost(
    AndroidComposition composition,
    Action onExited,
    Func<bool> exiting
) : IFullRunReplayHost
{
    private readonly AndroidReplayOpponent _opponent = new();
    private readonly FullRunReplayHighlightCoordinator<
        CardController,
        EncounterCardVFXController,
        CardVFXController
    > _highlight = new(AndroidHighlightAdapter.Instance);
    private AndroidReplayBootstrapContext? _context;
    private FullRunReplayTimeline? _timeline;
    private Cards? _previousEntities;

    internal bool UpdateNativeHighlight(string? instanceId) => _highlight.Update(instanceId);

    internal void ClearNativeHighlight() => _highlight.Clear();

    private static Cards SnapshotCards()
    {
        var cards = new Cards();
        foreach (var card in Data.Entities.Values)
            if (card is { WasCollected: false })
                cards.Add(card);
        return cards;
    }

    private static INetMessage Decode(byte[] bytes) =>
        AndroidReplayMessages.Deserialize<INetMessage>(bytes, "full_run_stream");

    public FullRunMessageMetadata InspectMessage(byte[] bytes)
    {
        try
        {
            var message = Decode(bytes);
            if (message.TryCast<NetMessageRunInitialized>() != null)
                return new(FullRunMessageKind.RunInitialized);
            if (message.TryCast<NetMessageGameStateSync>() is { } sync)
            {
                var data = sync.Data;
                var state = data.CurrentState;
                return new(
                    FullRunMessageKind.GameStateSync,
                    checked((int)data.Run.Day),
                    checked((int)data.Run.Hour),
                    state?.StateName.ToString(),
                    state?.CurrentEncounterId
                );
            }
            if (message.TryCast<NetMessageGameSim>() is { } sim)
            {
                var data = sim.Data;
                var state = data.CurrentState;
                GameSimEventStateTransitioned? transition = null;
                foreach (var item in data.Events)
                    if (item?.TryCast<GameSimEventStateTransitioned>() is { } change)
                        transition = change;
                return new(
                    FullRunMessageKind.GameSim,
                    checked((int)data.Run.Day),
                    checked((int)data.Run.Hour),
                    transition?.ToState.ToString() ?? state?.StateName.ToString(),
                    transition?.CurrentEncounterId ?? state?.CurrentEncounterId,
                    transition != null
                );
            }
            if (message.TryCast<NetMessageError>() != null)
                return new(FullRunMessageKind.Error);
        }
        catch (Exception)
        {
            // Old or damaged stream entries carry no usable timeline metadata.
        }
        return default;
    }

    public async Task<bool> StartRunSceneAsync(FullRunReplayTimeline timeline, CancellationToken ct)
    {
        if (
            !timeline
                .Steps[0]
                .Messages.Any(f =>
                    f.Metadata.MessageKind
                        is FullRunMessageKind.GameSim
                            or FullRunMessageKind.GameStateSync
                )
        )
            return false;
        _timeline = timeline;
        var hero = _opponent.ApplySelectedHeroOverride(timeline.Run.Hero);
        await AndroidReplayBootstrap.EnsureBootstrapReadyAsync(timeline.Run.RunId, hero);
        BoardManager.Instance.SetReadOnlyInspectionMode(true);
        _context = AndroidReplayBootstrap.ResolveDependencies();
        var setup = timeline.Steps[0];
        await ApplyStepAsync(setup, false, ct);
        if (_previousEntities != null)
            await ReconcileAsync(false);
        return true;
    }

    private static bool Blocked(ERunState state) =>
        state
            is ERunState.Combat
                or ERunState.PVPCombat
                or ERunState.EndRunVictory
                or ERunState.EndRunDefeat;

    private static void SanitizeSimEvents(NetMessageGameSim sim)
    {
        if (sim?.Data?.Events is not { } events)
            return;
        for (int i = events.Count - 1; i >= 0; i--)
        {
            var item = events[i];
            if (
                item == null
                || item.TryCast<GameSimEventRunCompleted>() != null
                || item.TryCast<GameSimEventStateTransitioned>() is { } change
                    && Blocked(change.ToState)
            )
                events.RemoveAt(i);
        }
    }

    public async Task ApplyStepAsync(FullRunReplayStep step, bool fastForward, CancellationToken ct)
    {
        _highlight.Clear();
        if (fastForward)
            _previousEntities ??= SnapshotCards();
        else if (_previousEntities != null)
            await ReconcileAsync(true);
        foreach (var frame in step.Messages)
        {
            ct.ThrowIfCancellationRequested();
            if (
                frame.Metadata.MessageKind is FullRunMessageKind.Unknown or FullRunMessageKind.Error
            )
                continue;
            var message = Decode(frame.Bytes);
            if (message.TryCast<NetMessageRunInitialized>() is { } init)
            {
                if (
                    Enum.TryParse<EPlayMode>(init.PlayMode, true, out var mode)
                    && Enum.IsDefined(mode)
                )
                    Data.Run.PlayMode = mode;
            }
            else if (message.TryCast<NetMessageGameStateSync>() is { } sync)
            {
                _previousEntities ??= SnapshotCards();
                Data.UpdateFromStateSync(sync);
                SetEncounter(sync.Data.CurrentState?.CurrentEncounterId);
                Data.AssignHoursInADay();
                if (!fastForward && step.Index != 0)
                    await ReconcileAsync(false);
            }
            else if (message.TryCast<NetMessageGameSim>() is { } sim)
            {
                // Fold the encounter ID even for transitions that must never reach AppState.
                if (fastForward)
                    Fold(sim);
                SanitizeSimEvents(sim);
                if (!fastForward)
                {
                    var handler = _context!.GameSimHandler;
                    AppState._cachedGameSim = sim;
                    // A rewind can revisit the same recorded message.
                    handler._handledMessages?.Remove(sim.MessageId);
                    await Il2CppTasks.AwaitAsync(
                        step.Index == 0 ? handler.HandleRunSync(sim) : handler.Handle(sim),
                        "Full run GameSim"
                    );
                }
            }
        }
    }

    private static void Fold(NetMessageGameSim sim)
    {
        if (sim?.Data?.Events is not { } events)
            return;
        var transformed = new Il2CppSystem.Collections.Generic.List<GameSimEventCardTransformed>();
        var reverted =
            new Il2CppSystem.Collections.Generic.List<GameSimEventCardTransformReverted>();
        // Data updates attributes only for existing cards. Materialize newly dealt and
        // spawned cards before applying their deltas, without playing deal animations.
        var spawned = new Il2CppSystem.Collections.Generic.List<GameSimEventCardSpawned>();
        var disposed = new Il2CppSystem.Collections.Generic.List<GameSimEventCardDisposed>();
        foreach (var item in events)
        {
            if (item == null)
                continue;
            if (item.TryCast<GameSimEventCardTransformed>() is { } transform)
                transformed.Add(transform);
            else if (item.TryCast<GameSimEventCardTransformReverted>() is { } revert)
                reverted.Add(revert);
            else if (item.TryCast<GameSimEventCardDealt>() is { } deal)
                Data.GetOrCreateCard(deal.InstanceId, deal.TemplateId, deal.Type);
            else if (item.TryCast<GameSimEventCardSpawned>() is { } spawn)
                spawned.Add(spawn);
            else if (item.TryCast<GameSimEventCardDisposed>() is { } removal)
                disposed.Add(removal);
        }
        var handler = AppState._gameSimHandler;
        handler._transformedCards.Clear();
        if (transformed.Count > 0)
            handler.ProcessCardTransformedEvents(
                transformed.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardTransformed>>(),
                sim.Data.Cards
            );
        if (reverted.Count > 0)
            handler.ProcessTransformRevertedEvents(
                reverted.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardTransformReverted>>(),
                sim.Data.Cards
            );
        if (spawned.Count > 0)
            handler.ProcessCardSpawnedEvents(
                spawned.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardSpawned>>(),
                sim.Data.Cards,
                false
            );
        Data.UpdateFromGameSimAsync(sim);
        AppState._cachedGameSim = sim;
        foreach (var item in events)
            if (item != null)
                FoldEvent(item);
        if (disposed.Count > 0)
            handler.ProcessCardDisposedEvents(
                disposed.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardDisposed>>(),
                false,
                false
            );
    }

    private static void SetEncounter(string? id) =>
        Data.CurrentEncounterId = AndroidGameIds.Optional<Il2CppSystem.Guid>(
            Guid.TryParse(id, out var guid) ? Il2CppSystem.Guid.Parse(guid.ToString()) : null
        );

    private static Card? FindCard(string id) => Data.ContainsCard(id) ? Data.GetCard(id) : null;

    private static void FoldEvent(IGameSimEvent item)
    {
        var run = Data.Run;
        if (item.TryCast<GameSimEventStateTransitioned>() is { } transition)
            SetEncounter(transition.CurrentEncounterId);
        else if (item.TryCast<GameSimEventSocketsUnlocked>() is { } sockets)
        {
            run.Player.Hand.Container.UnlockedSockets = sockets.UnlockedSocketsBitmask;
            run.Player.Socket.Container.UnlockedSockets = sockets.UnlockedSocketsBitmask;
        }
        else if (
            item.TryCast<GameSimEventPlayerSkillEquipped>() is { } equip
            && FindCard(equip.InstanceId)?.TryCast<SkillCard>() is { } skill
        )
        {
            var skills = (equip.Owner == ECombatantId.Player ? run.Player : run.Opponent).Skills;
            if (!skills.Contains(skill))
                skills.Add(skill);
        }
        else if (
            item.TryCast<GameSimEventCardPurchased>() is { } purchase
            && FindCard(purchase.InstanceId) is { } bought
        )
        {
            if (AndroidGameIds.Unboxed(() => purchase.CombatantId) is { } owner)
                bought.Owner = (
                    owner == ECombatantId.Player ? run.Player : run.Opponent
                ).Cast<IPlayer>();
            bought.Section = AndroidGameIds.Optional(
                AndroidGameIds.Unboxed(() => purchase.Section)
            );
            bought.LeftSocketId = AndroidGameIds.Optional(
                AndroidGameIds.Unboxed(() => purchase.LeftSocketId)
            );
        }
        else if (
            item.TryCast<GameSimEventCardMoved>() is { } move
            && FindCard(move.InstanceId) is { } moved
        )
        {
            moved.Owner = (
                move.Owner == ECombatantId.Player ? run.Player : run.Opponent
            ).Cast<IPlayer>();
            moved.Section = AndroidGameIds.Optional<EInventorySection>(move.ToInventory);
            moved.LeftSocketId = AndroidGameIds.Optional<EContainerSocketId>(move.ToSocket);
        }
        else if (
            item.TryCast<GameSimEventCardUpgraded>() is { } upgrade
            && FindCard(upgrade.InstanceId) is { } upgraded
        )
            upgraded.Tier = upgrade.NewTier;
        else if (
            item.TryCast<GameSimEventCardEnchanted>() is { } enchant
            && FindCard(enchant.InstanceId)?.TryCast<ItemCard>() is { } enchanted
        )
            enchanted.Enchantment = AndroidGameIds.Optional(
                AndroidGameIds.Unboxed(() => enchant.EnchantmentType)
            );
    }

    private static async Task ResetVisualsAsync()
    {
        if (BoardManager.Instance is { WasCollected: false } board)
            await Il2CppTasks.AwaitAsync(
                board.HardResetObservedBoardVisualsAsync(),
                "Reset observed board"
            );
    }

    private async Task ReconcileAsync(bool reset)
    {
        if (reset)
            await ResetVisualsAsync();
        var state = Data.CurrentState.StateName;
        if (
            state
            is ERunState.Choice
                or ERunState.Encounter
                or ERunState.LevelUp
                or ERunState.Pedestal
                or ERunState.Loot
        )
            await Il2CppTasks.AwaitAsync(AppState.SetState(state), "Restore run state");
        await Il2CppTasks.AwaitAsync(
            AppState._gameStateHandler.SyncItems(_previousEntities!, true),
            "Sync replay items"
        );
        await Il2CppTasks.AwaitAsync(
            BoardManager.Instance.ReconcilePresentationAfterStateSyncAsync(true),
            "Reconcile observed board"
        );
        await AndroidReplayGameServices.RebuildSkillPresentationAsync();
        BoardManager.Instance.SetReadOnlyInspectionMode(true);
        _previousEntities = null;
    }

    public async Task ResetToStepAsync(
        FullRunReplayTimeline timeline,
        int targetIndex,
        CancellationToken ct
    )
    {
        _highlight.Clear();
        _previousEntities = SnapshotCards();
        await ResetVisualsAsync();
        Data.ResetRunData();
        if (AndroidReplayOpponent.TryParseHero(timeline.Run.Hero, out var hero))
            Data.Run.Player.Hero = hero;
        for (var i = 0; i <= targetIndex; i++)
            await ApplyStepAsync(timeline.Steps[i], true, ct);
        await ReconcileAsync(false);
    }

    public async Task PlayPvpCombatAsync(
        FullRunReplayStep step,
        FullRunPvpBattleRef battle,
        CancellationToken ct
    )
    {
        _highlight.Clear();
        var catalog = new SavedReplayCatalog(composition.Battles, composition.Replays);
        using var lease =
            composition.ReplayGate.TryAcquirePlayback()
            ?? throw new InvalidOperationException("Replay storage busy.");
        var manifest =
            catalog.LoadBattle(battle.BattleId)
            ?? throw new InvalidDataException("Missing battle.");
        var payload =
            catalog.LoadPayload(manifest) ?? throw new InvalidDataException("Missing replay.");
        var sequence = AndroidCombatReplayLoader.Load(payload);
        // The saved payload is decoded independently of the timeline frames.
        SanitizeSimEvents(sequence.SpawnMessage);
        SanitizeSimEvents(sequence.DespawnMessage);
        var outcome = new ReplayPlaybackLogOperation(
            battle.BattleId,
            CombatReplayPlaybackSource.LocalSaved,
            false
        );
        try
        {
            _opponent.EnsureOpponentIdentity(manifest, sequence.SpawnMessage, outcome);
            await _opponent.EnsureTemporaryPortraitAsync(manifest, outcome);
            ct.ThrowIfCancellationRequested();
            await AndroidReplayBootstrap.InjectSavedReplayAsync(
                _context!,
                manifest,
                sequence,
                outcome,
                ReplayPlaybackPublishOutcome.Success
            );
            await AndroidMainThread.Host.WhenAsync(
                () => AppState.CurrentState?.TryCast<ReplayState>()?.IsReplaying != true,
                TimeSpan.FromMinutes(10),
                ct
            );
        }
        finally
        {
            try
            {
                if (AppState.CurrentState?.TryCast<ReplayState>() is { } replay)
                {
                    if (replay.IsReplaying)
                        AppState._combatSimHandler.CancelCombat();
                    try
                    {
                        await AndroidMainThread.Host.WhenAsync(
                            () =>
                                AppState.CurrentState?.TryCast<ReplayState>()?.IsReplaying != true
                                && BoardManager.Instance?.StorageMoving != true,
                            TimeSpan.FromSeconds(5)
                        );
                    }
                    catch (TimeoutException)
                    {
                        // A cancelled native replay may never clear its playback flag.
                    }
                    if (AppState.CurrentState?.TryCast<ReplayState>() != null)
                        await Il2CppTasks.AwaitAsync(
                            AppState.CanPopState()
                                ? AppState.PopState()
                                : AppState.SetState<EmptyState>(true),
                            "Leave PvP replay"
                        );
                }
            }
            finally
            {
                AndroidReplayPlaybackUi.ClearBoardUi();
                _opponent.Cleanup(battle.BattleId);
                _highlight.Clear();
                if (!exiting())
                    await ResetToStepAsync(_timeline!, step.Index, CancellationToken.None);
            }
        }
    }

    public Task ExitRunSceneAsync(CancellationToken ct)
    {
        try
        {
            _highlight.Clear();
            if (_timeline != null)
            {
                try
                {
                    if (BoardManager.Instance is { WasCollected: false } board)
                        board.SetReadOnlyInspectionMode(false);
                    _opponent.Cleanup(null);
                }
                finally
                {
                    try
                    {
                        _opponent.RestoreSelectedHeroOverride();
                        Data.ResetRunData();
                    }
                    finally
                    {
                        if (
                            !AndroidLobbyScene.IsActive()
                            && SceneLoader.IsSceneLoaded(SceneID.GameScene)
                        )
                            Services.Get<RunManager>()?.ReturnToMainMenu();
                    }
                }
            }
        }
        finally
        {
            _timeline = null;
            _context = null;
            _previousEntities = null;
            onExited();
        }
        return Task.CompletedTask;
    }

    public static string? TryResolveCardName(string instanceId)
    {
        try
        {
            if (
                Data.ContainsCard(instanceId)
                && Data.GetCard(instanceId) is { WasCollected: false } card
            )
                return AndroidCardTemplateText.Title(
                    card.Template?.TryCast<Il2CppBazaarGameShared.Domain.Cards.TCardBase>()
                );
        }
        catch (Exception) { }
        return null;
    }

    private static bool IsUnityAlive([NotNullWhen(true)] UnityEngine.Object? value) =>
        value is { WasCollected: false } && value != null;

    public static Vector3? TryGetCardWorldPosition(string instanceId)
    {
        try
        {
            if (
                TryResolveCardController(instanceId) is { } controller
                && IsUnityAlive(controller.transform)
            )
                return controller.transform.position;
        }
        catch (Exception) { }
        return null;
    }

    internal static CardController? TryResolveCardController(string instanceId)
    {
        try
        {
            if (
                IsUnityAlive(BoardManager.Instance)
                && Data.ContainsCard(instanceId)
                && Data.GetCard(instanceId) is { WasCollected: false } card
                && Data.CardAndSkillLookup?.GetCardController(card) is { } controller
                && IsUnityAlive(controller)
                && IsUnityAlive(controller.gameObject)
                && controller.gameObject.activeInHierarchy
            )
                return controller;
        }
        catch (Exception) { }
        return null;
    }

    private sealed class AndroidHighlightAdapter
        : IFullRunHighlightAdapter<CardController, EncounterCardVFXController, CardVFXController>
    {
        internal static readonly AndroidHighlightAdapter Instance = new();

        public CardController? ResolveLiveCard(string instanceId) =>
            TryResolveCardController(instanceId);

        public bool IsCardAlive(CardController? card)
        {
            try
            {
                return IsUnityAlive(card)
                    && IsUnityAlive(card.gameObject)
                    && card.gameObject.activeInHierarchy;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool IsSameCard(CardController? first, CardController? second) =>
            IsUnityAlive(first) && IsUnityAlive(second) && first.Pointer == second.Pointer;

        public EncounterCardVFXController? FindEncounterVfx(CardController card)
        {
            try
            {
                var vfx = card.GetComponentInChildren<EncounterCardVFXController>(true);
                return IsUnityAlive(vfx) ? vfx : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public bool IsEncounterVfxAlive(EncounterCardVFXController? vfx) => IsUnityAlive(vfx);

        public bool TryStartEncounterHighlight(EncounterCardVFXController vfx)
        {
            try
            {
                if (
                    !IsUnityAlive(vfx)
                    || !IsUnityAlive(vfx.highlightEffect)
                    || !IsUnityAlive(vfx.highlightEffect.gameObject)
                )
                    return false;
                vfx.OnHoverEnter();
                if (IsEncounterHighlightActive(vfx))
                    return true;
                vfx.OnHoverExit();
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool IsEncounterHighlightActive(EncounterCardVFXController vfx)
        {
            try
            {
                return IsUnityAlive(vfx) && IsParticleVisiblyPlaying(vfx.highlightEffect);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void StopEncounterHighlight(EncounterCardVFXController vfx)
        {
            try
            {
                if (IsUnityAlive(vfx))
                    vfx.OnHoverExit();
            }
            catch (Exception) { }
        }

        public CardVFXController? FindHintVfx(CardController card)
        {
            try
            {
                var vfx = card.VFXController;
                return
                    IsUnityAlive(vfx)
                    && IsUnityAlive(vfx.hintEffectVFX)
                    && IsUnityAlive(vfx.hintEffectVFX.gameObject)
                    ? vfx
                    : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public bool IsCardVfxAlive(CardVFXController? vfx) => IsUnityAlive(vfx);

        public bool TryStartHintHighlight(CardVFXController vfx)
        {
            try
            {
                if (
                    !IsUnityAlive(vfx)
                    || !IsUnityAlive(vfx.hintEffectVFX)
                    || !IsUnityAlive(vfx.hintEffectVFX.gameObject)
                )
                    return false;
                var particle = vfx.hintEffectVFX;
                var go = particle.gameObject;
                try
                {
                    vfx.PlayHintEffectVFX();
                }
                catch (Exception)
                {
                    // Native PlayHintEffectVFX calls StopHintEffectVFX first, which throws if
                    // sibling hintPrereqVFX / hintTriggerVFX are unassigned on the prefab.
                }
                if (!IsParticleVisiblyPlaying(particle))
                {
                    if (!go.activeSelf)
                        go.SetActive(true);
                    particle.Play();
                }
                return IsParticleVisiblyPlaying(particle);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool IsHintHighlightActive(CardVFXController vfx)
        {
            try
            {
                return IsUnityAlive(vfx) && IsParticleVisiblyPlaying(vfx.hintEffectVFX);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void StopHintHighlight(CardVFXController vfx)
        {
            if (!IsUnityAlive(vfx))
                return;
            try
            {
                vfx.StopHintEffectVFX();
            }
            catch (Exception) { }
            try
            {
                if (IsUnityAlive(vfx.hintEffectVFX) && IsUnityAlive(vfx.hintEffectVFX.gameObject))
                {
                    vfx.hintEffectVFX.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    vfx.hintEffectVFX.gameObject.SetActive(false);
                }
            }
            catch (Exception) { }
        }

        public bool TryShowFocusIndicator(CardController card)
        {
            try
            {
                var indicator = FocusIndicator.Instance;
                if (!IsUnityAlive(indicator) || !IsUnityAlive(indicator.icon))
                    return false;
                FocusIndicator.Show(card, FocusSide.Up);
                return IsFocusIndicatorShowing(card);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool IsFocusIndicatorShowing(CardController card)
        {
            try
            {
                var indicator = FocusIndicator.Instance;
                return IsUnityAlive(indicator)
                    && IsUnityAlive(indicator.icon)
                    && IsUnityAlive(indicator.icon.gameObject)
                    && indicator.icon.gameObject.activeInHierarchy
                    && IsUnityAlive(indicator._worldTarget)
                    && IsUnityAlive(card)
                    && indicator._worldTarget.Pointer == card.Pointer;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void HideFocusIndicatorIfShowing(CardController card)
        {
            try
            {
                if (IsFocusIndicatorShowing(card))
                    FocusIndicator.Hide();
            }
            catch (Exception) { }
        }

        private static bool IsParticleVisiblyPlaying(ParticleSystem? particle) =>
            IsUnityAlive(particle)
            && IsUnityAlive(particle.gameObject)
            && particle.gameObject.activeInHierarchy
            && particle.isPlaying;
    }
}

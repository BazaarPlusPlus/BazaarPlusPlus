#nullable enable
using System.Reflection;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Runs;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatReplay.Bootstrap;
using BazaarPlusPlus.Game.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Game.CombatReplay.Warmup;
using MessagePack;
using TheBazaar;
using TheBazaar.AppFramework;
using TheBazaar.Game.Cards;
using TheBazaar.Inputs.Navigation;
using UnityEngine;
using Cards = System.Collections.Generic.List<BazaarGameClient.Domain.Models.Cards.Card>;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayHost(
    SavedReplayCatalog catalog,
    ReplayPayloadOperationGate gate,
    Action onExited,
    Func<bool> exiting
) : IFullRunReplayHost
{
    private readonly OpponentPortraitController _opponent = new(UnityEngine.Object.Destroy);
    private readonly FullRunReplayHighlightCoordinator<
        CardController,
        EncounterCardVFXController,
        CardVFXController
    > _highlight = new(DesktopHighlightAdapter.Instance);
    private ReplayBootstrapContext? _context;
    private FullRunReplayTimeline? _timeline;
    private Cards? _previousEntities;

    internal bool UpdateNativeHighlight(string? instanceId) => _highlight.Update(instanceId);

    internal void ClearNativeHighlight() => _highlight.Clear();

    private static Cards SnapshotCards() =>
        Data.Entities.Values.Where(card => card != null).ToList();

    private static INetMessage Decode(byte[] bytes) =>
        MessagePackSerializer.Deserialize<INetMessage>(bytes, MessagePackConfig.Options);

    public FullRunMessageMetadata InspectMessage(byte[] bytes)
    {
        try
        {
            var message = Decode(bytes);
            if (message is NetMessageRunInitialized)
                return new(FullRunMessageKind.RunInitialized);
            if (message is NetMessageGameStateSync sync)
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
            if (message is NetMessageGameSim sim)
            {
                var data = sim.Data;
                var state = data.CurrentState;
                GameSimEventStateTransitioned? transition = null;
                foreach (var item in data.Events)
                    if (item is GameSimEventStateTransitioned change)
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
            if (message is NetMessageError)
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
        var hero = _opponent.ApplyRunHeroOverride(timeline.Run.Hero);
        await ReplayBootstrap.EnsureBootstrapReadyAsync(hero);
        SetReadOnlyInspectionMode(true);
        _context = ReplayBootstrap.ResolveDependencies(
            new ReplayPlaybackLogOperation(
                timeline.Run.RunId,
                CombatReplayPlaybackSource.LocalSaved,
                false
            )
        );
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
                || item is GameSimEventRunCompleted
                || item is GameSimEventStateTransitioned change && Blocked(change.ToState)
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
            if (message is NetMessageRunInitialized init)
            {
                if (
                    Enum.TryParse<EPlayMode>(init.PlayMode, true, out var mode)
                    && Enum.IsDefined(typeof(EPlayMode), mode)
                )
                    Data.Run.PlayMode = mode;
            }
            else if (message is NetMessageGameStateSync sync)
            {
                _previousEntities ??= SnapshotCards();
                Data.UpdateFromStateSync(sync);
                SetEncounter(sync.Data.CurrentState?.CurrentEncounterId);
                Data.AssignHoursInADay();
                if (!fastForward && step.Index != 0)
                    await ReconcileAsync(false);
            }
            else if (message is NetMessageGameSim sim)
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
                    await (step.Index == 0 ? handler.HandleRunSync(sim) : handler.Handle(sim));
                }
            }
        }
    }

    private static void Fold(NetMessageGameSim sim)
    {
        if (sim?.Data?.Events is not { } events)
            return;
        var transformed = new List<GameSimEventCardTransformed>();
        var reverted = new List<GameSimEventCardTransformReverted>();
        // Data updates attributes only for existing cards. Materialize newly dealt and
        // spawned cards before applying their deltas, without playing deal animations.
        var spawned = new List<GameSimEventCardSpawned>();
        var disposed = new List<GameSimEventCardDisposed>();
        foreach (var item in events)
        {
            if (item == null)
                continue;
            if (item is GameSimEventCardTransformed transform)
                transformed.Add(transform);
            else if (item is GameSimEventCardTransformReverted revert)
                reverted.Add(revert);
            else if (item is GameSimEventCardDealt deal)
                Data.GetOrCreateCard(deal.InstanceId, deal.TemplateId, deal.Type);
            else if (item is GameSimEventCardSpawned spawn)
                spawned.Add(spawn);
            else if (item is GameSimEventCardDisposed removal)
                disposed.Add(removal);
        }
        var handler = AppState._gameSimHandler;
        handler._transformedCards.Clear();
        if (transformed.Count > 0)
            handler.ProcessCardTransformedEvents(transformed, sim.Data.Cards);
        if (reverted.Count > 0)
            handler.ProcessTransformRevertedEvents(reverted, sim.Data.Cards);
        if (spawned.Count > 0)
            handler.ProcessCardSpawnedEvents(spawned, sim.Data.Cards, false);
        Data.UpdateFromGameSimAsync(sim);
        AppState._cachedGameSim = sim;
        foreach (var item in events)
            if (item != null)
                FoldEvent(item);
        if (disposed.Count > 0)
            handler.ProcessCardDisposedEvents(disposed, false, false);
    }

    private static void SetEncounter(string? id) =>
        Data.CurrentEncounterId = Guid.TryParse(id, out var guid) ? guid : null;

    private static Card? FindCard(string id) => Data.ContainsCard(id) ? Data.GetCard(id) : null;

    private static void FoldEvent(IGameSimEvent item)
    {
        var run = Data.Run;
        if (item is GameSimEventStateTransitioned transition)
            SetEncounter(transition.CurrentEncounterId);
        else if (item is GameSimEventSocketsUnlocked sockets)
        {
            run.Player.Hand.Container.UnlockedSockets = sockets.UnlockedSocketsBitmask;
            run.Player.Socket.Container.UnlockedSockets = sockets.UnlockedSocketsBitmask;
        }
        else if (
            item is GameSimEventPlayerSkillEquipped equip
            && FindCard(equip.InstanceId) is SkillCard skill
        )
        {
            var skills = (equip.Owner == ECombatantId.Player ? run.Player : run.Opponent)?.Skills;
            if (skills != null && !skills.Contains(skill))
                skills.Add(skill);
        }
        else if (
            item is GameSimEventCardPurchased purchase
            && FindCard(purchase.InstanceId) is { } bought
        )
        {
            if (purchase.CombatantId is { } owner)
                bought.Owner = owner == ECombatantId.Player ? run.Player : run.Opponent;
            bought.Section = purchase.Section;
            bought.LeftSocketId = purchase.LeftSocketId;
        }
        else if (item is GameSimEventCardMoved move && FindCard(move.InstanceId) is { } moved)
        {
            moved.Owner = (move.Owner == ECombatantId.Player ? run.Player : run.Opponent);
            moved.Section = move.ToInventory;
            moved.LeftSocketId = move.ToSocket;
        }
        else if (
            item is GameSimEventCardUpgraded upgrade
            && FindCard(upgrade.InstanceId) is { } upgraded
        )
            upgraded.Tier = upgrade.NewTier;
        else if (
            item is GameSimEventCardEnchanted enchant
            && FindCard(enchant.InstanceId) is ItemCard enchanted
        )
            enchanted.Enchantment = enchant.EnchantmentType;
    }

    // 13176 predates observed boards and has a one-argument SyncItems.
    private const BindingFlags InstanceMethods =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static MethodInfo? BoardMethod(string name, params Type[] args) =>
        typeof(BoardManager).GetMethod(name, InstanceMethods, null, args, null);

    private static void SetReadOnlyInspectionMode(bool enabled)
    {
        if (Singleton<BoardManager>.Instance != null)
            BoardMethod("SetReadOnlyInspectionMode", typeof(bool))
                ?.Invoke(Singleton<BoardManager>.Instance, [enabled]);
    }

    private static Task ResetVisualsAsync()
    {
        var board = Singleton<BoardManager>.Instance;
        if (board == null)
            return Task.CompletedTask;
        return BoardMethod("HardResetObservedBoardVisualsAsync")?.Invoke(board, null) as Task
            ?? Task.CompletedTask;
    }

    internal static MethodInfo ResolveSyncItems(Type handler) =>
        handler.GetMethod("SyncItems", InstanceMethods, null, [typeof(Cards), typeof(bool)], null)
        ?? handler.GetMethod("SyncItems", InstanceMethods, null, [typeof(Cards)], null)
        ?? throw new MissingMethodException(handler.FullName, "SyncItems");

    private static Task SyncItems(Cards previous)
    {
        var handler = AppState._gameStateHandler;
        var sync = ResolveSyncItems(handler.GetType());
        return (Task)
            sync.Invoke(handler, sync.GetParameters().Length == 2 ? [previous, true] : [previous])!;
    }

    private static Task ReconcilePresentationAfterStateSyncAsync(bool forceRefresh)
    {
        var board = Singleton<BoardManager>.Instance;
        if (board == null)
            return Task.CompletedTask;
        return BoardMethod("ReconcilePresentationAfterStateSyncAsync", typeof(bool))
                ?.Invoke(board, [forceRefresh]) as Task
            ?? Task.CompletedTask;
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
            await AppState.SetState(state);
        await SyncItems(_previousEntities!);
        await ReconcilePresentationAfterStateSyncAsync(true);
        await AppStateHandlerInstaller.RebuildSkillPresentationAsync();
        SetReadOnlyInspectionMode(true);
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
        if (CombatReplayHeroIdentity.TryParse(timeline.Run.Hero, out var hero))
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
        using var lease =
            gate.TryAcquirePlayback()
            ?? throw new InvalidOperationException("Replay storage busy.");
        var manifest =
            catalog.LoadBattle(battle.BattleId)
            ?? throw new InvalidDataException("Missing battle.");
        var payload =
            catalog.LoadPayload(manifest) ?? throw new InvalidDataException("Missing replay.");
        var sequence = new CombatReplayLoader().Load(payload);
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
            await _opponent.EnsureTemporaryOpponentPortraitAsync(manifest, outcome);
            ct.ThrowIfCancellationRequested();
            await ReplayBootstrap.InjectSavedReplayAsync(_context!, manifest, sequence, outcome);
            await BootstrapManagerInitializer.WaitUntilAsync(
                () =>
                    ct.IsCancellationRequested
                    || AppState.CurrentState is not ReplayState { IsReplaying: true },
                TimeSpan.FromMinutes(10)
            );
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            try
            {
                if (AppState.CurrentState is ReplayState replay)
                {
                    if (replay.IsReplaying)
                        AppState._combatSimHandler.CancelCombat();
                    try
                    {
                        await BootstrapManagerInitializer.WaitUntilAsync(
                            () =>
                                AppState.CurrentState is not ReplayState { IsReplaying: true }
                                && Singleton<BoardManager>.Instance?.StorageMoving != true,
                            TimeSpan.FromSeconds(5)
                        );
                    }
                    catch (TimeoutException)
                    {
                        // Native cancellation may leave the playback flag set.
                    }
                    if (AppState.CurrentState is ReplayState)
                        await (
                            AppState.CanPopState()
                                ? AppState.PopState()
                                : AppState.SetState<EmptyState>(true)
                        );
                }
            }
            finally
            {
                if (AppState.CurrentState is not ReplayState)
                    AudioBankWarmer.ReleaseOwnedBanks(battle.BattleId);
                PlaybackUiState.InitializedBoardUiControllers.Clear();
                ReplayOpeningStateRestorer.Cleanup();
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
                    AudioBankWarmer.ReleaseOwnedBanks(null);
                    SetReadOnlyInspectionMode(false);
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
                            SceneLoader.ActiveScene != SceneID.HeroSelectScene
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

    public static string? TryResolveCardName(string instanceId) =>
        FindCard(instanceId)?.Template?.Localization?.Title?.Text;

    public static Vector3? TryGetCardWorldPosition(string instanceId)
    {
        var controller = TryResolveCardController(instanceId);
        return controller != null ? controller.transform.position : null;
    }

    internal static CardController? TryResolveCardController(string instanceId)
    {
        if (Singleton<BoardManager>.Instance == null)
            return null;
        if (FindCard(instanceId) is not { } card)
            return null;
        var controller = Data.CardAndSkillLookup?.GetCardController(card);
        return controller != null && controller.gameObject.activeInHierarchy ? controller : null;
    }

    private sealed class DesktopHighlightAdapter
        : IFullRunHighlightAdapter<CardController, EncounterCardVFXController, CardVFXController>
    {
        internal static readonly DesktopHighlightAdapter Instance = new();

        public CardController? ResolveLiveCard(string instanceId) =>
            TryResolveCardController(instanceId);

        public bool IsCardAlive(CardController? card) =>
            card != null && card.gameObject.activeInHierarchy;

        public bool IsSameCard(CardController? first, CardController? second) =>
            ReferenceEquals(first, second);

        public EncounterCardVFXController? FindEncounterVfx(CardController card)
        {
            var vfx = card.GetComponentInChildren<EncounterCardVFXController>(true);
            return vfx != null ? vfx : null;
        }

        public bool IsEncounterVfxAlive(EncounterCardVFXController? vfx) => vfx != null;

        public bool TryStartEncounterHighlight(EncounterCardVFXController vfx)
        {
            try
            {
                if (vfx.highlightEffect == null || vfx.highlightEffect.gameObject == null)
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
                return IsParticleVisiblyPlaying(vfx.highlightEffect);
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
                vfx.OnHoverExit();
            }
            catch (Exception) { }
        }

        public CardVFXController? FindHintVfx(CardController card)
        {
            var vfx = card.VFXController;
            return vfx != null && vfx.hintEffectVFX != null && vfx.hintEffectVFX.gameObject != null
                ? vfx
                : null;
        }

        public bool IsCardVfxAlive(CardVFXController? vfx) => vfx != null;

        public bool TryStartHintHighlight(CardVFXController vfx)
        {
            try
            {
                var particle = vfx.hintEffectVFX;
                if (particle == null || particle.gameObject == null)
                    return false;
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
                    if (!particle.gameObject.activeSelf)
                        particle.gameObject.SetActive(true);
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
                return IsParticleVisiblyPlaying(vfx.hintEffectVFX);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void StopHintHighlight(CardVFXController vfx)
        {
            try
            {
                vfx.StopHintEffectVFX();
            }
            catch (Exception) { }
            try
            {
                var particle = vfx.hintEffectVFX;
                if (particle != null && particle.gameObject != null)
                {
                    particle.Stop(
                        withChildren: true,
                        ParticleSystemStopBehavior.StopEmittingAndClear
                    );
                    particle.gameObject.SetActive(false);
                }
            }
            catch (Exception) { }
        }

        public bool TryShowFocusIndicator(CardController card)
        {
            try
            {
                var indicator = FocusIndicator.Instance;
                if (indicator == null || indicator.icon == null)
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
                return indicator != null
                    && indicator.icon != null
                    && indicator.icon.gameObject.activeInHierarchy
                    && indicator._worldTarget == card;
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
            particle != null
            && particle.gameObject != null
            && particle.gameObject.activeInHierarchy
            && particle.isPlaying;
    }
}

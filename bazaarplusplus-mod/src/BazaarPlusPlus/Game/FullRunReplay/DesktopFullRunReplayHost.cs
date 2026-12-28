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
using BazaarPlusPlus.Game.CombatStatusBar;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.PvpBattles;
using MessagePack;
using TheBazaar;
using TheBazaar.AppFramework;
using Cards = System.Collections.Generic.List<BazaarGameClient.Domain.Models.Cards.Card>;
using CombatBar = BazaarPlusPlus.Game.CombatStatusBar.CombatStatusBar;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayHost(
    SavedReplayCatalog catalog,
    ReplayPayloadOperationGate gate,
    FullRunReplayRuntimeController runtime
) : FullRunReplayHostCoordinator<Cards, CombatSequenceMessages>(catalog, gate, runtime)
{
    private bool _opening;
    private readonly ReplayPlayerHeroOverride _playerHero = new();
    private readonly OpponentPortraitController _opponent = new(UnityEngine.Object.Destroy);
    private ReplayBootstrapContext? _context;

    protected override CombatStatusBarState CombatStatus => CombatBar.State;

    protected override Cards SnapshotCards() =>
        Data.Entities.Values.Where(card => card != null).ToList();

    // The game's MessagePack decode is managed code with no Unity calls.
    public override bool CanDecodeOffThread => true;

    private static INetMessage Decode(byte[] bytes) =>
        MessagePackSerializer.Deserialize<INetMessage>(bytes, MessagePackConfig.Options);

    public override FullRunMessageMetadata InspectMessage(byte[] bytes)
    {
        try
        {
            var message = Decode(bytes);
            if (message is NetMessageCombatSim)
                return new(FullRunMessageKind.CombatSim);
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
                    state?.StateName.ToString()
                );
            }
            if (message is NetMessageGameSim sim)
            {
                var data = sim.Data;
                var state = data.CurrentState;
                GameSimEventStateTransitioned? transition = null;
                string? upgradeTarget = null;
                foreach (var item in data.Events)
                    if (item is GameSimEventStateTransitioned change)
                        transition = change;
                    else if (item != null && item is GameSimEventCardFused fusion)
                        upgradeTarget = fusion.FusedInstanceId;
                    else if (item != null && item is GameSimEventCardUpgraded upgrade)
                        upgradeTarget = upgrade.InstanceId;
                    else if (item != null && item is GameSimEventCardEnchanted enchant)
                        upgradeTarget = enchant.InstanceId;
                return new(
                    FullRunMessageKind.GameSim,
                    checked((int)data.Run.Day),
                    checked((int)data.Run.Hour),
                    transition?.ToState.ToString() ?? state?.StateName.ToString(),
                    transition != null
                )
                {
                    EncounterId = transition?.CurrentEncounterId ?? state?.CurrentEncounterId,
                    UpgradeTargetId = upgradeTarget,
                };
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

    protected override async Task BootstrapAsync(FullRunReplayRecord run)
    {
        _playerHero.Apply(run.Hero);
        _opening = await ReplayBootstrap.EnsureBootstrapReadyAsync(_playerHero);
        SetReadOnlyInspectionMode(true);
        var outcome = new ReplayPlaybackLogOperation(
            run.RunId,
            CombatReplayPlaybackSource.LocalSaved,
            false
        );
        _context = ReplayBootstrap.ResolveDependencies(outcome);
        await AudioBankWarmer.WarmAudioBanksAsync(outcome);
        AudioBankWarmer.EnsureAudioReadyForPlayback(outcome);
        ReplayMusic.Session.StartRun();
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

    protected override async Task ApplyFrameAsync(byte[] bytes, bool setup, bool fastForward)
    {
        var message = TimedDecode(Decode, bytes);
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
            Data.UpdateFromStateSync(sync);
            SetEncounter(sync.Data.CurrentState?.CurrentEncounterId);
            Data.AssignHoursInADay();
            _playerHero.ApplyRunHero();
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
                var action = await DesktopReplayActions.BeforeAsync(sim, bytes);
                try
                {
                    await (setup ? handler.HandleRunSync(sim) : handler.Handle(sim));
                    if (action != null)
                        await action.FinishAsync();
                }
                finally
                {
                    action?.Restore();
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
            else if (item is GameSimEventCardFused fusion)
                disposed.Add(
                    new GameSimEventCardDisposed(
                        fusion.SelectedInstanceId,
                        ECardDisposalReason.Consumed
                    )
                );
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

    internal static Card? FindCard(string id) => Data.ContainsCard(id) ? Data.GetCard(id) : null;

    private static void FoldEvent(IGameSimEvent item)
    {
        var run = Data.Run;
        if (item is GameSimEventCardFused fusion)
        {
            if (FindCard(fusion.FusedInstanceId) is { } fused)
            {
                fused.Tier = fusion.NewTier;
                if (fused is ItemCard result && fusion.EnchantmentType is { } enchantment)
                    result.Enchantment = enchantment;
            }
            return;
        }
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

    private static readonly MethodInfo? InspectionMode = BoardMethod(
        "SetReadOnlyInspectionMode",
        typeof(bool)
    );

    private static readonly MethodInfo? CardMoveListening = BoardMethod(
        "SetObservedCardMoveListening",
        typeof(bool)
    );

    private static readonly MethodInfo? HardResetVisuals = BoardMethod(
        "HardResetObservedBoardVisualsAsync"
    );

    private static readonly MethodInfo? ReconcilePresentation = BoardMethod(
        "ReconcilePresentationAfterStateSyncAsync",
        typeof(bool)
    );

    private static readonly MethodInfo? EnsureEncounterPortrait = BoardMethod(
        "EnsureCurrentEncounterPortraitAsync"
    );

    private static void SetReadOnlyInspectionMode(bool enabled)
    {
        var board = Singleton<BoardManager>.Instance;
        if (board == null)
            return;
        InspectionMode?.Invoke(board, [enabled]);
        CardMoveListening?.Invoke(board, [enabled]);
    }

    private static Task ResetVisualsAsync()
    {
        DesktopReplayActions.KillCardTweens();
        var board = Singleton<BoardManager>.Instance;
        if (board == null)
            return Task.CompletedTask;
        return HardResetVisuals?.Invoke(board, null) as Task ?? Task.CompletedTask;
    }

    internal static MethodInfo ResolveSyncItems(Type handler) =>
        handler.GetMethod("SyncItems", InstanceMethods, null, [typeof(Cards), typeof(bool)], null)
        ?? handler.GetMethod("SyncItems", InstanceMethods, null, [typeof(Cards)], null)
        ?? throw new MissingMethodException(handler.FullName, "SyncItems");

    // Main thread only, so a plain dictionary is enough.
    private static readonly Dictionary<Type, (MethodInfo Method, bool TakesFlag)> SyncItemsMethods =
        new();

    private static Task SyncItems(Cards previous)
    {
        var handler = AppState._gameStateHandler;
        var type = handler.GetType();
        if (!SyncItemsMethods.TryGetValue(type, out var sync))
        {
            var method = ResolveSyncItems(type);
            sync = (method, method.GetParameters().Length == 2);
            SyncItemsMethods.Add(type, sync);
        }
        return (Task)sync.Method.Invoke(handler, sync.TakesFlag ? [previous, true] : [previous])!;
    }

    private static Task ReconcilePresentationAfterStateSyncAsync(bool forceRefresh)
    {
        var board = Singleton<BoardManager>.Instance;
        if (board == null)
            return Task.CompletedTask;
        return ReconcilePresentation?.Invoke(board, [forceRefresh]) as Task ?? Task.CompletedTask;
    }

    protected override async Task ReconcileAsync(Cards previous, bool reset)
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
        if (_opening)
        {
            _opening = false;
            await FullRunReplayBoard.WaitForOpeningAsync(
                () =>
                    Data.TransitionIn
                        is not TheBazaar.SequenceFramework.VisualSequences.TransitionInComponent
                        {
                            ReadyToDisplay: false
                        },
                BootstrapManagerInitializer.WaitUntilAsync
            );
        }
        await _playerHero.RefreshWarmBoardAsync();
        await SyncItems(previous);
        await ReconcilePresentationAfterStateSyncAsync(true);
        await AppStateHandlerInstaller.RebuildSkillPresentationAsync();
        SetReadOnlyInspectionMode(true);
    }

    protected override bool IsInStash(string instanceId) =>
        FindCard(instanceId)?.Section == EInventorySection.Stash;

    private static readonly MethodInfo? SetStorageOpen = BoardMethod(
        "SetStorageOpenFromSystemAsync",
        typeof(bool)
    );

    private static readonly FieldInfo? PendingChoices = typeof(BoardManager).GetField(
        "EncounterChoicesToStash",
        InstanceMethods
    );

    private static bool StorageReady(BoardManager board) =>
        FullRunReplayBoard.IsStorageReady(
            board.StorageMoving,
            board.IsHidingStorageItems,
            (PendingChoices?.GetValue(board) as System.Collections.ICollection)?.Count ?? 0,
            Data.TransitionOut?.IsProcessing == true || Data.TransitionIn?.IsProcessing == true,
            Data.CardRemoval?.HasCardsPendingRemoval() == true
        );

    protected override async Task SetStorageOpenAsync(bool open)
    {
        var board = Singleton<BoardManager>.Instance;
        if (board == null || SetStorageOpen == null)
            return;
        if (
            Data.IsStorageOpen == open
            || !await FullRunReplayBoard.WaitForStorageAsync(
                () => StorageReady(board),
                BootstrapManagerInitializer.WaitUntilAsync
            )
            || Data.IsStorageOpen == open
        )
            return;
        var hadPortrait = FullRunReplayBoard.PrepareStoragePortrait(
            Data.CurrentEncounterId.HasValue,
            () => Data.CurrentEncounterController != null,
            board.ClearPortrait
        );
        try
        {
            if (SetStorageOpen.Invoke(board, [open]) is Task transition)
                await transition;
        }
        catch (NullReferenceException)
            when (FullRunReplayBoard.PortraitRemovedDuringToggle(
                    hadPortrait,
                    Data.CurrentEncounterController != null,
                    Data.IsStorageOpen == open
                )
            )
        {
            // The board already toggled. Only its stale portrait was lost.
        }
        await FullRunReplayBoard.WaitForStorageAsync(
            () => StorageReady(board),
            BootstrapManagerInitializer.WaitUntilAsync
        );
    }

    protected override async Task ResetBoardAsync()
    {
        await ResetVisualsAsync();
        _playerHero.ResetRunData();
        await _playerHero.RefreshWarmBoardAsync();
    }

    protected override CombatSequenceMessages DecodeCombat(PvpReplayPayload payload)
    {
        var sequence = new CombatReplayLoader().Load(payload);
        // The saved payload is decoded independently of the timeline frames.
        SanitizeSimEvents(sequence.SpawnMessage);
        SanitizeSimEvents(sequence.DespawnMessage);
        return sequence;
    }

    protected override (
        PvpBattleManifest Manifest,
        CombatSequenceMessages Sequence
    ) DecodePveCombat(FullRunPveBattleRef battle)
    {
        var sequence = DecodePveSequence(battle);
        var manifest = FullRunPveManifest.Create<INetMessage>(
            battle,
            sequence.SpawnMessage,
            new DesktopPvpBattleReads()
        );
        return (manifest, sequence);
    }

    internal static CombatSequenceMessages DecodePveSequence(FullRunPveBattleRef battle)
    {
        // Stream messages include the INetMessage union header. Saved PvP payloads do not.
        var sequence = new CombatSequenceMessages(
            (NetMessageGameSim)Decode(battle.SpawnMessageBytes),
            (NetMessageGameSim)Decode(battle.DespawnMessageBytes),
            (NetMessageCombatSim)Decode(battle.CombatMessageBytes)
        );
        SanitizeSimEvents(sequence.SpawnMessage);
        SanitizeSimEvents(sequence.DespawnMessage);
        return sequence;
    }

    protected override async Task PrepareOpponentAsync(
        PvpBattleManifest manifest,
        CombatSequenceMessages sequence,
        ReplayPlaybackLogOperation outcome
    )
    {
        _opponent.EnsureOpponentIdentity(manifest, sequence.SpawnMessage, outcome);
        await _opponent.EnsureTemporaryOpponentPortraitAsync(manifest, outcome);
    }

    private static async Task RestoreMonsterPortraitAsync(string? encounterId)
    {
        var displayed = Data.CurrentEncounterController;
        var templateId = displayed != null ? displayed.CardData?.TemplateId : null;
        if (FullRunReplayBoard.MonsterPortraitToRestore(encounterId, templateId) is not { } monster)
            return;

        var board = Singleton<BoardManager>.Instance;
        var id = monster.ToString();
        SetEncounter(id);
        if (
            !Data.Entities.Values.Any(card =>
                card?.TemplateId == monster && board.IsEncounterCard(card)
            )
        )
        {
            // The filtered Combat transition normally creates this card in GameSimHandler.
            var card = Data.GetOrCreateCard(
                Guid.NewGuid().ToString(),
                id,
                ECardType.CombatEncounter
            );
            card.LeftSocketId = EContainerSocketId.Socket_5;
        }
        await EnsureEncounterPortraitAsync(board);
    }

    internal static Task EnsureEncounterPortraitAsync(BoardManager board) =>
        EnsureEncounterPortrait?.Invoke(board, null) as Task ?? Task.CompletedTask;

    protected override async Task InjectAndWaitAsync(
        PvpBattleManifest manifest,
        CombatSequenceMessages sequence,
        ReplayPlaybackLogOperation outcome,
        CancellationToken ct
    )
    {
        if (manifest.CombatKind == "Combat")
        {
            Data.SimPvpOpponent = null;
            await RestoreMonsterPortraitAsync(manifest.EncounterId);
            HealthBarBinder.EnsureOpponentPortraitVisible();
        }
        await ReplayBootstrap.InjectSavedReplayAsync(_context!, manifest, sequence, outcome);
        await BootstrapManagerInitializer.WaitUntilAsync(
            () =>
                ct.IsCancellationRequested
                || AppState.CurrentState is not ReplayState { IsReplaying: true },
            TimeSpan.FromMinutes(10)
        );
        ct.ThrowIfCancellationRequested();
    }

    protected override async Task LeaveCombatAsync()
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

    protected override void CleanupCombat(string battleId)
    {
        ReplayMusic.Session.EndCombat(!Exiting);
        PlaybackUiState.InitializedBoardUiControllers.Clear();
        ReplayOpeningStateRestorer.Cleanup();
        _opponent.Cleanup(battleId);
    }

    private readonly List<UnityEngine.GameObject> _hiddenOpponentUi = new();

    protected override async Task FinishRunAsync()
    {
        var board = Singleton<BoardManager>.Instance;
        if (board == null)
            return;
        if (Data.CardRemoval?.HasCardsPendingRemoval() == true && Data.TransitionIn != null)
            await Data.TransitionIn.TryProcessCardsPendingRemoval(false, false);
        board.ToggleOpponentPortrait(false);
        board.HideOpponentCarpet();
        Hide(board.GetAnchor(AnchorSide.Opponent, AnchorType.Board)?.gameObject);
        Hide(Data.OpponentSkillPresenationManager?.gameObject);
        Hide(board.battleFrame);
        Hide(board.merchantFrame);
        Hide(board.opponentStashAnchor?.gameObject);
        Hide(board.opponentBankAnchor?.gameObject);
    }

    private void Hide(UnityEngine.GameObject? root)
    {
        if (root == null || !root.activeSelf)
            return;
        _hiddenOpponentUi.Add(root);
        root.SetActive(false);
    }

    protected override void RestoreOpponentUi()
    {
        foreach (var root in _hiddenOpponentUi)
            if (root != null)
                root.SetActive(true);
        _hiddenOpponentUi.Clear();
    }

    protected override void ReleaseScene()
    {
        try
        {
            ReplayMusic.Session.Exit();
            AudioBankWarmer.ReleaseOwnedBanks(null);
            SetReadOnlyInspectionMode(false);
            _opponent.Cleanup(null);
        }
        finally
        {
            try
            {
                DesktopReplayActions.KillCardTweens();
                _playerHero.Restore();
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

    protected override void ClearContext() => _context = null;

    public static string? TryResolveCardName(string instanceId) =>
        FindCard(instanceId)?.Template?.Localization?.Title?.Text;
}

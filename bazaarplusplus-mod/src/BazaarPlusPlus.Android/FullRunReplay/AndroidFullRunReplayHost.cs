using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.CombatReplay.Bootstrap;
using BazaarPlusPlus.Android.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatStatusBar;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.PvpBattles;
using Il2Cpp;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.Domain.Players;
using Il2CppBazaarGameShared.Infra.Messages;
using Il2CppBazaarGameShared.Infra.Messages.GameSimEvents;
using Il2CppTheBazaar;
using Cards = Il2CppSystem.Collections.Generic.List<Il2CppBazaarGameClient.Domain.Models.Cards.Card>;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayHost(
    AndroidComposition composition,
    FullRunReplayLifecycle runtime
)
    : FullRunBoardHost<Cards, CombatSequenceMessages>(
        new SavedReplayCatalog(composition.Battles, composition.Replays),
        composition.ReplayGate,
        runtime
    )
{
    private readonly AndroidReplayPlayerHeroOverride _playerHero = new();
    private readonly AndroidReplaySockets _sockets = new();
    private readonly AndroidReplayOpponent _opponent = new();
    private AndroidReplayBootstrapContext? _context;

    protected override CombatStatusBarState? CombatStatus =>
        AndroidPatchHost.Features?.CombatStatus?.State;

    protected override Cards SnapshotCards()
    {
        var cards = new Cards();
        foreach (var card in Data.Entities.Values)
            if (card is { WasCollected: false })
                cards.Add(card);
        return cards;
    }

    // AndroidReplayMessages calls the game's IL2CPP serializer, so decoding stays on the main thread.
    public override Task YieldFrameAsync(CancellationToken ct) =>
        AndroidMainThread.Host.FramesAsync(1, ct);

    public override bool CanDecodeOffThread => false;

    private static INetMessage Decode(byte[] bytes) =>
        AndroidReplayMessages.Deserialize<INetMessage>(bytes, "full_run_stream");

    public override FullRunMessageMetadata InspectMessage(byte[] bytes)
    {
        try
        {
            var message = TimedDecode(Decode, bytes);
            if (message.TryCast<NetMessageCombatSim>() != null)
                return new(FullRunMessageKind.CombatSim);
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
                    state?.StateName.ToString()
                );
            }
            if (message.TryCast<NetMessageGameSim>() is { } sim)
            {
                var data = sim.Data;
                var state = data.CurrentState;
                GameSimEventStateTransitioned? transition = null;
                string? upgradeTarget = null;
                foreach (var item in data.Events)
                    if (item?.TryCast<GameSimEventStateTransitioned>() is { } change)
                        transition = change;
                    else if (item != null && item.TryCast<GameSimEventCardFused>() is { } fusion)
                        upgradeTarget = fusion.FusedInstanceId;
                    else if (
                        item != null
                        && item.TryCast<GameSimEventCardUpgraded>() is { } upgrade
                    )
                        upgradeTarget = upgrade.InstanceId;
                    else if (
                        item != null
                        && item.TryCast<GameSimEventCardEnchanted>() is { } enchant
                    )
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
            if (message.TryCast<NetMessageError>() != null)
                return new(FullRunMessageKind.Error);
        }
        catch (Exception)
        {
            // Old or damaged stream entries carry no usable timeline metadata.
        }
        return default;
    }

    protected override async Task BootstrapAsync(FullRunReplayRecord run, CancellationToken ct)
    {
        _playerHero.Apply(run.Hero);
        Opening = await AndroidReplayBootstrap.EnsureBootstrapReadyAsync(
            run.RunId,
            _playerHero,
            ct
        );
        EnableInspection();
        _context = AndroidReplayBootstrap.ResolveDependencies();
        await AndroidReplayMusic.StartRunAsync();
    }

    private static void SanitizeSimEvents(NetMessageGameSim sim)
    {
        if (sim?.Data?.Events is not { } events)
            return;
        FullRunReplaySimulation.Sanitize(
            events.Count,
            i =>
                events[i] is not { WasCollected: false } entry
                || entry.TryCast<GameSimEventRunCompleted>() != null,
            i => events[i].TryCast<GameSimEventStateTransitioned>()?.ToState.ToString(),
            events.RemoveAt
        );
    }

    protected override async Task ApplyFrameAsync(
        byte[] bytes,
        bool setup,
        bool fastForward,
        FullRunReplayStep? liveStep
    )
    {
        var message = TimedDecode(Decode, bytes);
        if (message.TryCast<NetMessageRunInitialized>() is { } init)
        {
            if (Enum.TryParse<EPlayMode>(init.PlayMode, true, out var mode) && Enum.IsDefined(mode))
                Data.Run.PlayMode = mode;
        }
        else if (message.TryCast<NetMessageGameStateSync>() is { } sync)
        {
            Data.UpdateFromStateSync(sync);
            SetEncounter(sync.Data.CurrentState?.CurrentEncounterId);
            Data.AssignHoursInADay();
            _playerHero.ApplyRunHero();
        }
        else if (message.TryCast<NetMessageGameSim>() is { } sim)
        {
            // Fold the encounter ID even for transitions that must never reach AppState.
            if (fastForward)
            {
                Fold(sim);
                return;
            }
            // Native pedestal handlers consume events. Keep the recorded list intact for seeks.
            var events = sim.Data?.Events;
            List<IGameSimEvent>? original = null;
            if (events != null)
            {
                original = new List<IGameSimEvent>(events.Count);
                foreach (var item in events)
                    original.Add(item);
            }
            try
            {
                SanitizeSimEvents(sim);
                var handler = _context!.GameSimHandler;
                AppState._cachedGameSim = sim;
                // A rewind can revisit the same recorded message.
                handler._handledMessages?.Remove(sim.MessageId);
                var action = await AndroidReplayActions.BeforeAsync(sim, bytes, liveStep);
                await FullRunReplayActionCoordinator.DispatchAsync(
                    action,
                    () =>
                        Il2CppTasks.AwaitAsync(
                            setup ? handler.HandleRunSync(sim) : handler.Handle(sim),
                            "Full run GameSim"
                        )
                );
            }
            finally
            {
                if (events != null && original != null)
                {
                    events.Clear();
                    foreach (var item in original)
                        events.Add(item);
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
            else if (item.TryCast<GameSimEventCardFused>() is { } fusion)
                disposed.Add(
                    new GameSimEventCardDisposed(
                        fusion.SelectedInstanceId,
                        ECardDisposalReason.Consumed
                    )
                );
        }
        var handler = AppState._gameSimHandler;
        handler._transformedCards.Clear();
        FullRunReplaySimulation.Fold(
            () =>
            {
                if (transformed.Count > 0)
                    handler.ProcessCardTransformedEvents(
                        transformed.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardTransformed>>(),
                        sim.Data.Cards
                    );
            },
            () =>
            {
                if (reverted.Count > 0)
                    handler.ProcessTransformRevertedEvents(
                        reverted.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardTransformReverted>>(),
                        sim.Data.Cards
                    );
            },
            () =>
            {
                if (spawned.Count > 0)
                    handler.ProcessCardSpawnedEvents(
                        spawned.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardSpawned>>(),
                        sim.Data.Cards,
                        false
                    );
            },
            () =>
            {
                Data.UpdateFromGameSimAsync(sim);
                AppState._cachedGameSim = sim;
            },
            () =>
            {
                foreach (var item in events)
                    if (item != null)
                        FoldEvent(item);
            },
            () =>
            {
                if (disposed.Count > 0)
                    handler.ProcessCardDisposedEvents(
                        disposed.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardDisposed>>(),
                        false,
                        false
                    );
            }
        );
    }

    private static void SetEncounter(string? id) =>
        Data.CurrentEncounterId = AndroidGameIds.Optional<Il2CppSystem.Guid>(
            Guid.TryParse(id, out var guid) ? Il2CppSystem.Guid.Parse(guid.ToString()) : null
        );

    internal static Card? FindCard(string id) =>
        Data.ContainsCard(id) && Data.GetCard(id) is { WasCollected: false } card ? card : null;

    private static void FoldEvent(IGameSimEvent item)
    {
        var run = Data.Run;
        if (item.TryCast<GameSimEventCardFused>() is { } fusion)
        {
            if (FindCard(fusion.FusedInstanceId) is { } fused)
            {
                fused.Tier = fusion.NewTier;
                if (
                    fused.TryCast<ItemCard>() is { } result
                    && AndroidGameIds.Unboxed(() => fusion.EnchantmentType) is { } enchantment
                )
                    result.Enchantment = AndroidGameIds.Optional<EEnchantmentType>(enchantment);
            }
            return;
        }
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
            var skills = (equip.Owner == ECombatantId.Player ? run.Player : run.Opponent)?.Skills;
            if (skills is { WasCollected: false } && !skills.Contains(skill))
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
                )?.Cast<IPlayer>();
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
            )?.Cast<IPlayer>();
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

    public override async Task ResetVisualsAsync()
    {
        AndroidReplayActions.KillCardTweens();
        if (BoardManager.Instance is { WasCollected: false } board && board != null)
            await Il2CppTasks.AwaitAsync(
                board.HardResetObservedBoardVisualsAsync(),
                "Reset observed board"
            );
    }

    public override string CurrentState => Data.CurrentState.StateName.ToString();

    public override Task RefreshHeroAsync() => _playerHero.RefreshWarmBoardAsync();

    protected override void ResetRunData() => _playerHero.ResetRunData();

    public override Task WaitAsync(Func<bool> condition, TimeSpan timeout) =>
        AndroidReplayGameServices.WaitUntilAsync(condition, timeout);

    public override Task EnterCurrentStateAsync() =>
        Il2CppTasks.AwaitAsync(AppState.SetState(Data.CurrentState.StateName), "Restore run state");

    public override bool OpeningReady =>
        Data.TransitionIn?.TryCast<Il2CppTheBazaar.SequenceFramework.VisualSequences.TransitionInComponent>()?.ReadyToDisplay
        != false;

    public override Task SyncItemsAsync(Cards previous) =>
        Il2CppTasks.AwaitAsync(
            AppState._gameStateHandler.SyncItems(previous, true),
            "Sync replay items"
        );

    public override Task RefreshPresentationAsync() =>
        BoardManager.Instance is { WasCollected: false } board && board != null
            ? Il2CppTasks.AwaitAsync(
                board.ReconcilePresentationAfterStateSyncAsync(true),
                "Reconcile observed board"
            )
            : Task.CompletedTask;

    public override Task RebuildSkillsAsync() =>
        AndroidReplayGameServices.RebuildSkillPresentationAsync();

    public override void EnableInspection()
    {
        if (BoardManager.Instance is { WasCollected: false } board && board != null)
        {
            board.SetReadOnlyInspectionMode(true);
            board.SetObservedCardMoveListening(true);
        }
    }

    protected override bool IsInStash(string instanceId) =>
        FindCard(instanceId) is { WasCollected: false } card
        && AndroidGameIds.Unboxed(() => card.Section) == EInventorySection.Stash;

    // IL2CPP exposes the native field as a property.
    private static readonly System.Reflection.PropertyInfo? PendingChoices =
        typeof(BoardManager).GetProperty("EncounterChoicesToStash");

    private static bool IsReady(BoardManager board) =>
        FullRunReplayBoard.IsStorageReady(
            board.StorageMoving,
            board.IsHidingStorageItems,
            (
                PendingChoices?.GetValue(board)
                as Il2CppSystem.Collections.Generic.List<UnityEngine.GameObject>
            )?.Count
                ?? 0,
            Data.TransitionOut?.IsProcessing == true || Data.TransitionIn?.IsProcessing == true,
            Data.CardRemoval?.HasCardsPendingRemoval() == true
        );

    protected override bool StorageOpen => Data.IsStorageOpen;
    protected override bool StorageReady => IsReady(Board!);

    protected override void ClearPortrait() => Board!.ClearPortrait();

    protected override bool StorageMoving => Board?.StorageMoving == true;
    private static BoardManager? Board =>
        BoardManager.Instance is { WasCollected: false } board && board != null ? board : null;
    protected override bool StorageAvailable => Board != null;
    protected override bool HasEncounter =>
        AndroidGameIds.Unboxed(() => Data.CurrentEncounterId).HasValue;
    protected override bool HasPortrait =>
        Data.CurrentEncounterController is { WasCollected: false } view && view != null;

    protected override Task ToggleStorageAsync(bool open) =>
        Il2CppTasks.AwaitAsync(Board!.SetStorageOpenFromSystemAsync(open), "Toggle replay stash");

    protected override bool IsPortraitFault(Exception ex) => ex is Il2CppTaskFaultedException;

    protected override CombatSequenceMessages DecodeCombat(PvpReplayPayload payload)
    {
        var sequence = AndroidCombatReplayLoader.Load(payload);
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
        // Stream messages include the INetMessage union header. Saved PvP payloads do not.
        var sequence = new CombatSequenceMessages(
            Decode(battle.SpawnMessageBytes).Cast<NetMessageGameSim>(),
            Decode(battle.DespawnMessageBytes).Cast<NetMessageGameSim>(),
            Decode(battle.CombatMessageBytes).Cast<NetMessageCombatSim>()
        );
        SanitizeSimEvents(sequence.SpawnMessage);
        SanitizeSimEvents(sequence.DespawnMessage);
        var manifest = FullRunPveManifest.Create<INetMessage>(
            battle,
            sequence.SpawnMessage.Cast<INetMessage>(),
            new AndroidPvpBattleReads(),
            RunId
        );
        return (manifest, sequence);
    }

    protected override async Task PrepareOpponentAsync(
        PvpBattleManifest manifest,
        CombatSequenceMessages sequence,
        ReplayPlaybackLogOperation outcome
    )
    {
        _opponent.EnsureOpponentIdentity(manifest, sequence.SpawnMessage, outcome);
        await _opponent.EnsureTemporaryPortraitAsync(manifest, outcome);
    }

    private static async Task RestoreMonsterPortraitAsync(string? encounterId)
    {
        var displayed = Data.CurrentEncounterController;
        Guid.TryParse(
            displayed is { WasCollected: false } && displayed != null
                ? displayed.CardData?.TemplateId.ToString()
                : null,
            out var templateId
        );
        if (Board is not { } board || board == null)
            return;
        await FullRunBoardPresentation.RestoreMonsterAsync(
            encounterId,
            templateId,
            SetEncounter,
            monster => HasEncounterCard(board, monster.ToString()),
            id =>
            {
                // The filtered Combat transition normally creates this card in GameSimHandler.
                var card = Data.GetOrCreateCard(
                    Guid.NewGuid().ToString(),
                    id,
                    ECardType.CombatEncounter
                );
                card.LeftSocketId = AndroidGameIds.Optional<EContainerSocketId>(
                    EContainerSocketId.Socket_5
                );
            },
            () =>
                Il2CppTasks.AwaitAsync(
                    board.EnsureCurrentEncounterPortraitAsync(),
                    "Restore monster portrait"
                )
        );
    }

    private static bool HasEncounterCard(BoardManager board, string id)
    {
        foreach (var card in Data.Entities.Values)
            if (
                card is { WasCollected: false }
                && card.TemplateId.ToString() == id
                && board.IsEncounterCard(card)
            )
                return true;
        return false;
    }

    protected override async Task PrepareMonsterAsync(string? encounterId)
    {
        Data.SimPvpOpponent = null;
        await RestoreMonsterPortraitAsync(encounterId);
        AndroidReplayPlaybackUi.EnsureOpponentPortraitVisible();
    }

    protected override void CancelCombat() => AppState._combatSimHandler.CancelCombat();

    protected override Task InjectAsync(
        PvpBattleManifest manifest,
        CombatSequenceMessages sequence,
        ReplayPlaybackLogOperation outcome
    ) =>
        AndroidReplayBootstrap.InjectSavedReplayAsync(
            _context!,
            manifest,
            sequence,
            outcome,
            ReplayPlaybackPublishOutcome.Success,
            () => _sockets.RestoreAsync(_context!.GameSimHandler, manifest, sequence.SpawnMessage)
        );

    protected override bool InReplay =>
        AppState.CurrentState?.TryCast<ReplayState>() is { WasCollected: false };
    protected override bool Playing =>
        AppState.CurrentState?.TryCast<ReplayState>() is { WasCollected: false, IsReplaying: true };

    protected override Task PopCombatAsync() =>
        Il2CppTasks.AwaitAsync(
            AppState.CanPopState() ? AppState.PopState() : AppState.SetState<EmptyState>(true),
            "Leave combat replay"
        );

    protected override void CleanupCombat(string battleId)
    {
        AndroidReplayMusic.Session.EndCombat(!Exiting);
        _sockets.Clear();
        AndroidReplayPlaybackUi.ClearBoardUi();
        _opponent.Cleanup(battleId);
    }

    private readonly List<UnityEngine.GameObject> _hiddenOpponentUi = new();

    protected override async Task DrainRemovalsAsync()
    {
        var board = BoardManager.Instance;
        if (board is not { WasCollected: false } || board == null)
            return;
        if (Data.CardRemoval?.HasCardsPendingRemoval() == true && Data.TransitionIn != null)
            await Il2CppTasks.AwaitAsync(
                Data.TransitionIn.TryProcessCardsPendingRemoval(false, false),
                "Finish opponent removal"
            );
    }

    protected override void HideOpponent()
    {
        if (Board is not { } board || board == null)
            return;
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
        if (root is not { WasCollected: false } || root == null || !root.activeSelf)
            return;
        _hiddenOpponentUi.Add(root);
        root.SetActive(false);
    }

    protected override void RestoreOpponentUi()
    {
        foreach (var root in _hiddenOpponentUi)
            if (root is { WasCollected: false } && root != null)
                root.SetActive(true);
        _hiddenOpponentUi.Clear();
    }

    protected override async Task ReleaseSceneAsync(CancellationToken ct)
    {
        try
        {
            _sockets.Clear();
            AndroidReplayMusic.Session.Exit();
            if (BoardManager.Instance is { WasCollected: false } board && board != null)
            {
                board.SetObservedCardMoveListening(false);
                board.SetReadOnlyInspectionMode(false);
            }
            _opponent.Cleanup(null);
        }
        finally
        {
            try
            {
                AndroidReplayActions.KillCardTweens();
                _playerHero.Restore();
            }
            finally
            {
                var shuttingDown = ShuttingDown;
                if (
                    FullRunBoardPresentation.ShouldRollbackScene(
                        !shuttingDown && AndroidLobbyScene.IsActive(),
                        !shuttingDown && SceneLoader.IsSceneLoaded(SceneID.GameScene),
                        !shuttingDown && SceneLoader.IsSceneLoaded(SceneID.GameplayLoading),
                        shuttingDown
                    )
                )
                {
                    var outcome = new ReplayPlaybackLogOperation(
                        RunId ?? "full-run-replay",
                        CombatReplayPlaybackSource.LocalSaved,
                        false
                    );
                    var rollback = await AndroidReplayBootstrap.RollbackBootstrapAsync(outcome);
                    if (rollback.Exception != null)
                        throw rollback.Exception;
                }
                else
                {
                    try
                    {
                        AppState.Reset();
                        Data.ResetRunData();
                        if (
                            GameServiceManager.Instance is { WasCollected: false } manager
                            && manager != null
                        )
                            manager.PauseOrUnpauseGame(false);
                    }
                    catch (Exception)
                    {
                        // IL2CPP services may already be destroyed during shutdown.
                    }
                }
            }
        }
    }

    protected override void ClearContext() => _context = null;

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
}

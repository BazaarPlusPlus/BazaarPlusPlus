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
using Il2CppBazaarGameShared.Domain.Runs;
using Il2CppBazaarGameShared.Infra.Messages;
using Il2CppBazaarGameShared.Infra.Messages.GameSimEvents;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;
using Cards = Il2CppSystem.Collections.Generic.List<Il2CppBazaarGameClient.Domain.Models.Cards.Card>;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayHost(
    AndroidComposition composition,
    FullRunReplayRuntimeController runtime
)
    : FullRunReplayHostCoordinator<Cards, CombatSequenceMessages>(
        new SavedReplayCatalog(composition.Battles, composition.Replays),
        composition.ReplayGate,
        runtime
    )
{
    private bool _opening;
    private readonly AndroidReplayPlayerHeroOverride _playerHero = new();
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
    public override bool CanDecodeOffThread => false;

    private static INetMessage Decode(byte[] bytes) =>
        AndroidReplayMessages.Deserialize<INetMessage>(bytes, "full_run_stream");

    public override FullRunMessageMetadata InspectMessage(byte[] bytes)
    {
        try
        {
            var message = Decode(bytes);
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

    protected override async Task BootstrapAsync(FullRunReplayRecord run)
    {
        _playerHero.Apply(run.Hero);
        _opening = await AndroidReplayBootstrap.EnsureBootstrapReadyAsync(run.RunId, _playerHero);
        BoardManager.Instance.SetReadOnlyInspectionMode(true);
        BoardManager.Instance.SetObservedCardMoveListening(true);
        _context = AndroidReplayBootstrap.ResolveDependencies();
        await AndroidReplayMusic.StartRunAsync();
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

    protected override async Task ApplyFrameAsync(byte[] bytes, bool setup, bool fastForward)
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
                Fold(sim);
            SanitizeSimEvents(sim);
            if (!fastForward)
            {
                var handler = _context!.GameSimHandler;
                AppState._cachedGameSim = sim;
                // A rewind can revisit the same recorded message.
                handler._handledMessages?.Remove(sim.MessageId);
                var action = await AndroidReplayActions.BeforeAsync(sim, bytes);
                try
                {
                    await Il2CppTasks.AwaitAsync(
                        setup ? handler.HandleRunSync(sim) : handler.Handle(sim),
                        "Full run GameSim"
                    );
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

    internal static Card? FindCard(string id) => Data.ContainsCard(id) ? Data.GetCard(id) : null;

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
        AndroidReplayActions.KillCardTweens();
        if (BoardManager.Instance is { WasCollected: false } board)
            await Il2CppTasks.AwaitAsync(
                board.HardResetObservedBoardVisualsAsync(),
                "Reset observed board"
            );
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
            await Il2CppTasks.AwaitAsync(AppState.SetState(state), "Restore run state");
        if (_opening)
        {
            _opening = false;
            await FullRunReplayBoard.WaitForOpeningAsync(
                () =>
                    Data.TransitionIn?.TryCast<Il2CppTheBazaar.SequenceFramework.VisualSequences.TransitionInComponent>()?.ReadyToDisplay
                    != false,
                AndroidReplayGameServices.WaitUntilAsync
            );
        }
        await _playerHero.RefreshWarmBoardAsync();
        await Il2CppTasks.AwaitAsync(
            AppState._gameStateHandler.SyncItems(previous, true),
            "Sync replay items"
        );
        await Il2CppTasks.AwaitAsync(
            BoardManager.Instance.ReconcilePresentationAfterStateSyncAsync(true),
            "Reconcile observed board"
        );
        await AndroidReplayGameServices.RebuildSkillPresentationAsync();
        BoardManager.Instance.SetReadOnlyInspectionMode(true);
    }

    protected override bool IsInStash(string instanceId) =>
        FindCard(instanceId) is { WasCollected: false } card
        && AndroidGameIds.Unboxed(() => card.Section) == EInventorySection.Stash;

    // IL2CPP exposes the native field as a property.
    private static readonly System.Reflection.PropertyInfo? PendingChoices =
        typeof(BoardManager).GetProperty("EncounterChoicesToStash");

    private static bool StorageReady(BoardManager board) =>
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

    protected override async Task SetStorageOpenAsync(bool open)
    {
        if (BoardManager.Instance is not { WasCollected: false } board || board == null)
            return;
        if (
            Data.IsStorageOpen == open
            || !await FullRunReplayBoard.WaitForStorageAsync(
                () => StorageReady(board),
                AndroidReplayGameServices.WaitUntilAsync
            )
            || Data.IsStorageOpen == open
        )
            return;
        var hadPortrait = FullRunReplayBoard.PrepareStoragePortrait(
            AndroidGameIds.Unboxed(() => Data.CurrentEncounterId).HasValue,
            () => Data.CurrentEncounterController != null,
            board.ClearPortrait
        );
        try
        {
            await Il2CppTasks.AwaitAsync(
                board.SetStorageOpenFromSystemAsync(open),
                "Toggle replay stash"
            );
        }
        catch (Il2CppTaskFaultedException)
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
            AndroidReplayGameServices.WaitUntilAsync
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
            new AndroidPvpBattleReads()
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
        if (FullRunReplayBoard.MonsterPortraitToRestore(encounterId, templateId) is not { } monster)
            return;

        var board = BoardManager.Instance;
        var id = monster.ToString();
        SetEncounter(id);
        if (!HasEncounterCard(board, id))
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
        }
        await Il2CppTasks.AwaitAsync(
            board.EnsureCurrentEncounterPortraitAsync(),
            "Restore monster portrait"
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
            AndroidReplayPlaybackUi.EnsureOpponentPortraitVisible();
        }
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

    protected override async Task LeaveCombatAsync()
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
                    "Leave combat replay"
                );
        }
    }

    protected override void CleanupCombat(string battleId)
    {
        AndroidReplayMusic.Session.EndCombat(!Exiting);
        AndroidReplayPlaybackUi.ClearBoardUi();
        _opponent.Cleanup(battleId);
    }

    private readonly List<UnityEngine.GameObject> _hiddenOpponentUi = new();

    protected override async Task FinishRunAsync()
    {
        var board = BoardManager.Instance;
        if (board == null)
            return;
        if (Data.CardRemoval?.HasCardsPendingRemoval() == true && Data.TransitionIn != null)
            await Il2CppTasks.AwaitAsync(
                Data.TransitionIn.TryProcessCardsPendingRemoval(false, false),
                "Finish opponent removal"
            );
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
            if (root is { WasCollected: false } && root != null)
                root.SetActive(true);
        _hiddenOpponentUi.Clear();
    }

    protected override void ReleaseScene()
    {
        try
        {
            AndroidReplayMusic.Session.Exit();
            if (BoardManager.Instance is { WasCollected: false } board)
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
                Data.ResetRunData();
            }
            finally
            {
                if (!AndroidLobbyScene.IsActive() && SceneLoader.IsSceneLoaded(SceneID.GameScene))
                    Services.Get<RunManager>()?.ReturnToMainMenu();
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

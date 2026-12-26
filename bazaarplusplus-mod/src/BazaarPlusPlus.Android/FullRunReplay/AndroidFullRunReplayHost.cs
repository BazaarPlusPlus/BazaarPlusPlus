using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.CombatReplay.Bootstrap;
using BazaarPlusPlus.Android.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using Il2Cpp;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.Domain.Runs;
using Il2CppBazaarGameShared.Infra.Messages;
using Il2CppBazaarGameShared.Infra.Messages.GameSimEvents;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;
using UnityEngine;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayHost(AndroidComposition composition, Action onExited)
    : IFullRunReplayHost
{
    private readonly AndroidReplayOpponent _opponent = new();
    private AndroidReplayBootstrapContext? _context;
    private FullRunReplayTimeline? _timeline;
    private bool _needsReconcile;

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
        using var scope = AndroidMainThread.Host.Enter();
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
        _context = AndroidReplayBootstrap.ResolveDependencies();
        var setup = timeline.Steps[0];
        await ApplyStepAsync(setup, false, ct);
        if (!setup.Messages.Any(f => f.Metadata.MessageKind == FullRunMessageKind.GameSim))
            await ReconcileAsync(false);
        return true;
    }

    private static bool Blocked(ERunState state) =>
        state
            is ERunState.Combat
                or ERunState.PVPCombat
                or ERunState.EndRunVictory
                or ERunState.EndRunDefeat;

    private static void StripTransitions(NetMessageGameSim sim)
    {
        var events = sim.Data.Events;
        for (int i = events.Count - 1; i >= 0; i--)
            if (
                events[i]?.TryCast<GameSimEventStateTransitioned>() is { } change
                && Blocked(change.ToState)
            )
                events.RemoveAt(i);
    }

    public async Task ApplyStepAsync(FullRunReplayStep step, bool fastForward, CancellationToken ct)
    {
        using var scope = AndroidMainThread.Host.Enter();
        if (!fastForward && _needsReconcile)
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
                Data.UpdateFromStateSync(sync);
                Data.AssignHoursInADay();
                if (!fastForward && step.Index != 0)
                    await ReconcileAsync(false);
            }
            else if (message.TryCast<NetMessageGameSim>() is { } sim)
            {
                StripTransitions(sim);
                if (fastForward)
                    Fold(sim);
                else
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
        _needsReconcile = fastForward;
    }

    private static void Fold(NetMessageGameSim sim)
    {
        // Data updates attributes only for existing cards. Materialize newly dealt and
        // spawned cards before applying their deltas, without playing deal animations.
        var spawned = new Il2CppSystem.Collections.Generic.List<GameSimEventCardSpawned>();
        var disposed = new Il2CppSystem.Collections.Generic.List<GameSimEventCardDisposed>();
        foreach (var item in sim.Data.Events)
        {
            if (item.TryCast<GameSimEventCardDealt>() is { } deal)
                Data.GetOrCreateCard(deal.InstanceId, deal.TemplateId, deal.Type);
            else if (item.TryCast<GameSimEventCardSpawned>() is { } spawn)
                spawned.Add(spawn);
            else if (item.TryCast<GameSimEventCardDisposed>() is { } removal)
                disposed.Add(removal);
        }
        var handler = AppState._gameSimHandler;
        handler._transformedCards.Clear();
        if (spawned.Count > 0)
            handler.ProcessCardSpawnedEvents(
                spawned.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardSpawned>>(),
                sim.Data.Cards,
                false
            );
        Data.UpdateFromGameSimAsync(sim);
        AppState._cachedGameSim = sim;
        if (disposed.Count > 0)
            handler.ProcessCardDisposedEvents(
                disposed.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardDisposed>>(),
                false,
                false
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
            BoardManager.Instance.ReconcilePresentationAfterStateSyncAsync(true),
            "Reconcile observed board"
        );
        await AndroidReplayGameServices.RebuildSkillPresentationAsync();
        _needsReconcile = false;
    }

    public async Task ResetToStepAsync(
        FullRunReplayTimeline timeline,
        int targetIndex,
        CancellationToken ct
    )
    {
        using var scope = AndroidMainThread.Host.Enter();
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
        using var scope = AndroidMainThread.Host.Enter();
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
        StripTransitions(sequence.SpawnMessage);
        StripTransitions(sequence.DespawnMessage);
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
                    await Il2CppTasks.AwaitAsync(AppState.PopState(), "Leave PvP replay");
                }
            }
            finally
            {
                AndroidReplayPlaybackUi.ClearBoardUi();
                _opponent.Cleanup(battle.BattleId);
                await ResetToStepAsync(_timeline!, step.Index, CancellationToken.None);
            }
        }
    }

    public Task ExitRunSceneAsync(CancellationToken ct)
    {
        using var scope = AndroidMainThread.Host.Enter();
        try
        {
            if (_timeline != null)
            {
                try
                {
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
                        Services.Get<RunManager>()?.ReturnToMainMenu();
                    }
                }
            }
        }
        finally
        {
            _timeline = null;
            _context = null;
            _needsReconcile = false;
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

    public static Vector3? TryGetCardWorldPosition(string instanceId)
    {
        try
        {
            if (
                Data.ContainsCard(instanceId)
                && Data.GetCard(instanceId) is { WasCollected: false } card
                && Data.CardAndSkillLookup?.GetCardController(card)
                    is { WasCollected: false } controller
                && controller.transform is { WasCollected: false } transform
                && controller.gameObject.activeInHierarchy
            )
                return transform.position;
        }
        catch (Exception) { }
        return null;
    }
}

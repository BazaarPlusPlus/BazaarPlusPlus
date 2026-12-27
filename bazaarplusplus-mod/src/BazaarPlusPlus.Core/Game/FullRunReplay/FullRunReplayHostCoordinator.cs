using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.PvpBattles;

namespace BazaarPlusPlus.Game.FullRunReplay;

// Keep native card snapshots and decoded combat messages opaque. Only the adapter
// knows how to apply them, but both hosts must rebuild and release them in the same order.
public abstract class FullRunReplayHostCoordinator<TCards, TSequence>(
    SavedReplayCatalog catalog,
    ReplayPayloadOperationGate gate,
    FullRunReplayRuntimeController runtime
) : IFullRunReplayHost
    where TCards : class
{
    private FullRunReplayTimeline? _timeline;
    private TCards? _previousEntities;

    public abstract FullRunMessageMetadata InspectMessage(byte[] bytes);
    protected abstract Task BootstrapAsync(FullRunReplayRecord run);
    protected abstract TCards SnapshotCards();
    protected abstract Task ApplyFrameAsync(byte[] bytes, bool setup, bool fastForward);
    protected abstract Task ReconcileAsync(TCards previous, bool reset);
    protected abstract Task ResetBoardAsync();
    protected abstract void ReleaseScene();
    protected abstract void ClearContext();

    public async Task<bool> StartRunSceneAsync(FullRunReplayTimeline timeline, CancellationToken ct)
    {
        var setup = timeline.Steps[0];
        if (
            !setup.Messages.Any(f =>
                f.Metadata.MessageKind
                    is FullRunMessageKind.GameSim
                        or FullRunMessageKind.GameStateSync
            )
        )
            return false;
        _timeline = timeline;
        await BootstrapAsync(timeline.Run);
        await ApplyStepAsync(setup, false, ct);
        await FlushCardsAsync(reset: false);
        return true;
    }

    public async Task ApplyStepAsync(FullRunReplayStep step, bool fastForward, CancellationToken ct)
    {
        runtime.Highlight.Clear();
        if (fastForward)
            _previousEntities ??= SnapshotCards();
        else
            await FlushCardsAsync(reset: true);

        foreach (var frame in step.Messages)
        {
            ct.ThrowIfCancellationRequested();
            var kind = frame.Metadata.MessageKind;
            if (kind is FullRunMessageKind.Unknown or FullRunMessageKind.Error)
                continue;
            if (kind == FullRunMessageKind.GameStateSync)
                _previousEntities ??= SnapshotCards();
            await ApplyFrameAsync(frame.Bytes, step.Index == 0, fastForward);
            if (kind == FullRunMessageKind.GameStateSync && !fastForward && step.Index != 0)
                await FlushCardsAsync(reset: false);
        }
    }

    // Fast-forward and setup batch their state syncs into one presentation rebuild.
    private async Task FlushCardsAsync(bool reset)
    {
        if (_previousEntities == null)
            return;
        await ReconcileAsync(_previousEntities, reset);
        _previousEntities = null;
    }

    public async Task ResetToStepAsync(
        FullRunReplayTimeline timeline,
        int targetIndex,
        CancellationToken ct
    )
    {
        runtime.Highlight.Clear();
        _previousEntities = SnapshotCards();
        await ResetBoardAsync();
        for (var i = 0; i <= targetIndex; i++)
            await ApplyStepAsync(timeline.Steps[i], true, ct);
        await FlushCardsAsync(reset: false);
    }

    protected abstract TSequence DecodeCombat(PvpReplayPayload payload);
    protected abstract Task PrepareOpponentAsync(
        PvpBattleManifest manifest,
        TSequence sequence,
        ReplayPlaybackLogOperation outcome
    );
    protected abstract Task InjectAndWaitAsync(
        PvpBattleManifest manifest,
        TSequence sequence,
        ReplayPlaybackLogOperation outcome,
        CancellationToken ct
    );
    protected abstract Task LeaveCombatAsync();
    protected abstract void CleanupCombat(string battleId);

    public async Task PlayPvpCombatAsync(
        FullRunReplayStep step,
        FullRunPvpBattleRef battle,
        CancellationToken ct
    )
    {
        runtime.Highlight.Clear();
        using var lease =
            gate.TryAcquirePlayback()
            ?? throw new InvalidOperationException("Replay storage busy.");
        var manifest =
            catalog.LoadBattle(battle.BattleId)
            ?? throw new InvalidDataException("Missing battle.");
        var payload =
            catalog.LoadPayload(manifest) ?? throw new InvalidDataException("Missing replay.");
        var sequence = DecodeCombat(payload);
        var outcome = new ReplayPlaybackLogOperation(
            battle.BattleId,
            CombatReplayPlaybackSource.LocalSaved,
            false
        );
        try
        {
            await PrepareOpponentAsync(manifest, sequence, outcome);
            ct.ThrowIfCancellationRequested();
            await InjectAndWaitAsync(manifest, sequence, outcome, ct);
        }
        finally
        {
            try
            {
                await LeaveCombatAsync();
            }
            finally
            {
                CleanupCombat(battle.BattleId);
                runtime.Highlight.Clear();
                // Skip restores the board before advancing. Exit tears it down instead.
                if (!runtime.Exiting)
                    await ResetToStepAsync(_timeline!, step.Index, CancellationToken.None);
            }
        }
    }

    public Task ExitRunSceneAsync(CancellationToken ct)
    {
        try
        {
            runtime.Highlight.Clear();
            if (_timeline != null)
                ReleaseScene();
        }
        finally
        {
            _timeline = null;
            ClearContext();
            _previousEntities = null;
            runtime.OnExited();
        }
        return Task.CompletedTask;
    }
}

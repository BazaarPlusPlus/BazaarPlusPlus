using System.Diagnostics;
using System.Runtime.ExceptionServices;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatStatusBar;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;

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
    private PendingSavedReplayRead? _pendingCombatRead;
    private TCards? _previousEntities;
    private long _decodeTicks;
    private int _decodedMessages;

    public abstract FullRunMessageMetadata InspectMessage(byte[] bytes);

    // Covers InspectMessage and DecodeCombat. Each host states it, since an IL2CPP serializer must
    // stay on the main thread.
    public abstract bool CanDecodeOffThread { get; }
    protected abstract Task BootstrapAsync(FullRunReplayRecord run);
    protected abstract TCards SnapshotCards();
    protected abstract Task ApplyFrameAsync(byte[] bytes, bool setup, bool fastForward);
    protected abstract Task ReconcileAsync(TCards previous, bool reset);
    protected abstract Task ResetBoardAsync();
    protected bool Exiting => runtime.Exiting;
    protected virtual CombatStatusBarState? CombatStatus => null;

    protected virtual bool IsInStash(string instanceId) => false;

    protected virtual Task SetStorageOpenAsync(bool open) => Task.CompletedTask;

    public async Task SyncStorageAsync(FullRunReplayStep? upcoming)
    {
        await FlushCardsAsync(reset: true);
        var open =
            upcoming != null
            && !runtime.Exiting
            && (
                (
                    upcoming.Kind
                        is FullRunReplayStepKind.SellCard
                            or FullRunReplayStepKind.CommitToPedestal
                    || upcoming is { Kind: FullRunReplayStepKind.MoveItem, ActionCount: 1 }
                )
                    && upcoming.TargetInstanceId is { } id
                    && IsInStash(id)
                || upcoming.Messages.Any(frame =>
                    frame.Metadata.UpgradeTargetId is { } target && IsInStash(target)
                )
            );
        await SetStorageOpenAsync(open);
    }

    protected virtual Task FinishRunAsync() => Task.CompletedTask;

    protected virtual void RestoreOpponentUi() { }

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
        CombatStatus?.ResetPlayback();
        await BootstrapAsync(timeline.Run);
        await ApplyStepAsync(setup, false, ct);
        await FlushCardsAsync(reset: false);
        return true;
    }

    public async Task ApplyStepAsync(FullRunReplayStep step, bool fastForward, CancellationToken ct)
    {
        runtime.Highlight.Clear();
        if (fastForward)
        {
            await SetStorageOpenAsync(false);
            _previousEntities ??= SnapshotCards();
        }
        else
        {
            if (CombatStatus is { HasCompletedCombatPlayback: true } status)
                status.ResetPlayback();
            // The user can toggle storage after the preview.
            await SyncStorageAsync(step);
        }

        foreach (var frame in step.Messages)
        {
            ct.ThrowIfCancellationRequested();
            var kind = frame.Metadata.MessageKind;
            if (
                kind
                is FullRunMessageKind.Unknown
                    or FullRunMessageKind.Error
                    or FullRunMessageKind.CombatSim
            )
                continue;
            if (kind == FullRunMessageKind.GameStateSync)
                _previousEntities ??= SnapshotCards();
            FullRunReplayGuard.LiveStep = !fastForward && step.Index != 0 ? step : null;
            try
            {
                await ApplyFrameAsync(frame.Bytes, step.Index == 0, fastForward);
            }
            finally
            {
                FullRunReplayGuard.LiveStep = null;
            }
            if (kind == FullRunMessageKind.GameStateSync && !fastForward && step.Index != 0)
                await FlushCardsAsync(reset: false);
        }
        // EndRun's live AppState transition is filtered, so nothing drains the final
        // opponent removals. A seek must finish rebuilding before hiding those visuals.
        if (step.Kind == FullRunReplayStepKind.EndRun)
        {
            await FlushCardsAsync(reset: true);
            await FinishRunAsync();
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

    public Task ResetToStepAsync(
        FullRunReplayTimeline timeline,
        int targetIndex,
        CancellationToken ct
    )
    {
        runtime.Highlight.Clear();
        CombatStatus?.ResetPlayback();
        return RestoreBoardAsync(timeline, targetIndex, ct);
    }

    private async Task RestoreBoardAsync(
        FullRunReplayTimeline timeline,
        int targetIndex,
        CancellationToken ct
    )
    {
        await SetStorageOpenAsync(false);
        RestoreOpponentUi();
        var started = Stopwatch.GetTimestamp();
        _previousEntities = SnapshotCards();
        await ResetBoardAsync();
        var reset = Stopwatch.GetTimestamp();
        _decodeTicks = 0;
        _decodedMessages = 0;
        for (var i = 0; i <= targetIndex; i++)
            await ApplyStepAsync(timeline.Steps[i], true, ct);
        var applied = Stopwatch.GetTimestamp();
        await FlushCardsAsync(reset: false);
        BppLog.InfoEvent(
            new BppLogEvent(
                BppLogFeatureScope.CombatReplay,
                "combat_replay.full_run.board_restored"
            ),
            ("step", targetIndex),
            ("messages", _decodedMessages),
            ("reset_ms", Milliseconds(reset - started)),
            ("decode_ms", Milliseconds(_decodeTicks)),
            ("apply_ms", Milliseconds(applied - reset - _decodeTicks)),
            ("flush_ms", Milliseconds(Stopwatch.GetTimestamp() - applied))
        );
    }

    private static double Milliseconds(long ticks) =>
        Math.Round(ticks * 1000.0 / Stopwatch.Frequency, 1);

    // ApplyFrameAsync decodes and applies in one call. Route its decode through here so the board
    // restore can report the two apart.
    protected TMessage TimedDecode<TMessage>(Func<byte[], TMessage> decode, byte[] bytes)
    {
        var started = Stopwatch.GetTimestamp();
        var message = decode(bytes);
        _decodeTicks += Stopwatch.GetTimestamp() - started;
        _decodedMessages++;
        return message;
    }

    protected abstract TSequence DecodeCombat(PvpReplayPayload payload);

    protected virtual (PvpBattleManifest Manifest, TSequence Sequence) DecodePveCombat(
        FullRunPveBattleRef battle
    ) => throw new NotSupportedException("PvE playback is unavailable.");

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
        await SetStorageOpenAsync(false);
        var pending = new PendingSavedReplayRead(AcquirePlayback());
        _pendingCombatRead = pending;
        runtime.Disposing += AbandonCombatRead;
        try
        {
            var decodeOffThread = CanDecodeOffThread;
            var result = await pending.LoadAsync<TSequence>(
                catalog,
                battle.BattleId,
                decodeOffThread ? DecodeCombat : null
            );
            if (!ReferenceEquals(_pendingCombatRead, pending))
                return;
            if (result.Exception != null)
                ExceptionDispatchInfo.Capture(result.Exception).Throw();
            var manifest = result.Manifest ?? throw new InvalidDataException("Missing battle.");
            var payload = result.Payload ?? throw new InvalidDataException("Missing replay.");
            var sequence = decodeOffThread ? result.Decoded! : DecodeCombat(payload);
            using var playbackLease = pending.TakeOwnerLease();
            await PlayCombatAsync(step, manifest, sequence, ct);
        }
        finally
        {
            runtime.Disposing -= AbandonCombatRead;
            if (ReferenceEquals(_pendingCombatRead, pending))
                _pendingCombatRead = null;
            pending.ReleaseOwner();
        }
    }

    public async Task PlayPveCombatAsync(
        FullRunReplayStep step,
        FullRunPveBattleRef battle,
        CancellationToken ct
    )
    {
        runtime.Highlight.Clear();
        await SetStorageOpenAsync(false);
        using var lease = AcquirePlayback();
        var (manifest, sequence) = DecodePveCombat(battle);
        await PlayCombatAsync(step, manifest, sequence, ct);
    }

    private void AbandonCombatRead()
    {
        _pendingCombatRead?.ReleaseOwner();
        _pendingCombatRead = null;
    }

    private IDisposable AcquirePlayback() =>
        gate.TryAcquirePlayback() ?? throw new InvalidOperationException("Replay storage busy.");

    private async Task PlayCombatAsync(
        FullRunReplayStep step,
        PvpBattleManifest manifest,
        TSequence sequence,
        CancellationToken ct
    )
    {
        var outcome = new ReplayPlaybackLogOperation(
            manifest.BattleId,
            CombatReplayPlaybackSource.LocalSaved,
            false
        );
        var status = CombatStatus;
        status?.ResetPlayback();
        try
        {
            // The player can skip or exit during the read. Cleanup below still has to run.
            ct.ThrowIfCancellationRequested();
            if (step.Kind == FullRunReplayStepKind.PvpCombat)
                await PrepareOpponentAsync(manifest, sequence, outcome);
            ct.ThrowIfCancellationRequested();
            await InjectAndWaitAsync(manifest, sequence, outcome, ct);
        }
        finally
        {
            try
            {
                // Native cancellation waits on animations that cannot run at timeScale zero.
                if (status is { IsCombatPaused: true })
                    status.SetCombatPaused(false);
                await LeaveCombatAsync();
            }
            finally
            {
                // Automatic restoration revisits this combat step. Keep its final time until navigation.
                if (
                    status
                    is not {
                        HasCompletedCombatPlayback: true,
                        IsCombatPlaybackActive: false,
                        IsCombatPaused: false
                    }
                )
                    status?.ResetPlayback();
                CleanupCombat(manifest.BattleId);
                runtime.Highlight.Clear();
                // Skip restores the board before advancing. Exit tears it down instead.
                if (!runtime.Exiting)
                    await RestoreBoardAsync(_timeline!, step.Index, CancellationToken.None);
            }
        }
    }

    public async Task ExitRunSceneAsync(CancellationToken ct)
    {
        try
        {
            runtime.Highlight.Clear();
            if (_timeline != null)
            {
                try
                {
                    await SetStorageOpenAsync(false);
                }
                finally
                {
                    CombatStatus?.ResetPlayback();
                    RestoreOpponentUi();
                    ReleaseScene();
                }
            }
        }
        finally
        {
            AbandonCombatRead();
            _timeline = null;
            ClearContext();
            _previousEntities = null;
            runtime.OnExited();
        }
    }
}

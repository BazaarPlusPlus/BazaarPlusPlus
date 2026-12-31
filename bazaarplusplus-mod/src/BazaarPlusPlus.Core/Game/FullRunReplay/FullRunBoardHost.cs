using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.PvpBattles;

namespace BazaarPlusPlus.Game.FullRunReplay;

// Native adapters translate collections, object lifetime and task types at these boundaries.
public abstract class FullRunBoardHost<TCards, TSequence>(
    SavedReplayCatalog catalog,
    ReplayPayloadOperationGate gate,
    FullRunReplayLifecycle lifecycle
)
    : FullRunReplayHostCoordinator<TCards, TSequence>(catalog, gate, lifecycle),
        IFullRunBoardPresentation<TCards>
    where TCards : class
{
    public abstract Task WaitAsync(Func<bool> condition, TimeSpan timeout);
    public abstract Task ResetVisualsAsync();
    public abstract string CurrentState { get; }
    public abstract Task EnterCurrentStateAsync();
    public abstract bool OpeningReady { get; }
    public abstract Task RefreshHeroAsync();
    protected abstract void ResetRunData();
    public abstract Task SyncItemsAsync(TCards previous);
    public abstract Task RefreshPresentationAsync();
    public abstract Task RebuildSkillsAsync();
    public abstract void EnableInspection();

    protected sealed override Task ReconcileAsync(TCards previous, bool reset)
    {
        var opening = Opening;
        Opening = false;
        return FullRunBoardPresentation.ReconcileAsync(this, previous, reset, opening);
    }

    protected sealed override async Task ResetBoardAsync()
    {
        await ResetVisualsAsync();
        ResetRunData();
        await RefreshHeroAsync();
    }

    protected abstract bool StorageAvailable { get; }
    protected abstract bool StorageReady { get; }
    protected abstract bool StorageOpen { get; }
    protected abstract bool HasEncounter { get; }
    protected abstract bool HasPortrait { get; }
    protected abstract void ClearPortrait();
    protected abstract Task ToggleStorageAsync(bool open);
    protected abstract bool IsPortraitFault(Exception ex);

    protected sealed override async Task SetStorageOpenAsync(bool open)
    {
        bool Settled() => Exiting || !StorageAvailable || StorageReady;
        if (
            Exiting
            || !StorageAvailable
            || StorageOpen == open
            || !await FullRunReplayBoard.WaitForStorageAsync(Settled, WaitAsync)
            || Exiting
            || !StorageAvailable
            || StorageOpen == open
        )
            return;
        var hadPortrait = FullRunReplayBoard.PrepareStoragePortrait(
            HasEncounter,
            () => HasPortrait,
            ClearPortrait
        );
        try
        {
            await ToggleStorageAsync(open);
        }
        catch (Exception ex)
            when (IsPortraitFault(ex)
                && FullRunReplayBoard.PortraitRemovedDuringToggle(
                    hadPortrait,
                    HasPortrait,
                    StorageOpen == open
                )
            )
        {
            // Toggle committed before the portrait disappeared.
        }
        await FullRunReplayBoard.WaitForStorageAsync(Settled, WaitAsync);
    }

    protected abstract Task PrepareMonsterAsync(string? encounterId);
    protected abstract Task InjectAsync(
        PvpBattleManifest manifest,
        TSequence sequence,
        ReplayPlaybackLogOperation outcome
    );
    protected abstract bool InReplay { get; }
    protected abstract bool Playing { get; }
    protected abstract bool StorageMoving { get; }
    protected abstract void CancelCombat();
    protected abstract Task PopCombatAsync();

    protected sealed override async Task InjectAndWaitAsync(
        PvpBattleManifest manifest,
        TSequence sequence,
        ReplayPlaybackLogOperation outcome,
        CancellationToken ct
    )
    {
        if (manifest.CombatKind == "Combat")
            await PrepareMonsterAsync(manifest.EncounterId);
        ct.ThrowIfCancellationRequested();
        await InjectAsync(manifest, sequence, outcome);
        await WaitAsync(() => ct.IsCancellationRequested || !Playing, TimeSpan.FromMinutes(10));
        ct.ThrowIfCancellationRequested();
    }

    protected sealed override async Task LeaveCombatAsync()
    {
        if (!InReplay)
            return;
        if (Playing)
            CancelCombat();
        try
        {
            await WaitAsync(
                () => Exiting && !InReplay || !Playing && !StorageMoving,
                TimeSpan.FromSeconds(5)
            );
        }
        catch (TimeoutException)
        { /* Native cancellation may leave playback marked active. */
        }
        if (InReplay)
            await PopCombatAsync();
    }

    protected abstract Task DrainRemovalsAsync();
    protected abstract void HideOpponent();

    protected sealed override async Task FinishRunAsync()
    {
        await DrainRemovalsAsync();
        HideOpponent();
    }
}

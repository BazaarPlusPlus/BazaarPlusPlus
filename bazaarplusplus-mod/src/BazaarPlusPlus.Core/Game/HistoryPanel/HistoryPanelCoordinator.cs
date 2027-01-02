#nullable enable
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.AccountLink;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.HistoryPanel.Favorites;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.ModApi.Clients;

namespace BazaarPlusPlus.Game.HistoryPanel;

public sealed partial class HistoryPanelCoordinator : IDisposable
{
    private readonly HistoryPanelState _state;
    private readonly IRunContext _runContext;
    private readonly HistoryPanelDataService _dataService;
    private readonly IHistoryPanelReplay _replayService;
    private readonly HistoryFavoriteService? _favorites;
    private readonly ModApiSession? _modApiSession;
    private readonly BazaarDbLinkClient? _linkClient;
    private readonly BazaarDbAccountLinkStore _accountLinkStore;
    private readonly BppGameAuthReader? _gameAuthReader;
    private readonly Func<float> _unscaledTime;
    private readonly Func<string?> _profileAccountId;
    private readonly Action _requestUiRefresh;
    private readonly Action _requestPreviewRefresh;
    private readonly HistoryPanelReplayReturnPort _replayReturn;
    private readonly HistoryPanelSessionScope _session = new();
    private string? _importedGhostBattle;
    private bool _openGhostSectionOnNextShow;
    private bool _forceGhostSyncOnNextShow;
    private int _ghostNavigationEpoch;
    private bool _replayReturnPending;
    private bool _launchingRun;
    private readonly Func<string, Task<bool>>? _launchFullRunReplay;

    public event Action? PanelShown;

    // Poll only once a second while open. Showing the panel or using the account-link row checks immediately.
    private const float AccountObserveInterval = 1f;
    private float _nextAccountObserveAt = float.NegativeInfinity;

    public HistoryPanelCoordinator(
        HistoryPanelState state,
        HistoryPanelDependencies dependencies,
        Action requestUiRefresh,
        Action requestPreviewRefresh,
        HistoryPanelReplayReturnPort replayReturn
    )
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        if (dependencies == null)
            throw new ArgumentNullException(nameof(dependencies));
        _runContext = dependencies.RunContext;
        _dataService = dependencies.DataService;
        _replayService = dependencies.ReplayService;
        _launchFullRunReplay = dependencies.LaunchFullRunReplay;
        _favorites = dependencies.Favorites;
        _modApiSession = dependencies.ModApiSession;
        _linkClient = dependencies.AccountLinkClient;
        _accountLinkStore = dependencies.AccountLinkStore;
        _gameAuthReader = dependencies.GameAuthReader;
        _unscaledTime = dependencies.UnscaledTime;
        _profileAccountId = dependencies.ProfileAccountId;
        _requestUiRefresh =
            requestUiRefresh ?? throw new ArgumentNullException(nameof(requestUiRefresh));
        _requestPreviewRefresh =
            requestPreviewRefresh ?? throw new ArgumentNullException(nameof(requestPreviewRefresh));
        _replayReturn = replayReturn ?? throw new ArgumentNullException(nameof(replayReturn));
    }

    public void Dispose()
    {
        _archiveReads.Clear();
        _battleReads.Clear();
        _detailReads.Clear();
        _maintenanceReads.Clear();
        _favoriteReads.Clear();
        _openGhostSectionOnNextShow = false;
        _forceGhostSyncOnNextShow = false;
        _replayReturnPending = false;
        _session.Dispose();
    }

    public bool ReplayReturnPending => _replayReturnPending;

    /// <summary>If the Host is unable to show History yet, keep the return armed for the next tick.</summary>
    public void TickHidden()
    {
        if (
            !_replayReturnPending
            || _launchingRun
            || FullRunReplayGuard.IsActive
            || _replayReturn.SavedReplays() is not { HasSavedReplaySession: false }
            || !_replayReturn.LobbyActive()
        )
            return;
        _replayReturn.Show();
    }

    /// <summary>Hosts cancel on their own close paths. Android must preserve the return when replay itself hides the panel (ADR-0003).</summary>
    public bool CancelReplayReturn()
    {
        if (!_replayReturnPending)
            return false;
        _replayReturnPending = false;
        return true;
    }

    // A push is about to launch a replay. Defer archive reads until History has a live session.
    public void TrackImportedGhostBattle(string localBattleId) =>
        _importedGhostBattle = localBattleId;

    public void RequestGhostSectionOnNextOpen(bool forceRefresh = true)
    {
        _openGhostSectionOnNextShow = true;
        _forceGhostSyncOnNextShow = forceRefresh;
    }

    public void ClearPendingGhostSectionRequest()
    {
        _openGhostSectionOnNextShow = false;
        _forceGhostSyncOnNextShow = false;
    }

    public void OpenGhostSectionNow(bool forceRefresh = true)
    {
        PanelShown?.Invoke();
        _openGhostSectionOnNextShow = false;
        _forceGhostSyncOnNextShow = false;
        _importedGhostBattle = null;
        _state.SectionMode = HistorySectionMode.Ghost;
        _state.GhostBattleFilter = GhostBattleFilter.All;
        _state.GhostDayMin10 = false;
        ClearDetail();
        ClearDeleteRunConfirmation();
        ClearTransientStatus();
        RefreshSectionOnEntry(forceGhostSync: forceRefresh, resetSelection: true);
    }

    /// <summary>True signals a replay return so the Host can resume the previous selection, filters, and pages.</summary>
    public bool OnPanelShown()
    {
        PanelShown?.Invoke();
        var resumeSelection = _replayReturnPending;
        _replayReturnPending = false;
        _session.Begin();
        _state.AccountLinkExpanded = false;
        // A redeem cancelled by Begin returns before clearing its busy flag. Clear it here so the link row can be used again.
        _state.AccountLinkInProgress = false;
        ClearPendingBppAccountFlow();
        // Adopt inside this session because ObserveAccount would start another one and sync twice.
        AdoptProfileAccount();
        SetAccountLinkBanner(null, StatusSeverity.Neutral);
        SetBppAccountBanner(null, StatusSeverity.Neutral);
        RefreshAccountLinkHint();
        _state.ReplayActionInProgress = false;
        _state.ReplayActionBattleId = null;
        _state.ReplayFailureMessage = null;
        _state.FavoriteActionInProgress = false;
        // Explicit Ghost notice navigation overrides any stale unconsumed replay target and clears restrictive filters.
        if (_openGhostSectionOnNextShow)
        {
            var forceSync = _forceGhostSyncOnNextShow;
            _openGhostSectionOnNextShow = false;
            _forceGhostSyncOnNextShow = false;
            _importedGhostBattle = null;
            resumeSelection = false;
            _state.SectionMode = HistorySectionMode.Ghost;
            _state.GhostBattleFilter = GhostBattleFilter.All;
            _state.GhostDayMin10 = false;
            ClearDetail();
            ClearDeleteRunConfirmation();
            ClearTransientStatus();
            RefreshSectionOnEntry(forceGhostSync: forceSync, resetSelection: true);
        }
        else if (_importedGhostBattle is { } imported)
        {
            _importedGhostBattle = null;
            OpenGhostBattleWithoutFullSync(imported);
        }
        else if (resumeSelection)
        {
            ClearTransientStatus();
            LoadArchive(
                new(
                    _state.SectionMode switch
                    {
                        HistorySectionMode.Ghost => _state.GhostPage.First,
                        HistorySectionMode.Favorites => _state.FavoritePage.First,
                        _ => _state.RunPage.First,
                    },
                    Inclusive: true
                ),
                true
            );
        }
        else
            RefreshSectionOnEntry();
        StartGhostMaintenance();
        return resumeSelection;
    }

    // Replay arms the return just before hiding the panel, so hiding must preserve it.
    public void OnPanelHidden()
    {
        _state.GhostSync = GhostSyncPhase.NotStarted;
        _state.ReplayActionInProgress = false;
        _state.ServerHealthProbeInProgress = false;
        _state.AccountLinkInProgress = false;
        ClearPendingBppAccountFlow();
        ClearDeleteRunConfirmation();
        _archiveReads.Clear();
        _battleReads.Clear();
        _detailReads.Clear();
        _maintenanceReads.Clear();
        _favoriteReads.Clear();
        _session.End();
    }

    public void Tick(float now)
    {
        if (now >= _nextAccountObserveAt)
        {
            _nextAccountObserveAt = now + AccountObserveInterval;
            ObserveAccount();
        }
        if (!_state.DeleteRunConfirmation.HasExpired(now))
            return;

        var shouldClearStatus = _state.ShouldClearStatusWhenDeleteConfirmationExpires();
        ClearDeleteRunConfirmation();
        if (shouldClearStatus)
            SetStatusMessage(null);
        _requestUiRefresh();
    }

    private void RefreshSectionOnEntry(bool forceGhostSync = false, bool resetSelection = false)
    {
        if (resetSelection)
            LoadArchive(new(), preserveSelection: false);
        else
            RefreshData();

        if (_state.SectionMode == HistorySectionMode.Ghost && _dataService.CanSyncGhostBattles)
            _ = TrySyncGhostBattlesAsync(forceGhostSync);
        if (_state.SectionMode == HistorySectionMode.Favorites)
            SweepFavoriteCopies();
    }

    private void RefreshData() => LoadArchive(new(), preserveSelection: true);

    private void RefreshGhostData() =>
        LoadArchive(new(_state.GhostPage.First, Inclusive: true), preserveSelection: true);

    public void SetSectionMode(HistorySectionMode mode)
    {
        if (_state.SectionMode == mode)
            return;
        _ghostNavigationEpoch++;
        _state.SectionMode = mode;
        ClearDetail();
        ClearDeleteRunConfirmation();
        ClearTransientStatus();
        RefreshSectionOnEntry();
    }

    /// <summary>
    /// Selects a resolved Ghost Battle in the Ghost tab without triggering the 200-row
    /// <see cref="TrySyncGhostBattlesAsync()"/> discovery sweep.
    /// </summary>
    public void OpenGhostBattleWithoutFullSync(string localBattleId)
    {
        if (string.IsNullOrWhiteSpace(localBattleId))
            return;
        _ghostNavigationEpoch++;
        _state.SectionMode = HistorySectionMode.Ghost;
        _state.GhostBattleFilter = GhostBattleFilter.All;
        _state.GhostDayMin10 = false;
        ClearDetail();
        ClearDeleteRunConfirmation();
        ClearTransientStatus();
        LoadArchive(new(AnchorId: localBattleId.Trim()), preserveSelection: false);
    }

    public void SetGhostBattleFilter(GhostBattleFilter filter)
    {
        if (_state.GhostBattleFilter == filter)
            return;
        _ghostNavigationEpoch++;
        _state.GhostBattleFilter = filter;
        LoadArchive(new(AnchorId: ActiveBattle()?.BattleId), preserveSelection: true);
    }

    public void SetRunHeroFilter(string hero)
    {
        _state.SelectedRunHero =
            string.IsNullOrEmpty(hero)
            || HistoryPanelHeroPresentation.IsSelected(_state.SelectedRunHero, hero)
                ? null
                : hero;
        LoadArchive(new(AnchorId: GetSelectedRun()?.RunId), preserveSelection: true);
    }

    public void ToggleGhostDayMin10() => SetGhostDayMin10(!_state.GhostDayMin10);

    public void SetGhostDayMin10(bool value)
    {
        if (_state.GhostDayMin10 == value)
            return;
        _ghostNavigationEpoch++;
        _state.GhostDayMin10 = value;
        LoadArchive(new(AnchorId: ActiveBattle()?.BattleId), preserveSelection: true);
    }

    public void SelectRun(int index)
    {
        if (index < 0 || index >= _state.Runs.Count || index == _state.SelectedRunIndex)
            return;
        _state.SelectedRunIndex = index;
        ClearDeleteRunConfirmation();
        LoadBattlesForSelectedRun();
        _requestUiRefresh();
    }

    public void SelectBattle(int index)
    {
        var count = _state.SectionMode switch
        {
            HistorySectionMode.Ghost => _state.GhostBattles.Count,
            HistorySectionMode.Favorites => _state.Favorites.Count,
            _ => _state.Battles.Count,
        };
        if (index < 0 || index >= count)
            return;
        if (_state.SectionMode == HistorySectionMode.Favorites)
        {
            _state.SelectedFavoriteIndex = index;
            ClearDeleteRunConfirmation();
        }
        else if (_state.SectionMode == HistorySectionMode.Ghost)
        {
            _ghostNavigationEpoch++;
            _state.SelectedGhostBattleIndex = index;
        }
        else
            _state.SelectedBattleIndex = index;
        LoadSelectedDetail();
        _requestUiRefresh();
    }

    public bool CanReplaySelectedBattle(
        HistoryBattleRecord? activeSelectedBattle,
        out string reason
    )
    {
        if (_state.SectionMode == HistorySectionMode.Favorites)
            return CanReplaySelectedFavorite(out reason);
        if (IsBeingDeleted(activeSelectedBattle))
        {
            reason = HistoryPanelText.DeletingRun();
            return false;
        }
        return _replayService.CanReplayBattle(activeSelectedBattle, out reason);
    }

    // Rows remain visible during deletion, so block replay and favorite actions before their files disappear.
    public bool IsBeingDeleted(HistoryBattleRecord? battle) =>
        battle != null
        && battle.Source == HistoryBattleSource.Local
        && _state.DeletingRunId != null
        && battle.RunId == _state.DeletingRunId;

    public bool CanRecordLoadedReplay(out string reason) =>
        _replayService.CanRecordLoadedReplay(out reason);

    public bool RecordingSupported => _replayService.RecordingSupported;

    public void PrewarmRecordingAvailability()
    {
        _replayService.PrewarmRecordingAvailability();
    }

    public bool CanDeleteSelectedRun(HistoryRunRecord? selectedRun, out string reason)
    {
        return HistoryPanelDecisions.CanDeleteRun(
            _state.SectionMode,
            selectedRun,
            _runContext.IsInGameRun,
            _runContext.CurrentServerRunId,
            _dataService.IsAvailable,
            out reason
        );
    }

    public bool CanReplayRun(HistoryRunRecord? run) =>
        _launchFullRunReplay != null
        && run is { HasFullRunReplay: true }
        && run.RunId != _state.DeletingRunId
        && _replayReturn.LobbyActive();

    public async Task<bool> TryReplaySelectedRunAsync()
    {
        if (
            _launchFullRunReplay == null
            || _replayReturnPending
            || _state.ReplayActionInProgress
            || _state.SectionMode != HistorySectionMode.Runs
            || _state.GetSelectedRun(GetFilteredRuns()) is not { } run
            || !CanReplayRun(run)
        )
            return false;

        _launchingRun = _replayReturnPending = true;
        string? failure = null;
        var cancelled = false;
        try
        {
            _replayReturn.Hide();
            if (await _launchFullRunReplay(run.RunId))
                return true;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }
        finally
        {
            _launchingRun = false;
        }
        if (_replayReturnPending)
        {
            try
            {
                if (_replayReturn.LobbyActive())
                {
                    _replayReturn.Show();
                    _replayReturnPending = false;
                }
            }
            finally
            {
                if (!cancelled)
                    SetStatusMessage(
                        failure == null
                            ? HistoryPanelText.FullReplayFailed()
                            : HistoryPanelText.ReplayFailed(failure),
                        StatusSeverity.Failure
                    );
                _requestUiRefresh();
            }
        }
        return false;
    }

    public async Task TryReplaySelectedBattleAsync(
        HistoryBattleRecord? activeSelectedBattle,
        bool recordVideo
    )
    {
        var battle = activeSelectedBattle;
        if (battle == null)
            return;

        if (_state.ReplayActionInProgress)
        {
            SetStatusMessage(HistoryPanelText.ReplayActionAlreadyRunning());
            _requestUiRefresh();
            return;
        }

        if (!CanReplaySelectedBattle(battle, out var replayUnavailableReason))
        {
            SetStatusMessage(replayUnavailableReason);
            _requestUiRefresh();
            return;
        }

        var logRequestId = NewLogRequestId();

        if (recordVideo)
        {
            string recordUnavailableReason;
            HistoryPanelReplayReasonCode recordingReasonCode;
            var canRecord =
                _state.SectionMode == HistorySectionMode.Favorites
                    ? _replayService.CanRecordLoadedReplay(
                        out recordUnavailableReason,
                        out recordingReasonCode
                    )
                    : _replayService.CanRecordReplay(
                        battle,
                        out recordUnavailableReason,
                        out recordingReasonCode
                    );
            LogReplayPreflight(
                logRequestId,
                battle.BattleId,
                recordVideo,
                canRecord,
                recordingReasonCode
            );
            if (!canRecord)
            {
                SetStatusMessage(recordUnavailableReason);
                LogReplayFailed(
                    logRequestId,
                    battle.BattleId,
                    recordVideo,
                    recordingReasonCode,
                    exception: null
                );
                _requestUiRefresh();
                return;
            }
        }

        _state.ReplayActionInProgress = true;
        _state.ReplayActionBattleId = battle.BattleId;
        _state.ReplayFailureMessage = null;
        var sessionVersion = _session.Version;
        var replayAccount = _state.CachedAccountId;
        var favorite =
            _state.SectionMode == HistorySectionMode.Favorites
                ? _state.GetSelectedFavorite()
                : null;
        SetStatusMessage(
            favorite == null
            && battle.Source == HistoryBattleSource.Ghost
            && battle.Replay != ReplayAvailability.Saved
                ? HistoryPanelText.DownloadingGhostReplay()
                : HistoryPanelText.StartingReplay(),
            StatusSeverity.Pending
        );
        HistoryPanelReplayAttemptResult replayResult;
        try
        {
            _requestPreviewRefresh();
            _requestUiRefresh();
            Func<bool> canCommit = () =>
                _session.IsCurrent(sessionVersion)
                && ActiveBattle()?.BattleId == battle.BattleId
                && (favorite != null || !IsBeingDeleted(battle))
                && replayAccount == NormalizeAccountId(_profileAccountId());
            replayResult =
                favorite != null && _favorites != null
                    ? await _favorites.ReplayAsync(favorite, recordVideo, _session.Token, canCommit)
                    : await _replayService.ReplayBattleAsync(
                        battle,
                        recordVideo,
                        _session.Token,
                        canCommit
                    );
        }
        catch (OperationCanceledException ex)
        {
            var cancellation = HistoryPanelCancellationRouter.Resolve(
                _session.IsCurrent(sessionVersion)
            );
            if (cancellation == HistoryPanelCancellationDisposition.AbandonStaleRequest)
            {
                return;
            }

            _state.ReplayActionInProgress = false;
            LogReplayFailed(
                logRequestId,
                battle.BattleId,
                recordVideo,
                HistoryPanelReplayReasonCode.Canceled,
                ex
            );
            SetReplayFailure(battle, HistoryPanelText.ReplayFailed(ex.Message));
            _requestUiRefresh();
            return;
        }
        catch (Exception ex)
        {
            if (!_session.IsCurrent(sessionVersion))
            {
                return;
            }

            _state.ReplayActionInProgress = false;
            SetReplayFailure(battle, HistoryPanelText.ReplayFailed(ex.Message));
            LogReplayFailed(
                logRequestId,
                battle.BattleId,
                recordVideo,
                HistoryPanelReplayReasonCode.UnexpectedException,
                ex
            );
            _requestUiRefresh();
            return;
        }

        if (!_session.IsCurrent(sessionVersion))
        {
            return;
        }

        _state.ReplayActionInProgress = false;
        if (!replayResult.Succeeded)
        {
            LogReplayFailed(
                logRequestId,
                battle.BattleId,
                recordVideo,
                replayResult.ReasonCode,
                replayResult.Exception
            );
            SetReplayFailure(battle, replayResult.StatusMessage);
            _requestUiRefresh();
            return;
        }

        LogReplayAccepted(logRequestId, battle.BattleId, recordVideo);
        SetStatusMessage(replayResult.StatusMessage, StatusSeverity.Success);
        _replayReturnPending = true;
        _replayReturn.Hide();
    }

    private void SetReplayFailure(HistoryBattleRecord battle, string message)
    {
        _state.ReplayActionBattleId = battle.BattleId;
        _state.ReplayFailureMessage = message;
        SetStatusMessage(message, StatusSeverity.Failure);
        if (
            battle.Source == HistoryBattleSource.Ghost
            && _state.SectionMode == HistorySectionMode.Ghost
        )
            RefreshGhostData();
        _requestPreviewRefresh();
    }

    public bool IsDeleteRunConfirmationActive(string runId, float now) =>
        _state.DeleteRunConfirmation.IsActiveFor(runId, now);

    public void DeleteSelected()
    {
        if (_state.SectionMode == HistorySectionMode.Favorites)
            _ = TryRemoveSelectedFavoriteAsync();
        else
            _ = TryDeleteSelectedRunAsync(GetSelectedRun());
    }

    private sealed record RunDeleteOutcome(
        bool Deleted,
        bool SealProtected,
        IReadOnlyList<string> BattleIds,
        Exception? Error,
        ReplayPayloadCleanupResult Cleanup
    );

    private async Task TryDeleteSelectedRunAsync(HistoryRunRecord? selectedRun)
    {
        var run = selectedRun;
        if (run == null || _state.RunDeleteInProgress)
            return;

        if (!CanDeleteSelectedRun(run, out var reason))
        {
            ClearDeleteRunConfirmation();
            SetStatusMessage(reason);
            _requestUiRefresh();
            return;
        }

        var now = _unscaledTime();
        if (!IsDeleteRunConfirmationActive(run.RunId, now))
        {
            _state.DeleteRunConfirmation = new DeleteConfirmation(run.RunId, now + 5f);
            SetStatusMessage(
                HistoryPanelText.DeleteRunConfirm(RecordingSupported),
                isDeleteConfirmation: true
            );
            _requestUiRefresh();
            return;
        }

        ClearDeleteRunConfirmation();

        var logRequestId = NewLogRequestId();
        var session = _session.Version;
        _state.DeletingRunId = run.RunId;
        var deletingMessage = HistoryPanelText.DeletingRun();
        SetStatusMessage(deletingMessage, StatusSeverity.Pending);
        _requestUiRefresh();

        // Once a run delete starts, it must finish even if the panel session ends.
        var dataService = _dataService;
        var replayService = _replayService;
        RunDeleteOutcome outcome;
        try
        {
            var acquireMaintenance = replayService.PreparePayloadMaintenance();
            outcome = await Task.Run(() =>
            {
                using var maintenance =
                    acquireMaintenance()
                    ?? throw new InvalidOperationException(
                        "Replay payload maintenance unavailable."
                    );
                var deleted = dataService.TryDeleteRun(
                    run.RunId,
                    out var battleIds,
                    out var sealProtected,
                    out var error
                );
                // The committed run delete still succeeds if subsequent file cleanup fails.
                ReplayPayloadCleanupResult cleanup = default;
                if (deleted)
                {
                    try
                    {
                        cleanup = replayService.CleanupReplayPayloads(battleIds);
                    }
                    catch (Exception ex)
                    {
                        cleanup = new ReplayPayloadCleanupResult(battleIds.Count, ex);
                    }
                }
                return new RunDeleteOutcome(deleted, sealProtected, battleIds, error, cleanup);
            });
        }
        catch (Exception ex)
        {
            outcome = new RunDeleteOutcome(false, false, Array.Empty<string>(), ex, default);
        }

        if (outcome.SealProtected)
            LogRunDeleteRefused(logRequestId, run.RunId);
        else if (!outcome.Deleted)
            LogRunDeleteFailed(
                logRequestId,
                run.RunId,
                outcome.BattleIds.Count,
                outcome.Error ?? new InvalidOperationException("Unknown run delete failure.")
            );
        else
            LogRunDeleteCompleted(
                logRequestId,
                run.RunId,
                outcome.BattleIds.Count,
                outcome.Cleanup.FailedBattleCount,
                outcome.Cleanup.Exception
            );

        _state.DeletingRunId = null;
        // A different session drops the old result but reloads an open Runs page that may predate the delete.
        if (!_session.IsCurrent(session) || _state.SectionMode != HistorySectionMode.Runs)
        {
            if (_state.StatusMessage == deletingMessage)
                SetStatusMessage(null);
            if (!_session.IsActive)
                return;
            if (outcome.Deleted && _state.SectionMode == HistorySectionMode.Runs)
                LoadArchive(new(_state.RunPage.First, Inclusive: true), preserveSelection: true);
            _requestUiRefresh();
            return;
        }
        if (outcome.SealProtected)
        {
            SetStatusMessage(HistoryPanelText.SealProtectedRunDeleteUnavailable());
            LoadArchive(new(_state.RunPage.First, Inclusive: true), preserveSelection: true);
            _requestUiRefresh();
            return;
        }

        if (!outcome.Deleted)
        {
            SetStatusMessage(
                HistoryPanelText.RunDeleteFailed(
                    outcome.Error?.Message ?? HistoryPanelText.Unknown()
                ),
                StatusSeverity.Failure
            );
            _requestUiRefresh();
            return;
        }

        var deletedMessage = HistoryPanelText.DeletedRun(
            outcome.BattleIds.Count,
            RecordingSupported
        );
        LoadArchive(new(_state.RunPage.First, Inclusive: true), preserveSelection: true);
        SetStatusMessage(deletedMessage, StatusSeverity.Success);
        _requestUiRefresh();
    }

    public HistoryPanelDatabaseChip ResolveDatabaseChip()
    {
        return HistoryPanelDecisions.ResolveDatabaseChip(
            _dataService.IsAvailable,
            _dataService.DatabaseExists
        );
    }

    public string GetReplayActionLabel(HistoryBattleRecord? battle)
    {
        return _state.SectionMode == HistorySectionMode.Favorites
            ? HistoryPanelText.Replay()
            : _replayService.GetReplayActionLabel(battle);
    }

    public async Task TryCheckServerHealthAsync()
    {
        if (_state.ServerHealthProbeInProgress)
        {
            SetStatusMessage(HistoryPanelText.ServerHealthAlreadyRunning());
            _requestUiRefresh();
            return;
        }

        if (_modApiSession == null)
        {
            var unavailable = HistoryPanelServerHealthFormatter.Unavailable();
            SetStatusMessage(unavailable.StatusMessage);
            _requestUiRefresh();
            return;
        }

        var logRequestId = NewLogRequestId();
        var logStartedAt = LogTimestampMilliseconds();

        _state.ServerHealthProbeInProgress = true;
        var sessionVersion = _session.Version;
        var checking = HistoryPanelServerHealthFormatter.Checking();
        SetStatusMessage(checking.StatusMessage, StatusSeverity.Pending);

        ModApiHealthProbeResult result;
        try
        {
            _requestUiRefresh();
            result = await _modApiSession.ProbeHealthAsync(_session.Token);
        }
        catch (OperationCanceledException ex)
        {
            var cancellation = HistoryPanelCancellationRouter.Resolve(
                _session.IsCurrent(sessionVersion)
            );
            if (cancellation == HistoryPanelCancellationDisposition.AbandonStaleRequest)
            {
                return;
            }

            _state.ServerHealthProbeInProgress = false;
            LogServerHealth(
                logRequestId,
                logStartedAt,
                succeeded: false,
                HistoryPanelServerHealthReasonCode.Canceled,
                ex
            );
            SetStatusMessage(
                HistoryPanelText.ServerHealthFailed(0, ex.Message),
                StatusSeverity.Failure
            );
            _requestUiRefresh();
            return;
        }
        catch (Exception ex)
        {
            if (!_session.IsCurrent(sessionVersion))
            {
                return;
            }

            _state.ServerHealthProbeInProgress = false;
            SetStatusMessage(
                HistoryPanelText.ServerHealthFailed(0, ex.Message),
                StatusSeverity.Failure
            );
            LogServerHealth(
                logRequestId,
                logStartedAt,
                succeeded: false,
                HistoryPanelServerHealthReasonCode.UnexpectedException,
                ex
            );
            _requestUiRefresh();
            return;
        }

        if (!_session.IsCurrent(sessionVersion))
        {
            return;
        }

        _state.ServerHealthProbeInProgress = false;
        if (result.Succeeded)
        {
            LogServerHealth(
                logRequestId,
                logStartedAt,
                succeeded: true,
                HistoryPanelServerHealthReasonCode.Completed,
                exception: null
            );
        }
        else
        {
            LogServerHealth(
                logRequestId,
                logStartedAt,
                succeeded: false,
                HistoryPanelServerHealthReasonClassifier.Classify(result.Error),
                result.DiagnosticException
            );
        }
        var display = HistoryPanelServerHealthFormatter.FromProbeResult(result);
        SetStatusMessage(
            display.StatusMessage,
            result.Succeeded ? StatusSeverity.Success : StatusSeverity.Failure
        );
        _requestUiRefresh();
    }

    public async Task TryRedeemBazaarDbAccountAsync(string? code)
    {
        if (_state.AccountLinkInProgress)
        {
            SetAccountLinkBanner(
                HistoryPanelText.AccountLink.AlreadyRunning(),
                StatusSeverity.Neutral
            );
            _requestUiRefresh();
            return;
        }

        var logRequestId = NewLogRequestId();
        const AccountLinkMethod linkMethod = AccountLinkMethod.Redeem;
        string? accountId;
        try
        {
            accountId = RefreshAccountLinkIdentityFromGame(clearBanner: false);
        }
        catch (Exception ex)
        {
            AccountLinkLog.Failed(
                logRequestId,
                linkMethod,
                AccountLinkReason.UnexpectedException,
                ex
            );
            throw;
        }
        var trimmedCode = code?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            SetAccountLinkBanner(HistoryPanelText.AccountLink.SignedOut(), StatusSeverity.Failure);
            AccountLinkLog.Skipped(logRequestId, AccountLinkReason.SignedOut);
            _requestUiRefresh();
            return;
        }

        if (string.IsNullOrEmpty(trimmedCode))
        {
            SetAccountLinkBanner(HistoryPanelText.AccountLink.EmptyCode(), StatusSeverity.Failure);
            AccountLinkLog.Skipped(logRequestId, AccountLinkReason.EmptyCode);
            _requestUiRefresh();
            return;
        }

        if (_linkClient == null)
        {
            SetAccountLinkBanner(HistoryPanelText.AccountLink.Offline(), StatusSeverity.Failure);
            AccountLinkLog.Skipped(logRequestId, AccountLinkReason.ClientUnavailable);
            _requestUiRefresh();
            return;
        }

        _state.AccountLinkInProgress = true;
        SetAccountLinkBanner(HistoryPanelText.AccountLink.Linking(), StatusSeverity.Pending);
        _requestUiRefresh();

        var sessionVersion = _session.Version;
        BazaarDbLinkResult result;
        try
        {
            result = await _linkClient.RedeemAsync(trimmedCode, accountId, _session.Token);
        }
        catch (OperationCanceledException ex)
        {
            if (!_session.IsCurrent(sessionVersion))
            {
                return; // panel closed / re-opened mid-flight: discard silently.
            }

            // A stale session signals user cancellation. Cancellation in the current session comes from HttpClient timing out.
            _state.AccountLinkInProgress = false;
            SetAccountLinkBanner(HistoryPanelText.AccountLink.Offline(), StatusSeverity.Failure);
            AccountLinkLog.Failed(logRequestId, linkMethod, AccountLinkReason.RequestTimeout, ex);
            _requestUiRefresh();
            return;
        }
        catch (Exception ex)
        {
            if (!_session.IsCurrent(sessionVersion))
            {
                return;
            }

            _state.AccountLinkInProgress = false;
            SetAccountLinkBanner(HistoryPanelText.AccountLink.Offline(), StatusSeverity.Failure);
            AccountLinkLog.Failed(
                logRequestId,
                linkMethod,
                AccountLinkReason.UnexpectedException,
                ex
            );
            _requestUiRefresh();
            return;
        }

        if (!_session.IsCurrent(sessionVersion))
        {
            return;
        }

        _state.AccountLinkInProgress = false;
        string? currentAccountId;
        try
        {
            currentAccountId = NormalizeAccountId(_profileAccountId());
        }
        catch (Exception ex)
        {
            AccountLinkLog.Failed(
                logRequestId,
                linkMethod,
                AccountLinkReason.UnexpectedException,
                ex
            );
            throw;
        }
        if (!string.Equals(currentAccountId, accountId, StringComparison.Ordinal))
        {
            try
            {
                RefreshAccountLinkIdentityFromGame();
            }
            catch (Exception ex)
            {
                AccountLinkLog.Failed(
                    logRequestId,
                    linkMethod,
                    AccountLinkReason.UnexpectedException,
                    ex
                );
                throw;
            }
            AccountLinkLog.Skipped(logRequestId, AccountLinkReason.AccountChanged);
            _requestUiRefresh();
            return;
        }

        if (OutcomeConfirmsLink(result.Outcome))
        {
            _state.LocalLinkedHint = true;
            _state.AccountLinkExpanded = false;
            try
            {
                _accountLinkStore.SaveHint(accountId);
            }
            catch (Exception ex)
            {
                AccountLinkLog.Failed(
                    logRequestId,
                    linkMethod,
                    AccountLinkReason.UnexpectedException,
                    ex
                );
                throw;
            }
            AccountLinkLog.Succeeded(logRequestId, linkMethod);
        }
        else
            AccountLinkLog.Failed(
                logRequestId,
                linkMethod,
                result.Outcome,
                result.DiagnosticException
            );

        SetAccountLinkBanner(
            RedeemBannerMessage(result.Outcome),
            RedeemBannerSeverity(result.Outcome)
        );
        _requestUiRefresh();
    }

    // The BazaarDB contract uses 409 when the game account is linked to a different BazaarDB user. Only 200 confirms this link.
    internal static bool OutcomeConfirmsLink(BazaarDbLinkOutcome outcome) =>
        outcome == BazaarDbLinkOutcome.Linked;

    private static StatusSeverity RedeemBannerSeverity(BazaarDbLinkOutcome outcome) =>
        OutcomeConfirmsLink(outcome) ? StatusSeverity.Success : StatusSeverity.Failure;

    private static string RedeemBannerMessage(BazaarDbLinkOutcome outcome) =>
        outcome switch
        {
            BazaarDbLinkOutcome.Linked => HistoryPanelText.AccountLink.Linked(),
            BazaarDbLinkOutcome.AlreadyLinked => HistoryPanelText.AccountLink.AlreadyLinked(),
            BazaarDbLinkOutcome.InvalidOrExpired or BazaarDbLinkOutcome.MissingFields =>
                HistoryPanelText.AccountLink.InvalidOrExpired(),
            BazaarDbLinkOutcome.ServerError => HistoryPanelText.AccountLink.ServerBusy(),
            _ => HistoryPanelText.AccountLink.Offline(),
        };

    public void ToggleAccountLinkForm()
    {
        if (_state.AccountLinkInProgress)
            return;

        if (_state.AccountLinkExpanded)
        {
            _state.AccountLinkExpanded = false;
            SetAccountLinkBanner(null, StatusSeverity.Neutral);
            _requestUiRefresh();
            return;
        }

        var accountId = RefreshAccountLinkIdentityFromGame();
        if (string.IsNullOrWhiteSpace(accountId))
        {
            _requestUiRefresh();
            return;
        }

        _state.AccountLinkExpanded = true;
        _requestUiRefresh();
    }

    public void MarkAccountLinkedManually()
    {
        if (_state.AccountLinkInProgress)
            return;

        var logRequestId = NewLogRequestId();
        const AccountLinkMethod linkMethod = AccountLinkMethod.Manual;
        string? accountId;
        try
        {
            accountId = RefreshAccountLinkIdentityFromGame(clearBanner: false);
        }
        catch (Exception ex)
        {
            AccountLinkLog.Failed(
                logRequestId,
                linkMethod,
                AccountLinkReason.UnexpectedException,
                ex
            );
            throw;
        }
        if (string.IsNullOrWhiteSpace(accountId))
        {
            SetAccountLinkBanner(HistoryPanelText.AccountLink.SignedOut(), StatusSeverity.Failure);
            AccountLinkLog.Skipped(logRequestId, AccountLinkReason.SignedOut);
            _requestUiRefresh();
            return;
        }

        _state.LocalLinkedHint = true;
        _state.AccountLinkExpanded = false;
        try
        {
            _accountLinkStore.SaveHint(accountId);
        }
        catch (Exception ex)
        {
            AccountLinkLog.Failed(
                logRequestId,
                linkMethod,
                AccountLinkReason.UnexpectedException,
                ex
            );
            throw;
        }
        SetAccountLinkBanner(null, StatusSeverity.Neutral);
        AccountLinkLog.Succeeded(logRequestId, linkMethod);
        _requestUiRefresh();
    }

    public Task TrySyncGhostBattlesAsync() => TrySyncGhostBattlesAsync(forceRefresh: false);

    public async Task TrySyncGhostBattlesAsync(bool forceRefresh)
    {
        if (_state.GhostSync == GhostSyncPhase.Running)
        {
            SetStatusMessage(HistoryPanelText.GhostSyncAlreadyRunning());
            _requestUiRefresh();
            return;
        }

        if (!_dataService.CanSyncGhostBattles)
        {
            SetStatusMessage(HistoryPanelText.GhostSyncUnavailable());
            _requestUiRefresh();
            return;
        }

        var logRequestId = NewLogRequestId();

        _state.GhostSync = GhostSyncPhase.Running;
        var sessionVersion = _session.Version;
        var navEpochAtStart = _ghostNavigationEpoch;
        SetStatusMessage(HistoryPanelText.SyncingGhostBattles(), StatusSeverity.Pending);

        HistoryPanelAttemptResult syncResult;
        try
        {
            _requestUiRefresh();
            syncResult = await _dataService.SyncGhostBattlesAsync(_session.Token, forceRefresh);
        }
        catch (OperationCanceledException ex)
        {
            var cancellation = HistoryPanelCancellationRouter.Resolve(
                _session.IsCurrent(sessionVersion)
            );
            if (cancellation == HistoryPanelCancellationDisposition.AbandonStaleRequest)
            {
                return;
            }

            _state.GhostSync = GhostSyncPhase.Failed;
            LogGhostSync(
                logRequestId,
                succeeded: false,
                0,
                HistoryPanelGhostSyncReasonCode.Canceled,
                ex
            );
            SetStatusMessage(HistoryPanelText.GhostSyncFailed(ex.Message), StatusSeverity.Failure);
            _requestUiRefresh();
            return;
        }
        catch (Exception ex)
        {
            if (!_session.IsCurrent(sessionVersion))
            {
                return;
            }

            _state.GhostSync = GhostSyncPhase.Failed;
            SetStatusMessage(HistoryPanelText.GhostSyncFailed(ex.Message), StatusSeverity.Failure);
            LogGhostSync(
                logRequestId,
                succeeded: false,
                0,
                HistoryPanelGhostSyncReasonCode.UnexpectedException,
                ex
            );
            _requestUiRefresh();
            return;
        }

        if (!_session.IsCurrent(sessionVersion))
        {
            return;
        }

        if (!syncResult.Succeeded)
        {
            _state.GhostSync = GhostSyncPhase.Failed;
            LogGhostSync(
                logRequestId,
                succeeded: false,
                0,
                syncResult.ReasonCode,
                syncResult.Error
            );
            SetStatusMessage(syncResult.StatusMessage, StatusSeverity.Failure);
            _requestUiRefresh();
            return;
        }

        _state.GhostSync = GhostSyncPhase.Completed;
        LogGhostSync(
            logRequestId,
            succeeded: true,
            syncResult.ImportedCount,
            syncResult.ReasonCode,
            exception: null
        );
        var ghost = _state.SectionMode == HistorySectionMode.Ghost;
        var message = ghost && syncResult.ImportedCount > 0 ? syncResult.StatusMessage : null;
        if (ghost && syncResult.ReasonCode != HistoryPanelGhostSyncReasonCode.UpToDate)
        {
            if (forceRefresh && navEpochAtStart == _ghostNavigationEpoch)
                LoadArchive(new(), preserveSelection: false);
            else
                RefreshGhostData();
        }
        if (message != null || _state.StatusMessage == HistoryPanelText.SyncingGhostBattles())
            SetStatusMessage(message, StatusSeverity.Success);
        _requestUiRefresh();
    }

    public IReadOnlyList<HistoryBattleRecord> GetFilteredGhostBattles() => _state.GhostBattles;

    public IReadOnlyList<HistoryRunRecord> GetFilteredRuns() => _state.Runs;

    private HistoryRunRecord? GetSelectedRun() => _state.GetSelectedRun(_state.Runs);

    private static int ClampIndex(int index, int count)
    {
        if (count <= 0)
            return 0;

        if (index < 0)
            return 0;

        return index >= count ? count - 1 : index;
    }

    private void ClearDeleteRunConfirmation()
    {
        _state.DeleteRunConfirmation = default;
        _state.DeleteRunConfirmationStatusActive = false;
    }

    private void ClearTransientStatus()
    {
        if (
            !_state.ReplayActionInProgress
            && _state.GhostSync != GhostSyncPhase.Running
            && !_state.ServerHealthProbeInProgress
        )
            SetStatusMessage(null);
    }

    // The account-link row can see a changed profile first. Route through ObserveAccount so Ghost follows the account.
    private string? RefreshAccountLinkIdentityFromGame(bool clearBanner = true)
    {
        ObserveAccount();
        if (clearBanner)
            SetAccountLinkBanner(null, StatusSeverity.Neutral);
        RefreshAccountLinkHint();
        return _state.CachedAccountId;
    }

    private void RefreshAccountLinkHint()
    {
        var accountId = _state.CachedAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            _state.LocalLinkedHint = false;
            _state.AccountLinkExpanded = false;
            return;
        }

        _state.LocalLinkedHint = _accountLinkStore.IsLinked(accountId);
    }

    private void SetAccountLinkBanner(string? message, StatusSeverity severity)
    {
        _state.AccountLinkBannerMessage = message;
        _state.AccountLinkBannerSeverity = string.IsNullOrWhiteSpace(message)
            ? StatusSeverity.Neutral
            : severity;
    }

    private void SetStatusMessage(
        string? statusMessage,
        StatusSeverity severity = StatusSeverity.Neutral,
        bool isDeleteConfirmation = false
    )
    {
        _state.StatusMessage = statusMessage;
        _state.DeleteRunConfirmationStatusActive =
            isDeleteConfirmation && !string.IsNullOrWhiteSpace(statusMessage);
        // Store severity with the message so its color cannot drift when async flags change.
        _state.StatusSeverity =
            string.IsNullOrWhiteSpace(statusMessage) ? StatusSeverity.Neutral
            : isDeleteConfirmation ? StatusSeverity.Confirm
            : severity;
    }

    private static string? NormalizeAccountId(string? accountId)
    {
        var normalized = accountId?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }
}

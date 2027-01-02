#nullable enable
using BazaarPlusPlus.Game.CombatReplay;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public readonly record struct GhostLobbyNoticeLaunchReadiness(
    bool IsInGameRun,
    bool IsLobbyActive,
    bool HasSavedReplaySession,
    bool IsFullRunReplayActive,
    string? AccountId,
    bool HasOpenPanel = false,
    bool HasNativeObstruction = false
)
{
    public GhostDeepLinkReadiness ToDeepLinkReadiness() =>
        new(IsInGameRun, IsLobbyActive, HasSavedReplaySession, IsFullRunReplayActive, AccountId);

    public bool CanCommitFor(string? expectedAccountId) =>
        !string.IsNullOrWhiteSpace(expectedAccountId)
        && string.Equals(AccountId?.Trim(), expectedAccountId!.Trim(), StringComparison.Ordinal)
        && !IsInGameRun
        && IsLobbyActive
        && !HasSavedReplaySession
        && !IsFullRunReplayActive
        && !HasOpenPanel
        && !HasNativeObstruction;
}

public sealed class GhostLobbyNoticeLauncher : IDisposable
{
    private readonly GhostDeepLinkReplayController _deepLink;
    private readonly Func<GhostLobbyNoticeLaunchReadiness> _readinessProbe;
    private readonly Func<int>? _sessionGenerationProvider;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<bool> _openGhostTab;
    private readonly Action<string, GhostDeepLinkOutcome, string?>? _onReplayFallback;
    private readonly CancellationTokenSource _disposeCts = new();

    private CancellationTokenSource? _activeLaunchCts;
    private GhostLobbyNoticeAction _activeAction = GhostLobbyNoticeAction.None;
    private bool _launchInFlight;
    private bool _disposed;

    public GhostLobbyNoticeLauncher(
        GhostBattleSyncService syncService,
        Func<ISavedReplayRuntime?> replayRuntimeAccessor,
        string replayDirectoryPath,
        Func<GhostLobbyNoticeLaunchReadiness> readinessProbe,
        Func<bool> openGhostTab,
        Func<int>? sessionGenerationProvider = null,
        Action<string>? onBattleImported = null,
        Action? beforeReplay = null,
        Func<DateTimeOffset>? utcNow = null,
        Action<string, GhostDeepLinkOutcome, string?>? onReplayFallback = null
    )
    {
        _readinessProbe = readinessProbe ?? throw new ArgumentNullException(nameof(readinessProbe));
        _sessionGenerationProvider = sessionGenerationProvider;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _openGhostTab = openGhostTab ?? throw new ArgumentNullException(nameof(openGhostTab));
        _onReplayFallback = onReplayFallback;
        _deepLink = new GhostDeepLinkReplayController(
            syncService,
            replayRuntimeAccessor,
            replayDirectoryPath,
            ReadDeepLinkReadiness,
            utcNow: _utcNow,
            onBattleImported: onBattleImported,
            beforeReplay: beforeReplay,
            checkTapValidity: CheckActiveActionValidity
        );
    }

    public bool IsBusy => _launchInFlight;

    public bool CanAcceptActionFor(string? accountId)
    {
        if (_disposed || _launchInFlight || string.IsNullOrWhiteSpace(accountId))
            return false;
        return TryReadReadiness(out var readiness) && readiness.CanCommitFor(accountId);
    }

    /// <summary>Cancels any in-flight resolve/download when leaving the safe lobby or switching account.</summary>
    public void InvalidatePending()
    {
        _activeAction = GhostLobbyNoticeAction.None;
        _deepLink.ClearPending();
        try
        {
            _activeLaunchCts?.Cancel();
        }
        catch { }
    }

    public bool TryExecute(GhostLobbyNoticeAction action)
    {
        if (_disposed || _launchInFlight || action.Kind == GhostLobbyNoticeActionKind.None)
            return false;
        if (!IsActionStillValid(action))
            return false;

        if (action.Kind == GhostLobbyNoticeActionKind.OpenGhostTab)
            return TryOpenGhostTab();

        if (
            action.Kind != GhostLobbyNoticeActionKind.ReplaySingle
            || string.IsNullOrWhiteSpace(action.Locator)
        )
            return TryOpenGhostTab();

        _ = LaunchSingleReplayOrFallbackAsync(action, _disposeCts.Token);
        return true;
    }

    public async Task<GhostDeepLinkOutcome> LaunchSingleReplayOrFallbackAsync(
        GhostLobbyNoticeAction action,
        CancellationToken ct
    )
    {
        if (_disposed || _launchInFlight || !IsActionStillValid(action))
            return GhostDeepLinkOutcome.AbortedUnsafeAtCommit;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            ct,
            _disposeCts.Token
        );
        _activeLaunchCts = linkedCts;
        _launchInFlight = true;
        _activeAction = action;
        try
        {
            _deepLink.ClearPending();
            if (
                string.IsNullOrWhiteSpace(action.Locator)
                || !_deepLink.EnqueueLocator(
                    action.Locator,
                    action.ExpiresAtUtc > DateTimeOffset.MinValue ? action.ExpiresAtUtc : null
                )
            )
            {
                FallbackToGhostTabIfSafe(
                    action,
                    GhostDeepLinkOutcome.ResolveFailed,
                    "invalid_locator"
                );
                return GhostDeepLinkOutcome.ResolveFailed;
            }

            var result = await _deepLink.TryProcessPendingAsync(linkedCts.Token);
            _deepLink.ClearPending();
            if (result.Outcome == GhostDeepLinkOutcome.Launched)
                return GhostDeepLinkOutcome.Launched;

            if (result.Outcome != GhostDeepLinkOutcome.AbortedUnsafeAtCommit)
                FallbackToGhostTabIfSafe(action, result.Outcome, result.ErrorCode);
            return result.Outcome;
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested || _disposed)
        {
            _deepLink.ClearPending();
            return GhostDeepLinkOutcome.AbortedUnsafeAtCommit;
        }
        catch (Exception ex)
        {
            _deepLink.ClearPending();
            FallbackToGhostTabIfSafe(action, GhostDeepLinkOutcome.ResolveFailed, ex.GetType().Name);
            return GhostDeepLinkOutcome.ResolveFailed;
        }
        finally
        {
            if (ReferenceEquals(_activeLaunchCts, linkedCts))
                _activeLaunchCts = null;
            _activeAction = GhostLobbyNoticeAction.None;
            _launchInFlight = false;
        }
    }

    private GhostDeepLinkReadiness ReadDeepLinkReadiness() =>
        TryReadReadiness(out var readiness)
            ? readiness.ToDeepLinkReadiness()
            : new GhostDeepLinkReadiness(true, false, true, true, null);

    private GhostTapCommitValidity CheckActiveActionValidity() =>
        !_disposed && IsActionStillValid(_activeAction)
            ? GhostTapCommitValidity.Valid
            : GhostTapCommitValidity.Invalidated;

    private bool IsActionStillValid(GhostLobbyNoticeAction action)
    {
        if (
            action.Kind == GhostLobbyNoticeActionKind.None
            || string.IsNullOrWhiteSpace(action.AccountId)
        )
            return false;
        if (
            _sessionGenerationProvider != null
            && action.SessionGeneration > 0
            && _sessionGenerationProvider() != action.SessionGeneration
        )
            return false;
        if (action.ExpiresAtUtc > DateTimeOffset.MinValue && _utcNow() >= action.ExpiresAtUtc)
            return false;
        return TryReadReadiness(out var readiness) && readiness.CanCommitFor(action.AccountId);
    }

    private bool TryReadReadiness(out GhostLobbyNoticeLaunchReadiness readiness)
    {
        try
        {
            readiness = _readinessProbe();
            return true;
        }
        catch
        {
            readiness = new GhostLobbyNoticeLaunchReadiness(
                IsInGameRun: true,
                IsLobbyActive: false,
                HasSavedReplaySession: true,
                IsFullRunReplayActive: true,
                AccountId: null,
                HasOpenPanel: true,
                HasNativeObstruction: true
            );
            return false;
        }
    }

    private bool TryOpenGhostTab()
    {
        try
        {
            return _openGhostTab();
        }
        catch
        {
            return false;
        }
    }

    private void FallbackToGhostTabIfSafe(
        GhostLobbyNoticeAction action,
        GhostDeepLinkOutcome outcome,
        string? errorCode
    )
    {
        if (_disposed || !IsActionStillValid(action))
            return;

        _onReplayFallback?.Invoke(action.Locator ?? string.Empty, outcome, errorCode);
        TryOpenGhostTab();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        InvalidatePending();
        try
        {
            _disposeCts.Cancel();
        }
        catch { }
        _disposeCts.Dispose();
    }
}

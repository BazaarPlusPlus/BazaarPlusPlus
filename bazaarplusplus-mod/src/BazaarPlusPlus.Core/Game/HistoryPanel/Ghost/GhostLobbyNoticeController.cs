#nullable enable
using BazaarPlusPlus.ModApi.Clients;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public enum GhostLobbyNoticePillPhase
{
    Hidden = 0,
    Settling = 1,
    FadingIn = 2,
    Visible = 3,
    YieldingOut = 4,
    Yielded = 5,
    YieldingIn = 6,
    FadingOutAuto = 7,
    FadingOutDismiss = 8,
}

public enum GhostLobbyNoticeActionKind
{
    None = 0,
    ReplaySingle = 1,
    OpenGhostTab = 2,
}

public readonly record struct GhostLobbyNoticeAction(
    GhostLobbyNoticeActionKind Kind,
    string? AccountId,
    int SessionGeneration,
    string? Locator,
    DateTimeOffset ExpiresAtUtc
)
{
    public static GhostLobbyNoticeAction None =>
        new(GhostLobbyNoticeActionKind.None, null, 0, null, default);
}

public readonly record struct GhostLobbyNoticeSnapshot(
    int UnreadCount,
    bool HasMore,
    string? NewestLocator,
    DateTimeOffset NewestCreatedAtUtc,
    DateTimeOffset NewestExpiresAtUtc,
    GhostLobbyNoticePillPhase Phase,
    float Alpha,
    float SlideOffsetY,
    bool Interactable
)
{
    public bool HasUnread => UnreadCount > 0;

    public bool PillVisible =>
        Phase
            is GhostLobbyNoticePillPhase.FadingIn
                or GhostLobbyNoticePillPhase.Visible
                or GhostLobbyNoticePillPhase.YieldingOut
                or GhostLobbyNoticePillPhase.YieldingIn
                or GhostLobbyNoticePillPhase.FadingOutAuto
                or GhostLobbyNoticePillPhase.FadingOutDismiss;
}

public sealed class GhostLobbyNoticeController : IDisposable
{
    public const int SeedPageLimit = 100;
    public const int MaxSeedPages = 5;
    public const int PollPageLimit = 50;
    public const int MaxPollPages = 3;

    public const float LobbySettleDelaySeconds = 0.8f;
    public const float FadeInSeconds = 0.18f;
    public const float FadeInSlideDistance = 6f;
    public const float AutoDismissSeconds = 6.0f;
    public const float ResumeMinRemainingSeconds = 2.0f;
    public const float MinSeenOnLobbyExitSeconds = 2.0f;
    public const float AutoFadeOutSeconds = 0.24f;
    public const float DismissFadeOutSeconds = 0.14f;
    public const float YieldFadeOutSeconds = 0.12f;
    public const float YieldFadeInSeconds = 0.18f;

    public static readonly TimeSpan LobbyReentryCooldown = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan InLobbyRefreshInterval = TimeSpan.FromSeconds(180);
    public static readonly TimeSpan WarmupRetryDelay = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DrainContinueDelay = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ErrorRetryBackoff = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan CursorMismatchCooldown = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DirtySaveRetryInterval = TimeSpan.FromSeconds(5);

    private readonly Func<string?, int, CancellationToken, Task<GhostInboxPollResult>> _pollInbox;
    private readonly GhostLobbyNoticeStore _store;
    private readonly Func<string?> _accountIdProvider;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Action<string>? _onPersistenceFailure;
    private readonly Action? _onSessionInvalidated;
    private readonly CancellationTokenSource _cts = new();

    private readonly List<GhostInboxItemRecord> _unreadItems = new();
    private bool _unreadHasMore;
    private string? _tailCursor;

    private string? _activeAccountId;
    private GhostLobbyNoticeAccountState _accountState = new(false, null, null, 0);
    private int _accountGeneration;
    private int _sessionGeneration;
    private int _readGeneration;
    private int _pollSeq;
    private int _inFlightPollId;
    private int _readAdoptedPollId;
    private long _readAdoptedCutoffMs;
    private bool _pollInFlight;
    private bool _wasInLobby;
    private bool _refreshRequested;
    private bool _recheckRequested;
    private bool _stateDirty;
    private DateTimeOffset _lastPollSucceededUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _backoffUntilUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nextDirtySaveRetryUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPersistenceLogUtc = DateTimeOffset.MinValue;

    private GhostLobbyNoticePillPhase _phase = GhostLobbyNoticePillPhase.Hidden;
    private float _phaseElapsed;
    private float _remainingSeconds = AutoDismissSeconds;
    private float _visibleElapsedSeconds;
    private float _alpha;
    private float _slideOffsetY;
    private string? _activePillLocator;
    private bool _disposed;

    public GhostLobbyNoticeController(
        Func<string?, int, CancellationToken, Task<GhostInboxPollResult>> pollInbox,
        GhostLobbyNoticeStore store,
        Func<string?> accountIdProvider,
        Func<DateTimeOffset>? utcNow = null,
        Action<string>? onPersistenceFailure = null,
        Action? onSessionInvalidated = null
    )
    {
        _pollInbox = pollInbox ?? throw new ArgumentNullException(nameof(pollInbox));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _accountIdProvider =
            accountIdProvider ?? throw new ArgumentNullException(nameof(accountIdProvider));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _onPersistenceFailure = onPersistenceFailure;
        _onSessionInvalidated = onSessionInvalidated;
    }

    public GhostLobbyNoticeSnapshot CurrentSnapshot => BuildSnapshot();

    public string? ActiveAccountId => _activeAccountId;

    public int AccountGeneration => _accountGeneration;

    /// <summary>Increments on account switch or leaving the safe lobby, invalidating in-flight clicks.</summary>
    public int SessionGeneration => _sessionGeneration;

    public string BadgeText =>
        _activeAccountId == null
            ? string.Empty
            : GhostLobbyNoticeText.FormatBadge(_unreadItems.Count, _unreadHasMore);

    public bool HasUnread => _activeAccountId != null && _unreadItems.Count > 0;

    public bool IsPollInFlight => _pollInFlight;

    public bool HasPendingStateSave => _stateDirty;

    public GhostLobbyNoticeSnapshot Tick(
        float deltaTime,
        bool inLobby,
        bool surfaceClear,
        bool hovered,
        bool latencyPopoverOpen,
        bool canRenderPill = true
    )
    {
        if (_disposed)
            return BuildSnapshot();

        var dt = float.IsFinite(deltaTime) && deltaTime > 0f ? Math.Min(deltaTime, 0.25f) : 0f;
        var now = _utcNow();

        ObserveAccount();
        RetryDirtyStateSaveIfDue(now);
        PruneExpiredUnread(now);

        var enteredLobby = inLobby && !_wasInLobby;
        var leftLobby = !inLobby && _wasInLobby;
        _wasInLobby = inLobby;

        if (leftLobby)
            HandleLobbyExited(now);

        if (inLobby && surfaceClear && _activeAccountId != null && !_pollInFlight)
            TryStartPollIfDue(now, enteredLobby);

        AdvancePillState(
            dt,
            inLobby,
            surfaceClear,
            canRenderPill,
            hovered,
            latencyPopoverOpen,
            now
        );
        return BuildSnapshot();
    }

    public void DismissPill()
    {
        if (_disposed)
            return;
        if (
            _phase is GhostLobbyNoticePillPhase.Hidden or GhostLobbyNoticePillPhase.FadingOutDismiss
        )
            return;

        PersistSeenActiveLocator(_utcNow());
        if (_alpha <= 0.001f)
        {
            ResetPillHidden();
            return;
        }
        _phase = GhostLobbyNoticePillPhase.FadingOutDismiss;
        _phaseElapsed = 0f;
        _slideOffsetY = 0f;
    }

    /// <summary>
    /// Validates and builds the primary click action without consuming unread state yet,
    /// so refused opens (Busy/Disabled/OpenFailed) preserve the unread badge.
    /// </summary>
    public GhostLobbyNoticeAction PreparePrimaryAction(Func<string?, bool>? canCommit = null)
    {
        if (_disposed)
            return GhostLobbyNoticeAction.None;

        var now = _utcNow();
        ObserveAccount();
        PruneExpiredUnread(now);
        if (!HasUnread || _activeAccountId == null)
        {
            ResetPillHidden();
            return GhostLobbyNoticeAction.None;
        }

        if (canCommit != null && !canCommit(_activeAccountId))
            return GhostLobbyNoticeAction.None;

        if (_unreadItems.Count == 1 && !_unreadHasMore)
        {
            var single = _unreadItems[0];
            return new GhostLobbyNoticeAction(
                GhostLobbyNoticeActionKind.ReplaySingle,
                _activeAccountId,
                _sessionGeneration,
                single.Id,
                single.ExpiresAtUtc
            );
        }

        var newest = _unreadItems[^1];
        return new GhostLobbyNoticeAction(
            GhostLobbyNoticeActionKind.OpenGhostTab,
            _activeAccountId,
            _sessionGeneration,
            newest.Id,
            newest.ExpiresAtUtc
        );
    }

    /// <summary>Commits unread consumption after the host accepted the primary action.</summary>
    public void CommitPrimaryAction(GhostLobbyNoticeAction action)
    {
        if (_disposed || action.Kind == GhostLobbyNoticeActionKind.None)
            return;

        var now = _utcNow();
        ObserveAccount();
        if (
            _activeAccountId == null
            || !string.Equals(_activeAccountId, action.AccountId, StringComparison.Ordinal)
            || action.SessionGeneration != _sessionGeneration
        )
            return;

        if (action.Kind == GhostLobbyNoticeActionKind.ReplaySingle)
            ConsumeSingleReplay(action, now);
        else
            MarkAllRead(now);
    }

    /// <summary>Convenience path that prepares and commits immediately when execution is unconditional.</summary>
    public GhostLobbyNoticeAction ActivatePrimaryAction(Func<string?, bool>? canCommit = null)
    {
        var action = PreparePrimaryAction(canCommit);
        if (action.Kind != GhostLobbyNoticeActionKind.None)
            CommitPrimaryAction(action);
        return action;
    }

    public void NotifyHistoryOpened()
    {
        if (_disposed)
            return;
        ObserveAccount();
        if (_activeAccountId == null)
        {
            ResetPillHidden();
            return;
        }
        MarkAllRead(_utcNow());
    }

    public void NotifyAppResumed()
    {
        if (!_disposed)
            _refreshRequested = true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _cts.Cancel();
        }
        catch { }
        _cts.Dispose();
        ResetPillHidden();
    }

    private void ObserveAccount()
    {
        string? raw;
        try
        {
            raw = _accountIdProvider()?.Trim();
        }
        catch
        {
            raw = null;
        }

        var normalized = string.IsNullOrEmpty(raw) ? null : raw;
        if (string.Equals(normalized, _activeAccountId, StringComparison.Ordinal))
            return;

        _accountGeneration++;
        _sessionGeneration++;
        _activeAccountId = normalized;
        _unreadItems.Clear();
        _unreadHasMore = false;
        _tailCursor = null;
        _readAdoptedPollId = 0;
        _readAdoptedCutoffMs = 0;
        _refreshRequested = false;
        _recheckRequested = false;
        _stateDirty = false;
        _lastPollSucceededUtc = DateTimeOffset.MinValue;
        _backoffUntilUtc = DateTimeOffset.MinValue;
        _nextDirtySaveRetryUtc = DateTimeOffset.MinValue;
        ResetPillHidden();
        _onSessionInvalidated?.Invoke();

        _accountState =
            normalized != null
                ? _store.Load(normalized)
                : new GhostLobbyNoticeAccountState(false, null, null, 0);
    }

    private void PruneExpiredUnread(DateTimeOffset now)
    {
        if (_unreadItems.Count == 0)
            return;
        var removed = false;
        for (var i = _unreadItems.Count - 1; i >= 0; i--)
        {
            if (_unreadItems[i].ExpiresAtUtc <= now)
            {
                _unreadItems.RemoveAt(i);
                removed = true;
            }
        }

        if (!removed)
            return;

        if (_unreadItems.Count == 0)
        {
            if (_unreadHasMore)
            {
                _unreadHasMore = false;
                _recheckRequested = true;
            }
            ResetPillHidden();
        }
    }

    private void TryStartPollIfDue(DateTimeOffset now, bool enteredLobby)
    {
        if (now < _backoffUntilUtc)
            return;

        var needsSilentDrain = !_accountState.Initialized || _accountState.CatchUpPending;
        var shouldPoll =
            needsSilentDrain
            || _recheckRequested
            || _lastPollSucceededUtc == DateTimeOffset.MinValue
            || (
                (enteredLobby || _refreshRequested)
                && now - _lastPollSucceededUtc >= LobbyReentryCooldown
            )
            || now - _lastPollSucceededUtc >= InLobbyRefreshInterval;

        if (!shouldPoll)
            return;

        var account = _activeAccountId;
        if (account == null)
            return;

        _refreshRequested = false;
        _recheckRequested = false;

        var generation = _accountGeneration;
        var readGeneration = _readGeneration;
        var pollId = ++_pollSeq;
        _inFlightPollId = pollId;
        var initialState = _accountState;
        _pollInFlight = true;
        _ = PollInboxPagesAsync(
            account,
            generation,
            pollId,
            readGeneration,
            initialState,
            _cts.Token
        );
    }

    private async Task PollInboxPagesAsync(
        string accountId,
        int generation,
        int pollId,
        int readGeneration,
        GhostLobbyNoticeAccountState initialState,
        CancellationToken ct
    )
    {
        try
        {
            if (!initialState.Initialized)
                await SeedInitialCursorAsync(accountId, generation, initialState.SeedCursor, ct);
            else if (initialState.CatchUpPending)
                await CatchUpTailSilentlyAsync(
                    accountId,
                    generation,
                    initialState.SeenCursor,
                    initialState.ReadCutoffMs ?? initialState.UpdatedAtMs,
                    ct
                );
            else
                await PollIncrementalAsync(
                    accountId,
                    generation,
                    pollId,
                    readGeneration,
                    initialState.SeenCursor,
                    initialState.ReadCutoffMs,
                    ct
                );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || _disposed) { }
        catch
        {
            if (!_disposed && generation == _accountGeneration)
                _backoffUntilUtc = _utcNow().Add(ErrorRetryBackoff);
        }
        finally
        {
            if (_inFlightPollId == pollId)
                _inFlightPollId = 0;
            _pollInFlight = false;
        }
    }

    private async Task SeedInitialCursorAsync(
        string accountId,
        int generation,
        string? startCursor,
        CancellationToken ct
    )
    {
        var cursor = startCursor;
        var lastCursor = startCursor;
        var lastItemId = _accountState.SeenNewestId;
        var reachedEnd = false;

        for (var page = 0; page < MaxSeedPages; page++)
        {
            var result = await _pollInbox(cursor, SeedPageLimit, ct);
            if (_disposed || generation != _accountGeneration)
                return;

            if (!result.Succeeded)
            {
                HandlePollFailure(accountId, result);
                return;
            }
            if (!string.Equals(result.AccountId, accountId, StringComparison.Ordinal))
                return;

            if (result.Items.Count > 0)
                lastItemId = result.Items[^1].Id;
            if (!string.IsNullOrEmpty(result.NextCursor))
                lastCursor = result.NextCursor;

            if (!result.HasMore)
            {
                reachedEnd = true;
                break;
            }

            if (
                string.IsNullOrEmpty(result.NextCursor)
                || string.Equals(result.NextCursor, cursor, StringComparison.Ordinal)
            )
            {
                _backoffUntilUtc = _utcNow().Add(ErrorRetryBackoff);
                return;
            }

            cursor = result.NextCursor;
        }

        var now = _utcNow();
        if (reachedEnd)
        {
            SaveAccountState(
                accountId,
                new GhostLobbyNoticeAccountState(
                    Initialized: true,
                    SeenCursor: lastCursor,
                    SeenNewestId: lastItemId,
                    UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                    SeedCursor: null,
                    CatchUpPending: false,
                    ReadCutoffMs: null
                ),
                now
            );
            _unreadItems.Clear();
            _unreadHasMore = false;
            _tailCursor = lastCursor;
            _lastPollSucceededUtc = now;
            _backoffUntilUtc = DateTimeOffset.MinValue;
            return;
        }

        SaveAccountState(
            accountId,
            new GhostLobbyNoticeAccountState(
                Initialized: false,
                SeenCursor: null,
                SeenNewestId: lastItemId,
                UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                SeedCursor: lastCursor,
                CatchUpPending: false,
                ReadCutoffMs: null
            ),
            now
        );
        _unreadItems.Clear();
        _unreadHasMore = false;
        _backoffUntilUtc = now.Add(DrainContinueDelay);
    }

    private async Task CatchUpTailSilentlyAsync(
        string accountId,
        int generation,
        string? startCursor,
        long readCutoffMs,
        CancellationToken ct
    )
    {
        var cursor = startCursor;
        var safeCursor = startCursor;
        var lastReadId = _accountState.SeenNewestId;
        var reachedEnd = false;
        var hitPostReadItem = false;

        for (var page = 0; page < MaxSeedPages; page++)
        {
            var result = await _pollInbox(cursor, SeedPageLimit, ct);
            if (_disposed || generation != _accountGeneration)
                return;

            if (!result.Succeeded)
            {
                HandlePollFailure(accountId, result);
                return;
            }
            if (!string.Equals(result.AccountId, accountId, StringComparison.Ordinal))
                return;

            // Stop advancing SeenCursor before any page that contains battles created after the
            // player opened History; keep safeCursor + ReadCutoffMs so mixed pages filter old items
            // and immediately surface the newer arrivals.
            if (readCutoffMs > 0 && HasItemAfterCutoff(result.Items, readCutoffMs))
            {
                hitPostReadItem = true;
                break;
            }

            if (result.Items.Count > 0)
                lastReadId = result.Items[^1].Id;
            if (!string.IsNullOrEmpty(result.NextCursor))
                safeCursor = result.NextCursor;

            if (!result.HasMore)
            {
                reachedEnd = true;
                break;
            }

            if (
                string.IsNullOrEmpty(result.NextCursor)
                || string.Equals(result.NextCursor, cursor, StringComparison.Ordinal)
            )
            {
                _backoffUntilUtc = _utcNow().Add(ErrorRetryBackoff);
                return;
            }

            cursor = result.NextCursor;
        }

        var now = _utcNow();
        if (!_accountState.Initialized)
            return;

        if (hitPostReadItem)
        {
            SaveAccountState(
                accountId,
                new GhostLobbyNoticeAccountState(
                    Initialized: true,
                    SeenCursor: safeCursor ?? _accountState.SeenCursor,
                    SeenNewestId: lastReadId,
                    UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                    SeedCursor: null,
                    CatchUpPending: false,
                    ReadCutoffMs: readCutoffMs > 0 ? readCutoffMs : null
                ),
                now
            );
            _tailCursor = safeCursor ?? _tailCursor;
            _recheckRequested = true;
            _backoffUntilUtc = DateTimeOffset.MinValue;
            return;
        }

        SaveAccountState(
            accountId,
            new GhostLobbyNoticeAccountState(
                Initialized: true,
                SeenCursor: safeCursor ?? _accountState.SeenCursor,
                SeenNewestId: lastReadId,
                UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                SeedCursor: null,
                CatchUpPending: !reachedEnd,
                ReadCutoffMs: !reachedEnd && readCutoffMs > 0 ? readCutoffMs : null
            ),
            now
        );
        _unreadItems.Clear();
        _unreadHasMore = false;
        _tailCursor = safeCursor ?? _tailCursor;
        if (reachedEnd)
        {
            _lastPollSucceededUtc = now;
            _backoffUntilUtc = DateTimeOffset.MinValue;
        }
        else
        {
            _backoffUntilUtc = now.Add(DrainContinueDelay);
        }
    }

    private async Task PollIncrementalAsync(
        string accountId,
        int generation,
        int pollId,
        int readGeneration,
        string? seenCursor,
        long? readCutoffMs,
        CancellationToken ct
    )
    {
        var collected = new List<GhostInboxItemRecord>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var cursor = seenCursor;
        var lastCursor = seenCursor;
        var hasMore = false;

        for (var page = 0; page < MaxPollPages; page++)
        {
            var result = await _pollInbox(cursor, PollPageLimit, ct);
            if (_disposed || generation != _accountGeneration)
                return;

            if (!result.Succeeded)
            {
                HandlePollFailure(accountId, result);
                return;
            }
            if (!string.Equals(result.AccountId, accountId, StringComparison.Ordinal))
                return;

            foreach (var item in result.Items)
            {
                if (seenIds.Add(item.Id))
                    collected.Add(item);
            }

            if (!string.IsNullOrEmpty(result.NextCursor))
                lastCursor = result.NextCursor;

            hasMore = result.HasMore;
            if (!result.HasMore)
                break;

            if (
                string.IsNullOrEmpty(result.NextCursor)
                || string.Equals(result.NextCursor, cursor, StringComparison.Ordinal)
            )
            {
                _backoffUntilUtc = _utcNow().Add(ErrorRetryBackoff);
                return;
            }

            cursor = result.NextCursor;
        }

        var now = _utcNow();
        if (!_accountState.Initialized)
            return;

        if (pollId == _readAdoptedPollId)
        {
            var adoptedCutoffMs = _readAdoptedCutoffMs;
            _readAdoptedPollId = 0;
            _readAdoptedCutoffMs = 0;

            if (adoptedCutoffMs > 0 && HasItemAfterCutoff(collected, adoptedCutoffMs))
            {
                // A battle arrived after History opened while this poll was returning:
                // keep the pre-arrival SeenCursor, persist cutoff, and re-poll to surface it.
                SaveAccountState(
                    accountId,
                    new GhostLobbyNoticeAccountState(
                        Initialized: true,
                        SeenCursor: _accountState.SeenCursor,
                        SeenNewestId: _accountState.SeenNewestId,
                        UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                        SeedCursor: null,
                        CatchUpPending: false,
                        ReadCutoffMs: adoptedCutoffMs
                    ),
                    now
                );
                _recheckRequested = true;
                _backoffUntilUtc = DateTimeOffset.MinValue;
                return;
            }

            if (!string.IsNullOrEmpty(lastCursor) || hasMore)
            {
                var newestReadId =
                    collected.Count > 0 ? collected[^1].Id : _accountState.SeenNewestId;
                var catchUpMore = hasMore || _accountState.CatchUpPending;
                SaveAccountState(
                    accountId,
                    new GhostLobbyNoticeAccountState(
                        Initialized: true,
                        SeenCursor: lastCursor ?? _accountState.SeenCursor,
                        SeenNewestId: newestReadId,
                        UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                        SeedCursor: null,
                        CatchUpPending: catchUpMore,
                        ReadCutoffMs: catchUpMore && adoptedCutoffMs > 0 ? adoptedCutoffMs : null
                    ),
                    now
                );
                if (catchUpMore)
                    _backoffUntilUtc = now.Add(DrainContinueDelay);
            }

            _tailCursor = lastCursor ?? _tailCursor;
            _lastPollSucceededUtc = now;
            return;
        }

        // A single-battle replay (not History open) consumed only its known cursor while this poll
        // was in flight: never swallow newer arrivals beyond the consumed cursor.
        if (
            readGeneration != _readGeneration
            || !string.Equals(_accountState.SeenCursor, seenCursor, StringComparison.Ordinal)
        )
        {
            if (
                hasMore
                || !string.Equals(lastCursor, _accountState.SeenCursor, StringComparison.Ordinal)
            )
            {
                _recheckRequested = true;
                _backoffUntilUtc = DateTimeOffset.MinValue;
            }
            else
            {
                _lastPollSucceededUtc = now;
            }
            return;
        }

        _unreadItems.Clear();
        foreach (var item in collected)
        {
            if (item.ExpiresAtUtc <= now)
                continue;
            if (readCutoffMs is > 0 && item.CreatedAtUtc.ToUnixTimeMilliseconds() <= readCutoffMs)
                continue;
            _unreadItems.Add(item);
        }

        if (_unreadItems.Count == 0 && collected.Count > 0 && !string.IsNullOrEmpty(lastCursor))
        {
            // Every item fetched through lastCursor is expired or prior to the read cutoff;
            // advance SeenCursor so subsequent polls do not re-scan them forever.
            SaveAccountState(
                accountId,
                new GhostLobbyNoticeAccountState(
                    Initialized: true,
                    SeenCursor: lastCursor,
                    SeenNewestId: _accountState.SeenNewestId,
                    UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                    SeedCursor: null,
                    CatchUpPending: false,
                    ReadCutoffMs: hasMore ? readCutoffMs : null
                ),
                now
            );
        }

        if (_unreadItems.Count == 0 && hasMore)
        {
            _unreadHasMore = false;
            _tailCursor = lastCursor;
            _recheckRequested = true;
            _backoffUntilUtc = now.Add(DrainContinueDelay);
            ResetPillHidden();
            return;
        }

        _unreadHasMore = hasMore && _unreadItems.Count > 0;
        _tailCursor = lastCursor;
        _lastPollSucceededUtc = now;
        _backoffUntilUtc = DateTimeOffset.MinValue;

        if (!HasUnread)
        {
            ResetPillHidden();
            return;
        }

        var newestId = _unreadItems[^1].Id;
        if (
            _activePillLocator != null
            && !string.Equals(_activePillLocator, newestId, StringComparison.Ordinal)
        )
        {
            if (
                _phase
                is GhostLobbyNoticePillPhase.FadingOutAuto
                    or GhostLobbyNoticePillPhase.FadingOutDismiss
            )
            {
                ResetPillHidden();
            }
            else if (_phase == GhostLobbyNoticePillPhase.Visible)
            {
                _activePillLocator = newestId;
                _visibleElapsedSeconds = 0f;
                _remainingSeconds = Math.Max(_remainingSeconds, ResumeMinRemainingSeconds);
            }
        }
    }

    private void HandlePollFailure(string accountId, GhostInboxPollResult result)
    {
        var now = _utcNow();
        if (result.StatusCode == 409)
        {
            SaveAccountState(
                accountId,
                new GhostLobbyNoticeAccountState(
                    Initialized: false,
                    SeenCursor: null,
                    SeenNewestId: _accountState.SeenNewestId,
                    UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                    SeedCursor: null,
                    CatchUpPending: false,
                    ReadCutoffMs: null
                ),
                now
            );
            _unreadItems.Clear();
            _unreadHasMore = false;
            _tailCursor = null;
            ResetPillHidden();
            _backoffUntilUtc = now.Add(CursorMismatchCooldown);
            return;
        }

        if (result.StatusCode == 429)
        {
            var retry = TimeSpan.FromSeconds(Math.Max(15, result.RetryAfterSeconds ?? 60));
            _backoffUntilUtc = now.Add(retry);
            return;
        }

        if (
            string.Equals(result.Error, "player_account_id_unavailable", StringComparison.Ordinal)
            || string.Equals(result.Error, "game_auth_unavailable", StringComparison.Ordinal)
        )
        {
            _backoffUntilUtc = now.Add(WarmupRetryDelay);
            return;
        }

        _backoffUntilUtc = now.Add(ErrorRetryBackoff);
    }

    private void HandleLobbyExited(DateTimeOffset now)
    {
        _sessionGeneration++;
        _onSessionInvalidated?.Invoke();

        if (
            _phase
                is GhostLobbyNoticePillPhase.FadingIn
                    or GhostLobbyNoticePillPhase.Visible
                    or GhostLobbyNoticePillPhase.YieldingOut
                    or GhostLobbyNoticePillPhase.Yielded
                    or GhostLobbyNoticePillPhase.YieldingIn
                    or GhostLobbyNoticePillPhase.FadingOutAuto
                    or GhostLobbyNoticePillPhase.FadingOutDismiss
            && _visibleElapsedSeconds >= MinSeenOnLobbyExitSeconds
        )
        {
            PersistSeenActiveLocator(now);
        }

        ResetPillHidden();
    }

    private void AdvancePillState(
        float dt,
        bool inLobby,
        bool surfaceClear,
        bool canRenderPill,
        bool hovered,
        bool latencyPopoverOpen,
        DateTimeOffset now
    )
    {
        if (!inLobby || !HasUnread)
        {
            ResetPillHidden();
            return;
        }

        var newest = _unreadItems[^1];
        var newestId = newest.Id;
        var isNewerThanSeen =
            !string.IsNullOrEmpty(newestId)
            && !string.Equals(newestId, _accountState.SeenNewestId, StringComparison.Ordinal);

        if (!surfaceClear || !canRenderPill)
        {
            if (_phase == GhostLobbyNoticePillPhase.Settling)
            {
                _phase = GhostLobbyNoticePillPhase.Hidden;
                _phaseElapsed = 0f;
            }
            else if (
                _phase
                is GhostLobbyNoticePillPhase.FadingOutAuto
                    or GhostLobbyNoticePillPhase.FadingOutDismiss
            )
            {
                ResetPillHidden();
            }
            else if (_phase != GhostLobbyNoticePillPhase.Hidden)
            {
                _alpha = 0f;
                _slideOffsetY = 0f;
                if (_phase == GhostLobbyNoticePillPhase.FadingIn)
                    _phaseElapsed = 0f;
                else if (
                    _phase
                    is GhostLobbyNoticePillPhase.Visible
                        or GhostLobbyNoticePillPhase.YieldingOut
                        or GhostLobbyNoticePillPhase.YieldingIn
                )
                {
                    _phase = GhostLobbyNoticePillPhase.Yielded;
                    _phaseElapsed = 0f;
                }
            }
            return;
        }

        switch (_phase)
        {
            case GhostLobbyNoticePillPhase.Hidden:
                if (isNewerThanSeen && !latencyPopoverOpen)
                {
                    _phase = GhostLobbyNoticePillPhase.Settling;
                    _phaseElapsed = 0f;
                    _activePillLocator = newestId;
                    _remainingSeconds = AutoDismissSeconds;
                    _visibleElapsedSeconds = 0f;
                    _alpha = 0f;
                    _slideOffsetY = -FadeInSlideDistance;
                }
                break;

            case GhostLobbyNoticePillPhase.Settling:
                if (!isNewerThanSeen)
                {
                    ResetPillHidden();
                    break;
                }
                if (latencyPopoverOpen)
                {
                    _phaseElapsed = 0f;
                    break;
                }
                _activePillLocator = newestId;
                _phaseElapsed += dt;
                if (_phaseElapsed >= LobbySettleDelaySeconds)
                {
                    _phase = GhostLobbyNoticePillPhase.FadingIn;
                    _phaseElapsed = 0f;
                    _alpha = 0f;
                    _slideOffsetY = -FadeInSlideDistance;
                }
                break;

            case GhostLobbyNoticePillPhase.FadingIn:
                if (latencyPopoverOpen)
                {
                    _phase = GhostLobbyNoticePillPhase.YieldingOut;
                    _phaseElapsed = 0f;
                    break;
                }
                if (!string.Equals(_activePillLocator, newestId, StringComparison.Ordinal))
                {
                    _activePillLocator = newestId;
                    _visibleElapsedSeconds = 0f;
                }
                _phaseElapsed += dt;
                _visibleElapsedSeconds += dt;
                var inProgress = Math.Clamp(_phaseElapsed / FadeInSeconds, 0f, 1f);
                var eased = 1f - (1f - inProgress) * (1f - inProgress);
                _alpha = eased;
                _slideOffsetY = -FadeInSlideDistance * (1f - eased);
                if (inProgress >= 1f)
                {
                    _phase = GhostLobbyNoticePillPhase.Visible;
                    _phaseElapsed = 0f;
                    _alpha = 1f;
                    _slideOffsetY = 0f;
                }
                break;

            case GhostLobbyNoticePillPhase.Visible:
                if (latencyPopoverOpen)
                {
                    _phase = GhostLobbyNoticePillPhase.YieldingOut;
                    _phaseElapsed = 0f;
                    break;
                }
                if (!string.Equals(_activePillLocator, newestId, StringComparison.Ordinal))
                {
                    _activePillLocator = newestId;
                    _visibleElapsedSeconds = 0f;
                    _remainingSeconds = Math.Max(_remainingSeconds, ResumeMinRemainingSeconds);
                }
                _alpha = 1f;
                _slideOffsetY = 0f;
                _visibleElapsedSeconds += dt;
                if (!hovered)
                {
                    _remainingSeconds -= dt;
                    if (_remainingSeconds <= 0f)
                    {
                        PersistSeenActiveLocator(now);
                        _phase = GhostLobbyNoticePillPhase.FadingOutAuto;
                        _phaseElapsed = 0f;
                    }
                }
                break;

            case GhostLobbyNoticePillPhase.YieldingOut:
                if (!latencyPopoverOpen)
                {
                    _phase = GhostLobbyNoticePillPhase.YieldingIn;
                    _phaseElapsed = 0f;
                    break;
                }
                _phaseElapsed += dt;
                var yieldOutStep = YieldFadeOutSeconds > 0f ? dt / YieldFadeOutSeconds : 1f;
                _alpha = Math.Max(0f, _alpha - yieldOutStep);
                _slideOffsetY = 0f;
                if (_alpha <= 0.001f)
                {
                    _alpha = 0f;
                    _phase = GhostLobbyNoticePillPhase.Yielded;
                    _phaseElapsed = 0f;
                }
                break;

            case GhostLobbyNoticePillPhase.Yielded:
                _alpha = 0f;
                _slideOffsetY = 0f;
                if (!latencyPopoverOpen)
                {
                    _phase = GhostLobbyNoticePillPhase.YieldingIn;
                    _phaseElapsed = 0f;
                }
                break;

            case GhostLobbyNoticePillPhase.YieldingIn:
                if (latencyPopoverOpen)
                {
                    _phase = GhostLobbyNoticePillPhase.YieldingOut;
                    _phaseElapsed = 0f;
                    break;
                }
                if (!string.Equals(_activePillLocator, newestId, StringComparison.Ordinal))
                {
                    _activePillLocator = newestId;
                    _visibleElapsedSeconds = 0f;
                }
                _phaseElapsed += dt;
                var yieldInStep = YieldFadeInSeconds > 0f ? dt / YieldFadeInSeconds : 1f;
                _alpha = Math.Min(1f, _alpha + yieldInStep);
                _slideOffsetY = 0f;
                if (_alpha >= 0.999f)
                {
                    _alpha = 1f;
                    _remainingSeconds = Math.Max(_remainingSeconds, ResumeMinRemainingSeconds);
                    _phase = GhostLobbyNoticePillPhase.Visible;
                    _phaseElapsed = 0f;
                }
                break;

            case GhostLobbyNoticePillPhase.FadingOutAuto:
                _phaseElapsed += dt;
                var autoStep = AutoFadeOutSeconds > 0f ? dt / AutoFadeOutSeconds : 1f;
                _alpha = Math.Max(0f, _alpha - autoStep);
                _slideOffsetY = 0f;
                if (_alpha <= 0.001f)
                    ResetPillHidden();
                break;

            case GhostLobbyNoticePillPhase.FadingOutDismiss:
                _phaseElapsed += dt;
                var dismissStep = DismissFadeOutSeconds > 0f ? dt / DismissFadeOutSeconds : 1f;
                _alpha = Math.Max(0f, _alpha - dismissStep);
                _slideOffsetY = 0f;
                if (_alpha <= 0.001f)
                    ResetPillHidden();
                break;
        }
    }

    private void PersistSeenActiveLocator(DateTimeOffset now)
    {
        if (_activeAccountId == null || !_accountState.Initialized)
            return;
        var shownId = _activePillLocator;
        if (string.IsNullOrEmpty(shownId))
            return;
        if (string.Equals(_accountState.SeenNewestId, shownId, StringComparison.Ordinal))
            return;

        SaveAccountState(
            _activeAccountId,
            new GhostLobbyNoticeAccountState(
                Initialized: true,
                SeenCursor: _accountState.SeenCursor,
                SeenNewestId: shownId,
                UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                SeedCursor: null,
                CatchUpPending: _accountState.CatchUpPending,
                ReadCutoffMs: _accountState.ReadCutoffMs
            ),
            now
        );
    }

    private void ConsumeSingleReplay(GhostLobbyNoticeAction action, DateTimeOffset now)
    {
        _readGeneration++;
        if (_activeAccountId != null && _accountState.Initialized)
        {
            var nextCursor = _tailCursor ?? _accountState.SeenCursor;
            var consumedId = !string.IsNullOrWhiteSpace(action.Locator)
                ? action.Locator
                : _accountState.SeenNewestId;
            SaveAccountState(
                _activeAccountId,
                new GhostLobbyNoticeAccountState(
                    Initialized: true,
                    SeenCursor: nextCursor,
                    SeenNewestId: consumedId,
                    UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                    SeedCursor: null,
                    CatchUpPending: false,
                    ReadCutoffMs: null
                ),
                now
            );
        }

        _unreadItems.Clear();
        _unreadHasMore = false;
        ResetPillHidden();
    }

    private void MarkAllRead(DateTimeOffset now)
    {
        _readGeneration++;
        if (_activeAccountId != null && _accountState.Initialized)
        {
            var cutoffMs = ComputeReadCutoffMs(now);
            if (_pollInFlight && _inFlightPollId > 0)
            {
                _readAdoptedPollId = _inFlightPollId;
                _readAdoptedCutoffMs = cutoffMs;
            }

            var nextCursor = _tailCursor ?? _accountState.SeenCursor;
            var newestId =
                _unreadItems.Count > 0 ? _unreadItems[^1].Id : _accountState.SeenNewestId;
            var catchUpPending = _accountState.CatchUpPending || _unreadHasMore;
            long? nextReadCutoffMs = catchUpPending ? cutoffMs : null;
            var changed =
                !string.Equals(_accountState.SeenCursor, nextCursor, StringComparison.Ordinal)
                || !string.Equals(_accountState.SeenNewestId, newestId, StringComparison.Ordinal)
                || _accountState.CatchUpPending != catchUpPending
                || _accountState.ReadCutoffMs != nextReadCutoffMs;
            if (changed)
            {
                SaveAccountState(
                    _activeAccountId,
                    new GhostLobbyNoticeAccountState(
                        Initialized: true,
                        SeenCursor: nextCursor,
                        SeenNewestId: newestId,
                        UpdatedAtMs: now.ToUnixTimeMilliseconds(),
                        SeedCursor: null,
                        CatchUpPending: catchUpPending,
                        ReadCutoffMs: nextReadCutoffMs
                    ),
                    now
                );
            }
        }

        _unreadItems.Clear();
        _unreadHasMore = false;
        ResetPillHidden();
    }

    private long ComputeReadCutoffMs(DateTimeOffset now)
    {
        var cutoffMs = now.ToUnixTimeMilliseconds();
        foreach (var item in _unreadItems)
        {
            var createdMs = item.CreatedAtUtc.ToUnixTimeMilliseconds();
            if (createdMs > cutoffMs)
                cutoffMs = createdMs;
        }
        return cutoffMs;
    }

    private static bool HasItemAfterCutoff(
        IReadOnlyList<GhostInboxItemRecord> items,
        long readCutoffMs
    )
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].CreatedAtUtc.ToUnixTimeMilliseconds() > readCutoffMs)
                return true;
        }
        return false;
    }

    private void SaveAccountState(
        string accountId,
        GhostLobbyNoticeAccountState state,
        DateTimeOffset now
    )
    {
        _accountState = state;
        if (_store.Save(accountId, state))
        {
            _stateDirty = false;
            return;
        }

        _stateDirty = true;
        _nextDirtySaveRetryUtc = now.Add(DirtySaveRetryInterval);
        if (now - _lastPersistenceLogUtc >= TimeSpan.FromMinutes(1))
        {
            _lastPersistenceLogUtc = now;
            _onPersistenceFailure?.Invoke("save_failed");
        }
    }

    private void RetryDirtyStateSaveIfDue(DateTimeOffset now)
    {
        if (!_stateDirty || _activeAccountId == null || now < _nextDirtySaveRetryUtc)
            return;
        if (_store.Save(_activeAccountId, _accountState))
            _stateDirty = false;
        else
            _nextDirtySaveRetryUtc = now.Add(DirtySaveRetryInterval);
    }

    private void ResetPillHidden()
    {
        _phase = GhostLobbyNoticePillPhase.Hidden;
        _phaseElapsed = 0f;
        _remainingSeconds = AutoDismissSeconds;
        _visibleElapsedSeconds = 0f;
        _alpha = 0f;
        _slideOffsetY = 0f;
        _activePillLocator = null;
    }

    private GhostLobbyNoticeSnapshot BuildSnapshot()
    {
        if (_activeAccountId == null)
            return default;

        var newest = _unreadItems.Count > 0 ? _unreadItems[^1] : default;
        var interactable =
            _phase
                is GhostLobbyNoticePillPhase.FadingIn
                    or GhostLobbyNoticePillPhase.Visible
                    or GhostLobbyNoticePillPhase.YieldingIn
            && _alpha > 0.25f;

        return new GhostLobbyNoticeSnapshot(
            UnreadCount: _unreadItems.Count,
            HasMore: _unreadHasMore && _unreadItems.Count > 0,
            NewestLocator: newest.Id,
            NewestCreatedAtUtc: newest.CreatedAtUtc,
            NewestExpiresAtUtc: newest.ExpiresAtUtc,
            Phase: _phase,
            Alpha: _alpha,
            SlideOffsetY: _slideOffsetY,
            Interactable: interactable
        );
    }
}

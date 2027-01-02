#nullable enable
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.Game.BundlePipeline;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.ModApi.Bundle;
using BazaarPlusPlus.ModApi.Clients;
using BazaarPlusPlus.ModApi.Models;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

/// <summary>The profile reader needs the caller's context. The template lookup must also work from a worker after download.</summary>
public sealed class GhostBattleSyncService
{
    private const int MaxSyncBattleLimit = 200;
    private const int DefaultInboxLimit = 50;
    private const int LocatorLength = 22;
    private readonly HistoryPanelRepository _repository;
    private readonly ModApiSession _modApiSession;
    private readonly Func<string?> _profileAccountId;
    private readonly BppGameAuthReader? _gameAuthReader;
    private readonly IPvpBattleEvidenceBinding _evidence;
    private readonly Func<Guid, bool> _hasCardTemplate;

    // Avoid a discovery request every time the player returns to Ghost.
    private static readonly TimeSpan SyncTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SessionRefreshSkew = TimeSpan.FromMinutes(2);
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly object _sessionLock = new();

    // Read and write only under _syncGate.
    private readonly Dictionary<string, long> _lastSyncedUtcTicks = new(StringComparer.Ordinal);
    private long _cooldownUntilUtcTicks;
    private CachedGhostSession? _cachedSession;

    public GhostBattleSyncService(
        HistoryPanelRepository repository,
        ModApiSession modApiSession,
        Func<string?> profileAccountId,
        IPvpBattleEvidenceBinding evidence,
        Func<Guid, bool> hasCardTemplate
    )
        : this(repository, modApiSession, profileAccountId, evidence, hasCardTemplate, null) { }

    public GhostBattleSyncService(
        HistoryPanelRepository repository,
        ModApiSession modApiSession,
        Func<string?> profileAccountId,
        IPvpBattleEvidenceBinding evidence,
        Func<Guid, bool> hasCardTemplate,
        BppGameAuthReader? gameAuthReader
    )
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _modApiSession = modApiSession ?? throw new ArgumentNullException(nameof(modApiSession));
        _profileAccountId =
            profileAccountId ?? throw new ArgumentNullException(nameof(profileAccountId));
        _evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
        _hasCardTemplate =
            hasCardTemplate ?? throw new ArgumentNullException(nameof(hasCardTemplate));
        _gameAuthReader = gameAuthReader;
    }

    public Task<GhostBattleSyncResult> SyncRecentBattlesAsync(
        CancellationToken cancellationToken
    ) => SyncRecentBattlesAsync(cancellationToken, forceRefresh: false);

    public async Task<GhostBattleSyncResult> SyncRecentBattlesAsync(
        CancellationToken cancellationToken,
        bool forceRefresh
    )
    {
        // A cancelled sync can still be unwinding when the next session starts. Resume on the caller's context for the game profile read.
        await _syncGate.WaitAsync(cancellationToken);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var playerAccountId = ResolvePlayerAccountId();
            if (string.IsNullOrWhiteSpace(playerAccountId))
                return GhostBattleSyncResult.Failure(
                    "player_account_id_unavailable",
                    HistoryPanelGhostSyncReasonCode.IdentityUnavailable
                );

            if (
                !forceRefresh
                && _lastSyncedUtcTicks.TryGetValue(playerAccountId!, out var syncedAt)
                && now.UtcTicks - syncedAt < SyncTtl.Ticks
            )
                return GhostBattleSyncResult.UpToDate();

            if (now.UtcTicks < Interlocked.Read(ref _cooldownUntilUtcTicks))
                return GhostBattleSyncResult.Failure(
                    "ghost_sync_rate_limited",
                    HistoryPanelGhostSyncReasonCode.QueryFailed
                );

            var gameAuth = ResolveGameAuthSnapshot();
            var result = await QueryAndPersistAsync(playerAccountId!, gameAuth, cancellationToken)
                .ConfigureAwait(false);
            if (result.Succeeded)
                _lastSyncedUtcTicks[playerAccountId!] = DateTimeOffset.UtcNow.UtcTicks;
            return result;
        }
        finally
        {
            _syncGate.Release();
        }
    }

    public async Task<GhostBattleReplayDownloadResult> DownloadReplayAsync(
        string battleId,
        string replayDirectoryPath,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(battleId))
            return Failure("battle_id_required", HistoryPanelReplayReasonCode.ReplayUnavailable);
        if (string.IsNullOrWhiteSpace(replayDirectoryPath))
            return Failure(
                "replay_directory_required",
                HistoryPanelReplayReasonCode.ReplayDirectoryUnavailable
            );

        cancellationToken.ThrowIfCancellationRequested();
        var account = ResolvePlayerAccountId();
        var gameAuth = ResolveGameAuthSnapshot();
        var reference = _repository.TryGetGhostBundleReference(battleId);
        if (reference == null)
            return Failure("ghost_battle_missing", HistoryPanelReplayReasonCode.ReplayUnavailable);

        if (string.IsNullOrWhiteSpace(account))
            return Failure(
                "player_account_id_unavailable",
                HistoryPanelReplayReasonCode.ReplayUnavailable
            );
        if (!reference.CanRead(account))
            return Failure(
                "ghost_account_mismatch",
                HistoryPanelReplayReasonCode.ReplayUnavailable
            );
        var payloadStore = new GhostBattlePayloadStore(
            GhostBattlePayloadStore.ResolveDirectory(replayDirectoryPath)
        );
        if (reference.ReplayState == ReplayAvailability.Saved)
        {
            var cached = await Task.Run(
                    () => payloadStore.LoadDetailed(reference.LocalBattleId),
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (
                cached.Status == FileBackedPayloadLoadStatus.Loaded
                && GhostBattlePayloadReader.MatchesIdentity(
                    cached.Payload,
                    reference.LocalBattleId,
                    reference.LocalPlayerAccountId,
                    reference.UploaderAccountId
                )
            )
                return GhostBattleReplayDownloadResult.Success(cached.Payload!, reference);

            // A Tempo download is local history only. Never refresh its URL under an SDK login.
            if (reference.LocalPlayerAccountId != account)
                return Failure(
                    "ghost_local_payload_invalid",
                    HistoryPanelReplayReasonCode.GhostBattleMismatch
                );
        }
        if (reference.ReplayState is ReplayAvailability.Expired or ReplayAvailability.Unavailable)
            return AvailabilityFailure(reference.ReplayState);

        var refreshed = false;
        if (reference.DownloadExpiresAtMs <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            var refresh = await RefreshReferenceAsync(reference, gameAuth, cancellationToken)
                .ConfigureAwait(false);
            refreshed = true;
            if (refresh.Kind == GhostRefreshOutcome.Expired)
            {
                _repository.MarkGhostReplayUnavailable(
                    battleId,
                    ReplayAvailability.Expired,
                    "url_expired"
                );
                return AvailabilityFailure(ReplayAvailability.Expired);
            }
            if (refresh.Kind != GhostRefreshOutcome.Refreshed || refresh.Reference == null)
                return Failure(
                    refresh.Error ?? "ghost_refresh_failed",
                    HistoryPanelReplayReasonCode.GhostDownloadFailed,
                    refresh.Exception
                );
            reference = refresh.Reference;
        }

        var download = await _modApiSession
            .DownloadGhostBundleAsync(reference.DownloadUrl, cancellationToken)
            .ConfigureAwait(false);
        if (!download.Succeeded && download.StatusCode is 403 or 404 && !refreshed)
        {
            var refresh = await RefreshReferenceAsync(reference, gameAuth, cancellationToken)
                .ConfigureAwait(false);
            refreshed = true;
            if (refresh.Kind == GhostRefreshOutcome.Refreshed && refresh.Reference != null)
            {
                reference = refresh.Reference;
                download = await _modApiSession
                    .DownloadGhostBundleAsync(reference.DownloadUrl, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (refresh.Kind == GhostRefreshOutcome.TransientFailure)
            {
                return Failure(
                    refresh.Error ?? "ghost_refresh_failed",
                    HistoryPanelReplayReasonCode.GhostDownloadFailed,
                    refresh.Exception
                );
            }
        }

        if (!download.Succeeded || download.Bytes == null)
        {
            if (download.StatusCode is not (403 or 404))
                return Failure(
                    download.Error ?? "ghost_bundle_download_failed",
                    HistoryPanelReplayReasonCode.GhostDownloadFailed,
                    download.DiagnosticException
                );
            _repository.MarkGhostReplayUnavailable(
                battleId,
                ReplayAvailability.Expired,
                "object_unavailable"
            );
            return AvailabilityFailure(ReplayAvailability.Expired, download.DiagnosticException);
        }

        var extraction = ExtractPayload(reference!, download.Bytes, _evidence);
        if (!extraction.Succeeded || extraction.Payload == null)
        {
            _repository.MarkGhostReplayUnavailable(
                battleId,
                ReplayAvailability.Unavailable,
                extraction.Error ?? "payload_invalid"
            );
            return Failure(
                extraction.Error ?? "ghost_bundle_import_failed",
                extraction.ReasonCode,
                extraction.Exception
            );
        }

        payloadStore.Save(extraction.Payload);
        // Ghost table player_*/opponent_* columns retain the recorder perspective.
        _repository.MarkGhostReplayDownloaded(
            battleId,
            HistoryBattleSnapshotCounter.Count(
                extraction.Payload.BattleManifest.Snapshots,
                _hasCardTemplate
            )
        );
        return GhostBattleReplayDownloadResult.Success(extraction.Payload, reference!);
    }

    public static bool IsValidLocator(string? value)
    {
        if (string.IsNullOrEmpty(value) || value!.Length != LocatorLength)
            return false;
        foreach (var ch in value)
        {
            var ok =
                ch
                is (>= 'A' and <= 'Z')
                    or (>= 'a' and <= 'z')
                    or (>= '0' and <= '9')
                    or '-'
                    or '_';
            if (!ok)
                return false;
        }
        return true;
    }

    public async Task<GhostInboxPollResult> PollInboxAsync(
        string? afterCursor,
        int limit,
        CancellationToken cancellationToken
    )
    {
        var playerAccountId = ResolvePlayerAccountId();
        if (string.IsNullOrWhiteSpace(playerAccountId))
            return GhostInboxPollResult.Failure(
                "player_account_id_unavailable",
                HistoryPanelGhostSyncReasonCode.IdentityUnavailable
            );
        if (DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref _cooldownUntilUtcTicks))
            return GhostInboxPollResult.Failure(
                "ghost_sync_rate_limited",
                HistoryPanelGhostSyncReasonCode.QueryFailed,
                statusCode: 429
            );

        var gameAuth = ResolveGameAuthSnapshot();
        var session = await AcquireRequiredSessionAsync(
                playerAccountId!,
                gameAuth,
                forceRefresh: false,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (!session.Succeeded)
            return GhostInboxPollResult.Failure(
                session.Failure.Error ?? "game_auth_unavailable",
                session.Failure.ReasonCode,
                session.StatusCode,
                session.RetryAfterSeconds,
                session.Failure.Exception
            );

        var effectiveLimit = limit <= 0 ? DefaultInboxLimit : limit;
        var result = await _modApiSession
            .QueryGhostInboxAsync(session.Token!, afterCursor, effectiveLimit, cancellationToken)
            .ConfigureAwait(false);
        // 409 indicates cursor-account mismatch, so only refresh and retry cached tokens on 401.
        if (!result.Succeeded && session.UsedCached && result.StatusCode == 401)
        {
            var refreshed = await AcquireRequiredSessionAsync(
                    playerAccountId!,
                    gameAuth,
                    forceRefresh: true,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (!refreshed.Succeeded)
                return GhostInboxPollResult.Failure(
                    refreshed.Failure.Error ?? "game_auth_unavailable",
                    refreshed.Failure.ReasonCode,
                    refreshed.StatusCode,
                    refreshed.RetryAfterSeconds,
                    refreshed.Failure.Exception
                );
            result = await _modApiSession
                .QueryGhostInboxAsync(
                    refreshed.Token!,
                    afterCursor,
                    effectiveLimit,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        if (!result.Succeeded)
        {
            if (result.StatusCode == 401)
                ClearCachedSession(playerAccountId!);
            if (result.StatusCode == 429)
                RecordCooldown(result.RetryAfterSeconds);
            return GhostInboxPollResult.Failure(
                result.ErrorCode ?? "ghost_inbox_failed",
                HistoryPanelGhostSyncReasonCode.QueryFailed,
                result.StatusCode,
                result.RetryAfterSeconds,
                result.DiagnosticException
            );
        }

        return GhostInboxPollResult.Success(
            playerAccountId!,
            result.Items,
            result.NextCursor,
            result.HasMore
        );
    }

    public async Task<GhostBattleResolveImportResult> ResolveAndImportLocatorAsync(
        string locator,
        CancellationToken cancellationToken
    )
    {
        var trimmed = locator?.Trim();
        if (!IsValidLocator(trimmed))
            return GhostBattleResolveImportResult.Failure(
                "invalid_locator",
                HistoryPanelGhostSyncReasonCode.QueryFailed,
                statusCode: 400
            );

        var playerAccountId = ResolvePlayerAccountId();
        if (string.IsNullOrWhiteSpace(playerAccountId))
            return GhostBattleResolveImportResult.Failure(
                "player_account_id_unavailable",
                HistoryPanelGhostSyncReasonCode.IdentityUnavailable
            );
        if (DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref _cooldownUntilUtcTicks))
            return GhostBattleResolveImportResult.Failure(
                "ghost_sync_rate_limited",
                HistoryPanelGhostSyncReasonCode.QueryFailed,
                statusCode: 429
            );

        var gameAuth = ResolveGameAuthSnapshot();
        var session = await AcquireRequiredSessionAsync(
                playerAccountId!,
                gameAuth,
                forceRefresh: false,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (!session.Succeeded)
            return GhostBattleResolveImportResult.Failure(
                session.Failure.Error ?? "game_auth_unavailable",
                session.Failure.ReasonCode,
                session.StatusCode,
                session.RetryAfterSeconds,
                session.Failure.Exception
            );

        var resolved = await _modApiSession
            .ResolveGhostBattleAsync(session.Token!, trimmed!, cancellationToken)
            .ConfigureAwait(false);
        if (!resolved.Succeeded && session.UsedCached && resolved.StatusCode is 401 or 409)
        {
            var refreshed = await AcquireRequiredSessionAsync(
                    playerAccountId!,
                    gameAuth,
                    forceRefresh: true,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (!refreshed.Succeeded)
                return GhostBattleResolveImportResult.Failure(
                    refreshed.Failure.Error ?? "game_auth_unavailable",
                    refreshed.Failure.ReasonCode,
                    refreshed.StatusCode,
                    refreshed.RetryAfterSeconds,
                    refreshed.Failure.Exception
                );
            resolved = await _modApiSession
                .ResolveGhostBattleAsync(refreshed.Token!, trimmed!, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!resolved.Succeeded || resolved.Battle == null)
        {
            if (resolved.StatusCode is 401 or 409)
                ClearCachedSession(playerAccountId!);
            if (resolved.StatusCode == 429)
                RecordCooldown(resolved.RetryAfterSeconds);
            return GhostBattleResolveImportResult.Failure(
                resolved.ErrorCode ?? "ghost_resolve_failed",
                HistoryPanelGhostSyncReasonCode.QueryFailed,
                resolved.StatusCode,
                resolved.RetryAfterSeconds,
                resolved.DiagnosticException
            );
        }

        var battle = resolved.Battle;
        if (!string.Equals(battle.OpponentAccountId, playerAccountId, StringComparison.Ordinal))
            return GhostBattleResolveImportResult.Failure(
                "ghost_account_mismatch",
                HistoryPanelGhostSyncReasonCode.IdentityUnavailable,
                statusCode: 409
            );

        try
        {
            _repository.UpsertGhostBattles(playerAccountId!, [ToImportRow(battle)]);
            var localBattleId = HistoryPanelRepository.BuildGhostLocalBattleId(
                battle.PlayerAccountId ?? string.Empty,
                battle.BattleId
            );
            return GhostBattleResolveImportResult.Success(localBattleId, battle);
        }
        catch (Exception ex)
        {
            return GhostBattleResolveImportResult.Failure(
                "ghost_sync_repository_failed",
                HistoryPanelGhostSyncReasonCode.RepositoryFailed,
                exception: ex
            );
        }
    }

    public async Task<GhostBattleReplayDownloadResult> ResolveAndDownloadLocatorAsync(
        string locator,
        string replayDirectoryPath,
        CancellationToken cancellationToken
    )
    {
        // Preserve caller SynchronizationContext so DownloadReplayAsync reads game auth on the main thread.
        var imported = await ResolveAndImportLocatorAsync(locator, cancellationToken);
        if (!imported.Succeeded || string.IsNullOrEmpty(imported.LocalBattleId))
            return Failure(
                imported.Error ?? "ghost_resolve_failed",
                HistoryPanelReplayReasonCode.GhostDownloadFailed,
                imported.Exception
            );
        return await DownloadReplayAsync(
            imported.LocalBattleId!,
            replayDirectoryPath,
            cancellationToken
        );
    }

    private async Task<GhostBattleSyncResult> QueryAndPersistAsync(
        string playerAccountId,
        BppGameAuthSnapshot? gameAuth,
        CancellationToken cancellationToken
    )
    {
        var session = await AcquireSessionAsync(
                playerAccountId,
                gameAuth,
                forceRefresh: false,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (!session.Succeeded)
            return session.Failure;

        var result = await _modApiSession
            .QueryGhostBattlesAgainstMeAsync(
                playerAccountId,
                MaxSyncBattleLimit,
                cancellationToken,
                session.Token
            )
            .ConfigureAwait(false);
        if (!result.Succeeded && session.UsedCached && result.StatusCode is 401 or 409)
        {
            var refreshed = await AcquireSessionAsync(
                    playerAccountId,
                    gameAuth,
                    forceRefresh: true,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (!refreshed.Succeeded)
                return refreshed.Failure;

            result = await _modApiSession
                .QueryGhostBattlesAgainstMeAsync(
                    playerAccountId,
                    MaxSyncBattleLimit,
                    cancellationToken,
                    refreshed.Token
                )
                .ConfigureAwait(false);
        }

        if (!result.Succeeded)
        {
            if (result.StatusCode is 401 or 409)
                ClearCachedSession(playerAccountId);
            if (result.StatusCode == 429)
                RecordCooldown(result.RetryAfterSeconds);
            return GhostBattleSyncResult.Failure(
                result.Error ?? "ghost_sync_failed",
                HistoryPanelGhostSyncReasonCode.QueryFailed,
                result.DiagnosticException
            );
        }

        try
        {
            _repository.UpsertGhostBattles(
                playerAccountId,
                result.Battles.Select(ToImportRow).ToList()
            );
            _repository.MarkOldUndownloadedGhostBattlesDeleted(DateTimeOffset.UtcNow);
            return GhostBattleSyncResult.Success(
                result.Battles.Count,
                result.Battles.Count >= MaxSyncBattleLimit
            );
        }
        catch (Exception ex)
        {
            return GhostBattleSyncResult.Failure(
                "ghost_sync_repository_failed",
                HistoryPanelGhostSyncReasonCode.RepositoryFailed,
                ex
            );
        }
    }

    private async Task<GhostSessionAcquireResult> AcquireSessionAsync(
        string playerAccountId,
        BppGameAuthSnapshot? gameAuth,
        bool forceRefresh,
        CancellationToken cancellationToken
    )
    {
        if (_gameAuthReader == null)
            return GhostSessionAcquireResult.NoAuth();

        if (!forceRefresh && TryGetFreshCachedSession(playerAccountId, out var cachedToken))
            return GhostSessionAcquireResult.Authenticated(cachedToken!, usedCached: true);

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && TryGetFreshCachedSession(playerAccountId, out cachedToken))
                return GhostSessionAcquireResult.Authenticated(cachedToken!, usedCached: true);

            if (forceRefresh)
                ClearCachedSession(playerAccountId);

            if (gameAuth == null)
            {
                return GhostSessionAcquireResult.Failed(
                    GhostBattleSyncResult.Failure(
                        "game_auth_unavailable",
                        HistoryPanelGhostSyncReasonCode.IdentityUnavailable
                    )
                );
            }

            var exchanged = await _modApiSession
                .CreateGhostSessionAsync(
                    gameAuth.AccessToken,
                    playerAccountId,
                    gameAuth.Platform,
                    gameAuth.Flavor,
                    cancellationToken,
                    gameAuth.IsSdk ? "sdk" : null
                )
                .ConfigureAwait(false);
            if (exchanged.Succeeded)
            {
                if (!string.Equals(exchanged.AccountId, playerAccountId, StringComparison.Ordinal))
                {
                    return GhostSessionAcquireResult.Failed(
                        GhostBattleSyncResult.Failure(
                            "account_mismatch",
                            HistoryPanelGhostSyncReasonCode.IdentityUnavailable
                        ),
                        statusCode: 409
                    );
                }

                lock (_sessionLock)
                {
                    _cachedSession = new CachedGhostSession(
                        exchanged.AccountId!,
                        exchanged.SessionToken!,
                        exchanged.ExpiresAtUtc.UtcTicks
                    );
                }
                return GhostSessionAcquireResult.Authenticated(
                    exchanged.SessionToken!,
                    usedCached: false
                );
            }

            // Allow a newer Mod build to degrade cleanly if a server has not enabled /ghost-battles/session yet.
            if (exchanged.StatusCode == 404)
                return GhostSessionAcquireResult.NoAuth();

            if (exchanged.StatusCode == 429)
                RecordCooldown(exchanged.RetryAfterSeconds);

            return GhostSessionAcquireResult.Failed(
                GhostBattleSyncResult.Failure(
                    exchanged.ErrorCode ?? "ghost_session_failed",
                    HistoryPanelGhostSyncReasonCode.QueryFailed,
                    exchanged.DiagnosticException
                ),
                exchanged.StatusCode,
                exchanged.RetryAfterSeconds
            );
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private bool TryGetFreshCachedSession(string playerAccountId, out string? token)
    {
        var minExpiryTicks = DateTimeOffset.UtcNow.Add(SessionRefreshSkew).UtcTicks;
        lock (_sessionLock)
        {
            if (
                _cachedSession is { } cached
                && string.Equals(cached.AccountId, playerAccountId, StringComparison.Ordinal)
                && cached.ExpiresAtUtcTicks > minExpiryTicks
            )
            {
                token = cached.Token;
                return true;
            }
        }
        token = null;
        return false;
    }

    private void ClearCachedSession(string playerAccountId)
    {
        lock (_sessionLock)
        {
            if (
                _cachedSession != null
                && string.Equals(
                    _cachedSession.AccountId,
                    playerAccountId,
                    StringComparison.Ordinal
                )
            )
                _cachedSession = null;
        }
    }

    private void RecordCooldown(int? retryAfterSeconds)
    {
        var cooldown = TimeSpan.FromSeconds(Math.Max(1, retryAfterSeconds ?? 60));
        Interlocked.Exchange(
            ref _cooldownUntilUtcTicks,
            DateTimeOffset.UtcNow.Add(cooldown).UtcTicks
        );
    }

    private async Task<GhostSessionAcquireResult> AcquireRequiredSessionAsync(
        string playerAccountId,
        BppGameAuthSnapshot? gameAuth,
        bool forceRefresh,
        CancellationToken cancellationToken
    )
    {
        var session = await AcquireSessionAsync(
                playerAccountId,
                gameAuth,
                forceRefresh,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (!session.Succeeded)
            return session;
        if (string.IsNullOrWhiteSpace(session.Token))
            return GhostSessionAcquireResult.Failed(
                GhostBattleSyncResult.Failure(
                    "game_auth_unavailable",
                    HistoryPanelGhostSyncReasonCode.IdentityUnavailable
                )
            );
        return session;
    }

    private async Task<GhostRefreshResult> RefreshReferenceAsync(
        GhostBundleReference reference,
        BppGameAuthSnapshot? gameAuth,
        CancellationToken cancellationToken
    )
    {
        if (
            _gameAuthReader != null
            && !string.IsNullOrWhiteSpace(reference.UploaderAccountId)
            && !string.IsNullOrWhiteSpace(reference.RemoteBattleId)
            && !string.IsNullOrWhiteSpace(reference.BundleId)
        )
        {
            var session = await AcquireSessionAsync(
                    reference.LocalPlayerAccountId,
                    gameAuth,
                    forceRefresh: false,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (!session.Succeeded)
                return GhostRefreshResult.Transient(
                    session.Failure.Error ?? "ghost_session_failed",
                    session.Failure.Exception
                );

            if (!string.IsNullOrWhiteSpace(session.Token))
            {
                var resolved = await _modApiSession
                    .ResolveGhostBattleAsync(
                        session.Token!,
                        reference.UploaderAccountId,
                        reference.RemoteBattleId,
                        reference.BundleId,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (!resolved.Succeeded && session.UsedCached && resolved.StatusCode is 401 or 409)
                {
                    var refreshed = await AcquireSessionAsync(
                            reference.LocalPlayerAccountId,
                            gameAuth,
                            forceRefresh: true,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    if (!refreshed.Succeeded)
                        return GhostRefreshResult.Transient(
                            refreshed.Failure.Error ?? "ghost_session_failed",
                            refreshed.Failure.Exception
                        );
                    if (!string.IsNullOrWhiteSpace(refreshed.Token))
                        resolved = await _modApiSession
                            .ResolveGhostBattleAsync(
                                refreshed.Token!,
                                reference.UploaderAccountId,
                                reference.RemoteBattleId,
                                reference.BundleId,
                                cancellationToken
                            )
                            .ConfigureAwait(false);
                }

                if (
                    resolved.Succeeded
                    && resolved.Battle != null
                    && string.Equals(
                        resolved.Battle.OpponentAccountId,
                        reference.LocalPlayerAccountId,
                        StringComparison.Ordinal
                    )
                )
                {
                    _repository.UpsertGhostBattles(
                        reference.LocalPlayerAccountId,
                        [ToImportRow(resolved.Battle)]
                    );
                    var updated = _repository.TryGetGhostBundleReference(reference.LocalBattleId);
                    return updated != null
                        ? GhostRefreshResult.Refreshed(updated)
                        : GhostRefreshResult.Expired();
                }

                if (resolved.StatusCode == 429)
                {
                    RecordCooldown(resolved.RetryAfterSeconds);
                    return GhostRefreshResult.Transient(
                        resolved.ErrorCode ?? "rate_limited",
                        resolved.DiagnosticException
                    );
                }
                if (resolved.StatusCode is 401 or 409)
                {
                    ClearCachedSession(reference.LocalPlayerAccountId);
                    return GhostRefreshResult.Transient(
                        resolved.ErrorCode ?? "unauthorized",
                        resolved.DiagnosticException
                    );
                }
                if (resolved.StatusCode == 404 && resolved.IsBattleNotFound)
                    return GhostRefreshResult.Expired();
                if (resolved.StatusCode != 404)
                    return GhostRefreshResult.Transient(
                        resolved.ErrorCode ?? "ghost_resolve_failed",
                        resolved.DiagnosticException
                    );
            }
        }

        var result = await QueryAndPersistAsync(
                reference.LocalPlayerAccountId,
                gameAuth,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (!result.Succeeded)
            return GhostRefreshResult.Transient(
                result.Error ?? "ghost_sync_failed",
                result.Exception
            );
        var queried = _repository.TryGetGhostBundleReference(reference.LocalBattleId);
        return queried != null
            ? GhostRefreshResult.Refreshed(queried)
            : GhostRefreshResult.Expired();
    }

    private static GhostPayloadExtraction ExtractPayload(
        GhostBundleReference reference,
        byte[] bundleBytes,
        IPvpBattleEvidenceBinding evidence
    )
    {
        try
        {
            var openResult = RunBundleV6Contract.Open(bundleBytes);
            if (!openResult.Succeeded)
            {
                var runIdentityMismatch =
                    openResult.FailureKind == RunBundleOpenFailureKind.RunIdentityMismatch;
                return GhostPayloadExtraction.Failure(
                    runIdentityMismatch
                        ? "ghost_run_identity_mismatch"
                        : openResult.Reason ?? "ghost_bundle_import_failed",
                    runIdentityMismatch
                        ? HistoryPanelReplayReasonCode.GhostBattleMismatch
                        : HistoryPanelReplayReasonCode.GhostArtifactInvalid,
                    openResult.Exception
                );
            }

            var opened = openResult.Value!;
            if (
                !string.Equals(
                    opened.Bundle.Manifest.BundleId,
                    reference.BundleId,
                    StringComparison.Ordinal
                )
                || !string.Equals(
                    opened.Bundle.Manifest.Run.PlayerAccountId,
                    reference.UploaderAccountId,
                    StringComparison.Ordinal
                )
            )
                return GhostPayloadExtraction.Failure(
                    "ghost_bundle_identity_mismatch",
                    HistoryPanelReplayReasonCode.GhostBattleMismatch
                );

            if (!opened.TryGetReplayableBattle(reference.RemoteBattleId, out var battle))
                return GhostPayloadExtraction.Failure(
                    "ghost_battle_replay_incomplete",
                    HistoryPanelReplayReasonCode.GhostArtifactInvalid
                );

            var replay = new PvpReplayPayload
            {
                BattleId = reference.LocalBattleId,
                Version = battle!.Replay!.Version,
                SpawnMessageBytes = battle.Replay.SpawnMessageBytes.ToArray(),
                CombatMessageBytes = battle.Replay.CombatMessageBytes.ToArray(),
                DespawnMessageBytes = battle.Replay.DespawnMessageBytes.ToArray(),
                PlayerAttributes = battle.Replay.PlayerAttributes,
                PlayerStash = GhostManifestProjection.BuildCardDocuments(
                    battle.Replay.PlayerStash,
                    evidence
                ),
                PlayerUnlockedHandSockets = battle.Replay.PlayerUnlockedHandSockets,
                PlayerUnlockedStashSockets = battle.Replay.PlayerUnlockedStashSockets,
            };
            evidence.VerifyReplay(replay);
            var manifest = GhostManifestProjection.BuildRecorderPerspectiveManifest(
                reference,
                opened.Payload.RunId,
                battle,
                evidence
            );
            return GhostPayloadExtraction.Success(
                new GhostBattlePayload
                {
                    BattleId = reference.LocalBattleId,
                    PerspectiveVersion = 1,
                    BattleManifest = manifest,
                    ReplayPayload = replay,
                }
            );
        }
        catch (Exception ex)
        {
            return GhostPayloadExtraction.Failure(
                // Keep an invalid replay unavailable across discovery so later syncs cannot retry it indefinitely.
                "ghost_bundle_import_failed",
                HistoryPanelReplayReasonCode.GhostArtifactInvalid,
                ex
            );
        }
    }

    private static GhostBattleImportRow ToImportRow(GhostBattleImportRecord battle) =>
        new()
        {
            BattleId = battle.BattleId,
            BundleId = battle.BundleId,
            DownloadUrl = battle.DownloadUrl,
            DownloadExpiresAtUtc = battle.DownloadExpiresAtUtc,
            RecordedAtUtc = battle.RecordedAtUtc,
            Day = battle.Day,
            Hour = battle.Hour,
            EncounterId = battle.EncounterId,
            PlayerName = battle.PlayerName,
            PlayerAccountId = battle.PlayerAccountId,
            PlayerHero = battle.PlayerHero,
            PlayerRank = battle.PlayerRank,
            PlayerRating = battle.PlayerRating,
            PlayerLevel = battle.PlayerLevel,
            PlayerPrestige = battle.PlayerPrestige,
            PlayerVictories = battle.PlayerVictories,
            OpponentName = battle.OpponentName,
            OpponentHero = battle.OpponentHero,
            OpponentRank = battle.OpponentRank,
            OpponentRating = battle.OpponentRating,
            OpponentLevel = battle.OpponentLevel,
            OpponentPrestige = battle.OpponentPrestige,
            OpponentVictories = battle.OpponentVictories,
            OpponentAccountId = battle.OpponentAccountId,
            CombatKind = battle.CombatKind,
            Result = battle.Result,
            WinnerCombatantId = battle.WinnerCombatantId,
            LoserCombatantId = battle.LoserCombatantId,
            IsFinalBattle = battle.IsFinalBattle,
        };

    // The game's profile cache may throw while it is warming up. Treat that as an absent account.
    private string? ResolvePlayerAccountId()
    {
        try
        {
            return _profileAccountId()?.Trim();
        }
        catch (Exception ex)
        {
            BppLog.DebugEvent(
                new BppLogEvent(
                    BppLogFeatureScope.HistoryPanel,
                    "history_panel.ghost_identity.read_failed"
                ),
                ex,
                () => [("reason_code", HistoryPanelGhostIdentityReasonCode.ClientCacheReadFailed)]
            );
            return null;
        }
    }

    private BppGameAuthSnapshot? ResolveGameAuthSnapshot()
    {
        if (_gameAuthReader == null)
            return null;

        try
        {
            var snapshot = _gameAuthReader();
            if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.AccessToken))
                return null;
            if (
                !snapshot.IsSdk
                && (
                    string.IsNullOrWhiteSpace(snapshot.Platform)
                    || string.IsNullOrWhiteSpace(snapshot.Flavor)
                )
            )
                return null;
            return snapshot;
        }
        catch
        {
            return null;
        }
    }

    private sealed record CachedGhostSession(
        string AccountId,
        string Token,
        long ExpiresAtUtcTicks
    );

    private enum GhostRefreshOutcome
    {
        Refreshed,
        Expired,
        TransientFailure,
    }

    private readonly struct GhostRefreshResult
    {
        private GhostRefreshResult(
            GhostRefreshOutcome kind,
            GhostBundleReference? reference,
            string? error,
            Exception? exception
        )
        {
            Kind = kind;
            Reference = reference;
            Error = error;
            Exception = exception;
        }

        public GhostRefreshOutcome Kind { get; }
        public GhostBundleReference? Reference { get; }
        public string? Error { get; }
        public Exception? Exception { get; }

        public static GhostRefreshResult Refreshed(GhostBundleReference reference) =>
            new(GhostRefreshOutcome.Refreshed, reference, null, null);

        public static GhostRefreshResult Expired() =>
            new(GhostRefreshOutcome.Expired, null, "url_expired", null);

        public static GhostRefreshResult Transient(string error, Exception? exception = null) =>
            new(GhostRefreshOutcome.TransientFailure, null, error, exception);
    }

    private readonly struct GhostSessionAcquireResult
    {
        private GhostSessionAcquireResult(
            bool succeeded,
            string? token,
            bool usedCached,
            GhostBattleSyncResult failure,
            int? statusCode,
            int? retryAfterSeconds
        )
        {
            Succeeded = succeeded;
            Token = token;
            UsedCached = usedCached;
            Failure = failure;
            StatusCode = statusCode;
            RetryAfterSeconds = retryAfterSeconds;
        }

        public bool Succeeded { get; }
        public string? Token { get; }
        public bool UsedCached { get; }
        public GhostBattleSyncResult Failure { get; }
        public int? StatusCode { get; }
        public int? RetryAfterSeconds { get; }

        public static GhostSessionAcquireResult NoAuth() =>
            new(true, null, false, default, null, null);

        public static GhostSessionAcquireResult Authenticated(string token, bool usedCached) =>
            new(true, token, usedCached, default, 200, null);

        public static GhostSessionAcquireResult Failed(
            GhostBattleSyncResult failure,
            int? statusCode = null,
            int? retryAfterSeconds = null
        ) => new(false, null, false, failure, statusCode, retryAfterSeconds);
    }

    private static GhostBattleReplayDownloadResult Failure(
        string error,
        HistoryPanelReplayReasonCode reasonCode,
        Exception? exception = null
    ) => GhostBattleReplayDownloadResult.Failure(error, reasonCode, exception);

    private static GhostBattleReplayDownloadResult AvailabilityFailure(
        ReplayAvailability availability,
        Exception? exception = null
    ) =>
        GhostBattleReplayDownloadResult.Failure(
            "ghost_replay_" + ReplayAvailabilityCodec.ToStoredState(availability),
            HistoryPanelReplayReasonCode.GhostDownloadFailed,
            exception,
            availability
        );
}

public readonly struct GhostBattleSyncResult
{
    private GhostBattleSyncResult(
        bool succeeded,
        int importedCount,
        string? error,
        HistoryPanelGhostSyncReasonCode reasonCode,
        Exception? exception,
        bool discoveryLimitReached = false
    )
    {
        Succeeded = succeeded;
        ImportedCount = importedCount;
        Error = error;
        ReasonCode = reasonCode;
        Exception = exception;
        DiscoveryLimitReached = discoveryLimitReached;
    }

    public bool Succeeded { get; }
    public int ImportedCount { get; }
    public bool DiscoveryLimitReached { get; }
    public string? Error { get; }
    public HistoryPanelGhostSyncReasonCode ReasonCode { get; }
    public Exception? Exception { get; }

    public static GhostBattleSyncResult Success(int importedCount, bool discoveryLimitReached) =>
        new(
            true,
            importedCount,
            null,
            HistoryPanelGhostSyncReasonCode.Completed,
            null,
            discoveryLimitReached
        );

    public static GhostBattleSyncResult UpToDate() =>
        new(true, 0, null, HistoryPanelGhostSyncReasonCode.UpToDate, null);

    public static GhostBattleSyncResult Failure(
        string error,
        HistoryPanelGhostSyncReasonCode reasonCode,
        Exception? exception = null
    ) => new(false, 0, error, reasonCode, exception);
}

public readonly struct GhostBattleReplayDownloadResult
{
    private GhostBattleReplayDownloadResult(
        GhostBattlePayload? payload,
        GhostBundleReference? reference,
        string? error,
        HistoryPanelReplayReasonCode reasonCode,
        Exception? exception,
        ReplayAvailability? availability
    )
    {
        Payload = payload;
        Reference = reference;
        Error = error;
        ReasonCode = reasonCode;
        Exception = exception;
        Availability = availability;
    }

    public bool Succeeded => Payload != null;

    public GhostBattlePayload? Payload { get; }
    internal GhostBundleReference? Reference { get; }
    public string? Error { get; }
    public HistoryPanelReplayReasonCode ReasonCode { get; }
    public Exception? Exception { get; }

    public ReplayAvailability? Availability { get; }

    public static GhostBattleReplayDownloadResult Success(
        GhostBattlePayload payload,
        GhostBundleReference reference
    ) =>
        new(
            payload ?? throw new ArgumentNullException(nameof(payload)),
            reference,
            null,
            HistoryPanelReplayReasonCode.Completed,
            null,
            null
        );

    public static GhostBattleReplayDownloadResult Failure(
        string error,
        HistoryPanelReplayReasonCode reasonCode,
        Exception? exception = null,
        ReplayAvailability? availability = null
    ) => new(null, null, error, reasonCode, exception, availability);
}

internal readonly struct GhostPayloadExtraction
{
    private GhostPayloadExtraction(
        GhostBattlePayload? payload,
        string? error,
        HistoryPanelReplayReasonCode reasonCode,
        Exception? exception
    )
    {
        Payload = payload;
        Error = error;
        ReasonCode = reasonCode;
        Exception = exception;
    }

    internal bool Succeeded => Payload != null;
    internal GhostBattlePayload? Payload { get; }
    internal string? Error { get; }
    internal HistoryPanelReplayReasonCode ReasonCode { get; }
    internal Exception? Exception { get; }

    internal static GhostPayloadExtraction Success(GhostBattlePayload payload) =>
        new(payload, null, HistoryPanelReplayReasonCode.Completed, null);

    internal static GhostPayloadExtraction Failure(
        string error,
        HistoryPanelReplayReasonCode reasonCode,
        Exception? exception = null
    ) => new(null, error, reasonCode, exception);
}

public readonly struct GhostInboxPollResult
{
    private GhostInboxPollResult(
        bool succeeded,
        string? accountId,
        IReadOnlyList<GhostInboxItemRecord>? items,
        string? nextCursor,
        bool hasMore,
        string? error,
        HistoryPanelGhostSyncReasonCode reasonCode,
        int? statusCode,
        int? retryAfterSeconds,
        Exception? exception
    )
    {
        Succeeded = succeeded;
        AccountId = accountId;
        Items = items ?? Array.Empty<GhostInboxItemRecord>();
        NextCursor = nextCursor;
        HasMore = hasMore;
        Error = error;
        ReasonCode = reasonCode;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        Exception = exception;
    }

    public bool Succeeded { get; }
    public string? AccountId { get; }
    public IReadOnlyList<GhostInboxItemRecord> Items { get; }
    public string? NextCursor { get; }
    public bool HasMore { get; }
    public string? Error { get; }
    public HistoryPanelGhostSyncReasonCode ReasonCode { get; }
    public int? StatusCode { get; }
    public int? RetryAfterSeconds { get; }
    public Exception? Exception { get; }

    public static GhostInboxPollResult Success(
        string accountId,
        IReadOnlyList<GhostInboxItemRecord> items,
        string? nextCursor,
        bool hasMore
    ) =>
        new(
            true,
            accountId,
            items,
            nextCursor,
            hasMore,
            null,
            HistoryPanelGhostSyncReasonCode.Completed,
            200,
            null,
            null
        );

    public static GhostInboxPollResult Failure(
        string error,
        HistoryPanelGhostSyncReasonCode reasonCode,
        int? statusCode = null,
        int? retryAfterSeconds = null,
        Exception? exception = null
    ) =>
        new(
            false,
            null,
            null,
            null,
            false,
            error,
            reasonCode,
            statusCode,
            retryAfterSeconds,
            exception
        );
}

public readonly struct GhostBattleResolveImportResult
{
    private GhostBattleResolveImportResult(
        bool succeeded,
        string? localBattleId,
        GhostBattleImportRecord? battle,
        string? error,
        HistoryPanelGhostSyncReasonCode reasonCode,
        int? statusCode,
        int? retryAfterSeconds,
        Exception? exception
    )
    {
        Succeeded = succeeded;
        LocalBattleId = localBattleId;
        Battle = battle;
        Error = error;
        ReasonCode = reasonCode;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        Exception = exception;
    }

    public bool Succeeded { get; }
    public string? LocalBattleId { get; }
    public GhostBattleImportRecord? Battle { get; }
    public string? Error { get; }
    public HistoryPanelGhostSyncReasonCode ReasonCode { get; }
    public int? StatusCode { get; }
    public int? RetryAfterSeconds { get; }
    public Exception? Exception { get; }

    public static GhostBattleResolveImportResult Success(
        string localBattleId,
        GhostBattleImportRecord battle
    ) =>
        new(
            true,
            localBattleId,
            battle,
            null,
            HistoryPanelGhostSyncReasonCode.Completed,
            200,
            null,
            null
        );

    public static GhostBattleResolveImportResult Failure(
        string error,
        HistoryPanelGhostSyncReasonCode reasonCode,
        int? statusCode = null,
        int? retryAfterSeconds = null,
        Exception? exception = null
    ) => new(false, null, null, error, reasonCode, statusCode, retryAfterSeconds, exception);
}

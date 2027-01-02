#nullable enable
namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public enum ExternalGhostSessionKind
{
    Unavailable = 0,
    SignedOut = 1,
    SignedIn = 2,
}

public readonly record struct ExternalGhostSessionSnapshot(
    ExternalGhostSessionKind Kind,
    string? AccountId = null,
    string? GameToken = null,
    string AuthProvider = "sdk",
    string? Platform = null,
    string? Flavor = null,
    bool UploadEligible = false,
    string? GamePath = null,
    string? Locale = null
);

public sealed record ExternalGhostTap(
    string TapId,
    string Locator,
    string? AccountId,
    long ExpiresAtMs,
    long TappedAtMs
);

public enum ExternalGhostTapPeekStatus
{
    Unavailable = 0,
    None = 1,
    Present = 2,
}

public readonly record struct ExternalGhostTapPeek(
    ExternalGhostTapPeekStatus Status,
    ExternalGhostTap? Tap = null
);

public readonly record struct ExternalGhostSyncOutcome(bool Accepted, bool OfflineDisablePersisted);

public interface IExternalGhostPushBridge : IDisposable
{
    bool IsAvailable { get; }

    GhostPushUiState ReadUiState(string? currentAccountId);

    ExternalGhostTapPeek PeekTap();

    Task<bool> HasTapHintAsync(CancellationToken ct);

    Task<GhostTapCommitValidity> VerifyTapStillCurrentAsync(
        string expectedTapId,
        CancellationToken ct
    );

    Task<ExternalGhostSyncOutcome> SyncSessionAsync(
        ExternalGhostSessionSnapshot session,
        CancellationToken ct
    );

    Task<bool> SetEnabledAsync(bool enable, bool replace, string? accountId, CancellationToken ct);

    Task<bool> TryAckTapAsync(string tapId, CancellationToken ct);
}

public abstract class DirectGhostPushBridge : IExternalGhostPushBridge
{
    public abstract bool IsAvailable { get; }

    public abstract GhostPushUiState ReadUiState(string? currentAccountId);

    public abstract bool SetEnabled(bool enable, bool replace);

    public abstract bool SyncSession(ExternalGhostSessionSnapshot session);

    public abstract ExternalGhostTapPeek PeekTap();

    public abstract bool TryAckTap(string tapId);

    public Task<bool> HasTapHintAsync(CancellationToken ct) => Task.FromResult(false);

    public Task<bool> TryAckTapAsync(string tapId, CancellationToken ct) =>
        Task.FromResult(TryAckTap(tapId));

    public Task<bool> SetEnabledAsync(
        bool enable,
        bool replace,
        string? accountId,
        CancellationToken ct
    ) => Task.FromResult(SetEnabled(enable, replace));

    public Task<ExternalGhostSyncOutcome> SyncSessionAsync(
        ExternalGhostSessionSnapshot session,
        CancellationToken ct
    ) => Task.FromResult(new ExternalGhostSyncOutcome(SyncSession(session), false));

    public Task<GhostTapCommitValidity> VerifyTapStillCurrentAsync(
        string expectedTapId,
        CancellationToken ct
    )
    {
        var peek = PeekTap();
        return Task.FromResult(
            peek.Status == ExternalGhostTapPeekStatus.Unavailable
                ? GhostTapCommitValidity.TransientlyUnavailable
            : peek.Status == ExternalGhostTapPeekStatus.Present && peek.Tap?.TapId == expectedTapId
                ? GhostTapCommitValidity.Valid
            : GhostTapCommitValidity.Invalidated
        );
    }

    public void Dispose() { }
}

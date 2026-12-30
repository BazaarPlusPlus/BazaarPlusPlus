#nullable enable
namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public enum GhostPushPermissionState
{
    Unknown = 0,
    Denied = 1,
    Authorized = 2,
}

public sealed record GhostPushStoredCredentials(
    string InstallationId,
    string Generation,
    string RevokeSecret,
    string AccountId,
    string ApnsTokenHash,
    long ExpiresAtMs,
    int RegistrationVersion
);

public interface IGhostPushPlatformBridge
{
    bool IsAvailable { get; }

    GhostPushPermissionState GetPermissionState();

    void RequestPermissionAndRegister();

    string? TryGetApnsTokenHex();

    string? TryDequeuePendingLocator();

    GhostPushStoredCredentials? LoadStoredCredentials();

    bool SaveStoredCredentials(GhostPushStoredCredentials credentials);

    bool ClearStoredCredentials();
}

#nullable enable
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.Localization;
using UnityEngine;

namespace BazaarPlusPlus.Game.HistoryPanel;

internal interface IGhostPushHostObserver
{
    GhostPushUiState ReadUiState();

    bool Toggle(bool enable);
}

internal sealed class DesktopGhostPushObserver : MonoBehaviour, IGhostPushHostObserver
{
    private readonly GameStateProbe _gameStateProbe = new();
    private ExternalGhostPushDriver? _driver;
    private string? _gameRootPath;
    private string? _lastConfirmedAccountHint;

    public void Initialize(
        IExternalGhostPushBridge bridge,
        GhostBattleSyncService syncService,
        IRunContext runContext,
        Func<ISavedReplayRuntime?> savedReplays,
        Func<bool> lobbyActive,
        string replayDirectoryPath,
        Action closeOpenPanel,
        Action<string> onBattleImported,
        string? gameRootPath
    )
    {
        _driver?.Dispose();
        _gameRootPath = gameRootPath;
        _driver = new ExternalGhostPushDriver(
            bridge,
            syncService,
            runContext,
            savedReplays,
            fullRunReplayActive: () => FullRunReplayGuard.IsActive,
            lobbyActive: () =>
            {
                try
                {
                    return lobbyActive() && !global::SceneLoader.IsTransitioning;
                }
                catch
                {
                    return false;
                }
            },
            replayDirectoryPath,
            closeOpenPanel,
            onBattleImported,
            ProbeLiveSession,
            IsLiveInGameRunOrSpectating
        );
    }

    public GhostPushUiState ReadUiState() => _driver?.ReadUiState() ?? GhostPushUiState.Unavailable;

    public bool Toggle(bool enable) => _driver?.Toggle(enable) == true;

    private void Update() => _driver?.Tick(Time.unscaledTime);

    private void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus)
            _driver?.NotifyWindowFocused();
    }

    private void OnDestroy()
    {
        _driver?.Dispose();
        _driver = null;
    }

    private bool IsLiveInGameRunOrSpectating()
    {
        try
        {
            return _gameStateProbe.ComputeIsInGameRun()
                || TournamentSpectateState.IsSpectatingOrFailClosed();
        }
        catch
        {
            return true;
        }
    }

    private ExternalGhostSessionSnapshot ProbeLiveSession()
    {
        try
        {
            var accountId = BppClientCacheBridge.TryGetProfileAccountId()?.Trim();
            var auth = BppGameAuthBridge.TryRead();
            string? locale = null;
            try
            {
                locale = L.CurrentLanguageCode;
            }
            catch { }

            if (
                !string.IsNullOrEmpty(accountId)
                && auth != null
                && !string.IsNullOrWhiteSpace(auth.AccessToken)
            )
            {
                _lastConfirmedAccountHint = accountId;
                return new ExternalGhostSessionSnapshot(
                    ExternalGhostSessionKind.SignedIn,
                    AccountId: accountId,
                    GameToken: auth.AccessToken.Trim(),
                    AuthProvider: auth.IsSdk ? "sdk" : "legacy",
                    Platform: auth.IsSdk ? null : auth.Platform,
                    Flavor: auth.IsSdk ? null : auth.Flavor,
                    UploadEligible: true,
                    GamePath: _gameRootPath,
                    Locale: locale
                );
            }

            if (
                string.IsNullOrEmpty(accountId)
                && auth == null
                && _lastConfirmedAccountHint != null
                && BppGameAuthBridge.HasSdkAuthRuntime()
            )
            {
                return new ExternalGhostSessionSnapshot(
                    ExternalGhostSessionKind.SignedOut,
                    UploadEligible: true,
                    GamePath: _gameRootPath,
                    Locale: locale
                );
            }

            return new ExternalGhostSessionSnapshot(
                ExternalGhostSessionKind.Unavailable,
                UploadEligible: true,
                GamePath: _gameRootPath,
                Locale: locale
            );
        }
        catch
        {
            return new ExternalGhostSessionSnapshot(
                ExternalGhostSessionKind.Unavailable,
                UploadEligible: true,
                GamePath: _gameRootPath
            );
        }
    }
}

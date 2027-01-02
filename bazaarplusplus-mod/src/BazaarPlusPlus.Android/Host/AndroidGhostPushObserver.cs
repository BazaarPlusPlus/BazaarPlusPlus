#nullable enable
using System.Globalization;
using System.Runtime.CompilerServices;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;

namespace BazaarPlusPlus.Android.Host;

/// <summary>
/// Thin frame-driven Android observer that synchronizes the live game session into Java's
/// single-writer Ghost Push coordinator and routes tapped notifications into single-battle replay.
/// </summary>
internal sealed class AndroidGhostPushObserver : IDisposable
{
    private readonly AndroidGameStateProbe _gameStateProbe = new();
    private readonly ExternalGhostPushDriver _driver;

    public AndroidGhostPushObserver(
        DirectGhostPushBridge bridge,
        GhostBattleSyncService syncService,
        IRunContext runContext,
        Func<ISavedReplayRuntime?> savedReplays,
        Func<bool> fullRunReplayActive,
        Func<bool> lobbyActive,
        string replayDirectoryPath,
        Action closeOpenPanel,
        Action<string> onBattleImported,
        Func<ExternalGhostSessionSnapshot>? sessionProbe = null,
        Func<bool>? liveInGameOrSpectatingOverride = null
    )
    {
        _driver = new ExternalGhostPushDriver(
            bridge,
            syncService,
            runContext,
            savedReplays,
            fullRunReplayActive,
            () =>
                lobbyActive()
                && (liveInGameOrSpectatingOverride != null || !IsIl2CppSceneTransitioning()),
            replayDirectoryPath,
            closeOpenPanel,
            onBattleImported,
            sessionProbe ?? ProbeLiveSession,
            liveInGameOrSpectatingOverride ?? IsLiveInGameRunOrSpectating
        );
    }

    public GhostPushUiState ReadUiState() => _driver.ReadUiState();

    public bool Toggle(bool enable) => _driver.Toggle(enable);

    public void Dispose() => _driver.Dispose();

    public void Tick(float nowSeconds)
    {
        using var scope = AndroidMainThread.Host.Enter();
        _driver.Tick(nowSeconds);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsIl2CppSceneTransitioning() => Il2Cpp.SceneLoader.IsTransitioning;

    private bool IsLiveInGameRunOrSpectating()
    {
        try
        {
            return _gameStateProbe.ComputeIsInGameRun()
                || AndroidGameStateProbe.IsSpectatingOrFailClosed();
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
            var session = AndroidClientCache.Session;
            if (session == null)
                return new ExternalGhostSessionSnapshot(ExternalGhostSessionKind.Unavailable);
            var rawId = AndroidGameIds.Unboxed(() => session.AccountId);
            var rawToken = session.AccessToken;
            if (rawId is > 0 && !string.IsNullOrWhiteSpace(rawToken))
            {
                return new ExternalGhostSessionSnapshot(
                    ExternalGhostSessionKind.SignedIn,
                    rawId.Value.ToString(CultureInfo.InvariantCulture),
                    rawToken.Trim(),
                    "sdk"
                );
            }
            if (rawId is not > 0 && string.IsNullOrWhiteSpace(rawToken))
                return new ExternalGhostSessionSnapshot(ExternalGhostSessionKind.SignedOut);
            return new ExternalGhostSessionSnapshot(ExternalGhostSessionKind.Unavailable);
        }
        catch
        {
            return new ExternalGhostSessionSnapshot(ExternalGhostSessionKind.Unavailable);
        }
    }
}

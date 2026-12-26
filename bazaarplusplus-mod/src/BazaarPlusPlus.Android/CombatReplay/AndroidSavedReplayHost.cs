using BazaarPlusPlus.Android.CombatReplay.Bootstrap;
using BazaarPlusPlus.Android.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;

namespace BazaarPlusPlus.Android.CombatReplay;

internal sealed class AndroidSavedReplayHost : ISavedReplayHost
{
    private readonly SavedReplayOfferCache _offers;
    private readonly AndroidReplayOpponent _opponent = new();
    private long _starts;
    private long _startFailures;
    private long _exitsHandled;
    private long _menuReturns;

    public AndroidSavedReplayHost(SavedReplayCatalog saved)
    {
        if (saved == null)
            throw new ArgumentNullException(nameof(saved));
        _offers = new SavedReplayOfferCache(saved.HasSavedReplay);
    }

    public long Starts => Interlocked.Read(ref _starts);

    public long StartFailures => Interlocked.Read(ref _startFailures);

    public long ExitsHandled => Interlocked.Read(ref _exitsHandled);

    public long MenuReturns => Interlocked.Read(ref _menuReturns);

    public IDisposable EnterHostContext() => AndroidMainThread.Host.Enter();

    public float Now => UnityEngine.Time.realtimeSinceStartup;

    public bool InReplayState => IsInReplayState();

    public bool IsSpectating => AndroidGameStateProbe.IsSpectating();

    public bool LobbyLoaded => AndroidLobbyScene.IsLoaded();

    public bool RecordsVideo => false;

    // Keep the fallback outside the cache so a transient probe failure can be retried.
    public bool CanOfferSavedReplay(string battleId)
    {
        try
        {
            return _offers.CanOffer(battleId, Now);
        }
        catch (Exception exception)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Android,
                    "android.replay.catalog_read_failed",
                    storm: ["reason_code"]
                ),
                exception,
                ("reason_code", exception.GetType().Name)
            );
            return false;
        }
    }

    public void ForgetOffer(string battleId) => _offers.Forget(battleId);

    public ISavedReplayStart BeginStart(
        PvpBattleManifest manifest,
        PvpReplayPayload payload,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        var sequence = AndroidCombatReplayLoader.Load(payload);
        AndroidReplayPlaybackUi.ClearBoardUi();
        return new AndroidSavedReplayStart(manifest, sequence, outcome, _opponent);
    }

    public ReplayPlaybackCleanupStep[] CleanupSteps(
        SavedReplayCleanupPath path,
        string? battleId
    ) =>
        path == SavedReplayCleanupPath.StartFailed
            ?
            [
                new("opponent_portrait", () => _opponent.Cleanup(battleId)),
                new("hero_restore", _opponent.RestoreSelectedHeroOverride),
            ]
            :
            [
                new("hero_restore", _opponent.RestoreSelectedHeroOverride),
                new("opponent_portrait", () => _opponent.Cleanup(battleId)),
                new("playback_ui", AndroidReplayPlaybackUi.ClearBoardUi),
            ];

    public void ReturnToMainMenu()
    {
        var runManager =
            Services.Get<Il2Cpp.RunManager>()
            ?? throw new InvalidOperationException("RunManager is unavailable.");
        runManager.ReturnToMainMenu();
    }

    public void Notify(in SavedReplayNotice notice)
    {
        switch (notice.Kind)
        {
            case SavedReplayNoticeKind.StartBegun:
                Interlocked.Increment(ref _starts);
                BppLog.InfoEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.replay.start_requested"),
                    ("battle_id", notice.BattleId, BppLogCorrelationPolicy.Short),
                    ("source", notice.Source),
                    ("from_lobby", !AndroidReplayBootstrap.IsBootstrapReady())
                );
                break;
            case SavedReplayNoticeKind.StartFailed:
                Interlocked.Increment(ref _startFailures);
                break;
            case SavedReplayNoticeKind.ExitRequested:
                BppLog.InfoEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.replay.exit_requested"),
                    ("decision", notice.ExitOutcome)
                );
                if (notice.ExitOutcome == SavedReplayExitOutcome.Proceed)
                    Interlocked.Increment(ref _exitsHandled);
                break;
            case SavedReplayNoticeKind.MenuReturnStarted:
                Interlocked.Increment(ref _menuReturns);
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Android,
                        "android.replay.menu_return_started"
                    ),
                    ("battle_id", notice.BattleId, BppLogCorrelationPolicy.Short),
                    ("end_reason_code", notice.EndReason)
                );
                break;
            case SavedReplayNoticeKind.MenuReturnSettled:
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Android,
                        "android.replay.menu_return_observed"
                    ),
                    ("battle_id", notice.BattleId, BppLogCorrelationPolicy.Short),
                    ("decision", notice.TimedOut ? "complete_timeout" : "complete_confirmed"),
                    ("scene", AndroidLobbyScene.Describe())
                );
                break;
        }
    }

    internal static bool IsInReplayState()
    {
        try
        {
            return AppState.CurrentState?.TryCast<ReplayState>() != null;
        }
        catch
        {
            return false;
        }
    }
}

internal sealed class AndroidSavedReplayStart(
    PvpBattleManifest manifest,
    CombatSequenceMessages sequence,
    IReplayPlaybackOutcomeSink outcome,
    AndroidReplayOpponent opponent
) : ISavedReplayStart
{
    private AndroidReplayBootstrapContext? _context;

    private EHero? _replayPlayerHero;

    public void Prepare()
    {
        opponent.Cleanup(outcome.BattleId);
        _replayPlayerHero = opponent.ApplySelectedHeroOverride(manifest.Participants?.PlayerHero);
        Data.ResetRunData();
        if (_replayPlayerHero is { } hero && hero != EHero.Common && Data.Run?.Player is { } player)
            player.Hero = hero;
    }

    public bool NeedsBootstrap => !AndroidReplayBootstrap.IsBootstrapReady();

    public async Task<bool> BootstrapAsync()
    {
        var bootstrappedFromLobby = await AndroidReplayBootstrap.EnsureBootstrapReadyAsync(
            outcome.BattleId,
            _replayPlayerHero
        );
        opponent.RestoreWarmPortrait = !bootstrappedFromLobby && _replayPlayerHero.HasValue;
        _context = AndroidReplayBootstrap.ResolveDependencies();
        return bootstrappedFromLobby;
    }

    public async Task PrepareOpponentAsync()
    {
        opponent.EnsureOpponentIdentity(manifest, sequence.SpawnMessage, outcome);
        await opponent.EnsureTemporaryPortraitAsync(manifest, outcome);
    }

    public Task InjectAsync(Func<ReplayPlaybackPublishOutcome> publishStarting) =>
        AndroidReplayBootstrap.InjectSavedReplayAsync(
            _context ?? throw new InvalidOperationException("Replay bootstrap did not resolve."),
            manifest,
            sequence,
            outcome,
            publishStarting
        );

    public Task<ReplayBootstrapRollback> RollbackBootstrapAsync() =>
        AndroidReplayBootstrap.RollbackBootstrapAsync(outcome);
}

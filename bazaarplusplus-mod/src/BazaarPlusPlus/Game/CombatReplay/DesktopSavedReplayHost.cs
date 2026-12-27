#nullable enable
using BazaarPlusPlus.Game.CombatReplay.Bootstrap;
using BazaarPlusPlus.Game.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Game.CombatReplay.Warmup;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.GameInterop;
using TheBazaar;
using TheBazaar.AppFramework;
using UnityEngine;

namespace BazaarPlusPlus.Game.CombatReplay;

internal sealed class DesktopSavedReplayHost : ISavedReplayHost
{
    private readonly SavedReplayOfferCache _offers;
    private readonly ReplayPlayerHeroOverride _playerHero = new();
    private readonly OpponentPortraitController _portrait;
    private readonly CombatReplayLoader _loader = new();
    private readonly Action _resetManagedRecordingUi;
    private readonly Func<bool> _isSpectating;

    public DesktopSavedReplayHost(
        SavedReplayCatalog catalog,
        OpponentPortraitController portrait,
        Action resetManagedRecordingUi,
        Func<bool>? isSpectating = null
    )
    {
        if (catalog == null)
            throw new ArgumentNullException(nameof(catalog));
        _offers = new SavedReplayOfferCache(catalog.HasSavedReplay);
        _portrait = portrait ?? throw new ArgumentNullException(nameof(portrait));
        _resetManagedRecordingUi =
            resetManagedRecordingUi
            ?? throw new ArgumentNullException(nameof(resetManagedRecordingUi));
        _isSpectating = isSpectating ?? TournamentSpectateState.IsSpectating;
    }

    // Unity calls the desktop on its main thread with no context to install.
    public IDisposable EnterHostContext() => NoContext.Instance;

    public float Now => Time.realtimeSinceStartup;

    public bool InReplayState => AppState.CurrentState is ReplayState;

    public bool IsSpectating => _isSpectating();

    public bool LobbyLoaded => SceneLoader.IsSceneLoaded(SceneID.HeroSelectScene);

    public bool RecordsVideo => true;

    // A read failure still reaches History; the shared cache never remembers exceptions.
    public bool CanOfferSavedReplay(string battleId) => _offers.CanOffer(battleId, Now);

    public void ForgetOffer(string battleId) => _offers.Forget(battleId);

    public ISavedReplayStart BeginStart(
        PvpBattleManifest manifest,
        PvpReplayPayload payload,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        // MessagePack decode is the heavy part of startup and can overlap Unity board bootstrap on a pool thread.
        var sequence = Task.Run(() => _loader.Load(payload));
        // A start that fails before BootstrapAsync never awaits the decode; observe its fault.
        _ = sequence.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
        PlaybackUiState.InitializedBoardUiControllers.Clear();
        return new DesktopSavedReplayStart(manifest, sequence, outcome, _portrait, _playerHero);
    }

    public ReplayPlaybackCleanupStep[] CleanupSteps(
        SavedReplayCleanupPath path,
        string? battleId
    ) =>
        path == SavedReplayCleanupPath.StartFailed
            ?
            [
                new("opponent_portrait", () => _portrait.Cleanup(battleId)),
                new("music", ReplayMusic.Session.Exit),
                new("hero_restore", _playerHero.Restore),
                new("opening_state", ReplayOpeningStateRestorer.Cleanup),
            ]
            :
            [
                new("music", ReplayMusic.Session.Exit),
                new("hero_restore", _playerHero.Restore),
                new("opponent_portrait", () => _portrait.Cleanup(battleId)),
                new("playback_ui", PlaybackUiState.InitializedBoardUiControllers.Clear),
                new("opening_state", ReplayOpeningStateRestorer.Cleanup),
            ];

    public void ReturnToMainMenu()
    {
        var runManager =
            Services.Get<RunManager>()
            ?? throw new InvalidOperationException("RunManager is unavailable.");
        runManager.ReturnToMainMenu();
    }

    public void Notify(in SavedReplayNotice notice)
    {
        if (notice.Kind is SavedReplayNoticeKind.Accepted or SavedReplayNoticeKind.Completed)
            _resetManagedRecordingUi();
        // The Exit prefix runs before the game leaves ReplayState and fades its music. Audio cleanup waits for the settled return.
        if (
            notice.Kind
                is SavedReplayNoticeKind.MenuReturnSettled
                    or SavedReplayNoticeKind.Completed
            && !InReplayState
            && notice.BattleId != null
        )
            AudioBankWarmer.ReleaseOwnedBanks(notice.BattleId);
    }

    private sealed class NoContext : IDisposable
    {
        public static readonly NoContext Instance = new();

        public void Dispose() { }
    }
}

internal sealed class DesktopSavedReplayStart(
    PvpBattleManifest manifest,
    Task<CombatSequenceMessages> decode,
    IReplayPlaybackOutcomeSink outcome,
    OpponentPortraitController portrait,
    ReplayPlayerHeroOverride playerHero
) : ISavedReplayStart
{
    private ReplayBootstrapContext? _context;
    private CombatSequenceMessages? _sequence;

    private CombatSequenceMessages Sequence =>
        _sequence ?? throw new InvalidOperationException("The replay payload was not decoded.");

    public void Prepare()
    {
        ReplayOpeningStateRestorer.Cleanup();
        portrait.Cleanup(outcome.BattleId);
        playerHero.Apply(manifest.Participants?.PlayerHero);
        playerHero.ResetRunData();
    }

    public bool NeedsBootstrap => !ReplayBootstrap.IsBootstrapReady();

    public async Task<bool> BootstrapAsync()
    {
        var bootstrappedFromLobby = await ReplayBootstrap.EnsureBootstrapReadyAsync(playerHero);
        if (!bootstrappedFromLobby)
            playerHero.MarkWarmBoard();
        _context = ReplayBootstrap.ResolveDependencies(outcome);
        _sequence = await decode;
        return bootstrappedFromLobby;
    }

    public async Task PrepareOpponentAsync()
    {
        portrait.EnsureOpponentIdentity(manifest, Sequence.SpawnMessage, outcome);
        await portrait.EnsureTemporaryOpponentPortraitAsync(manifest, outcome);
    }

    public Task InjectAsync(Func<ReplayPlaybackPublishOutcome> publishStarting) =>
        ReplayBootstrap.InjectSavedReplayAsync(
            _context ?? throw new InvalidOperationException("Replay bootstrap did not resolve."),
            manifest,
            Sequence,
            outcome,
            publishStarting
        );

    public Task<ReplayBootstrapRollback> RollbackBootstrapAsync() =>
        ReplayBootstrap.RollbackBootstrapAsync(outcome);
}

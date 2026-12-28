#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.Heroes;
using TheBazaar;
using TheBazaar.UI.EndOfRun;

namespace BazaarPlusPlus.Game.Screenshots;

internal interface IEndOfRunCaptureWorkflow
{
    bool ShouldBlockContinue(EndOfRunScreenController screen);
    void ObserveRevealStarted(EndOfRunSummaryController summary);
}

internal sealed class EndOfRunCaptureWorkflow : IEndOfRunCaptureWorkflow, IDisposable
{
    private const string TransitionCountFieldName = "_transitionCount";
    private const float SteadyContextRefreshIntervalSeconds = 1f;
    private readonly IBppServices _services;
    private readonly EndOfRunCaptureWorkflowCore<EndOfRunScreenController> _core;
    private readonly Func<bool> _isSpectating;
    private readonly Func<bool> _hasDeferredEndRun;
    private readonly Func<(EHero? Hero, int? Victories)?> _readDeferredEndRun;
    private readonly Func<EHero?> _readLivePlayerHero;
    private readonly Func<float>? _readUnscaledTime;
    private readonly Func<object?>? _readCurrentAppState;
    private EndOfRunCaptureDriver? _driver;
    private string? _bufferedRunId;
    private string? _bufferedHeroName;
    private RunBasicsSnapshot? _bufferedBasics;
    private bool _sawSpectatingSinceLocalRun;
    private bool _hasBufferedContext;
    private object? _lastObservedAppState;
    private float _lastContextRefreshAt;
    private float _nextContextRefreshAt;
    private EHero _canonicalHeroIdSource;
    private string? _canonicalHeroId;
    private bool _disposed;

    internal EndOfRunCaptureWorkflow(IBppServices services)
        : this(
            services,
            TournamentSpectateState.IsSpectating,
            TournamentSpectateState.HasDeferredEndRun,
            TournamentSpectateState.TryReadDeferredEndRun,
            static () => Data.Run?.Player?.Hero,
            static () => UnityEngine.Time.unscaledTime,
            static () => AppState.CurrentState
        ) { }

    internal EndOfRunCaptureWorkflow(
        IBppServices services,
        Func<bool> isSpectating,
        Func<bool> hasDeferredEndRun,
        Func<(EHero? Hero, int? Victories)?> readDeferredEndRun,
        Func<EHero?> readLivePlayerHero,
        Func<float>? readUnscaledTime = null,
        Func<object?>? readCurrentAppState = null
    )
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _isSpectating = isSpectating ?? throw new ArgumentNullException(nameof(isSpectating));
        _hasDeferredEndRun =
            hasDeferredEndRun ?? throw new ArgumentNullException(nameof(hasDeferredEndRun));
        _readDeferredEndRun =
            readDeferredEndRun ?? throw new ArgumentNullException(nameof(readDeferredEndRun));
        _readLivePlayerHero =
            readLivePlayerHero ?? throw new ArgumentNullException(nameof(readLivePlayerHero));
        _readUnscaledTime = readUnscaledTime;
        _readCurrentAppState = readCurrentAppState;
        _core = new EndOfRunCaptureWorkflowCore<EndOfRunScreenController>(
            new EndOfRunArtifactPersistence(services, databaseOptions: null),
            new UnityEndOfRunCaptureClock(),
            new SystemEndOfRunCaptureFileSystem(),
            EndOfRunCapturePolicy.Default,
            terminal =>
            {
                _driver?.ReportSamplingDiagnostics();
                services.EventBus.Publish(terminal);
            }
        );
        RefreshBufferedRunContext();
    }

    public bool ShouldBlockContinue(EndOfRunScreenController screen)
    {
        if (_disposed || screen == null || _driver == null)
            return false;

        try
        {
            return _core.ShouldBlockContinue(screen, ReadContext());
        }
        catch (Exception ex)
        {
            _core.FailOpenUnexpected(ex);
            return false;
        }
    }

    public void ObserveRevealStarted(EndOfRunSummaryController summary)
    {
        if (_disposed || summary == null || _driver == null)
            return;

        try
        {
            var screen = summary.StateMachine;
            if (screen != null && screen.gameObject.activeInHierarchy)
            {
                _hasBufferedContext = false;
                _core.ObserveRevealStarted(screen);
            }
        }
        catch (Exception ex)
        {
            _core.FailOpenUnexpected(ex);
        }
    }

    internal void AttachDriver(EndOfRunCaptureDriver driver)
    {
        if (_disposed)
            return;
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _core.AttachSurface(driver);
    }

    internal void DetachDriver(EndOfRunCaptureDriver driver)
    {
        if (!ReferenceEquals(_driver, driver))
            return;
        _core.DetachSurface(driver);
        _driver = null;
    }

    internal void OnFrame()
    {
        if (_disposed)
            return;
        try
        {
            _core.OnFrame(ReadFrameContext());
        }
        catch (Exception ex)
        {
            _core.FailOpenUnexpected(ex);
        }
    }

    internal void ObserveSpectating()
    {
        if (_disposed || _sawSpectatingSinceLocalRun)
            return;
        _sawSpectatingSinceLocalRun = true;
        _hasBufferedContext = false;
    }

    internal void OnRunStarted()
    {
        if (_disposed)
            return;
        if (_isSpectating())
        {
            _sawSpectatingSinceLocalRun = true;
            _hasBufferedContext = false;
            return;
        }
        _sawSpectatingSinceLocalRun = false;
        _core.OnRunStarted();
        _bufferedRunId = null;
        _bufferedHeroName = null;
        _bufferedBasics = null;
        RefreshBufferedRunContext();
    }

    internal void OnEndOfRunInitializing()
    {
        if (_disposed)
            return;
        _hasBufferedContext = false;
        _core.OnEndOfRunInitializing();
    }

    internal void ObserveRunInitialized(RunInitializedObserved observed)
    {
        if (_disposed)
            return;
        if (_isSpectating())
        {
            _sawSpectatingSinceLocalRun = true;
            return;
        }
        _sawSpectatingSinceLocalRun = false;
        if (!string.IsNullOrWhiteSpace(observed.RunId))
            _bufferedRunId = observed.RunId;
        RefreshBufferedRunContext();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_driver != null)
            _core.DetachSurface(_driver);
        _driver = null;
    }

    internal static EndOfRunCaptureReadinessOutcome ReadReadiness(
        object? screen,
        bool hasSummaryRevealStarted,
        bool hasVisuallySettledCards
    )
    {
        if (screen == null)
            return Outcome(EndOfRunCaptureReadinessState.NotSummary);

        try
        {
            var reveal = EndOfRunSummaryRevealDetector.GetRevealOutcome(screen);
            if (reveal.State == EndOfRunSummaryRevealState.TargetDetectionFailed)
            {
                return Outcome(
                    EndOfRunCaptureReadinessState.UnknownTarget,
                    reveal.ReasonCode,
                    reveal.Exception
                );
            }
            if (reveal.State == EndOfRunSummaryRevealState.NotSummary)
                return Outcome(EndOfRunCaptureReadinessState.NotSummary);

            if (!TryGetTransitionCount(screen, out var transitionCount))
            {
                return Outcome(
                    hasSummaryRevealStarted
                        ? EndOfRunCaptureReadinessState.DetectionFailed
                        : EndOfRunCaptureReadinessState.RevealNotStarted,
                    ScreenshotCaptureReasonCode.TransitionFieldMissing
                );
            }
            if (transitionCount > 0)
                return Outcome(EndOfRunCaptureReadinessState.TransitionInProgress);
            if (!hasSummaryRevealStarted)
                return Outcome(EndOfRunCaptureReadinessState.RevealNotStarted);

            var state = reveal.State switch
            {
                EndOfRunSummaryRevealState.NoLoadedCards => EndOfRunCaptureReadinessState.Ready,
                EndOfRunSummaryRevealState.RevealInProgress => hasVisuallySettledCards
                && reveal.SkillsSettled
                    ? EndOfRunCaptureReadinessState.Ready
                    : EndOfRunCaptureReadinessState.RevealInProgress,
                EndOfRunSummaryRevealState.RevealComplete => EndOfRunCaptureReadinessState.Ready,
                _ => EndOfRunCaptureReadinessState.DetectionFailed,
            };
            return Outcome(
                state,
                state == EndOfRunCaptureReadinessState.DetectionFailed
                    ? reveal.ReasonCode ?? ScreenshotCaptureReasonCode.RevealProbeFailed
                    : null,
                reveal.Exception
            );
        }
        catch (Exception ex)
        {
            return Outcome(
                hasSummaryRevealStarted
                    ? EndOfRunCaptureReadinessState.DetectionFailed
                    : EndOfRunCaptureReadinessState.RevealNotStarted,
                ScreenshotCaptureReasonCode.RevealProbeFailed,
                ex
            );
        }
    }

    internal EndOfRunCaptureContext ReadContext()
    {
        RefreshBufferedRunContext();
        return BuildCaptureContext();
    }

    internal EndOfRunCaptureContext ReadFrameContext()
    {
        var currentAppState = _readCurrentAppState?.Invoke();
        var needsRefresh =
            !_hasBufferedContext
            || _readUnscaledTime == null
            || (
                _readCurrentAppState != null
                && !ReferenceEquals(currentAppState, _lastObservedAppState)
            )
            || (currentAppState is AppState appState && appState.IsEndOfRunState());

        if (!needsRefresh)
        {
            var now = _readUnscaledTime!();
            needsRefresh = now >= _nextContextRefreshAt || now < _lastContextRefreshAt;
        }

        if (needsRefresh)
            RefreshBufferedRunContext(currentAppState);

        return BuildCaptureContext();
    }

    private EndOfRunCaptureContext BuildCaptureContext() =>
        new(
            _driver?.IsAvailable == true
                && EndOfRunScreenshotSettingsPolicy.IsEnabledOrForced(_services.Config),
            _bufferedRunId,
            _bufferedHeroName
        );

    internal ScreenshotCaptureMetadata CaptureMetadata()
    {
        RefreshBufferedRunContext();
        var spectating = _isSpectating();
        var hasDeferred = _hasDeferredEndRun();
        if (!spectating && !hasDeferred && !_sawSpectatingSinceLocalRun)
            return ScreenshotCaptureMetadata.Capture(_services.RunSnapshot);

        var deferred = hasDeferred ? _readDeferredEndRun() : null;
        var hero = deferred?.Hero is { } deferredHero
            ? CanonicalHeroId(deferredHero)
            : _bufferedHeroName ?? _bufferedBasics?.Hero;
        var rank = _services.RunSnapshot.TryGetRankSnapshot(hero, out var ranking) ? ranking : null;
        var position = _services.RunSnapshot.TryGetLeaderboardPosition(out var placement)
            ? placement
            : null;
        var victories = deferred?.Victories ?? _bufferedBasics?.Victories;
        return new ScreenshotCaptureMetadata(
            _bufferedBasics?.Day,
            victories,
            hero,
            rank?.Rank,
            rank?.Rating,
            position
        );
    }

    private void RefreshBufferedRunContext() =>
        RefreshBufferedRunContext(_readCurrentAppState?.Invoke());

    private void RefreshBufferedRunContext(object? currentAppState)
    {
        _lastObservedAppState = currentAppState;
        if (_readUnscaledTime != null)
        {
            var now = _readUnscaledTime();
            _lastContextRefreshAt = now;
            _nextContextRefreshAt = now + SteadyContextRefreshIntervalSeconds;
        }
        _hasBufferedContext = true;

        if (_isSpectating())
        {
            _sawSpectatingSinceLocalRun = true;
            return;
        }

        if (_hasDeferredEndRun())
        {
            var deferred = _readDeferredEndRun();
            if (deferred?.Hero is { } deferredHero)
                _bufferedHeroName = CanonicalHeroId(deferredHero);
            if (deferred?.Victories is { } deferredVictories)
            {
                _bufferedBasics = new RunBasicsSnapshot
                {
                    Day = _bufferedBasics?.Day,
                    Hour = _bufferedBasics?.Hour,
                    Victories = deferredVictories,
                    Losses = _bufferedBasics?.Losses,
                    Hero = _bufferedHeroName ?? _bufferedBasics?.Hero,
                    GameMode = _bufferedBasics?.GameMode,
                };
            }
            return;
        }

        if (_sawSpectatingSinceLocalRun)
            return;

        var runId = _services.RunContext.CurrentServerRunId;
        if (!string.IsNullOrWhiteSpace(runId))
            _bufferedRunId = runId;

        var heroName = _readLivePlayerHero() is { } liveHero ? CanonicalHeroId(liveHero) : null;
        if (!string.IsNullOrWhiteSpace(heroName))
            _bufferedHeroName = heroName;

        if (_services.RunSnapshot.TryGetRunBasics(out var basics))
        {
            _bufferedBasics = basics;
            if (
                string.IsNullOrWhiteSpace(_bufferedHeroName)
                && !string.IsNullOrWhiteSpace(basics.Hero)
            )
                _bufferedHeroName = basics.Hero;
        }
    }

    private string CanonicalHeroId(EHero hero)
    {
        if (_canonicalHeroId != null && _canonicalHeroIdSource == hero)
            return _canonicalHeroId;

        _canonicalHeroIdSource = hero;
        _canonicalHeroId = TheDragonsHeroIdentity.ToCanonicalId(hero);
        return _canonicalHeroId;
    }

    private static bool TryGetTransitionCount(object screen, out int transitionCount)
    {
        transitionCount = 0;
        var field = EndOfRunSummaryRevealDetector.FindCachedField(
            screen.GetType(),
            TransitionCountFieldName
        );
        if (field == null)
            return false;

        transitionCount = (int?)field.GetValue(screen) ?? 0;
        return true;
    }

    private static EndOfRunCaptureReadinessOutcome Outcome(
        EndOfRunCaptureReadinessState state,
        ScreenshotCaptureReasonCode? reasonCode = null,
        Exception? exception = null
    ) => new(state, reasonCode, exception);
}

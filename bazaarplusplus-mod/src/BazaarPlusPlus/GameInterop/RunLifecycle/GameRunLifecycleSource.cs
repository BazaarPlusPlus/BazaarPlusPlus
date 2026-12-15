#nullable enable
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;

namespace BazaarPlusPlus.GameInterop.RunLifecycle;

internal sealed class GameRunLifecycleSource : IRunLifecycleSource
{
    private readonly Func<bool> _isSpectating;

    public GameRunLifecycleSource()
        : this(TournamentSpectateState.IsSpectating) { }

    internal GameRunLifecycleSource(Func<bool> isSpectating)
    {
        _isSpectating = isSpectating ?? throw new ArgumentNullException(nameof(isSpectating));
    }

    public IDisposable Subscribe(Action runStarted, Action runEnded, Action runInterrupted)
    {
        if (runStarted == null)
            throw new ArgumentNullException(nameof(runStarted));
        if (runEnded == null)
            throw new ArgumentNullException(nameof(runEnded));
        if (runInterrupted == null)
            throw new ArgumentNullException(nameof(runInterrupted));

        Action guardedRunStarted = () =>
        {
            if (_isSpectating())
                return;
            runStarted();
        };
        TheBazaar.Events.RunStarted.AddListener(guardedRunStarted, null);
        TheBazaar.Events.RunEnded.AddListener(runEnded, null);
        TheBazaar.Events.RunInterrupted.AddListener(runInterrupted, null);
        return new Subscription(guardedRunStarted, runEnded, runInterrupted);
    }

    public BppLogField[] DescribeState() =>
        [
            ("app_state", AppState.CurrentState?.GetType().Name ?? "null"),
            ("run_state", Data.CurrentState?.StateName.ToString() ?? "null"),
            ("has_active_run", Data.HasActiveRun),
            ("is_spectating", _isSpectating()),
        ];

    private sealed class Subscription(Action runStarted, Action runEnded, Action runInterrupted)
        : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            TheBazaar.Events.RunStarted.RemoveListener(runStarted);
            TheBazaar.Events.RunEnded.RemoveListener(runEnded);
            TheBazaar.Events.RunInterrupted.RemoveListener(runInterrupted);
        }
    }
}

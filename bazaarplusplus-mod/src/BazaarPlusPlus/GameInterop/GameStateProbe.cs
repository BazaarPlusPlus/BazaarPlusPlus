#nullable enable
using BazaarPlusPlus.Core.GameState;
using TheBazaar;

namespace BazaarPlusPlus.GameInterop;

internal sealed class GameStateProbe : IGameStateProbe
{
    private readonly Func<bool> _isSpectating;

    public GameStateProbe()
        : this(TournamentSpectateState.IsSpectating) { }

    internal GameStateProbe(Func<bool> isSpectating)
    {
        _isSpectating = isSpectating ?? throw new ArgumentNullException(nameof(isSpectating));
    }

    public bool ComputeIsInGameRun()
    {
        if (_isSpectating())
            return false;

        if (Data.IsInCombat)
            return true;

        var currentAppState = AppState.CurrentState;
        if (currentAppState is RunAppState)
            return !currentAppState.IsEndOfRunState();

        if (currentAppState is ReplayState)
            return true;

        return currentAppState is StartRunAppState;
    }
}

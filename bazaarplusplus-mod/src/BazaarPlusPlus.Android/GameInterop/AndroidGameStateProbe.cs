using BazaarPlusPlus.Core.GameState;
using Il2CppNetworking;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;

namespace BazaarPlusPlus.Android.GameInterop;

// IL2CPP proxies require TryCast for game type tests.
internal sealed class AndroidGameStateProbe : IGameStateProbe
{
    private static TournamentSpectatorService? _spectator;

    public static bool IsSpectating() => IsSpectating(AppState.CurrentState);

    internal static bool IsSpectating(AppState? current)
    {
        try
        {
            if (
                current is { WasCollected: false }
                && current.TryCast<StartTournamentSpectateAppState>() != null
            )
                return true;
            var spectator = _spectator;
            if (spectator == null || spectator.WasCollected)
            {
                spectator = Services.TryGet<TournamentSpectatorService>(out _);
                _spectator = spectator is { WasCollected: false } ? spectator : null;
            }
            return spectator is { WasCollected: false } && spectator.IsSpectating;
        }
        catch
        {
            _spectator = null;
            return false;
        }
    }

    public bool ComputeIsInGameRun()
    {
        var current = AppState.CurrentState;
        if (IsSpectating(current))
            return false;
        if (Data.IsInCombat)
            return true;

        if (current == null || current.WasCollected)
            return false;
        if (current.TryCast<RunAppState>() != null)
            return !DataExtensions.IsEndOfRunState(current);
        if (current.TryCast<ReplayState>() != null)
            return true;
        return current.TryCast<StartRunAppState>() != null;
    }
}

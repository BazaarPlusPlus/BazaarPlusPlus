using BazaarPlusPlus.Core.GameState;
using Il2CppNetworking;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;

namespace BazaarPlusPlus.Android.GameInterop;

// IL2CPP proxies require TryCast for game type tests.
internal sealed class AndroidGameStateProbe : IGameStateProbe
{
    public static bool IsSpectating()
    {
        try
        {
            return IsSpectating(AppState.CurrentState);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSpectatingOrFailClosed()
    {
        try
        {
            var current = AppState.CurrentState;
            if (
                current is { WasCollected: false }
                && current.TryCast<StartTournamentSpectateAppState>() != null
            )
                return true;
            var spectator = Services.TryGet<TournamentSpectatorService>(out _);
            return spectator is { WasCollected: false }
                && spectator != null
                && spectator.IsSpectating;
        }
        catch
        {
            return true;
        }
    }

    internal static bool IsSpectating(AppState? current)
    {
        try
        {
            if (
                current is { WasCollected: false }
                && current.TryCast<StartTournamentSpectateAppState>() != null
            )
                return true;
            var spectator = Services.TryGet<TournamentSpectatorService>(out _);
            return spectator is { WasCollected: false }
                && spectator != null
                && spectator.IsSpectating;
        }
        catch
        {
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

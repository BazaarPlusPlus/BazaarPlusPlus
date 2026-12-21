using BazaarPlusPlus.Core.GameState;
using Il2CppTheBazaar;
#if BPP_ANDROID_BAZAAR_SDK
using Il2CppNetworking;
using Il2CppTheBazaar.AppFramework;
#endif

namespace BazaarPlusPlus.Android.GameInterop;

// IL2CPP proxies require TryCast for game type tests.
internal sealed class AndroidGameStateProbe : IGameStateProbe
{
    public static bool IsSpectating()
    {
#if BPP_ANDROID_BAZAAR_SDK
        try
        {
            if (AppState.CurrentState?.TryCast<StartTournamentSpectateAppState>() != null)
                return true;
            var spectator = Services.TryGet<TournamentSpectatorService>(out _);
            return spectator != null && spectator.IsSpectating;
        }
        catch
        {
            return false;
        }
#else
        return false;
#endif
    }

    public bool ComputeIsInGameRun()
    {
        if (IsSpectating())
            return false;
        if (Data.IsInCombat)
            return true;

        var current = AppState.CurrentState;
        if (current == null)
            return false;
        if (current.TryCast<RunAppState>() != null)
            return !DataExtensions.IsEndOfRunState(current);
        if (current.TryCast<ReplayState>() != null)
            return true;
        return current.TryCast<StartRunAppState>() != null;
    }
}

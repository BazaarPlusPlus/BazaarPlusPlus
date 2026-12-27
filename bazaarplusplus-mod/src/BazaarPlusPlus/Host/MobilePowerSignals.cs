using TheBazaar;

namespace BazaarPlusPlus.Host;

internal static class MobilePowerSignals
{
    internal static bool LowPowerMode { get; private set; }
    internal static bool DeferUploads { get; private set; }

    internal static bool IsPlayingCombatOrReplay(AppState? state) =>
        Data.IsInCombat || state is ReplayState or PVPCombatState;

    internal static void Update(TouchPowerGovernor governor, bool playing)
    {
        LowPowerMode = governor.LowPowerMode;
        DeferUploads = governor.DeferUploads(playing);
    }

    internal static void Reset()
    {
        LowPowerMode = false;
        DeferUploads = false;
    }
}

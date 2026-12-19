#nullable enable

namespace BazaarPlusPlus.Game.HeroPortraits;

public sealed class PortraitCachedSetupState(long generation)
{
    public long Generation { get; } = generation;
    public bool AwaitingNative { get; private set; } = true;
    public bool HoldsStatic { get; private set; } = true;

    public bool Commit(long generation)
    {
        if (Generation != generation)
            return false;
        AwaitingNative = false;
        return true;
    }

    // Transfer and cancellation both revoke ownership. An old async request can never
    // release the same hold twice after a newer setup has acquired the renderer.
    public bool ReleaseStatic()
    {
        if (!HoldsStatic)
            return false;
        HoldsStatic = false;
        return true;
    }
}

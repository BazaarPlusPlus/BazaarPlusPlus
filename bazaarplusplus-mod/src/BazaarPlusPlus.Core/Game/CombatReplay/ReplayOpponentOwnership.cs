namespace BazaarPlusPlus.Game.CombatReplay;

// Consume the claim before calling native cleanup, even if it throws or re-enters.
public sealed class ReplayOpponentOwnership
{
    private bool owned;

    public bool TryClaim(bool hasSpawn, bool hasParticipants)
    {
        if (!hasSpawn && !hasParticipants)
            return false;
        owned = true;
        return true;
    }

    public void Release(Action cleanup)
    {
        if (!owned)
            return;
        owned = false;
        cleanup();
    }
}

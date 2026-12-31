namespace BazaarPlusPlus.Game.FullRunReplay;

public static class FullRunReplaySimulation
{
    // These transitions launch live combat or end the actual run. Still fold their encounter IDs.
    public static void Sanitize(
        int count,
        Func<int, bool> completed,
        Func<int, string?> transition,
        Action<int> remove
    )
    {
        for (var i = count - 1; i >= 0; i--)
            if (
                completed(i)
                || transition(i) is "Combat" or "PVPCombat" or "EndRunVictory" or "EndRunDefeat"
            )
                remove(i);
    }

    // Native Data updates existing entities only. Materialize before applying deltas, and
    // dispose consumed inputs only after all ownership and socket changes have been folded.
    public static void Fold(
        Action transform,
        Action revert,
        Action spawn,
        Action update,
        Action applyEvents,
        Action dispose
    )
    {
        transform();
        revert();
        spawn();
        update();
        applyEvents();
        dispose();
    }
}

namespace BazaarPlusPlus.Game.FullRunReplay;

public static class FullRunReplayBoard
{
    // Choice timelines can still block ToggleStorage after the board stops moving.
    public static bool IsStorageReady(
        bool moving,
        bool hidingItems,
        int pendingChoices,
        bool transitioning = false,
        bool removing = false
    ) => !moving && !hidingItems && pendingChoices == 0 && !transitioning && !removing;

    public static bool PrepareStoragePortrait(
        bool hasEncounter,
        Func<bool> hasPortrait,
        Action clear
    )
    {
        if (!hasEncounter && hasPortrait())
            clear();
        return hasPortrait();
    }

    // ToggleStorage commits the open state before it awaits the portrait swap.
    public static bool PortraitRemovedDuringToggle(
        bool hadPortrait,
        bool hasPortrait,
        bool reachedTarget
    ) => hadPortrait && !hasPortrait && reachedTarget;

    public static Task<bool> WaitForStorageAsync(
        Func<bool> ready,
        Func<Func<bool>, TimeSpan, Task> wait
    ) => WaitForPresentationAsync(ready, wait);

    // Give the native reveal first use of the socket targets, but never fault a run
    // because a presentation callback did not arrive.
    public static Task<bool> WaitForOpeningAsync(
        Func<bool> ready,
        Func<Func<bool>, TimeSpan, Task> wait
    ) => WaitForPresentationAsync(ready, wait);

    private static async Task<bool> WaitForPresentationAsync(
        Func<bool> ready,
        Func<Func<bool>, TimeSpan, Task> wait
    )
    {
        try
        {
            if (!ready())
                await wait(ready, TimeSpan.FromSeconds(5));
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }
}

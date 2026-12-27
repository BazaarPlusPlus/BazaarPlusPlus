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

    // The native 0.3 s MoveAsync owns the root transform. Lift the rig independently.
    public static (float Lift, float Scale) Motion(float progress, bool selling)
    {
        var arc = 4 * progress * (1 - progress);
        return selling
            ? (1.6f * progress + .4f * arc, 1 - .65f * progress * progress)
            : (.42f * arc, 1 + .07f * arc);
    }

    public static Guid? MonsterPortraitToRestore(string? encounterId, Guid? displayedTemplateId) =>
        Guid.TryParse(encounterId, out var monster)
        && monster != Guid.Empty
        && monster != displayedTemplateId
            ? monster
            : null;
}

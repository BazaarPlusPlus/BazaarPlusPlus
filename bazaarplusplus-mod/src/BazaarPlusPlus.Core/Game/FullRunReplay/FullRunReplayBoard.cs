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

    public static async Task<bool> WaitForStorageAsync(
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
            // A preview is optional. Retry when the user advances the step.
            return false;
        }
    }

    public static async Task WaitForOpeningAsync(
        Func<bool> ready,
        Func<Func<bool>, TimeSpan, Task> wait
    )
    {
        // RevealCarpet needs an actual change of socket targets to receive its animation event.
        // Reconciliation applies the same targets instantly, so let the initial reveal run first.
        if (!ready())
            await wait(ready, TimeSpan.FromSeconds(5));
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

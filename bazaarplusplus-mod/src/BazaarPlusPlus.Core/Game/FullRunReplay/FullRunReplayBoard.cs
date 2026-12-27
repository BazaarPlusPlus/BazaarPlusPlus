namespace BazaarPlusPlus.Game.FullRunReplay;

public static class FullRunReplayBoard
{
    // Choice timelines can still block ToggleStorage after the board stops moving.
    public static bool IsStorageReady(bool moving, bool hidingItems, int pendingChoices) =>
        !moving && !hidingItems && pendingChoices == 0;

    public static Guid? MonsterPortraitToRestore(string? encounterId, Guid? displayedTemplateId) =>
        Guid.TryParse(encounterId, out var monster)
        && monster != Guid.Empty
        && monster != displayedTemplateId
            ? monster
            : null;
}

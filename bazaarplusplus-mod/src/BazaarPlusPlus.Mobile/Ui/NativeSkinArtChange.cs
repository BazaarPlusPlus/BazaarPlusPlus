#nullable enable
namespace BazaarPlusPlus.Mobile.Ui;

/// <summary>
/// Pure change-detection for the 4 native skin sprite slots so Mobile HUD rebuilds only when
/// usable artwork actually changes (gained, replaced, or destroyed) and never loops when an
/// optional sprite such as <c>TagFrame</c> remains absent.
/// </summary>
internal static class NativeSkinArtChange
{
    public static bool HasLostBuiltSprite(NativeSkinArt built, IMobilePlatformPort port) =>
        HasLostBuiltSprite(built.Button, built.Selected, built.Frame, built.TagFrame, port.IsAlive);

    public static bool NeedsRebuild(
        NativeSkinArt built,
        NativeSkinArt current,
        IMobilePlatformPort port
    ) =>
        NeedsRebuild(
            built.Button,
            built.Selected,
            built.Frame,
            built.TagFrame,
            current.Button,
            current.Selected,
            current.Frame,
            current.TagFrame,
            port.IsAlive,
            static (a, b) => ReferenceEquals(a, b) || a == b
        );

    public static bool HasLostBuiltSprite<TSprite>(
        TSprite? builtButton,
        TSprite? builtSelected,
        TSprite? builtFrame,
        TSprite? builtTagFrame,
        Func<TSprite?, bool> isAlive
    )
        where TSprite : class =>
        (builtButton is not null && !isAlive(builtButton))
        || (builtSelected is not null && !isAlive(builtSelected))
        || (builtFrame is not null && !isAlive(builtFrame))
        || (builtTagFrame is not null && !isAlive(builtTagFrame));

    public static bool NeedsRebuild<TSprite>(
        TSprite? builtButton,
        TSprite? builtSelected,
        TSprite? builtFrame,
        TSprite? builtTagFrame,
        TSprite? currentButton,
        TSprite? currentSelected,
        TSprite? currentFrame,
        TSprite? currentTagFrame,
        Func<TSprite?, bool> isAlive,
        Func<TSprite, TSprite, bool> isSame
    )
        where TSprite : class =>
        SlotChanged(builtButton, currentButton, isAlive, isSame)
        || SlotChanged(builtSelected, currentSelected, isAlive, isSame)
        || SlotChanged(builtFrame, currentFrame, isAlive, isSame)
        || SlotChanged(builtTagFrame, currentTagFrame, isAlive, isSame);

    private static bool SlotChanged<TSprite>(
        TSprite? built,
        TSprite? current,
        Func<TSprite?, bool> isAlive,
        Func<TSprite, TSprite, bool> isSame
    )
        where TSprite : class
    {
        var builtAlive = built is not null && isAlive(built);
        if (built is not null && !builtAlive)
            return true;
        var currentAlive = current is not null && isAlive(current);
        if (!builtAlive && !currentAlive)
            return false;
        if (builtAlive != currentAlive)
            return true;
        return !isSame(built!, current!);
    }
}

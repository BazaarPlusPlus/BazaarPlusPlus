#nullable enable
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Game.FullRunReplay;

/// <summary>
/// Manages the collapsible Day Strip drawer for both Desktop and Mobile full-run replay HUDs.
/// Always starts collapsed by default and auto-collapses on day jump or PvP playback start.
/// </summary>
public sealed class FullRunReplayDrawerState
{
    public bool IsExpanded { get; private set; }

    public bool Toggle(int daySegmentCount)
    {
        if (daySegmentCount <= 0)
        {
            IsExpanded = false;
            return false;
        }
        IsExpanded = !IsExpanded;
        return IsExpanded;
    }

    public void Collapse() => IsExpanded = false;

    public void OnDaySelected() => IsExpanded = false;

    public void OnPhaseChanged(FullRunReplayPhase phase)
    {
        if (phase is PlayingPvp or Idle or Exiting)
            IsExpanded = false;
    }
}

public static class FullRunReplayHudText
{
    public static string FormatDayToggle(FullRunReplayStep step, bool hasDays, bool expanded)
    {
        var day = step.Day is { } d ? $"D{d}" : "D?";
        var hour = step.Hour is { } h ? $"{h}h" : "0h";
        var baseText = $"{day} · {hour}";
        return hasDays ? baseText + (expanded ? " ▴" : " ▾") : baseText;
    }

    public static string FormatNextButton(FullRunReplayHudSnapshot snapshot, bool isChinese)
    {
        if (snapshot.Phase == PlayingPvp)
            return isChinese ? "跳过 ▶" : "Skip ▶";
        if (snapshot.IsCurrentStepPlayablePvp)
            return isChinese ? "播放 ▶" : "Play ▶";
        return isChinese ? "▶ 下一步" : "▶ Next";
    }

    public static string FormatPreview(
        FullRunReplayHudSnapshot snapshot,
        bool isChinese,
        Func<string, string?>? resolveCardName = null
    )
    {
        if (snapshot.StatusMessage is { Length: > 0 } message)
            return message;
        if (snapshot.CurrentStep is not { } step)
            return string.Empty;
        if (
            snapshot.UpcomingStep == null
            && !snapshot.IsCurrentStepPlayablePvp
            && snapshot.Phase != PlayingPvp
        )
            return isChinese ? "对局结束" : "Run complete";
        if (step.Kind is FullRunReplayStepKind.PveCombat or FullRunReplayStepKind.PvpCombat)
            return step.FormatUpcomingAction(isChinese);
        return snapshot.UpcomingStep is { } upcoming
                ? upcoming.FormatUpcomingAction(isChinese, resolveCardName)
            : isChinese ? "对局结束"
            : "Run complete";
    }
}

/// <summary>
/// Pure change-detection for the 4 native skin sprite slots so Mobile HUD rebuilds only when
/// usable artwork actually changes (gained, replaced, or destroyed) and never loops when an
/// optional sprite such as <c>TagFrame</c> remains absent.
/// </summary>
public static class NativeSkinArtChange
{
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

/// <summary>
/// Quantized cache key for Desktop's top-right Exit button placement so any change in
/// resolution, canvas scale, render mode, world camera, root rect, or Settings bar rect
/// invalidates cached placement cleanly.
/// </summary>
public readonly record struct DesktopExitPlacementKey(
    int ScreenWidth,
    int ScreenHeight,
    int RenderMode,
    int WorldCameraId,
    int ScaleMilli,
    int RootWidthTenths,
    int RootHeightTenths,
    int LeftEdgeTenths,
    int CenterYTenths,
    int GearWidthTenths,
    int GearHeightTenths
)
{
    public static DesktopExitPlacementKey Create(
        int screenWidth,
        int screenHeight,
        int renderMode,
        int worldCameraId,
        float scaleFactor,
        float rootWidth,
        float rootHeight,
        float leftEdge,
        float centerY,
        float gearWidth,
        float gearHeight
    ) =>
        new(
            screenWidth,
            screenHeight,
            renderMode,
            worldCameraId,
            (int)MathF.Round(scaleFactor * 1000f),
            (int)MathF.Round(rootWidth * 10f),
            (int)MathF.Round(rootHeight * 10f),
            (int)MathF.Round(leftEdge * 10f),
            (int)MathF.Round(centerY * 10f),
            (int)MathF.Round(gearWidth * 10f),
            (int)MathF.Round(gearHeight * 10f)
        );
}

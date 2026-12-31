#nullable enable
namespace BazaarPlusPlus.Core.Ui;

public static class TouchHudLayout
{
    public const float WallClockClearanceDp = 52f;

    public const float WallClockWidthRatio = 1.4f;

    // Native main-menu Gems currency bar extends ~3.7x gear diameter left of the settings gear.
    public const float MainMenuCurrencyClearanceRatio = 3.85f;

    // The game's RealWorldClockView sits immediately left of the gameplay settings gear
    // (170x170 gear, 16px gap, 240px right-aligned clock text in Resources_Tabs_P).
    public static float WallClockLeft(TouchMetrics metrics, TouchRect gear) =>
        Math.Max(
            metrics.SafeArea.Left,
            gear.Left - Math.Max(metrics.Dp(WallClockClearanceDp), gear.Width * WallClockWidthRatio)
        );

    public static TouchRect ShortcutInRow(
        TouchMetrics metrics,
        TouchRect gear,
        int index,
        float? rowRightEdge = null
    )
    {
        var target = ShortcutSize(metrics, gear);
        var safe = metrics.SafeArea;
        var gap = metrics.Dp(4);
        var top = Math.Clamp(gear.CenterY - target / 2, safe.Top, safe.Bottom - target);
        var anchorRight =
            rowRightEdge is { } customRight && float.IsFinite(customRight)
                ? Math.Min(WallClockLeft(metrics, gear), customRight)
                : WallClockLeft(metrics, gear);
        var right = anchorRight - gap - index * (target + gap);
        return new TouchRect(Math.Max(safe.Left, right - target), top, target, target);
    }

    public static bool ShortcutInRowFits(
        TouchMetrics metrics,
        TouchRect gear,
        int shortcutCount,
        float? rowRightEdge = null,
        TouchRect? avoid = null
    )
    {
        var count = Math.Max(1, shortcutCount);
        var target = ShortcutSize(metrics, gear);
        var safe = metrics.SafeArea;
        var gap = metrics.Dp(4);
        var top = Math.Clamp(gear.CenterY - target / 2, safe.Top, safe.Bottom - target);
        var anchorRight =
            rowRightEdge is { } customRight && float.IsFinite(customRight)
                ? Math.Min(WallClockLeft(metrics, gear), customRight)
                : WallClockLeft(metrics, gear);
        var rowLeft = anchorRight - gap - count * target - (count - 1) * gap;
        if (rowLeft < safe.Left - 0.01f)
            return false;

        if (avoid is { } blocked && top < blocked.Bottom && top + target > blocked.Top)
        {
            var rowRect = new TouchRect(rowLeft, top, anchorRight - gap - rowLeft, target);
            if (rowRect.Overlaps(blocked) || rowLeft < blocked.Right + gap - 0.01f)
                return false;
        }

        return true;
    }

    // Stack shortcuts vertically below the settings gear so nothing sits over the native
    // wall-clock text immediately left of the gear. When Screen Fill gathers the HUD above a
    // raised board on 4:3/squarer screens, place them in a row left of the wall clock (and
    // network signal) instead, falling back below the gear if the row would collide.
    public static TouchRect Shortcut(
        TouchMetrics metrics,
        TouchRect gear,
        int index,
        bool inRun,
        float? rowRightEdge = null,
        int shortcutCount = 2,
        TouchRect? avoid = null
    ) =>
        inRun
        && ScreenFill.GathersHudAbove(metrics.CanvasWidth / metrics.CanvasHeight)
        && ShortcutInRowFits(metrics, gear, Math.Max(shortcutCount, index + 1), rowRightEdge, avoid)
            ? ShortcutInRow(metrics, gear, index, rowRightEdge)
            : ShortcutBelow(metrics, gear, index);

    public static TouchRect ShortcutBelow(TouchMetrics metrics, TouchRect gear, int index = 0)
    {
        var target = ShortcutSize(metrics, gear);
        var safe = metrics.SafeArea;
        var gap = metrics.Dp(4);
        var left = Math.Clamp(gear.CenterX - target / 2, safe.Left, safe.Right - target);
        var top = Math.Max(safe.Top, gear.Bottom + gap + index * (target + gap));
        return new TouchRect(left, Math.Min(safe.Bottom - target, top), target, target);
    }

    private static float ShortcutSize(TouchMetrics metrics, TouchRect gear) =>
        Math.Max(metrics.MinTarget, Math.Max(gear.Width, gear.Height));

    public static bool FitsBesideVault(TouchMetrics metrics, TouchRect vault) =>
        float.IsFinite(vault.Left)
        && float.IsFinite(vault.Top)
        && float.IsFinite(vault.Width)
        && float.IsFinite(vault.Height)
        && new TouchRect(0, 0, metrics.CanvasWidth, metrics.CanvasHeight).Contains(vault)
        && vault.CenterX > metrics.CanvasWidth / 2
        && vault.Height >= metrics.MinTarget;

    // When the clock sits beside the vault, extend hit areas toward the screen edge to meet the touch target floor.
    public static PlaybackLayout Playback(
        TouchMetrics metrics,
        TouchRect vault,
        float? boardTop = null
    )
    {
        var target = metrics.MinTarget;
        var padding = metrics.Dp(4);
        var safe = metrics.SafeArea;
        TouchRect time;
        TouchRect controls;
        TouchRect panel;
        var width = metrics.Dp(RowTimeWidthDp) + 2 * target + 2 * padding;
        var above = (boardTop ?? safe.Top) - safe.Top - 2 * padding;
        var below = safe.Bottom - vault.Bottom - padding;
        if (above >= target || below >= target)
        {
            if (above >= target)
            {
                var height = Math.Min(above, metrics.Dp(RowHeightDp));
                var top = safe.Top + padding + (above - height) / 2;
                var left = Math.Clamp(
                    metrics.CanvasWidth / 2 - width / 2,
                    safe.Left,
                    safe.Right - width
                );
                panel = new(left, top, width, height);
            }
            else
            {
                var height = Math.Min(below, metrics.Dp(RowHeightDp));
                var left = Math.Clamp(vault.CenterX - width / 2, safe.Left, safe.Right - width);
                panel = new(left, vault.Bottom + padding, width, height);
            }
            var inner = panel.Inset(padding);
            controls = inner with { Left = inner.Right - 2 * target, Width = 2 * target };
            time = inner with { Width = controls.Left - inner.Left };
        }
        else
        {
            width = 2 * target + 2 * padding;
            var left = Math.Clamp(vault.Right + padding, safe.Left, safe.Right - width);
            var bottom = Math.Min(vault.Bottom, safe.Bottom);
            var top = Math.Max(safe.Top, Math.Min(vault.Top, bottom - metrics.Dp(80)));
            panel = new(left, top, width, bottom - top);
            var inner = panel.Inset(padding);
            var controlsHeight = inner.Height * .42f;
            time = inner with { Height = inner.Height - controlsHeight };
            controls = inner with { Top = time.Bottom, Height = controlsHeight };
        }
        float hitTop;
        float hitHeight;
        if (controls.Left >= time.Right - 0.01f)
        {
            hitHeight = Math.Max(target, controls.Height);
            hitTop = Math.Clamp(
                controls.CenterY - hitHeight / 2,
                safe.Top,
                safe.Bottom - hitHeight
            );
        }
        else
        {
            hitTop = Math.Min(controls.Top, safe.Bottom - target);
            hitHeight = safe.Bottom - hitTop;
        }
        var half = controls.Width / 2;
        return new(
            panel,
            time,
            controls,
            new(controls.Left, hitTop, half, hitHeight),
            new(controls.Left + half, hitTop, half, hitHeight)
        );
    }

    public const float RowHeightDp = 52f;

    public const float RowTimeWidthDp = 96f;

    public const float FullRunPlaqueMaxWidthDp = 620f;

    public const float FullRunPlaqueHeightDp = 48f;

    // Three controls, step count and room for the progress track.
    private const float FullRunPlaqueMinWidthDp = 390f;

    public static FullRunReplayHudLayout FullRunReplay(
        TouchMetrics metrics,
        TouchRect? gear,
        TouchRect? clock,
        TouchRect? vault = null
    )
    {
        var safe = metrics.SafeArea;
        var height = Math.Max(metrics.Dp(FullRunPlaqueHeightDp), metrics.MinTarget);
        var top = safe.Top + metrics.Dp(10);
        var gap = metrics.Dp(8);

        TouchRect exitButton;
        bool anchored;
        if (
            gear is { } g
            && float.IsFinite(g.Left)
            && float.IsFinite(g.Top)
            && float.IsFinite(g.Width)
            && float.IsFinite(g.Height)
            && g.Width > 0.01f
            && g.Height > 0.01f
        )
        {
            // Place the circular exit button below the settings gear so it never overlaps the
            // native wall-clock text immediately to the left of the gear.
            exitButton = ShortcutBelow(metrics, g);
            anchored = true;
        }
        else
        {
            var size = metrics.MinTarget;
            exitButton = new TouchRect(safe.Right - size - gap, top, size, size);
            anchored = false;
        }

        var gutter = metrics.Dp(4);
        var minWidth = metrics.Dp(FullRunPlaqueMinWidthDp);
        var bottom = safe.Bottom;
        var right = safe.Right;
        var band = 2 * height + 2 * gutter;
        // A clock beside the vault does not reserve the vault's own footprint.
        if (vault is { } bank && FitsBesideVault(metrics, bank) && bank.Bottom > bottom - band)
        {
            if (bank.Left - safe.Left >= minWidth + 2 * gutter)
                right = Math.Min(right, bank.Left);
            else
                bottom = bank.Top - gutter;
        }

        var width = Math.Min(metrics.Dp(FullRunPlaqueMaxWidthDp), right - safe.Left - 2 * gutter);
        var left = Math.Min(safe.CenterX - width / 2, right - gutter - width);
        if (clock is { } panel && panel.Bottom > bottom - band && panel.Top < bottom)
        {
            // The ordinary touch clock usually sits beside the vault at the far right.
            var after = right - panel.Right - 2 * gutter;
            var before = Math.Min(panel.Left, right) - safe.Left - 2 * gutter;
            if (after >= minWidth - .01f)
            {
                width = Math.Min(width, after);
                left = panel.Right + gutter;
            }
            else if (before >= minWidth - .01f)
            {
                width = Math.Min(width, before);
                left = Math.Min(panel.Left, right) - gutter - width;
            }
            else
                bottom = panel.Top - gutter;
        }

        var plaque = new TouchRect(left, bottom - height, width, height);
        var drawer = new TouchRect(left, plaque.Top - gutter - height, width, height);
        // Combat navigation, auto and speed use the same touch band as the open drawer.
        return new FullRunReplayHudLayout(plaque, drawer, drawer, exitButton, anchored);
    }

    // Local to the plaque. Only the visuals are inset, never the button hit areas.
    public static FullRunControls FullRunRow(TouchMetrics m, TouchRect plaque)
    {
        var pad = m.Dp(6);
        var gap = m.Dp(4);
        var height = plaque.Height;
        var toggle = new TouchRect(
            pad,
            0,
            Math.Clamp(plaque.Width * .21f, m.Dp(96), m.Dp(120)),
            height
        );
        var nextWidth = Math.Clamp(plaque.Width * .19f, m.Dp(88), m.Dp(108));
        var next = new TouchRect(plaque.Width - pad - nextWidth, 0, nextWidth, height);
        var prevWidth = Math.Max(m.MinTarget, m.Dp(68));
        var previous = new TouchRect(next.Left - gap - prevWidth, 0, prevWidth, height);
        var left = new TouchRect(toggle.Right + gap, m.Dp(8), m.Dp(1), height - m.Dp(16));
        var right = left with { Left = previous.Left - gap - left.Width };
        var count = new TouchRect(right.Left - gap - m.Dp(54), 0, m.Dp(54), height);
        var track = new TouchRect(
            left.Right + gap,
            (height - m.Dp(8)) / 2,
            Math.Max(0, count.Left - left.Right - 2 * gap),
            m.Dp(8)
        );
        return new(toggle, left, track, count, right, previous, next);
    }

    public static TouchLatencyLayout NetworkLatency(
        TouchMetrics metrics,
        TouchRect gear,
        bool inRun,
        int shortcutCount,
        float? mainMenuCurrencyLeft = null,
        TouchRect? avoid = null,
        TouchWallClockAnchor? wallClock = null
    )
    {
        var safe = metrics.SafeArea;
        var gearHeight = gear.Height > 0.01f ? gear.Height : metrics.MinTarget;
        var iconSize = Math.Clamp(gearHeight * 0.44f, metrics.Dp(18f), metrics.Dp(26f));
        var margin = metrics.Dp(6f);
        var availPopoverWidth = safe.Width - 2f * margin;
        var availPopoverHeight = safe.Height - 2f * margin;
        var visualHeight = Math.Max(metrics.Dp(24f), iconSize + metrics.Dp(4f));
        if (
            availPopoverWidth < metrics.Dp(160f)
            || availPopoverHeight < metrics.Dp(120f)
            || safe.Height < visualHeight
        )
        {
            var empty = new TouchRect(safe.Left, safe.Top, 0f, 0f);
            return new TouchLatencyLayout(empty, empty, empty, iconSize, Obstructed: true);
        }

        var width = Math.Min(safe.Width, visualHeight);
        var gap = metrics.Dp(8f);
        var centerY = gear.CenterY;

        float rightEdge;
        if (inRun)
        {
            if (wallClock is { Visible: true } measuredClock && float.IsFinite(measuredClock.Left))
            {
                rightEdge = Math.Min(gear.Left - gap, measuredClock.Left - gap);
                if (
                    float.IsFinite(measuredClock.CenterY)
                    && MathF.Abs(measuredClock.CenterY - gear.CenterY) <= gearHeight
                )
                    centerY = measuredClock.CenterY;
            }
            else if (wallClock is { Visible: false })
            {
                rightEdge = gear.Left - gap;
            }
            else
            {
                rightEdge = WallClockLeft(metrics, gear) - metrics.Dp(6f);
            }
        }
        else if (mainMenuCurrencyLeft is { } currencyLeft && float.IsFinite(currencyLeft))
        {
            rightEdge = currencyLeft - gap;
        }
        else
        {
            var gearWidth = gear.Width > 0.01f ? gear.Width : metrics.MinTarget;
            rightEdge = gear.Left - gearWidth * MainMenuCurrencyClearanceRatio;
        }

        var maxVisualTop = Math.Max(safe.Top, safe.Bottom - visualHeight);
        var visualTop = Math.Clamp(centerY - visualHeight / 2f, safe.Top, maxVisualTop);
        var hitHeight = Math.Min(safe.Height, Math.Max(metrics.MinTarget, visualHeight));
        var maxHitTop = Math.Max(safe.Top, safe.Bottom - hitHeight);
        var hitTop = Math.Clamp(
            visualTop + visualHeight / 2f - hitHeight / 2f,
            safe.Top,
            maxHitTop
        );

        var obstructed = rightEdge - safe.Left < width;
        var minRightEdge = Math.Min(safe.Right, safe.Left + width);
        rightEdge = Math.Clamp(rightEdge, minRightEdge, safe.Right);
        var (visual, hit) = BuildLatencyRects(
            safe,
            rightEdge,
            width,
            visualTop,
            visualHeight,
            hitTop,
            hitHeight,
            metrics.MinTarget
        );

        if (avoid is { } blocked && (hit.Overlaps(blocked) || visual.Overlaps(blocked)))
        {
            var shiftedRight = Math.Min(rightEdge, blocked.Left - gap);
            if (shiftedRight - safe.Left >= width)
            {
                rightEdge = shiftedRight;
                (visual, hit) = BuildLatencyRects(
                    safe,
                    rightEdge,
                    width,
                    visualTop,
                    visualHeight,
                    hitTop,
                    hitHeight,
                    metrics.MinTarget
                );
            }
            if (hit.Overlaps(blocked) || visual.Overlaps(blocked))
                obstructed = true;
        }

        var popoverWidth = Math.Min(metrics.Dp(216f), availPopoverWidth);
        var popoverHeight = Math.Min(metrics.Dp(120f), availPopoverHeight);
        var minPopLeft = safe.Left + margin;
        var maxPopLeft = Math.Max(minPopLeft, safe.Right - margin - popoverWidth);
        var minPopTop = safe.Top + margin;
        var maxPopTop = Math.Max(minPopTop, safe.Bottom - margin - popoverHeight);
        var popoverLeft = Math.Clamp(rightEdge - popoverWidth, minPopLeft, maxPopLeft);
        var popoverTop = Math.Clamp(
            Math.Max(visual.Bottom, hit.Bottom) + metrics.Dp(8f),
            minPopTop,
            maxPopTop
        );
        var popover = new TouchRect(popoverLeft, popoverTop, popoverWidth, popoverHeight);
        if (avoid is { } avoidRect && popover.Overlaps(avoidRect))
        {
            var belowAvoid = Math.Clamp(avoidRect.Bottom + metrics.Dp(8f), minPopTop, maxPopTop);
            popover = new TouchRect(popoverLeft, belowAvoid, popoverWidth, popoverHeight);
            if (popover.Overlaps(avoidRect))
                obstructed = true;
        }
        if (popover.Overlaps(hit))
            obstructed = true;

        return new TouchLatencyLayout(visual, hit, popover, iconSize, obstructed);
    }

    private static (TouchRect Visual, TouchRect Hit) BuildLatencyRects(
        TouchRect safe,
        float rightEdge,
        float width,
        float visualTop,
        float visualHeight,
        float hitTop,
        float hitHeight,
        float minTarget
    )
    {
        var visualLeft = Math.Max(safe.Left, rightEdge - width);
        var visual = new TouchRect(visualLeft, visualTop, rightEdge - visualLeft, visualHeight);
        var hitWidth = Math.Min(rightEdge - safe.Left, Math.Max(minTarget, visual.Width));
        var hit = new TouchRect(rightEdge - hitWidth, hitTop, hitWidth, hitHeight);
        return (visual, hit);
    }

    // Saved playback may not have spawned the vault yet. Reserve a compact clock until it does.
    public static PlaybackLayout FullRunClock(TouchMetrics metrics)
    {
        var safe = metrics.SafeArea;
        var width = metrics.Dp(80) + 2 * metrics.MinTarget;
        var left = Math.Max(
            safe.Left + metrics.Dp(4),
            Math.Min(
                safe.CenterX - width / 2,
                safe.Right - width - metrics.Dp(FullRunPlaqueMinWidthDp + 8)
            )
        );
        var time = new TouchRect(
            left,
            safe.Bottom - metrics.MinTarget,
            metrics.Dp(80),
            metrics.MinTarget
        );
        var speed = time with { Left = time.Right, Width = metrics.MinTarget };
        var pause = speed with { Left = speed.Right };
        var controls = speed with { Width = 2 * speed.Width };
        return new(time with { Width = time.Width + controls.Width }, time, controls, speed, pause);
    }
}

public readonly record struct TouchWallClockAnchor(bool Visible, float Left, float CenterY);

public readonly record struct FullRunControls(
    TouchRect Toggle,
    TouchRect LeftDivider,
    TouchRect Progress,
    TouchRect Count,
    TouchRect RightDivider,
    TouchRect Previous,
    TouchRect Next
);

public readonly record struct FullRunReplayHudLayout(
    TouchRect Plaque,
    TouchRect Action,
    TouchRect Drawer,
    TouchRect ExitButton,
    bool ExitAnchoredToGear
);

/// <summary>What the replay HUD was laid out for, compared every frame and so free of allocation.
/// Native anchors round to whole pixels, so their sub-pixel drift does not rebuild the HUD.</summary>
public readonly record struct FullRunReplayHudKey(
    string Screen,
    (int Left, int Top, int Width, int Height)? Gear,
    (int Left, int Top, int Width, int Height)? Vault
)
{
    public static FullRunReplayHudKey Create(string screen, TouchRect? gear, TouchRect? vault) =>
        new(screen, Round(gear), Round(vault));

    private static (int, int, int, int)? Round(TouchRect? rect) =>
        rect is { } r
            ? (
                (int)MathF.Round(r.Left),
                (int)MathF.Round(r.Top),
                (int)MathF.Round(r.Width),
                (int)MathF.Round(r.Height)
            )
            : null;
}

public readonly record struct PlaybackLayout(
    TouchRect Panel,
    TouchRect Time,
    TouchRect Controls,
    TouchRect Speed,
    TouchRect Pause
)
{
    public bool Row => Controls.Left >= Time.Right - 0.01f;
}

public readonly record struct TouchLatencyLayout(
    TouchRect Visual,
    TouchRect Hit,
    TouchRect Popover,
    float IconSize,
    bool Obstructed = false
);

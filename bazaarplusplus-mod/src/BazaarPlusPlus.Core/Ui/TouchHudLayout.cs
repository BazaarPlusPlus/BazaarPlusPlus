#nullable enable
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.NetworkLatency;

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

    public static bool ShortcutsFitInRow(
        TouchMetrics metrics,
        TouchRect gear,
        bool inRun,
        int shortcutCount,
        float? rowRightEdge = null,
        TouchRect? avoid = null
    ) =>
        inRun
        && ScreenFill.GathersHudAbove(metrics.CanvasWidth / metrics.CanvasHeight)
        && ShortcutInRowFits(metrics, gear, shortcutCount, rowRightEdge, avoid);

    public static (int VisibleCount, TouchShortcutBounds VisibleShortcuts) EffectiveShortcuts(
        bool shortcutsVisible,
        int activeShortcutCount,
        TouchShortcutBounds laidOutShortcuts
    ) =>
        shortcutsVisible
            ? (Math.Max(0, activeShortcutCount), laidOutShortcuts)
            : (0, TouchShortcutBounds.Empty);

    public static bool NeedsLatencyBadgeRebuild(
        TouchLatencyBadgeLayoutKey? currentKey,
        TouchLatencyBadgeLayoutKey nextKey,
        bool currentObstructed,
        bool rootAlive
    ) => currentKey != nextKey || (!currentObstructed && !rootAlive);

    public static TouchShortcutBounds ResolveShortcuts(
        TouchMetrics metrics,
        TouchRect gear,
        bool inRun,
        int shortcutCount,
        float? rowRightEdge = null,
        TouchRect? avoid = null
    )
    {
        var count = Math.Clamp(shortcutCount, 0, 2);
        if (count == 0)
            return TouchShortcutBounds.Empty;
        var first = Shortcut(metrics, gear, 0, inRun, rowRightEdge, count, avoid);
        if (count == 1)
            return new TouchShortcutBounds(1, first, default);
        var second = Shortcut(metrics, gear, 1, inRun, rowRightEdge, count, avoid);
        return new TouchShortcutBounds(2, first, second);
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
        ShortcutsFitInRow(
            metrics,
            gear,
            inRun,
            Math.Max(shortcutCount, index + 1),
            rowRightEdge,
            avoid
        )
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

    public static FullRunReplayHudLayout FullRunReplay(
        TouchMetrics metrics,
        TouchRect? gear,
        TouchRect? clock,
        TouchRect? vault = null,
        float? contentHeight = null,
        TouchRect? board = null
    )
    {
        var safe = metrics.SafeArea;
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

        var margin = metrics.Dp(8);
        var width = Math.Min(metrics.Dp(268), safe.Width - 2 * margin);
        var anchor = safe.Top + safe.Height * .45f;
        var tabCenter = anchor;
        var left = safe.Right - margin - width;
        if (
            board is { } b
            && float.IsFinite(b.Left)
            && float.IsFinite(b.Top)
            && float.IsFinite(b.Width)
            && float.IsFinite(b.Height)
            && b.Width > .01f
            && b.Height > .01f
        )
        {
            left = Math.Clamp(
                b.Right + b.Width * FullRunDock.BoardRightOffsetRatio,
                safe.Left + margin,
                Math.Max(safe.Left + margin, left)
            );
            anchor = b.Top - b.Height * FullRunDock.BoardTopRimRatio;
            tabCenter = b.CenterY;
        }
        var floor = exitButton.Bottom + gap;
        TouchRect Fit(float x, float w, float h, bool tab)
        {
            var bottom = safe.Bottom - margin;
            void Avoid(TouchRect panel)
            {
                if (panel.Right > x && panel.Left < x + w && panel.Top > floor)
                    bottom = Math.Min(bottom, panel.Top - gap);
            }
            if (clock is { } panel)
                Avoid(panel);
            if (vault is { } bank && FitsBesideVault(metrics, bank))
                Avoid(bank);
            h = Math.Min(h, Math.Max(0, bottom - floor));
            var y = Math.Clamp(
                tab ? tabCenter - h / 2 : anchor,
                floor,
                Math.Max(floor, bottom - h)
            );
            return new(x, y, w, h);
        }
        return new(
            Fit(left, width, contentHeight ?? metrics.Dp(224), false),
            Fit(safe.Right - metrics.MinTarget, metrics.MinTarget, metrics.Dp(96), true),
            exitButton,
            anchored
        );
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
        if (
            !TryComputeLatencyBadge(
                metrics,
                gear,
                inRun,
                mainMenuCurrencyLeft,
                avoid,
                wallClock,
                out var visual,
                out var hit,
                out var rightEdge,
                out var iconSize,
                out var obstructed
            )
        )
        {
            var safe = metrics.SafeArea;
            var empty = new TouchRect(safe.Left, safe.Top, 0f, 0f);
            return new TouchLatencyLayout(empty, empty, empty, iconSize, Obstructed: true);
        }

        var count = Math.Max(0, shortcutCount);
        Span<TouchRect> shortcuts = count <= 8 ? stackalloc TouchRect[count] : new TouchRect[count];
        var rowRightEdge = Math.Min(visual.Left, hit.Left);
        for (var i = 0; i < count; i++)
            shortcuts[i] = Shortcut(metrics, gear, i, inRun, rowRightEdge, count, avoid);

        return FinalizeLatencyLayout(
            metrics,
            gear,
            shortcuts,
            visual,
            hit,
            rightEdge,
            iconSize,
            obstructed,
            avoid
        );
    }

    public static TouchLatencyLayout NetworkLatency(
        TouchMetrics metrics,
        TouchRect gear,
        bool inRun,
        TouchShortcutBounds placedShortcuts,
        float? mainMenuCurrencyLeft = null,
        TouchRect? avoid = null,
        TouchWallClockAnchor? wallClock = null
    )
    {
        if (
            !TryComputeLatencyBadge(
                metrics,
                gear,
                inRun,
                mainMenuCurrencyLeft,
                avoid,
                wallClock,
                out var visual,
                out var hit,
                out var rightEdge,
                out var iconSize,
                out var obstructed
            )
        )
        {
            var safe = metrics.SafeArea;
            var empty = new TouchRect(safe.Left, safe.Top, 0f, 0f);
            return new TouchLatencyLayout(empty, empty, empty, iconSize, Obstructed: true);
        }

        Span<TouchRect> buf = stackalloc TouchRect[2];
        var count = placedShortcuts.CopyTo(buf);
        return FinalizeLatencyLayout(
            metrics,
            gear,
            buf[..count],
            visual,
            hit,
            rightEdge,
            iconSize,
            obstructed,
            avoid
        );
    }

    private static bool TryComputeLatencyBadge(
        TouchMetrics metrics,
        TouchRect gear,
        bool inRun,
        float? mainMenuCurrencyLeft,
        TouchRect? avoid,
        TouchWallClockAnchor? wallClock,
        out TouchRect visual,
        out TouchRect hit,
        out float rightEdge,
        out float iconSize,
        out bool obstructed
    )
    {
        var safe = metrics.SafeArea;
        var gearHeight = gear.Height > 0.01f ? gear.Height : metrics.MinTarget;
        iconSize = Math.Clamp(gearHeight * 0.44f, metrics.Dp(18f), metrics.Dp(26f));
        var margin = metrics.Dp(6f);
        var availPopoverWidth = safe.Width - 2f * margin;
        var availPopoverHeight = safe.Height - 2f * margin;
        var visualHeight = Math.Max(metrics.Dp(24f), iconSize + metrics.Dp(4f));
        if (
            availPopoverWidth < metrics.Dp(160f)
            || availPopoverHeight < metrics.Dp(NetworkLatencyCardLayout.MinCardHeightUnits)
            || safe.Height < visualHeight
        )
        {
            visual = default;
            hit = default;
            rightEdge = 0f;
            obstructed = true;
            return false;
        }

        var width = Math.Min(safe.Width, visualHeight);
        var gap = metrics.Dp(8f);
        var centerY = gear.CenterY;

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

        obstructed = rightEdge - safe.Left < width;
        var minRightEdge = Math.Min(safe.Right, safe.Left + width);
        rightEdge = Math.Clamp(rightEdge, minRightEdge, safe.Right);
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

        return true;
    }

    private static TouchLatencyLayout FinalizeLatencyLayout(
        TouchMetrics metrics,
        TouchRect gear,
        ReadOnlySpan<TouchRect> placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        float rightEdge,
        float iconSize,
        bool obstructed,
        TouchRect? avoid
    )
    {
        if (!obstructed)
        {
            for (var i = 0; i < placedShortcuts.Length; i++)
            {
                var shortcut = placedShortcuts[i];
                if (hit.Overlaps(shortcut) || visual.Overlaps(shortcut))
                {
                    obstructed = true;
                    break;
                }
            }
        }

        if (obstructed)
        {
            var safe = metrics.SafeArea;
            return new TouchLatencyLayout(
                visual,
                hit,
                new TouchRect(safe.Left, safe.Top, 0f, 0f),
                iconSize,
                Obstructed: true
            );
        }

        var budgetCapacity = MaxLatencyWidthBudgetCapacity(placedShortcuts.Length);
        Span<float> budgets =
            budgetCapacity <= 96 ? stackalloc float[budgetCapacity] : new float[budgetCapacity];
        var budgetCount = CollectLatencyPopoverWidthBudgetsCore(
            metrics,
            gear,
            placedShortcuts,
            visual,
            hit,
            avoid,
            budgets
        );
        var minWidth = metrics.Dp(160f);
        var minCardWidth = metrics.Dp(NetworkLatencyCardLayout.MinCardWidth);
        var minCardHeight = metrics.Dp(NetworkLatencyCardLayout.MinCardHeightUnits);
        TouchRect popover = default;
        var placedAny = false;
        var smallestFailedWidth = float.PositiveInfinity;
        for (var i = 0; i < budgetCount; i++)
        {
            var budget = budgets[i];
            if (budget < minWidth - 0.01f)
                continue;
            var attemptWidth = Math.Min(minCardWidth, budget);
            if (attemptWidth >= smallestFailedWidth - 0.002f)
                continue;
            if (
                TryPlaceLatencyPopover(
                    metrics,
                    gear,
                    placedShortcuts,
                    visual,
                    hit,
                    rightEdge,
                    attemptWidth,
                    minCardHeight,
                    avoid,
                    out popover
                )
            )
            {
                placedAny = true;
                break;
            }
            smallestFailedWidth = Math.Min(smallestFailedWidth, attemptWidth);
        }

        if (!placedAny)
        {
            var safe = metrics.SafeArea;
            popover = new TouchRect(safe.Left, safe.Top, 0f, 0f);
            obstructed = true;
        }

        return new TouchLatencyLayout(visual, hit, popover, iconSize, obstructed);
    }

    public static float MaxLatencyPopoverWidth(
        TouchMetrics metrics,
        TouchRect gear,
        bool inRun,
        int shortcutCount,
        TouchRect visual,
        TouchRect hit,
        TouchRect? avoid = null
    )
    {
        var count = Math.Max(0, shortcutCount);
        Span<TouchRect> shortcuts = count <= 8 ? stackalloc TouchRect[count] : new TouchRect[count];
        var rowRightEdge = Math.Min(visual.Left, hit.Left);
        for (var i = 0; i < count; i++)
            shortcuts[i] = Shortcut(metrics, gear, i, inRun, rowRightEdge, count, avoid);
        var budgetCapacity = MaxLatencyWidthBudgetCapacity(count);
        Span<float> budgets =
            budgetCapacity <= 96 ? stackalloc float[budgetCapacity] : new float[budgetCapacity];
        var budgetCount = CollectLatencyPopoverWidthBudgetsCore(
            metrics,
            gear,
            shortcuts,
            visual,
            hit,
            avoid,
            budgets
        );
        return budgetCount > 0 ? budgets[0] : 0f;
    }

    public static float MaxLatencyPopoverWidth(
        TouchMetrics metrics,
        TouchShortcutBounds placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        TouchRect? avoid = null
    )
    {
        Span<TouchRect> buf = stackalloc TouchRect[2];
        var count = placedShortcuts.CopyTo(buf);
        return MaxLatencyPopoverWidth(metrics, buf[..count], visual, hit, avoid);
    }

    public static float MaxLatencyPopoverWidth(
        TouchMetrics metrics,
        ReadOnlySpan<TouchRect> placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        TouchRect? avoid = null
    )
    {
        var budgetCapacity = MaxLatencyWidthBudgetCapacity(placedShortcuts.Length);
        Span<float> budgets =
            budgetCapacity <= 96 ? stackalloc float[budgetCapacity] : new float[budgetCapacity];
        var count = CollectLatencyPopoverWidthBudgetsCore(
            metrics,
            gear: null,
            placedShortcuts,
            visual,
            hit,
            avoid,
            budgets
        );
        return count > 0 ? budgets[0] : 0f;
    }

    public static int CollectLatencyPopoverWidthBudgets(
        TouchMetrics metrics,
        TouchShortcutBounds placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        TouchRect? avoid,
        Span<float> destination
    )
    {
        Span<TouchRect> buf = stackalloc TouchRect[2];
        var count = placedShortcuts.CopyTo(buf);
        return CollectLatencyPopoverWidthBudgetsCore(
            metrics,
            gear: null,
            buf[..count],
            visual,
            hit,
            avoid,
            destination
        );
    }

    public static int CollectLatencyPopoverWidthBudgets(
        TouchMetrics metrics,
        ReadOnlySpan<TouchRect> placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        TouchRect? avoid,
        Span<float> destination
    ) =>
        CollectLatencyPopoverWidthBudgetsCore(
            metrics,
            gear: null,
            placedShortcuts,
            visual,
            hit,
            avoid,
            destination
        );

    public static int CollectLatencyPopoverWidthBudgets(
        TouchMetrics metrics,
        TouchRect gear,
        TouchShortcutBounds placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        TouchRect? avoid,
        Span<float> destination
    )
    {
        Span<TouchRect> buf = stackalloc TouchRect[2];
        var count = placedShortcuts.CopyTo(buf);
        return CollectLatencyPopoverWidthBudgetsCore(
            metrics,
            gear,
            buf[..count],
            visual,
            hit,
            avoid,
            destination
        );
    }

    public static int CollectLatencyPopoverWidthBudgets(
        TouchMetrics metrics,
        TouchRect gear,
        ReadOnlySpan<TouchRect> placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        TouchRect? avoid,
        Span<float> destination
    ) =>
        CollectLatencyPopoverWidthBudgetsCore(
            metrics,
            gear,
            placedShortcuts,
            visual,
            hit,
            avoid,
            destination
        );

    private static int CollectLatencyPopoverWidthBudgetsCore(
        TouchMetrics metrics,
        TouchRect? gear,
        ReadOnlySpan<TouchRect> placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        TouchRect? avoid,
        Span<float> destination
    )
    {
        if (destination.Length == 0)
            return 0;

        var safe = metrics.SafeArea;
        var margin = metrics.Dp(6f);
        var gap = metrics.Dp(8f);
        var clearance = metrics.Dp(4f);
        var minWidth = metrics.Dp(160f);
        var maxCardWidth = metrics.Dp(NetworkLatencyCardLayout.MaxCardWidth);
        var minLeft = safe.Left + margin;
        var maxRight = safe.Right - margin;
        var safeInsetWidth = Math.Max(0f, maxRight - minLeft);
        if (safeInsetWidth < minWidth - 0.01f)
            return 0;

        var belowBadgeTop = Math.Max(visual.Bottom, hit.Bottom) + clearance;

        var minRightObstacleLeft = maxRight + gap;
        var maxRightObstacleBottom = belowBadgeTop;
        var hasBelowRightObstacle = false;
        for (var i = 0; i < placedShortcuts.Length; i++)
        {
            var shortcut = placedShortcuts[i];
            if (
                shortcut.Bottom > belowBadgeTop
                && shortcut.Left > minLeft
                && shortcut.CenterX > hit.CenterX
            )
            {
                hasBelowRightObstacle = true;
                minRightObstacleLeft = Math.Min(minRightObstacleLeft, shortcut.Left);
                maxRightObstacleBottom = Math.Max(maxRightObstacleBottom, shortcut.Bottom);
            }
        }

        var count = 0;
        var widthLeftWithGap = hasBelowRightObstacle
            ? Math.Min(safeInsetWidth, Math.Max(0f, minRightObstacleLeft - gap - minLeft))
            : safeInsetWidth;
        var widthLeftWithClearance = hasBelowRightObstacle
            ? Math.Min(safeInsetWidth, Math.Max(0f, minRightObstacleLeft - clearance - minLeft))
            : safeInsetWidth;
        var belowShortcutsRoom = safe.Bottom - margin - (maxRightObstacleBottom + clearance);
        var fitsBelowShortcuts =
            !hasBelowRightObstacle
            || belowShortcutsRoom >= metrics.Dp(NetworkLatencyCardLayout.MinCardHeightUnits);

        if (!hasBelowRightObstacle)
        {
            AddWidthBudget(destination, ref count, safeInsetWidth, minWidth, maxCardWidth);
        }
        else if (widthLeftWithGap >= minWidth)
        {
            AddWidthBudget(destination, ref count, widthLeftWithGap, minWidth, maxCardWidth);
            AddWidthBudget(destination, ref count, widthLeftWithClearance, minWidth, maxCardWidth);
            if (fitsBelowShortcuts)
                AddWidthBudget(destination, ref count, safeInsetWidth, minWidth, maxCardWidth);
        }
        else if (widthLeftWithClearance >= minWidth)
        {
            AddWidthBudget(destination, ref count, widthLeftWithClearance, minWidth, maxCardWidth);
            if (fitsBelowShortcuts)
                AddWidthBudget(destination, ref count, safeInsetWidth, minWidth, maxCardWidth);
        }
        else if (fitsBelowShortcuts)
        {
            AddWidthBudget(destination, ref count, safeInsetWidth, minWidth, maxCardWidth);
        }

        var obsCapacity = placedShortcuts.Length + 3;
        Span<TouchRect> obstacles =
            obsCapacity <= 16 ? stackalloc TouchRect[obsCapacity] : new TouchRect[obsCapacity];
        var obsCount = FillLatencyObstacles(gear, placedShortcuts, hit, avoid, obstacles);

        AddObstacleIntervalWidthBudgets(
            obstacles[..obsCount],
            minLeft,
            maxRight,
            gap,
            minWidth,
            maxCardWidth,
            destination,
            ref count
        );
        AddObstacleIntervalWidthBudgets(
            obstacles[..obsCount],
            minLeft,
            maxRight,
            clearance,
            minWidth,
            maxCardWidth,
            destination,
            ref count
        );

        return count;
    }

    private static void AddObstacleIntervalWidthBudgets(
        ReadOnlySpan<TouchRect> obstacles,
        float minLeft,
        float maxRight,
        float padding,
        float minWidth,
        float maxCardWidth,
        Span<float> destination,
        ref int count
    )
    {
        var edgeCap = obstacles.Length + 1;
        Span<float> lefts = edgeCap <= 16 ? stackalloc float[edgeCap] : new float[edgeCap];
        Span<float> rights = edgeCap <= 16 ? stackalloc float[edgeCap] : new float[edgeCap];
        var leftCount = 0;
        var rightCount = 0;
        lefts[leftCount++] = minLeft;
        rights[rightCount++] = maxRight;

        for (var i = 0; i < obstacles.Length; i++)
        {
            var obs = obstacles[i];
            var l = obs.Right + padding;
            if (l >= minLeft - 0.001f && l <= maxRight - minWidth + 0.01f)
                AddUniqueCoord(lefts, ref leftCount, Math.Max(minLeft, l));

            var r = obs.Left - padding;
            if (r <= maxRight + 0.001f && r >= minLeft + minWidth - 0.01f)
                AddUniqueCoord(rights, ref rightCount, Math.Min(maxRight, r));
        }

        var passStart = count;
        for (var li = 0; li < leftCount; li++)
        {
            var l = lefts[li];
            for (var ri = 0; ri < rightCount; ri++)
            {
                var width = rights[ri] - l;
                if (width < minWidth - 0.01f)
                    continue;
                AddWidthBudget(destination, ref count, width, minWidth, maxCardWidth);
            }
        }

        for (var i = passStart + 1; i < count; i++)
        {
            var key = destination[i];
            var j = i - 1;
            while (j >= passStart && destination[j] < key)
            {
                destination[j + 1] = destination[j];
                j--;
            }
            destination[j + 1] = key;
        }
    }

    private static int FillLatencyObstacles(
        TouchRect? gear,
        ReadOnlySpan<TouchRect> placedShortcuts,
        TouchRect hit,
        TouchRect? avoid,
        Span<TouchRect> destination
    )
    {
        var count = 0;
        destination[count++] = hit;
        if (gear is { } gearRect)
            destination[count++] = gearRect;
        for (var i = 0; i < placedShortcuts.Length; i++)
            destination[count++] = placedShortcuts[i];
        if (avoid is { } avoidRect)
            destination[count++] = avoidRect;
        return count;
    }

    private static int MaxLatencyWidthBudgetCapacity(int placedShortcutCount)
    {
        var obsCount = Math.Max(0, placedShortcutCount) + 3;
        var edgeCount = obsCount + 1;
        return 3 + 2 * edgeCount * edgeCount;
    }

    public static bool TryResolveLatencyPopover<TState>(
        TouchMetrics metrics,
        TouchRect gear,
        TouchShortcutBounds placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        float rightEdge,
        TouchRect? avoid,
        TState state,
        Func<
            TState,
            float,
            (NetworkLatencyWidthPlan Plan, NetworkLatencyCardGeometry Geometry)
        > measure,
        out NetworkLatencyWidthPlan plan,
        out NetworkLatencyCardGeometry geometry,
        out TouchRect placed
    )
    {
        var budgetCapacity = MaxLatencyWidthBudgetCapacity(placedShortcuts.Count);
        Span<float> budgets =
            budgetCapacity <= 96 ? stackalloc float[budgetCapacity] : new float[budgetCapacity];
        var budgetCount = CollectLatencyPopoverWidthBudgets(
            metrics,
            gear,
            placedShortcuts,
            visual,
            hit,
            avoid,
            budgets
        );
        var minWidth = metrics.Dp(160f);
        plan = default;
        geometry = default;
        placed = default;

        for (var i = 0; i < budgetCount; i++)
        {
            var budget = budgets[i];
            if (budget < minWidth - 0.01f)
                continue;
            var (candidatePlan, candidateGeo) = measure(state, budget);
            plan = candidatePlan;
            geometry = candidateGeo;
            if (
                TryPlaceLatencyPopover(
                    metrics,
                    gear,
                    placedShortcuts,
                    visual,
                    hit,
                    rightEdge,
                    candidateGeo.CardWidth,
                    candidateGeo.CardHeight,
                    avoid,
                    out placed
                )
            )
                return true;
        }

        return false;
    }

    private static void AddWidthBudget(
        Span<float> destination,
        ref int count,
        float value,
        float minWidth,
        float maxCardWidth
    )
    {
        if (count >= destination.Length || !float.IsFinite(value) || value < minWidth - 0.01f)
            return;

        var maxCeil = MathF.Ceiling(maxCardWidth);
        var cappedMax = value >= maxCeil - 0.001f;
        for (var i = 0; i < count; i++)
        {
            if (MathF.Abs(destination[i] - value) < 0.002f)
                return;
            if (cappedMax && destination[i] >= maxCeil - 0.001f)
                return;
        }

        destination[count++] = value;
    }

    public static bool TryPlaceLatencyPopover(
        TouchMetrics metrics,
        TouchRect gear,
        bool inRun,
        int shortcutCount,
        TouchRect visual,
        TouchRect hit,
        float rightEdge,
        float desiredWidth,
        float desiredHeight,
        TouchRect? avoid,
        out TouchRect placed
    )
    {
        var count = Math.Max(0, shortcutCount);
        Span<TouchRect> shortcuts = count <= 8 ? stackalloc TouchRect[count] : new TouchRect[count];
        var rowRightEdge = Math.Min(visual.Left, hit.Left);
        for (var i = 0; i < count; i++)
            shortcuts[i] = Shortcut(metrics, gear, i, inRun, rowRightEdge, count, avoid);
        return TryPlaceLatencyPopover(
            metrics,
            gear,
            shortcuts,
            visual,
            hit,
            rightEdge,
            desiredWidth,
            desiredHeight,
            avoid,
            out placed
        );
    }

    public static bool TryPlaceLatencyPopover(
        TouchMetrics metrics,
        TouchRect gear,
        TouchShortcutBounds placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        float rightEdge,
        float desiredWidth,
        float desiredHeight,
        TouchRect? avoid,
        out TouchRect placed
    )
    {
        Span<TouchRect> buf = stackalloc TouchRect[2];
        var count = placedShortcuts.CopyTo(buf);
        return TryPlaceLatencyPopover(
            metrics,
            gear,
            buf[..count],
            visual,
            hit,
            rightEdge,
            desiredWidth,
            desiredHeight,
            avoid,
            out placed
        );
    }

    public static bool TryPlaceLatencyPopover(
        TouchMetrics metrics,
        TouchRect gear,
        ReadOnlySpan<TouchRect> placedShortcuts,
        TouchRect visual,
        TouchRect hit,
        float rightEdge,
        float desiredWidth,
        float desiredHeight,
        TouchRect? avoid,
        out TouchRect placed
    )
    {
        var safe = metrics.SafeArea;
        var margin = metrics.Dp(6f);
        var gap = metrics.Dp(8f);
        var clearance = metrics.Dp(4f);
        var minLeft = safe.Left + margin;
        var maxRight = safe.Right - margin;
        var minTop = safe.Top + margin;
        var maxBottom = safe.Bottom - margin;

        if (
            !float.IsFinite(desiredWidth)
            || !float.IsFinite(desiredHeight)
            || desiredWidth <= 0f
            || desiredHeight <= 0f
            || desiredWidth > maxRight - minLeft + 0.5f
            || desiredHeight > maxBottom - minTop + 0.5f
        )
        {
            placed = default;
            return false;
        }

        var w = Math.Min(desiredWidth, maxRight - minLeft);
        var h = Math.Min(desiredHeight, maxBottom - minTop);
        var maxLeft = Math.Max(minLeft, maxRight - w);
        var maxTop = Math.Max(minTop, maxBottom - h);

        var obsCapacity = placedShortcuts.Length + 3;
        Span<TouchRect> obstacles =
            obsCapacity <= 16 ? stackalloc TouchRect[obsCapacity] : new TouchRect[obsCapacity];
        var obsCount = FillLatencyObstacles(gear, placedShortcuts, hit, avoid, obstacles);

        var prefLeft = Math.Clamp(rightEdge - w, minLeft, maxLeft);
        var prefTop = Math.Max(visual.Bottom, hit.Bottom) + gap;
        var belowBadgeMinTop = Math.Max(visual.Bottom, hit.Bottom) + clearance;

        var coordCapacity = obsCount * 4 + 3;
        Span<float> xs =
            coordCapacity <= 64 ? stackalloc float[coordCapacity] : new float[coordCapacity];
        Span<float> ys =
            coordCapacity <= 64 ? stackalloc float[coordCapacity] : new float[coordCapacity];
        var xCount = 0;
        var yCount = 0;
        AddUniqueCoord(xs, ref xCount, prefLeft);
        AddUniqueCoord(xs, ref xCount, minLeft);
        AddUniqueCoord(xs, ref xCount, maxLeft);
        AddUniqueCoord(ys, ref yCount, Math.Clamp(prefTop, minTop, maxTop));
        AddUniqueCoord(ys, ref yCount, minTop);
        AddUniqueCoord(ys, ref yCount, maxTop);

        for (var i = 0; i < obsCount; i++)
        {
            var obs = obstacles[i];
            AddUniqueCoord(xs, ref xCount, Math.Clamp(obs.Left - gap - w, minLeft, maxLeft));
            AddUniqueCoord(xs, ref xCount, Math.Clamp(obs.Right + gap, minLeft, maxLeft));
            AddUniqueCoord(xs, ref xCount, Math.Clamp(obs.Left - clearance - w, minLeft, maxLeft));
            AddUniqueCoord(xs, ref xCount, Math.Clamp(obs.Right + clearance, minLeft, maxLeft));
            AddUniqueCoord(ys, ref yCount, Math.Clamp(obs.Bottom + gap, minTop, maxTop));
            AddUniqueCoord(ys, ref yCount, Math.Clamp(obs.Top - gap - h, minTop, maxTop));
            AddUniqueCoord(ys, ref yCount, Math.Clamp(obs.Bottom + clearance, minTop, maxTop));
            AddUniqueCoord(ys, ref yCount, Math.Clamp(obs.Top - clearance - h, minTop, maxTop));
        }

        var found = false;
        var bestScore = float.PositiveInfinity;
        TouchRect best = default;
        var aboveCost = metrics.Dp(10000f);
        var tightCost = metrics.Dp(400f);

        for (var xi = 0; xi < xCount; xi++)
        {
            var cx = xs[xi];
            for (var yi = 0; yi < yCount; yi++)
            {
                var cy = ys[yi];
                var cand = new TouchRect(cx, cy, w, h);
                if (
                    cand.Left < minLeft - 0.5f
                    || cand.Right > maxRight + 0.5f
                    || cand.Top < minTop - 0.5f
                    || cand.Bottom > maxBottom + 0.5f
                )
                    continue;

                var collides = false;
                var tightClearance = false;
                for (var oi = 0; oi < obsCount; oi++)
                {
                    var obs = obstacles[oi];
                    if (
                        cand.Left < obs.Right + clearance - 0.01f
                        && cand.Right > obs.Left - clearance + 0.01f
                        && cand.Top < obs.Bottom + clearance - 0.01f
                        && cand.Bottom > obs.Top - clearance + 0.01f
                    )
                    {
                        collides = true;
                        break;
                    }
                    if (
                        !tightClearance
                        && cand.Left < obs.Right + gap - 0.01f
                        && cand.Right > obs.Left - gap + 0.01f
                        && cand.Top < obs.Bottom + gap - 0.01f
                        && cand.Bottom > obs.Top - gap + 0.01f
                    )
                    {
                        tightClearance = true;
                    }
                }
                if (collides)
                    continue;

                var abovePenalty = cy >= belowBadgeMinTop - 0.5f ? 0f : aboveCost;
                var tightPenalty = tightClearance ? tightCost : 0f;
                var score =
                    abovePenalty
                    + tightPenalty
                    + MathF.Abs(cy - prefTop) * 4f
                    + MathF.Abs(cx - prefLeft);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = cand;
                    found = true;
                }
            }
        }

        placed = best;
        return found;
    }

    private static void AddUniqueCoord(Span<float> buffer, ref int count, float value)
    {
        for (var i = 0; i < count; i++)
        {
            if (MathF.Abs(buffer[i] - value) < 0.001f)
                return;
        }
        buffer[count++] = value;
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
        var left = safe.CenterX - width / 2;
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

public readonly record struct FullRunReplayHudLayout(
    TouchRect Card,
    TouchRect CollapsedTab,
    TouchRect ExitButton,
    bool ExitAnchoredToGear
);

/// <summary>What the replay HUD was laid out for, compared every frame and so free of allocation.
/// Native anchors round to whole pixels, so their sub-pixel drift does not rebuild the HUD.</summary>
public readonly record struct FullRunReplayHudKey(
    string Screen,
    (int Left, int Top, int Width, int Height)? Gear,
    (int Left, int Top, int Width, int Height)? Vault,
    (int Left, int Top, int Width, int Height)? Board
)
{
    public static FullRunReplayHudKey Create(
        string screen,
        TouchRect? gear,
        TouchRect? vault,
        TouchRect? board = null
    ) => new(screen, Round(gear), Round(vault), Round(board));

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

public readonly record struct TouchShortcutBounds(int Count, TouchRect First, TouchRect Second)
{
    public static TouchShortcutBounds Empty => default;

    public TouchRect this[int index] => index == 0 ? First : Second;

    public int CopyTo(Span<TouchRect> destination)
    {
        var count = Math.Clamp(Count, 0, Math.Min(2, destination.Length));
        if (count >= 1)
            destination[0] = First;
        if (count >= 2)
            destination[1] = Second;
        return count;
    }
}

public readonly record struct TouchShortcutsLayoutKey(
    string Screen,
    TouchRect Gear,
    bool InRun,
    int ShortcutCount,
    int RowRightEdge,
    bool InRow,
    TouchRect? QuantizedAvoid
)
{
    public static TouchShortcutsLayoutKey Create(
        string screen,
        TouchRect gear,
        bool inRun,
        int shortcutCount,
        float? rowRightEdge,
        bool inRow,
        TouchRect? avoid
    )
    {
        var rowRightKey = rowRightEdge is { } r ? (int)MathF.Round(r) : int.MinValue;
        var quantizedAvoid = avoid is { } a
            ? new TouchRect(
                MathF.Round(a.Left),
                MathF.Round(a.Top),
                MathF.Round(a.Width),
                MathF.Round(a.Height)
            )
            : (TouchRect?)null;
        return new TouchShortcutsLayoutKey(
            screen,
            gear,
            inRun,
            shortcutCount,
            rowRightKey,
            inRow,
            quantizedAvoid
        );
    }
}

public readonly record struct TouchLatencyBadgeLayoutKey(
    string Screen,
    bool InRun,
    int ShortcutCount,
    long ShortcutLayoutRevision,
    int GearLeft,
    int GearTop,
    int GearWidth,
    int GearHeight,
    int CurrencyLeft,
    int WallClockState,
    int WallClockLeft,
    int WallClockCenterY,
    int AvoidLeft,
    int AvoidTop,
    int AvoidWidth,
    int AvoidHeight
)
{
    public static TouchLatencyBadgeLayoutKey Create(
        string screen,
        TouchRect gear,
        bool inRun,
        int shortcutCount,
        long shortcutLayoutRevision,
        float? currencyLeft,
        TouchWallClockAnchor? wallClock,
        TouchRect? avoid
    )
    {
        var cur = currencyLeft is { } c ? (int)MathF.Round(c) : -1;
        var clockState = wallClock is null ? -1 : (wallClock.Value.Visible ? 1 : 0);
        var clockLeft = wallClock is { Visible: true } wc ? (int)MathF.Round(wc.Left) : -1;
        var clockCenterY = wallClock is { Visible: true } wcy ? (int)MathF.Round(wcy.CenterY) : -1;
        return new TouchLatencyBadgeLayoutKey(
            screen,
            inRun,
            shortcutCount,
            shortcutLayoutRevision,
            (int)MathF.Round(gear.Left),
            (int)MathF.Round(gear.Top),
            (int)MathF.Round(gear.Width),
            (int)MathF.Round(gear.Height),
            cur,
            clockState,
            clockLeft,
            clockCenterY,
            avoid is { } a ? (int)MathF.Round(a.Left) : -1,
            avoid is { } b ? (int)MathF.Round(b.Top) : -1,
            avoid is { } d ? (int)MathF.Round(d.Width) : -1,
            avoid is { } e ? (int)MathF.Round(e.Height) : -1
        );
    }
}

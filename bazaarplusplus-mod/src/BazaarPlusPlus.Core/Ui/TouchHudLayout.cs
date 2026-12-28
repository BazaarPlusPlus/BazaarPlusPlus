#nullable enable
namespace BazaarPlusPlus.Core.Ui;

public static class TouchHudLayout
{
    public const float WallClockClearanceDp = 52f;

    public const float WallClockWidthRatio = 1.4f;

    // The game's RealWorldClockView sits immediately left of the gameplay settings gear
    // (170x170 gear, 16px gap, 240px right-aligned clock text in Resources_Tabs_P).
    public static float WallClockLeft(TouchMetrics metrics, TouchRect gear) =>
        Math.Max(
            metrics.SafeArea.Left,
            gear.Left - Math.Max(metrics.Dp(WallClockClearanceDp), gear.Width * WallClockWidthRatio)
        );

    public static TouchRect ShortcutInRow(TouchMetrics metrics, TouchRect gear, int index)
    {
        var target = ShortcutSize(metrics, gear);
        var safe = metrics.SafeArea;
        var gap = metrics.Dp(4);
        var top = Math.Clamp(gear.CenterY - target / 2, safe.Top, safe.Bottom - target);
        var right = WallClockLeft(metrics, gear) - gap - index * (target + gap);
        return new TouchRect(Math.Max(safe.Left, right - target), top, target, target);
    }

    // Stack shortcuts vertically below the settings gear so nothing sits over the native
    // wall-clock text immediately left of the gear. When Screen Fill gathers the HUD above a
    // raised board on 4:3/squarer screens, place them in a row left of the wall clock instead.
    public static TouchRect Shortcut(TouchMetrics metrics, TouchRect gear, int index, bool inRun) =>
        inRun && ScreenFill.GathersHudAbove(metrics.CanvasWidth / metrics.CanvasHeight)
            ? ShortcutInRow(metrics, gear, index)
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

    // Three controls, step count and enough space for the action preview.
    private const float FullRunPlaqueMinWidthDp = 390f;

    public static FullRunReplayHudLayout FullRunReplay(
        TouchMetrics metrics,
        TouchRect? gear,
        TouchRect? clock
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
        var width = Math.Min(metrics.Dp(FullRunPlaqueMaxWidthDp), safe.Width - 2 * gutter);
        var left = safe.CenterX - width / 2;
        var bottom = safe.Bottom;
        if (clock is { } panel && panel.Bottom > bottom - 2 * height - 2 * gutter)
        {
            // The ordinary touch clock usually sits beside the vault at the far right.
            var after = safe.Right - panel.Right - 2 * gutter;
            var before = panel.Left - safe.Left - 2 * gutter;
            if (after >= minWidth - .01f)
            {
                width = Math.Min(width, after);
                left = panel.Right + gutter;
            }
            else if (before >= minWidth - .01f)
            {
                width = Math.Min(width, before);
                left = panel.Left - gutter - width;
            }
            else
                bottom = panel.Top - gutter;
        }

        var plaque = new TouchRect(left, bottom - height, width, height);
        var drawer = new TouchRect(left, plaque.Top - gutter - height, width, height);
        return new FullRunReplayHudLayout(plaque, drawer, exitButton, anchored);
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

public readonly record struct FullRunReplayHudLayout(
    TouchRect Plaque,
    TouchRect Drawer,
    TouchRect ExitButton,
    bool ExitAnchoredToGear
);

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

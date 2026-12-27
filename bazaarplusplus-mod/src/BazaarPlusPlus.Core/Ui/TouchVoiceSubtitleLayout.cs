#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.VoiceSubtitles;

namespace BazaarPlusPlus.Core.Ui;

public readonly record struct TouchVoiceSubtitleLayout(
    TouchRect Bounds,
    float EnglishFont,
    float ChineseFont
)
{
    private const float BaseSp = 14f;

    public static TouchVoiceSubtitleLayout For(
        TouchMetrics metrics,
        SubtitlePosition position,
        float englishScale,
        float chineseScale,
        bool bilingual,
        TouchRect? gear = null,
        TouchRect? clock = null
    )
    {
        var safe = metrics.SafeArea;
        var gap = metrics.Dp(8);
        // Before the native gear is found, reserve a large gear and both in-run targets.
        var size = metrics.MinTarget * 1.5f;
        var anchor =
            gear ?? new TouchRect(safe.Right - metrics.Dp(20) - size, safe.Top, size, size);
        var collection = TouchHudLayout.Shortcut(metrics, anchor, 0, inRun: true);
        var builds = TouchHudLayout.Shortcut(metrics, anchor, 1, inRun: true);
        var wallClockLeft = TouchHudLayout.WallClockLeft(metrics, anchor);
        var right =
            Math.Min(
                safe.Right,
                Math.Min(
                    Math.Min(anchor.Left, wallClockLeft),
                    Math.Min(collection.Left, builds.Left)
                )
            ) - gap;
        var left = safe.Left + gap;
        var top = safe.Top + gap;
        var bottom = safe.Bottom - gap;

        // Mirror the right clearance to keep center alignment relative to the safe area.
        if (position == SubtitlePosition.TopCenter)
            left = safe.CenterX - (right - safe.CenterX);
        // A narrow foldable may leave only a few glyphs per line between mirrored insets.
        if (right - left < safe.Width / 3)
        {
            top = Math.Max(
                top,
                Math.Max(anchor.Bottom, Math.Max(collection.Bottom, builds.Bottom)) + gap
            );
            left = safe.Left + gap;
            right = safe.Right - gap;
        }
        if (clock is { } panel && panel.Right > left && panel.Left < right)
        {
            if (panel.CenterY < safe.CenterY)
                top = Math.Max(top, panel.Bottom + gap);
            else
                bottom = Math.Min(bottom, panel.Top - gap);
        }

        var english = Math.Clamp(englishScale, 1f, 2.5f);
        var chinese = Math.Clamp(chineseScale, 1f, 2.5f);
        var effectiveChinese = VoiceSubtitleText.ChineseScale(english, chinese, bilingual);
        return new(
            new TouchRect(left, top, right - left, Math.Max(0, bottom - top)),
            metrics.Sp(Math.Max(TouchMetrics.MinBodySp, BaseSp * english)),
            metrics.Sp(Math.Max(TouchMetrics.MinBodySp, BaseSp * Math.Min(effectiveChinese, 2.5f)))
        );
    }

    public TouchVoiceSubtitleLayout FitHeight(float measuredHeight, float minimumFont)
    {
        if (measuredHeight <= Bounds.Height)
            return this;
        var factor = Bounds.Height / measuredHeight;
        return this with
        {
            EnglishFont = Math.Max(minimumFont, EnglishFont * factor),
            ChineseFont = Math.Max(minimumFont, ChineseFont * factor),
        };
    }
}

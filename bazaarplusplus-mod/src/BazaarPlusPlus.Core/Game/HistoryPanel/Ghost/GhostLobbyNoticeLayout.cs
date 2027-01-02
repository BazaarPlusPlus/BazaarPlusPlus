#nullable enable
using BazaarPlusPlus.Core.Ui;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public enum GhostLobbyNoticeLayoutMode
{
    Hidden = 0,
    SingleLine = 1,
    DoubleLine = 2,
}

public readonly record struct GhostLobbyNoticeLayoutResult(
    GhostLobbyNoticeLayoutMode Mode,
    TouchRect Capsule,
    TouchRect Icon,
    TouchRect Title,
    TouchRect Time,
    TouchRect ActionVisual,
    TouchRect ActionHit,
    TouchRect CloseHit,
    float CloseGlyphSize,
    float TitleFontSize,
    float TimeFontSize,
    float ActionFontSize,
    float Scale,
    bool Obstructed
);

public static class GhostLobbyNoticeLayout
{
    public const float ReferenceHeight = 1080f;

    public const float DesktopSingleHeight = 44f;
    public const float DesktopDoubleHeight = 56f;
    public const float DesktopMinWidth = 316f;
    public const float DesktopMaxSingleWidth = 456f;
    public const float DesktopMaxDoubleWidth = 360f;

    public const float DesktopPadLeft = 9f;
    public const float DesktopIconSize = 26f;
    public const float DesktopIconToTextGap = 8f;
    public const float DesktopTextToButtonGap = 10f;
    public const float DesktopButtonHeight = 30f;
    public const float DesktopButtonMinWidth = 56f;
    public const float DesktopButtonPadX = 13f;
    public const float DesktopButtonToCloseGap = 2f;
    public const float DesktopCloseSize = 28f;
    public const float DesktopPadRight = 6f;
    public const float DesktopCloseGlyphSize = 10f;

    public const float DesktopTitleFontSize = 14f;
    public const float DesktopTimeFontSize = 12f;
    public const float DesktopActionFontSize = 14f;

    public const float DesktopGearTopGap = 10f;
    public const float DesktopLeftClearance = 240f;
    public const float DesktopEdgeMargin = 8f;

    public const float MobileShortcutGapDp = 8f;
    public const float MobileSafeMarginDp = 6f;
    public const float MobileButtonToCloseGapBase = 4f;

    // 9 + 26 + 8 + 10 + 2 + 28 + 6 = 89u on desktop.
    public const float DesktopChromeWidth =
        DesktopPadLeft
        + DesktopIconSize
        + DesktopIconToTextGap
        + DesktopTextToButtonGap
        + DesktopButtonToCloseGap
        + DesktopCloseSize
        + DesktopPadRight;

    public static float MobileScale(TouchMetrics metrics) =>
        Math.Max(1f, metrics.MinTarget / DesktopSingleHeight);

    public static GhostLobbyNoticeLayoutResult ComputeDesktop(
        float canvasWidth,
        float canvasHeight,
        TouchRect gear,
        float singleLineTextWidth,
        float doubleLineTextWidth,
        float actionLabelWidth
    )
    {
        if (
            !float.IsFinite(canvasWidth)
            || !float.IsFinite(canvasHeight)
            || canvasWidth <= DesktopLeftClearance
            || canvasHeight <= DesktopSingleHeight
            || !IsValidRect(gear)
        )
            return ObstructedResult(1f);

        var safeSingleText = SanitizeWidth(singleLineTextWidth);
        var safeDoubleText = SanitizeWidth(doubleLineTextWidth);
        var safeActionLabel = SanitizeWidth(actionLabelWidth);

        var buttonWidth = Math.Max(
            DesktopButtonMinWidth,
            MathF.Ceiling(safeActionLabel) + 2f * DesktopButtonPadX
        );

        var rawSingleW = MathF.Ceiling(safeSingleText) + buttonWidth + DesktopChromeWidth;
        var rawDoubleW = MathF.Ceiling(safeDoubleText) + buttonWidth + DesktopChromeWidth;

        var rightEdge = Math.Clamp(
            gear.Right,
            DesktopLeftClearance,
            canvasWidth - DesktopEdgeMargin
        );
        var availableWidth = rightEdge - DesktopLeftClearance;
        if (availableWidth < DesktopMinWidth)
            return ObstructedResult(1f);

        GhostLobbyNoticeLayoutMode mode;
        float width;
        float height;

        if (rawSingleW <= Math.Min(DesktopMaxSingleWidth, availableWidth))
        {
            mode = GhostLobbyNoticeLayoutMode.SingleLine;
            width = Math.Min(availableWidth, Math.Max(DesktopMinWidth, rawSingleW));
            height = DesktopSingleHeight;
        }
        else if (rawDoubleW <= Math.Min(DesktopMaxDoubleWidth, availableWidth))
        {
            mode = GhostLobbyNoticeLayoutMode.DoubleLine;
            width = Math.Min(availableWidth, Math.Max(DesktopMinWidth, rawDoubleW));
            height = DesktopDoubleHeight;
        }
        else
        {
            return ObstructedResult(1f);
        }

        var left = rightEdge - width;
        var maxTop = Math.Max(DesktopEdgeMargin, canvasHeight - height - DesktopEdgeMargin);
        var top = Math.Clamp(gear.Bottom + DesktopGearTopGap, DesktopEdgeMargin, maxTop);
        var capsule = new TouchRect(left, top, width, height);

        var icon = new TouchRect(
            DesktopPadLeft,
            (height - DesktopIconSize) * 0.5f,
            DesktopIconSize,
            DesktopIconSize
        );
        var closeLeft = width - DesktopPadRight - DesktopCloseSize;
        var close = new TouchRect(
            closeLeft,
            (height - DesktopCloseSize) * 0.5f,
            DesktopCloseSize,
            DesktopCloseSize
        );
        var actionLeft = closeLeft - DesktopButtonToCloseGap - buttonWidth;
        var actionVisual = new TouchRect(
            actionLeft,
            (height - DesktopButtonHeight) * 0.5f,
            buttonWidth,
            DesktopButtonHeight
        );

        var textLeft = DesktopPadLeft + DesktopIconSize + DesktopIconToTextGap;
        var textWidth = Math.Max(1f, actionLeft - DesktopTextToButtonGap - textLeft);

        TouchRect titleRect;
        TouchRect timeRect;
        if (mode == GhostLobbyNoticeLayoutMode.SingleLine)
        {
            titleRect = new TouchRect(textLeft, 0f, textWidth, height);
            timeRect = default;
        }
        else
        {
            var titleTop = height * 0.5f - 18f;
            var timeTop = height * 0.5f + 1f;
            titleRect = new TouchRect(textLeft, titleTop, textWidth, 20f);
            timeRect = new TouchRect(textLeft, timeTop, textWidth, 18f);
        }

        return new GhostLobbyNoticeLayoutResult(
            Mode: mode,
            Capsule: capsule,
            Icon: icon,
            Title: titleRect,
            Time: timeRect,
            ActionVisual: actionVisual,
            ActionHit: actionVisual,
            CloseHit: close,
            CloseGlyphSize: DesktopCloseGlyphSize,
            TitleFontSize: DesktopTitleFontSize,
            TimeFontSize: DesktopTimeFontSize,
            ActionFontSize: DesktopActionFontSize,
            Scale: 1f,
            Obstructed: false
        );
    }

    public static GhostLobbyNoticeLayoutResult ComputeMobile(
        TouchMetrics metrics,
        TouchRect gear,
        TouchRect collectionShortcut,
        float singleLineTextWidth,
        float doubleLineTextWidth,
        float actionLabelWidth
    )
    {
        var scale = MobileScale(metrics);
        if (!IsValidRect(gear) || !IsValidRect(collectionShortcut))
            return ObstructedResult(scale);

        var safe = metrics.SafeArea;
        var safeSingleText = SanitizeWidth(singleLineTextWidth);
        var safeDoubleText = SanitizeWidth(doubleLineTextWidth);
        var safeActionLabel = SanitizeWidth(actionLabelWidth);

        var singleH = Math.Max(metrics.MinTarget, DesktopSingleHeight * scale);
        var doubleH = DesktopDoubleHeight * scale;
        var padLeft = DesktopPadLeft * scale;
        var iconSize = DesktopIconSize * scale;
        var iconGap = DesktopIconToTextGap * scale;
        var textToBtnGap = DesktopTextToButtonGap * scale;
        var btnPadX = DesktopButtonPadX * scale;
        var btnHeight = DesktopButtonHeight * scale;
        var btnMinW = DesktopButtonMinWidth * scale;
        var btnToCloseGap = MobileButtonToCloseGapBase * scale;
        // Close hit target stays full-height MinTarget flush right so action and close hits never overlap.
        var closeHitW = singleH;

        var buttonWidth = Math.Max(btnMinW, MathF.Ceiling(safeActionLabel) + 2f * btnPadX);
        var mobileChrome = padLeft + iconSize + iconGap + textToBtnGap + btnToCloseGap + closeHitW;
        var extraCloseAllowance = Math.Max(0f, mobileChrome - DesktopChromeWidth * scale);

        var minW = DesktopMinWidth * scale;
        var maxSingleW = DesktopMaxSingleWidth * scale + extraCloseAllowance;
        var maxDoubleW = DesktopMaxDoubleWidth * scale + extraCloseAllowance;

        var rawSingleW = MathF.Ceiling(safeSingleText) + buttonWidth + mobileChrome;
        var rawDoubleW = MathF.Ceiling(safeDoubleText) + buttonWidth + mobileChrome;

        var shortcutGap = metrics.Dp(MobileShortcutGapDp);
        var rightEdge = Math.Min(
            safe.Right - metrics.Dp(MobileSafeMarginDp),
            collectionShortcut.Left - shortcutGap
        );
        var leftClearance = Math.Max(
            safe.Left + metrics.Dp(MobileSafeMarginDp),
            DesktopLeftClearance
        );
        var availableWidth = rightEdge - leftClearance;

        if (availableWidth < minW)
            return ObstructedResult(scale);

        GhostLobbyNoticeLayoutMode mode;
        float width;
        float height;

        if (rawSingleW <= Math.Min(maxSingleW, availableWidth))
        {
            mode = GhostLobbyNoticeLayoutMode.SingleLine;
            width = Math.Min(availableWidth, Math.Max(minW, rawSingleW));
            height = singleH;
        }
        else if (rawDoubleW <= Math.Min(maxDoubleW, availableWidth))
        {
            mode = GhostLobbyNoticeLayoutMode.DoubleLine;
            width = Math.Min(availableWidth, Math.Max(minW, rawDoubleW));
            height = doubleH;
        }
        else
        {
            return ObstructedResult(scale);
        }

        var left = rightEdge - width;
        var minTop = safe.Top + metrics.Dp(4f);
        var maxTop = Math.Max(minTop, safe.Bottom - height - metrics.Dp(4f));
        var top = Math.Clamp(collectionShortcut.CenterY - height * 0.5f, minTop, maxTop);
        var capsule = new TouchRect(left, top, width, height);

        if (capsule.Overlaps(collectionShortcut) || capsule.Left < leftClearance - 0.01f)
            return ObstructedResult(scale);

        var icon = new TouchRect(padLeft, (height - iconSize) * 0.5f, iconSize, iconSize);
        var closeLeft = width - closeHitW;
        var closeHit = new TouchRect(closeLeft, 0f, closeHitW, height);
        var actionLeft = closeLeft - btnToCloseGap - buttonWidth;
        var actionVisual = new TouchRect(
            actionLeft,
            (height - btnHeight) * 0.5f,
            buttonWidth,
            btnHeight
        );
        var actionHit = new TouchRect(actionLeft, 0f, buttonWidth, height);

        var textLeft = padLeft + iconSize + iconGap;
        var textWidth = Math.Max(1f, actionLeft - textToBtnGap - textLeft);

        TouchRect titleRect;
        TouchRect timeRect;
        var titleFontSize = Math.Max(metrics.BodyText, DesktopTitleFontSize * scale);
        var timeFontSize = Math.Max(metrics.BodyText, DesktopTimeFontSize * scale);
        var actionFontSize = Math.Max(metrics.BodyText, DesktopActionFontSize * scale);

        if (mode == GhostLobbyNoticeLayoutMode.SingleLine)
        {
            titleRect = new TouchRect(textLeft, 0f, textWidth, height);
            timeRect = default;
        }
        else
        {
            var titleH = Math.Max(20f * scale, titleFontSize * 1.45f);
            var timeH = Math.Max(18f * scale, timeFontSize * 1.45f);
            var titleTop = Math.Max(2f * scale, height * 0.5f - titleH + 1f * scale);
            var timeTop = Math.Min(height - timeH - 2f * scale, height * 0.5f + 1f * scale);
            titleRect = new TouchRect(textLeft, titleTop, textWidth, titleH);
            timeRect = new TouchRect(textLeft, timeTop, textWidth, timeH);
        }

        return new GhostLobbyNoticeLayoutResult(
            Mode: mode,
            Capsule: capsule,
            Icon: icon,
            Title: titleRect,
            Time: timeRect,
            ActionVisual: actionVisual,
            ActionHit: actionHit,
            CloseHit: closeHit,
            CloseGlyphSize: DesktopCloseGlyphSize * scale,
            TitleFontSize: titleFontSize,
            TimeFontSize: timeFontSize,
            ActionFontSize: actionFontSize,
            Scale: scale,
            Obstructed: false
        );
    }

    private static GhostLobbyNoticeLayoutResult ObstructedResult(float scale) =>
        new(
            Mode: GhostLobbyNoticeLayoutMode.Hidden,
            Capsule: default,
            Icon: default,
            Title: default,
            Time: default,
            ActionVisual: default,
            ActionHit: default,
            CloseHit: default,
            CloseGlyphSize: 0f,
            TitleFontSize: DesktopTitleFontSize * scale,
            TimeFontSize: DesktopTimeFontSize * scale,
            ActionFontSize: DesktopActionFontSize * scale,
            Scale: scale,
            Obstructed: true
        );

    private static bool IsValidRect(TouchRect rect) =>
        float.IsFinite(rect.Left)
        && float.IsFinite(rect.Top)
        && float.IsFinite(rect.Width)
        && float.IsFinite(rect.Height)
        && rect.Width > 0.5f
        && rect.Height > 0.5f;

    private static float SanitizeWidth(float value) =>
        float.IsFinite(value) && value > 0f ? value : 0f;
}

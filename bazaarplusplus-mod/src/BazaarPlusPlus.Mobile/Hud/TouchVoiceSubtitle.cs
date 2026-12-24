using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.VoiceSubtitles;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed class TouchVoiceSubtitle
{
    private readonly record struct DisplayKey(
        string Stem,
        string Screen,
        SubtitleLanguageMode Language,
        BppChineseLocaleMode Script,
        SubtitlePosition Position,
        float EnglishScale,
        float ChineseScale,
        TouchRect? Gear,
        TouchRect? Clock
    );

    private DisplayKey? _shown;
    private RectTransform? _root;
    private TextMeshProUGUI? _english;
    private TextMeshProUGUI? _chinese;

    public void Hide()
    {
        if (_shown == null)
            return;
        _shown = null;
        if (MobilePlatform.Port.IsAlive(_root))
            _root.gameObject.SetActive(false);
    }

    public void Show(
        Transform parent,
        VoiceLine line,
        SubtitleLanguageMode language,
        SubtitlePosition position,
        float englishScale,
        float chineseScale,
        TouchHud hud
    )
    {
        if (string.IsNullOrEmpty(line.Stem))
        {
            Hide();
            return;
        }

        var screen = TouchScreen.Key();
        var key = new DisplayKey(
            line.Stem,
            screen,
            language,
            L.CurrentMode,
            position,
            englishScale,
            chineseScale,
            hud.Shortcuts.GearFor(screen),
            hud.ClockPanel
        );
        if (key == _shown)
            return;

        var english = VoiceSubtitleText.English(line, language);
        var chinese =
            language == SubtitleLanguageMode.EnglishOnly
                ? string.Empty
                : VoiceSubtitleText.ConvertCenteredChineseTrailingPunctuation(
                    L.ResolveChinese(line.Chinese?.Trim() ?? string.Empty),
                    position
                );
        if (english.Length == 0 && chinese.Length == 0)
        {
            Hide();
            return;
        }
        var metrics = TouchScreen.Read();
        var layout = TouchVoiceSubtitleLayout.For(
            metrics,
            position,
            englishScale,
            chineseScale,
            english.Length > 0 && chinese.Length > 0,
            key.Gear,
            key.Clock
        );
        var alignment = position switch
        {
            SubtitlePosition.TopLeft => TextAlignmentOptions.TopLeft,
            SubtitlePosition.TopRight => TextAlignmentOptions.TopRight,
            _ => TextAlignmentOptions.Top,
        };
        if (
            !MobilePlatform.Port.IsAlive(_root)
            || !MobilePlatform.Port.IsAlive(_english)
            || !MobilePlatform.Port.IsAlive(_chinese)
        )
        {
            var font = MobilePlatform.Port.GameFont();
            if (font == null)
                return;
            _root = TouchScreen.Child("VoiceSubtitle", parent, layout.Bounds);
            // TMP must allow overflow to keep the first glyph. Clip the final mesh at the HUD boundary.
            _root.gameObject.AddComponent<RectMask2D>();
            _english = CreateLabel("English", _root, font, layout.EnglishFont, alignment);
            _chinese = CreateLabel("Chinese", _root, font, layout.ChineseFont, alignment);
        }
        _root.gameObject.SetActive(true);
        TouchScreen.Place(_root, layout.Bounds);
        var englishLabel = _english!;
        var chineseLabel = _chinese!;
        SetText(englishLabel, english, alignment);
        SetText(chineseLabel, chinese, alignment);

        var width = layout.Bounds.Width;
        var englishHeight = Measure(englishLabel, english, width, layout.EnglishFont);
        var chineseHeight = Measure(chineseLabel, chinese, width, layout.ChineseFont);
        var available = layout.Bounds.Height;
        if (englishHeight + chineseHeight > available)
        {
            var fit = layout.FitHeight(englishHeight + chineseHeight, metrics.BodyText);
            englishHeight = Measure(englishLabel, english, width, fit.EnglishFont);
            chineseHeight = Measure(chineseLabel, chinese, width, fit.ChineseFont);
        }
        englishHeight = Math.Min(englishHeight, available);
        chineseHeight = Math.Min(chineseHeight, available - englishHeight);
        TouchScreen.Place(englishLabel.rectTransform, new(0, 0, width, englishHeight));
        TouchScreen.Place(chineseLabel.rectTransform, new(0, englishHeight, width, chineseHeight));
        _shown = key;
    }

    private static TextMeshProUGUI CreateLabel(
        string name,
        Transform parent,
        TMP_FontAsset font,
        float size,
        TextAlignmentOptions alignment
    )
    {
        var label = UiKit.Text(
            TouchScreen.Child(name, parent, default),
            font,
            string.Empty,
            size,
            alignment,
            UiKit.TextColor
        );
        label.richText = false;
        label.raycastTarget = false;
        label.textWrappingMode = TextWrappingModes.Normal;
        label.overflowMode = TextOverflowModes.Overflow;
        label.fontStyle = FontStyles.Normal;
        label.outlineColor = InGameTheme.Outline;
        label.outlineWidth = 0.1f;
        return label;
    }

    private static void SetText(TextMeshProUGUI label, string text, TextAlignmentOptions alignment)
    {
        label.gameObject.SetActive(text.Length > 0);
        label.alignment = alignment;
        label.text = text;
        MobilePlatform.Port.CoverText(label);
    }

    private static float Measure(TextMeshProUGUI label, string text, float width, float size)
    {
        if (text.Length == 0)
            return 0;
        label.fontSize = size;
        return label.GetPreferredValues(text, width, 0f).y;
    }
}

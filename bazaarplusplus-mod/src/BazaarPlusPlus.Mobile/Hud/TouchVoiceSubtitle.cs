using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.VoiceSubtitles;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed class TouchVoiceSubtitle
{
    private TextMeshProUGUI? _label;
    private string? _stem;
    private string? _screen;
    private SubtitleLanguageMode _language;
    private BppChineseLocaleMode _script;

    public void Hide()
    {
        if (_stem == null)
            return;
        _stem = null;
        _label?.gameObject.SetActive(false);
    }

    public void Show(Transform parent, VoiceLine line, SubtitleLanguageMode language)
    {
        if (string.IsNullOrEmpty(line.Stem))
        {
            Hide();
            return;
        }

        var screen = TouchScreen.Key();
        if (
            _stem == line.Stem
            && _language == language
            && _script == L.CurrentMode
            && screen == _screen
        )
            return;

        var metrics = TouchScreen.Read();
        var safe = metrics.SafeArea;
        if (_label == null)
        {
            var font = MobilePlatform.Port.GameFont();
            if (font == null)
                return;
            _label = UiKit.Text(
                TouchScreen.Child("VoiceSubtitle", parent, default),
                font,
                string.Empty,
                metrics.Sp(14),
                TextAlignmentOptions.Top,
                UiKit.TextColor
            );
            _label.richText = false;
            _label.fontStyle = FontStyles.Normal;
            _label.outlineColor = InGameTheme.Outline;
            _label.outlineWidth = 0.1f;
        }
        _label.fontSize = metrics.Sp(14);
        _stem = line.Stem;
        _language = language;
        _script = L.CurrentMode;
        _screen = screen;
        var english =
            language == SubtitleLanguageMode.ChineseOnly
            || string.Equals(line.Stem, line.English, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : line.English;
        var chinese =
            language == SubtitleLanguageMode.EnglishOnly
                ? string.Empty
                : L.ResolveChinese(line.Chinese);
        _label.text =
            string.IsNullOrEmpty(english) ? chinese
            : string.IsNullOrEmpty(chinese) ? english
            : english + "\n" + chinese;
        MobilePlatform.Port.CoverText(_label);
        var width = safe.Width * 0.84f;
        var height = _label.GetPreferredValues(_label.text, width, 0f).y;
        TouchScreen.Place(
            _label.rectTransform,
            new TouchRect(
                safe.Left + (safe.Width - width) * 0.5f,
                safe.Top + metrics.Dp(8),
                width,
                height
            )
        );
        _label.gameObject.SetActive(_label.text.Length > 0);
    }
}

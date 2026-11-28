#nullable enable
using System.Globalization;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.VoiceSubtitles;

internal static class VoiceSubtitlesSettingsDockEntry
{
    internal static void RegisterAll(SettingsDockEntryRegistry registry)
    {
        if (registry == null)
            throw new ArgumentNullException(nameof(registry));

        registry.Register(VoiceSubtitleModeSetting.Create());
        registry.Register(VoiceSubtitlesPositionSettingsDockEntry.Create());
        registry.Register(VoiceSubtitlesEnglishFontScaleSettingsDockEntry.Create());
        registry.Register(VoiceSubtitlesChineseFontScaleSettingsDockEntry.Create());
    }
}

internal static class VoiceSubtitlesPositionSettingsDockEntry
{
    private static readonly LocalizedTextSet Label = new(
        "Subtitle Position",
        "字幕位置",
        "字幕位置"
    );
    private static readonly LocalizedTextSet TopLeft = new("Top Left", "左上", "左上");
    private static readonly LocalizedTextSet TopRight = new("Top Right", "右上", "右上");
    private static readonly LocalizedTextSet TopCenter = new("Top Center", "顶部居中", "頂部置中");

    internal static CyclingSettingsDockEntry<SubtitlePosition> Create() =>
        new(
            BppSettingsDockOrder.VoiceSubtitlesPosition,
            "VoiceSubtitlesPosition",
            ResolveLabel,
            new[]
            {
                SubtitlePosition.TopLeft,
                SubtitlePosition.TopRight,
                SubtitlePosition.TopCenter,
            },
            config => config.VoiceSubtitlesPositionConfig.Value,
            (config, position) =>
            {
                config.VoiceSubtitlesPositionConfig.Value = position;
            },
            position => position != BppSettings.DefaultVoiceSubtitlesPosition,
            ResolveStatus
        );

    private static string ResolveLabel(string languageCode) => Resolve(Label, languageCode);

    private static string ResolveStatus(SubtitlePosition position, string languageCode)
    {
        return Resolve(
            position switch
            {
                SubtitlePosition.TopRight => TopRight,
                SubtitlePosition.TopCenter => TopCenter,
                _ => TopLeft,
            },
            languageCode
        );
    }

    private static string Resolve(LocalizedTextSet text, string languageCode) =>
        text.Resolve(languageCode, L.CurrentMode);
}

internal static class VoiceSubtitlesEnglishFontScaleSettingsDockEntry
{
    internal static CyclingSettingsDockEntry<float> Create() =>
        VoiceSubtitlesFontScaleDockEntryFactory.Create(
            BppSettingsDockOrder.VoiceSubtitlesEnglishFontScale,
            "VoiceSubtitlesEnglishFontScale",
            new LocalizedTextSet("English Size", "英文字号", "英文字號"),
            config => config.VoiceSubtitlesEnglishFontScaleConfig.Value,
            (config, scale) =>
            {
                config.VoiceSubtitlesEnglishFontScaleConfig.Value = scale;
            }
        );
}

internal static class VoiceSubtitlesChineseFontScaleSettingsDockEntry
{
    internal static CyclingSettingsDockEntry<float> Create() =>
        VoiceSubtitlesFontScaleDockEntryFactory.Create(
            BppSettingsDockOrder.VoiceSubtitlesChineseFontScale,
            "VoiceSubtitlesChineseFontScale",
            new LocalizedTextSet("Chinese Size", "中文字号", "中文字號"),
            config => config.VoiceSubtitlesChineseFontScaleConfig.Value,
            (config, scale) =>
            {
                config.VoiceSubtitlesChineseFontScaleConfig.Value = scale;
            }
        );
}

internal static class VoiceSubtitlesFontScaleDockEntryFactory
{
    private const float ComparisonTolerance = 0.0001f;
    private static readonly float[] ScaleLadder = { 1f, 1.25f, 1.5f, 1.75f, 2f, 2.25f, 2.5f };

    internal static CyclingSettingsDockEntry<float> Create(
        int order,
        string key,
        LocalizedTextSet label,
        Func<BppSettings, float> read,
        Action<BppSettings, float> write
    ) =>
        new(
            order,
            key,
            languageCode => label.Resolve(languageCode, L.CurrentMode),
            ScaleLadder,
            read,
            write,
            scale => Math.Abs(scale - 1f) > ComparisonTolerance,
            (scale, _) => scale.ToString("0.##", CultureInfo.InvariantCulture) + "x"
        );
}

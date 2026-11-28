#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.VoiceSubtitles;

public static class VoiceSubtitleModeSetting
{
    private static readonly LocalizedTextSet Label = new("Subtitle Mode", "字幕模式", "字幕模式");
    private static readonly LocalizedTextSet Off = new("OFF", "关闭", "關閉");
    private static readonly LocalizedTextSet Both = new("BOTH", "双语", "雙語");
    private static readonly LocalizedTextSet Chinese = new("ZH", "中文", "中文");
    private static readonly LocalizedTextSet English = new("EN", "英文", "英文");

    public static ISettingsDockEntry Create() =>
        new CyclingSettingsDockEntry<SubtitleMode>(
            BppSettingsDockOrder.VoiceSubtitles,
            "VoiceSubtitles",
            languageCode => Label.Resolve(languageCode, L.CurrentMode),
            new[]
            {
                SubtitleMode.Off,
                SubtitleMode.Both,
                SubtitleMode.Chinese,
                SubtitleMode.English,
            },
            ReadMode,
            WriteMode,
            mode => mode != SubtitleMode.Off,
            ResolveStatus
        );

    private static SubtitleMode ReadMode(BppSettings config)
    {
        if (!config.EnableVoiceSubtitlesConfig.Value)
            return SubtitleMode.Off;

        return (config.VoiceSubtitlesLanguageModeConfig.Value) switch
        {
            SubtitleLanguageMode.ChineseOnly => SubtitleMode.Chinese,
            SubtitleLanguageMode.EnglishOnly => SubtitleMode.English,
            _ => SubtitleMode.Both,
        };
    }

    private static void WriteMode(BppSettings config, SubtitleMode mode)
    {
        config.EnableVoiceSubtitlesConfig.Value = mode != SubtitleMode.Off;

        config.VoiceSubtitlesLanguageModeConfig.Value = mode switch
        {
            SubtitleMode.Chinese => SubtitleLanguageMode.ChineseOnly,
            SubtitleMode.English => SubtitleLanguageMode.EnglishOnly,
            _ => SubtitleLanguageMode.Both,
        };
    }

    private static string ResolveStatus(SubtitleMode mode, string languageCode)
    {
        var text = mode switch
        {
            SubtitleMode.Both => Both,
            SubtitleMode.Chinese => Chinese,
            SubtitleMode.English => English,
            _ => Off,
        };
        return text.Resolve(languageCode, L.CurrentMode);
    }

    internal enum SubtitleMode
    {
        Off,
        Both,
        Chinese,
        English,
    }
}

#nullable enable
using BazaarPlusPlus.Core.Config;

namespace BazaarPlusPlus.Game.VoiceSubtitles;

public static class VoiceSubtitleText
{
    private const float ScaleComparisonTolerance = 0.0001f;
    private const float BilingualChineseScaleMultiplier = 1.08f;

    public static string English(VoiceLine line, SubtitleLanguageMode language)
    {
        if (language == SubtitleLanguageMode.ChineseOnly)
            return string.Empty;
        var english = line.English?.Trim() ?? string.Empty;
        var stem = line.Stem?.Trim() ?? string.Empty;
        return
            stem.IndexOf("Dooley", StringComparison.OrdinalIgnoreCase) >= 0
            && string.Equals(english, stem, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : english;
    }

    // At equal sizes Chinese glyphs look smaller next to English. Only adjust bilingual cues.
    public static float ChineseScale(float english, float chinese, bool bilingual) =>
        bilingual && Math.Abs(english - chinese) <= ScaleComparisonTolerance
            ? english * BilingualChineseScaleMultiplier
            : chinese;

    public static string ConvertCenteredChineseTrailingPunctuation(
        string chinese,
        SubtitlePosition position
    )
    {
        if (position != SubtitlePosition.TopCenter || string.IsNullOrEmpty(chinese))
            return chinese;

        var punctuationIndex = chinese.Length - 1;
        while (punctuationIndex >= 0 && IsClosingQuote(chinese[punctuationIndex]))
            punctuationIndex--;

        if (punctuationIndex < 0)
            return chinese;

        var halfwidthPunctuation = chinese[punctuationIndex] switch
        {
            '。' => '｡', // U+3002 IDEOGRAPHIC FULL STOP -> U+FF61 HALFWIDTH IDEOGRAPHIC FULL STOP
            '！' => '!',
            '？' => '?',
            _ => '\0',
        };
        if (halfwidthPunctuation == '\0')
            return chinese;

        return chinese.Substring(0, punctuationIndex)
            + halfwidthPunctuation
            + chinese.Substring(punctuationIndex + 1);
    }

    private static bool IsClosingQuote(char value) => value is '」' or '』' or '”' or '’';
}

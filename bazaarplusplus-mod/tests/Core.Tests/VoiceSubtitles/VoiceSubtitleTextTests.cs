using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.VoiceSubtitles;
using Xunit;

namespace VoiceSubtitles.Tests;

public sealed class VoiceSubtitleTextTests
{
    [Theory]
    [InlineData("001_Dooley", " 001_dooley ", SubtitleLanguageMode.Both, "")]
    [InlineData("001_Dooley", " Hello! ", SubtitleLanguageMode.Both, "Hello!")]
    [InlineData("Hello", "Hello", SubtitleLanguageMode.EnglishOnly, "Hello")]
    [InlineData("Hello", "Hello", SubtitleLanguageMode.ChineseOnly, "")]
    public void English_hides_only_placeholder_text_or_a_disabled_language(
        string stem,
        string english,
        SubtitleLanguageMode mode,
        string expected
    ) =>
        Assert.Equal(
            expected,
            VoiceSubtitleText.English(new VoiceLine(stem, english, "", 1), mode)
        );
}

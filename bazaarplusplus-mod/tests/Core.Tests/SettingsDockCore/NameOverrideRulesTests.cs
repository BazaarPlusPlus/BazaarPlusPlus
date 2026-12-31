using BazaarPlusPlus.Game.NameOverride;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class NameOverrideRulesTests
{
    [Theory]
    [InlineData(false, "Player", null)]
    [InlineData(true, "Player", "Anonymous")]
    [InlineData(true, "******", "Anonymous")]
    [InlineData(true, null, "Anonymous")]
    [InlineData(true, "Anonymous", null)]
    public void Profile_display_override_is_idempotent(
        bool enabled,
        string? original,
        string? expected
    )
    {
        Assert.Equal(
            expected != null,
            NameOverrideRules.TryGetDisplayNameOverride(enabled, original, out var result)
        );
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(false, "Player", "Player", null)]
    [InlineData(true, "Player", "Player", "Anonymous")]
    [InlineData(true, "Player", "player", null)]
    [InlineData(true, "Player", "Opponent", null)]
    [InlineData(true, "Player", "Anonymous", null)]
    [InlineData(true, "Anonymous", "Anonymous", "Anonymous")]
    [InlineData(true, null, "Player", null)]
    [InlineData(true, null, null, null)]
    [InlineData(true, "", "", null)]
    [InlineData(true, " ", " ", null)]
    public void Banner_override_requires_an_exact_profile_match(
        bool enabled,
        string? profile,
        string? original,
        string? expected
    )
    {
        Assert.Equal(
            expected != null,
            NameOverrideRules.TryGetReplacementName(enabled, profile, original, out var result)
        );
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(false, "Player", "Player", true)]
    [InlineData(false, "Player", "Anonymous", true)]
    [InlineData(false, "Player", "******", true)]
    [InlineData(false, "Player", "Opponent", false)]
    [InlineData(false, "Player", "player", false)]
    [InlineData(false, "Player", null, false)]
    [InlineData(false, null, "Anonymous", false)]
    [InlineData(true, "Player", "Player", false)]
    [InlineData(true, "Player", "Anonymous", false)]
    [InlineData(true, "Player", "******", false)]
    public void Only_matching_non_opponent_banners_refresh(
        bool opponent,
        string? profile,
        string? current,
        bool expected
    ) =>
        Assert.Equal(
            expected,
            NameOverrideRules.ShouldRefreshBanner(opponent, profile, current, "******")
        );
}

using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Game.BilingualItemNames;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class BilingualItemNamesTests
{
    [Theory]
    [InlineData(CardType.Item, true)]
    [InlineData(CardType.Skill, true)]
    [InlineData(CardType.CombatEncounter, true)]
    [InlineData(CardType.EncounterStep, true)]
    [InlineData(CardType.EventEncounter, true)]
    [InlineData(CardType.PedestalEncounter, true)]
    [InlineData(CardType.PvpEncounter, false)]
    [InlineData(CardType.SocketEffect, false)]
    [InlineData(CardType.PlayerEffect, false)]
    public void Only_supported_card_types_get_a_subtitle(CardType type, bool supported) =>
        Assert.Equal(supported, BilingualNameCardEligibility.IsSupported(type));

    [Theory]
    [InlineData(null, "Lighter", null)]
    [InlineData(" ", "Lighter", null)]
    [InlineData("Lighter", null, null)]
    [InlineData("Lighter", " ", null)]
    [InlineData(" Lighter", "Lighter ", null)]
    [InlineData("Lighter", " 打火机 ", "打火机")]
    [InlineData("打火机", " Lighter ", "Lighter")]
    public void Subtitle_requires_two_distinct_trimmed_titles(
        string? primary,
        string? secondary,
        string? expected
    ) => Assert.Equal(expected, BilingualItemNamePresentation.TryBuildSubtitle(primary, secondary));
}

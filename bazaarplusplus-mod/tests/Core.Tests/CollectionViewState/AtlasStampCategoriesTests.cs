#nullable enable
using BazaarPlusPlus.Core.Cards;
using Xunit;

namespace CollectionViewStates.Tests;

public sealed class AtlasStampCategoriesTests
{
    [Theory]
    [InlineData(CardType.EventEncounter, "Encounter")]
    [InlineData(CardType.PedestalEncounter, "Encounter")]
    [InlineData(CardType.CombatEncounter, "Monster")]
    [InlineData(CardType.Item, "Item")]
    [InlineData(CardType.Skill, "Skill")]
    [InlineData(CardType.EncounterStep, null)]
    [InlineData(CardType.PvpEncounter, null)]
    [InlineData(CardType.SocketEffect, null)]
    [InlineData(CardType.PlayerEffect, null)]
    public void AtlasCategoryForTooltip(CardType type, string? expected) =>
        Assert.Equal(expected, AtlasStampCategories.For(type));

    [Fact]
    public void AtlasLoadsSharedEncounterCategoryOnce() =>
        Assert.Equal(
            new[] { "Encounter", "Item", "Monster", "Skill" },
            AtlasStampCategories.All.OrderBy(x => x, StringComparer.Ordinal)
        );
}

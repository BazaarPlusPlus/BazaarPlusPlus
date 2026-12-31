using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Game.CollectionPanel.Data;
using BazaarPlusPlus.Mobile;
using BazaarPlusPlus.Mobile.Collection;
using Xunit;

namespace AndroidHost.Tests;

public sealed class TouchCollectionPreviewTests
{
    [Fact]
    public void Sell_price_uses_each_reachable_tier_color_and_fusion_separator()
    {
        Assert.Equal(
            "<color=#B46241>2</color> <sprite name=Fusion> <color=#C0C0C0>4</color> "
                + "<sprite name=Fusion> <color=#FFD700>8</color> <sprite name=Fusion> <color=#00FFFF>16</color>",
            Price(CardType.Item, CardTier.Bronze, 2, 4, 8, 16)
        );
    }

    [Fact]
    public void A_zero_starting_price_is_part_of_the_progression()
    {
        Assert.Equal(
            "<color=#C0C0C0>0</color> <sprite name=Fusion> <color=#FFD700>2</color> "
                + "<sprite name=Fusion> <color=#00FFFF>4</color>",
            Price(CardType.Item, CardTier.Silver, 0, 2, 4)
        );
    }

    [Theory]
    [InlineData(4, "4")]
    [InlineData(0, "0")]
    public void Constant_price_is_shown_once(float price, string expected)
    {
        Assert.Equal(expected, Price(CardType.Item, CardTier.Silver, price, price, price));
    }

    [Theory]
    [InlineData(CardType.Skill)]
    [InlineData(CardType.CombatEncounter)]
    public void Only_items_show_a_price(CardType type)
    {
        Assert.Empty(Price(type, CardTier.Gold, 2, 4));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1f)]
    public void An_invalid_price_prevents_merging_and_only_a_valid_starting_price_remains(
        float? invalid
    )
    {
        Assert.Empty(Price(CardType.Item, CardTier.Gold, invalid, 4));
        Assert.Equal("2", Price(CardType.Item, CardTier.Silver, 2, invalid, 8));
    }

    [Fact]
    public void Legendary_item_uses_one_preview_for_all_attributes_and_the_description_fallback()
    {
        var card = new CollectionCardVm
        {
            Type = CardType.Item,
            StartingTier = CardTier.Legendary,
            Description = "Fallback",
        };
        var preview = TouchCollectionPreview.Build(
            card,
            subject =>
            {
                Assert.Equal(CardTier.Legendary, subject.Tier);
                return new MobileCardPreview(
                    null,
                    Cooldown: 1.5f,
                    Ammo: 0,
                    Crit: 25,
                    SellPrice: 4.2f
                );
            }
        );
        Assert.Equal(new TouchCollectionPreview("Fallback", "1.5", "0", "25%", "4"), preview);
    }

    private static string Price(CardType type, CardTier startingTier, params float?[] prices) =>
        TouchCollectionPreview
            .Build(
                new CollectionCardVm { Type = type, StartingTier = startingTier },
                subject => new MobileCardPreview(
                    null,
                    SellPrice: prices[subject.Tier - startingTier]
                )
            )
            .SellPrice;
}

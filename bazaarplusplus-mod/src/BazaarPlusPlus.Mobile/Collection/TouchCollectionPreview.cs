using System.Globalization;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.CardRental;
using BazaarPlusPlus.Game.CollectionPanel.Data;
using BazaarPlusPlus.Game.CollectionPanel.Tooltips;

namespace BazaarPlusPlus.Mobile.Collection;

internal readonly record struct TouchCollectionPreview(
    string Text,
    string Cooldown,
    string Ammo,
    string Crit,
    string SellPrice
)
{
    public static TouchCollectionPreview Build(
        CollectionCardVm card,
        Func<CardRentalSubject, MobileCardPreview> previewAt
    )
    {
        var texts = new List<CollectionTierTooltipText>();
        var cooldowns = new List<CollectionTierTooltipText>();
        var ammunition = new List<CollectionTierTooltipText>();
        var crits = new List<CollectionTierTooltipText>();
        var sellPrices = new List<CollectionTierTooltipText>();
        var completePrices = card.Type == CardType.Item;
        foreach (var tier in ReachableTiers(card.StartingTier))
        {
            var preview = previewAt(new CardRentalSubject(card.Id, tier));
            if (preview.Text != null)
                texts.Add(new(tier, preview.Text));
            if (preview.Cooldown is > 0)
                cooldowns.Add(
                    new(tier, preview.Cooldown.Value.ToString("0.#", CultureInfo.InvariantCulture))
                );
            if (preview.Ammo is >= 0)
                ammunition.Add(
                    new(tier, preview.Ammo.Value.ToString("0", CultureInfo.InvariantCulture))
                );
            if (preview.Crit is > 0)
                crits.Add(
                    new(
                        tier,
                        preview.Crit.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%"
                    )
                );
            if (completePrices && preview.SellPrice is >= 0)
                sellPrices.Add(
                    new(tier, preview.SellPrice.Value.ToString("0", CultureInfo.InvariantCulture))
                );
            else
                completePrices = false;
        }

        // Like desktop, keep the starting price if a later tier cannot be compared.
        return new TouchCollectionPreview(
            texts.Count == 0
                ? card.Description
                : CollectionTierTooltipTextMerger.MergeLines(texts, keepValuesTogether: true),
            CollectionTierTooltipTextMerger.Merge(cooldowns),
            CollectionTierTooltipTextMerger.Merge(ammunition),
            CollectionTierTooltipTextMerger.Merge(crits),
            completePrices
                ? CollectionTierTooltipTextMerger.Merge(sellPrices)
                : sellPrices.FirstOrDefault().Text ?? string.Empty
        );
    }

    public static IEnumerable<CardTier> ReachableTiers(CardTier starting)
    {
        if (starting == CardTier.Legendary)
        {
            yield return CardTier.Legendary;
            yield break;
        }
        for (var tier = starting; tier <= CardTier.Diamond; tier++)
            yield return tier;
    }
}

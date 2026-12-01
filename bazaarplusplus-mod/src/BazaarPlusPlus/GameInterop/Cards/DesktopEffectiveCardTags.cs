#nullable enable
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.GameInterop.Cards;

internal static class DesktopEffectiveCardTags
{
    internal static EffectiveCardTags Read(Card card) =>
        Read(
            card.Tags,
            card.HiddenTags,
            card.Template,
            card is ItemCard item ? item.Enchantment : null
        );

    internal static EffectiveCardTags Read(
        IEnumerable<ECardTag>? runtimeTags,
        IEnumerable<EHiddenTag>? runtimeHiddenTags,
        ITCard? template,
        EEnchantmentType? activeEnchantment
    )
    {
        IEnumerable<ECardTag>? enchantmentTags = null;
        IEnumerable<EHiddenTag>? enchantmentHiddenTags = null;
        if (
            activeEnchantment is { } active
            && template is TCardItem { Enchantments: not null } itemTemplate
            && itemTemplate.Enchantments.TryGetValue(active, out var enchantment)
        )
        {
            enchantmentTags = enchantment?.Tags;
            enchantmentHiddenTags = enchantment?.HiddenTags;
        }

        return new EffectiveCardTags(
            Tags(runtimeTags),
            Tags(template?.Tags),
            Tags(enchantmentTags),
            HiddenTags(runtimeHiddenTags),
            HiddenTags(template?.HiddenTags),
            HiddenTags(enchantmentHiddenTags)
        );
    }

    private static IReadOnlyCollection<CardTag>? Tags(IEnumerable<ECardTag>? source) =>
        source == null ? null : DesktopCardFacets.Tag.ToFacetSet(source);

    private static IReadOnlyCollection<CardHiddenTag>? HiddenTags(
        IEnumerable<EHiddenTag>? source
    ) => source == null ? null : DesktopCardFacets.HiddenTag.ToFacetSet(source);
}

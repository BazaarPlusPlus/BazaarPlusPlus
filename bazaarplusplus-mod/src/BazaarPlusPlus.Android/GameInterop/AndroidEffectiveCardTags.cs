using BazaarPlusPlus.Core.Cards;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppBazaarGameShared.Domain.Cards;
using Il2CppBazaarGameShared.Domain.Cards.Item;
using Il2CppBazaarGameShared.Domain.Core.Types;

namespace BazaarPlusPlus.Android.GameInterop;

internal static class AndroidEffectiveCardTags
{
    internal static EffectiveCardTags Read(Card card, ITCard? fallbackTemplate = null)
    {
        var item = card.TryCast<ItemCard>();
        var active = item == null ? null : AndroidGameIds.Unboxed(() => item.Enchantment);
        return Read(card.Tags, card.HiddenTags, card.Template ?? fallbackTemplate, active);
    }

    internal static EffectiveCardTags Read(
        Il2CppSystem.Collections.Generic.HashSet<ECardTag>? runtimeTags,
        Il2CppSystem.Collections.Generic.HashSet<EHiddenTag>? runtimeHiddenTags,
        ITCard? template,
        EEnchantmentType? activeEnchantment
    )
    {
        HashSet<CardTag>? enchantmentTags = null;
        HashSet<CardHiddenTag>? enchantmentHiddenTags = null;
        var itemTemplate = template?.TryCast<TCardItem>();
        if (
            activeEnchantment is { } type
            && itemTemplate != null
            && itemTemplate.TryGetEnchantmentTemplate(type, out var enchantment)
            && enchantment != null
        )
        {
            enchantmentTags = AndroidCardFacets.Tag.ToFacetSet(Materialize(enchantment.Tags));
            enchantmentHiddenTags = AndroidCardFacets.HiddenTag.ToFacetSet(
                Materialize(enchantment.HiddenTags)
            );
        }

        return new EffectiveCardTags(
            AndroidCardFacets.Tag.ToFacetSet(Materialize(runtimeTags)),
            AndroidCardFacets.Tag.ToFacetSet(Materialize(template?.Tags)),
            enchantmentTags,
            AndroidCardFacets.HiddenTag.ToFacetSet(Materialize(runtimeHiddenTags)),
            AndroidCardFacets.HiddenTag.ToFacetSet(Materialize(template?.HiddenTags)),
            enchantmentHiddenTags
        );
    }

    private static HashSet<T> Materialize<T>(Il2CppSystem.Collections.Generic.HashSet<T>? source)
        where T : unmanaged
    {
        var values = new HashSet<T>();
        if (source != null)
            foreach (var value in source)
                values.Add(value);
        return values;
    }
}

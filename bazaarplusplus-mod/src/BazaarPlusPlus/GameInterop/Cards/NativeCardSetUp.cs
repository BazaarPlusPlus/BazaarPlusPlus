#nullable enable
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Cards.Interfaces;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Cards.Skill;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Cards.CardRental;
using TheBazaar.UI;

namespace BazaarPlusPlus.GameInterop.Cards;

// Keep saved values before SetUp because it overwrites the instance dictionary with starting
// tier values and replaces the client dictionary with tier and enchantment defaults.
internal static partial class NativeCardSetUp
{
    private const string TinyArtKeyword = "_ISTINY_ON";

    public static TCardInstance Instance(
        TCardBase template,
        CardRentalSubject subject,
        string instanceId
    )
    {
        var tier = DesktopCardFacets.Tier.TryToSource(subject.Tier, out var nativeTier)
            ? nativeTier
            : template.StartingTier;
        var attributes = Values(subject.Attributes);
        if (TinySize(template, subject) != null)
            attributes[ECardAttributeType.Tiny] = 1;
        if (template.Type == ECardType.Skill)
        {
            return new TCardInstanceSkill
            {
                TemplateId = template.Id,
                TemplateVersion = string.Empty,
                InstanceId = instanceId,
                Tier = tier,
                Attributes = attributes,
            };
        }
        return new TCardInstanceItem
        {
            TemplateId = template.Id,
            TemplateVersion = string.Empty,
            InstanceId = instanceId,
            Tier = tier,
            Attributes = attributes,
            EnchantmentType =
                subject.Enchantment is { } enchantment
                && DesktopCardFacets.Enchantment.TryToSource(enchantment, out var native)
                    ? native
                    : null,
        };
    }

    public static ECardSize ShownSize(TCardBase template, CardRentalSubject subject) =>
        template.Type == ECardType.Item
        && DesktopCardFacets.Size.TryToFacet(template.Size, out var templateSize)
        && DesktopCardFacets.Size.TryToSource(subject.ShownSize(templateSize), out var shown)
            ? shown
            : template.Size;

    public static ECardSize? TinySize(TCardBase template, CardRentalSubject subject) =>
        template.Type == ECardType.Item
        && DesktopCardFacets.Size.TryToFacet(template.Size, out var templateSize)
        && subject.IsTinyOn(templateSize)
            ? ShownSize(template, subject)
            : null;

    // Recent game builds reuse an existing _clientCard during CardPreviewBase.SetUp,
    // which accumulates attributes, size, and template identity across pooled cards.
    public static void ResetForReuse(CardPreviewBase? card)
    {
        if (card is null)
            return;
        card._clientCard = null!;
        card._enchantmentType = null;
    }

    // Apply Tiny after SetUp because SetUp uses the template size and clears the material keyword.
    public static void ShowTiny(CardPreviewBase card, ECardSize size)
    {
        if (card._clientCard != null)
            card._clientCard.Size = size;
        if (card._cardMaterial != null)
            card._cardMaterial.EnableKeyword(TinyArtKeyword);
    }

    public static Kept Keep(TCardInstance instance) => new(instance.Attributes);

    public static void Fill(
        Card card,
        TCardBase template,
        ITCard cardTemplate,
        CardRentalSubject subject
    )
    {
        var tier = DesktopCardFacets.Tier.TryToSource(subject.Tier, out var nativeTier)
            ? nativeTier
            : template.StartingTier;
        card.Attributes = new Dictionary<ECardAttributeType, int>();
        var tierData = template as IHasTierData;
        if (tierData?.Tiers != null)
            foreach (var entry in tierData.Tiers)
            {
                if (entry.Key > template.StartingTier)
                    continue;
                if (entry.Value?.Attributes == null)
                    continue;
                foreach (var attribute in entry.Value.Attributes)
                    card.Attributes[attribute.Key] = attribute.Value;
            }
        card.Tier = tier;
        var attributes = TheBazaar.CardExtensions.BuildAttributeDictionaryForTier(
            card,
            cardTemplate,
            tier
        );
        var item = card as ItemCard;
        var itemTemplate = template as TCardItem;
        if (item != null && itemTemplate != null)
            TheBazaar.CardExtensions.ApplyPreviewEnchantment(
                itemTemplate,
                item,
                attributes,
                subject.Enchantment is { } enchantment
                && DesktopCardFacets.Enchantment.TryToSource(enchantment, out var native)
                    ? new Nullable<EEnchantmentType>(native)
                    : new Nullable<EEnchantmentType>()
            );
        foreach (var pair in Values(subject.Attributes))
            attributes[pair.Key] = pair.Value;
        if (TinySize(template, subject) != null)
            attributes[ECardAttributeType.Tiny] = 1;
        card.Attributes = attributes;
        card.Size = ShownSize(template, subject);
        card.Tags = template.Tags;
    }

    internal sealed class Kept
    {
        private readonly Dictionary<ECardAttributeType, int>? _instance;
        private readonly Dictionary<ECardAttributeType, int> _values;

        internal Kept(Dictionary<ECardAttributeType, int>? instance)
        {
            _instance = instance;
            _values = instance != null ? new(instance) : new();
        }

        // Restore the instance dictionary too so later previews of the same instance key and show
        // the same saved values.
        public bool WriteOver(IDictionary<ECardAttributeType, int>? target)
        {
            if (_values.Count == 0)
                return false;
            _instance!.Clear();
            foreach (var pair in _values)
                _instance[pair.Key] = pair.Value;
            if (target == null)
                return false;
            foreach (var pair in _values)
                target[pair.Key] = pair.Value;
            return true;
        }

        public void ShowOn(CardPreviewBase card)
        {
            if (WriteOver(card._clientCard?.Attributes))
                (card as CardPreviewItem)?._gemGroupController?.Initialize(card._clientCard);
        }
    }
}

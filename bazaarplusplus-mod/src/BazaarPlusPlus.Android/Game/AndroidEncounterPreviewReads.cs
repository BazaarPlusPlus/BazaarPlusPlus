using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Game.EncounterPreview;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppTheBazaar;

namespace BazaarPlusPlus.Android.Game;

internal sealed class AndroidEncounterPreviewReads(AndroidEncounterPreview preview)
    : IEncounterPreviewReads
{
    public bool IsInCombat => Data.IsInCombat;

    public IEncounterPreviewPlans? TryGetPlans(out EncounterPreviewAvailability unavailable)
    {
        unavailable = EncounterPreviewAvailability.Loading;
        return preview.Plans is { } plans ? new Plans(plans.Snapshot) : null;
    }

    public CardHero? ReadCurrentHero() =>
        Data.Run?.Player is { } player
        && AndroidCardFacets.Hero.TryToFacet(player.Hero, out var hero)
        && hero != CardHero.Common
            ? hero
            : null;

    public EncounterInventory? ReadInventory()
    {
        var player = Data.Run?.Player;
        if (player == null)
            return null;
        var cards = new List<EncounterInventoryCard>();
        var seen = new HashSet<IntPtr>();
        void Add(Card card)
        {
            if (!seen.Add(card.Pointer) || !Guid.TryParse(card.TemplateId.ToString(), out var id))
                return;
            cards.Add(new EncounterInventoryCard(id, AndroidEffectiveCardTags.Read(card)));
        }
        foreach (var card in Data.Entities.Values)
            if (
                card != null
                && card.Owner?.Pointer == player.Pointer
                && AndroidGameIds.Unboxed(() => card.Section)
                    is EInventorySection.Hand
                        or EInventorySection.Stash
            )
                Add(card);
        if (player.Skills != null)
            foreach (var skill in player.Skills)
                if (skill != null)
                    Add(skill);
        return new(cards);
    }

    // The game's tooltip formatter already supplies colors and sprites.
    public string ColorKeywords(string text)
    {
        if (text.Contains('<'))
            return text;
        try
        {
            return Data.TooltipTypography?.ColorKeywords(
                    text,
                    false,
                    false,
                    new Il2CppSystem.Nullable<ECardAttributeType>()
                ) ?? text;
        }
        catch (Exception)
        {
            return text;
        }
    }

    public EncounterPreviewTemplatePlan Present(EncounterPreviewTemplatePlan template)
    {
        var id = template.TemplateId;
        var title = AndroidCardTemplateText.Title(id) ?? template.Title.FallbackText;
        var description =
            template.Kind == EncounterPreviewTemplateKind.CombatEncounter
                ? template.Description.FallbackText
                : AndroidCardTemplateText.Description(id) ?? template.Description.FallbackText;
        return new(
            id,
            template.Kind,
            template.Heroes,
            template.InternalName,
            new(null, title),
            new(null, description),
            null,
            template.RewardFilter
        );
    }

    private sealed class Plans(EncounterPreviewSnapshot snapshot) : IEncounterPreviewPlans
    {
        public EncounterPreviewSnapshot Snapshot => snapshot;

        public (int? Day, GameDataDayTierTable? Table) ReadDayTiers() =>
            (Data.Run is { } run ? (int)run.Day : null, AndroidDayTiers.Current());

        public LiveAbilityValueResolver? LiveValues => null;
    }
}

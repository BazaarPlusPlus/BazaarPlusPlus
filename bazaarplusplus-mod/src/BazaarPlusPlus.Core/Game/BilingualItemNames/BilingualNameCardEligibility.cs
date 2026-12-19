#nullable enable
using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.Game.BilingualItemNames;

public static class BilingualNameCardEligibility
{
    public static bool IsSupported(CardType cardType) =>
        cardType
            is CardType.Item
                or CardType.Skill
                or CardType.CombatEncounter
                or CardType.EncounterStep
                or CardType.EventEncounter
                or CardType.PedestalEncounter;
}

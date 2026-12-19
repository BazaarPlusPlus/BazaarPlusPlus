#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.GameInterop.Cards;

namespace BazaarPlusPlus.Game.BilingualItemNames;

internal static class DesktopBilingualNameCardEligibility
{
    internal static bool IsSupported(ECardType cardType) =>
        DesktopCardFacets.Type.TryToFacet(cardType, out var type)
        && BilingualNameCardEligibility.IsSupported(type);
}

#nullable enable
namespace BazaarPlusPlus.Game.CollectionPanel.Data;

public enum AtlasStampFilter
{
    All,
    Uncollected,
    BelowGold,
    BelowDiamond,
}

public static class AtlasStampProgress
{
    // Absence means the Atlas does not track this card. Only an explicit zero is unearned.
    public static bool Matches(AtlasStampFilter filter, int? tier) =>
        filter switch
        {
            AtlasStampFilter.All => true,
            AtlasStampFilter.Uncollected => tier == 0,
            AtlasStampFilter.BelowGold => tier is >= 0 and < 3,
            AtlasStampFilter.BelowDiamond => tier is >= 0 and < 4,
            _ => false,
        };
}

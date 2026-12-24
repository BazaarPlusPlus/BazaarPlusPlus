#nullable enable
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Core.Ui;

public enum CollectionOwnershipFilterMode
{
    All = 0,
    Unowned = 1,
    Owned = 2,
}

public static class CollectionOwnershipFilterRules
{
    public static bool Matches(int cost, CollectionOwnershipFilterMode mode) =>
        mode switch
        {
            CollectionOwnershipFilterMode.Unowned => cost > 0,
            CollectionOwnershipFilterMode.Owned => cost == 0,
            _ => true,
        };

    public static (int Total, int Owned, int Unowned) Count(IEnumerable<int> costs)
    {
        int total = 0,
            owned = 0,
            unowned = 0;
        foreach (var cost in costs)
        {
            total++;
            if (Matches(cost, CollectionOwnershipFilterMode.Owned))
                owned++;
            else if (Matches(cost, CollectionOwnershipFilterMode.Unowned))
                unowned++;
        }
        return (total, owned, unowned);
    }

    public static int CountForMode(
        (int Total, int Owned, int Unowned) counts,
        CollectionOwnershipFilterMode mode
    ) =>
        mode switch
        {
            CollectionOwnershipFilterMode.Unowned => counts.Unowned,
            CollectionOwnershipFilterMode.Owned => counts.Owned,
            _ => counts.Total,
        };

    // Only the native shelf builder knows which types, sizes and tabs can be displayed.
    public static CollectionOwnershipFilterMode ResolveMode(
        CollectionOwnershipFilterMode requested,
        bool anyTabAvailable
    ) => anyTabAvailable ? requested : CollectionOwnershipFilterMode.All;

    // All coordinates are local to the hero dropdown. Keep the left edge fixed as we
    // scale to fit between the hero selector and the gems counter on narrower canvases.
    public static (float Offset, float Scale, bool BelowHero) Placement(
        bool heroVisible,
        float width,
        float pivot,
        float gemsLeft
    )
    {
        const float gap = 22f;
        const float minimumScale = 0.5f;
        var available = gemsLeft + width * pivot - gap;
        if (width <= 0 || !float.IsFinite(available) || available < minimumScale * width)
            return default;

        // Wrap on narrow screens so an active filter can still be cleared.
        var left = heroVisible ? width + gap : 0f;
        var belowHero = heroVisible && available - left < minimumScale * width;
        if (belowHero)
            left = Math.Max(0f, available - width);
        var scale = Math.Min((available - left) / width, 1f);
        return (left - width * pivot * (1f - scale), scale, belowHero);
    }
}

public static class CollectionOwnershipFilterText
{
    public static LocalizedTextSet Label(CollectionOwnershipFilterMode mode) =>
        mode switch
        {
            CollectionOwnershipFilterMode.Unowned => new("Unowned", "未拥有", "未擁有"),
            CollectionOwnershipFilterMode.Owned => new("Owned", "已拥有", "已擁有"),
            _ => new("All", "全部", "全部"),
        };
}

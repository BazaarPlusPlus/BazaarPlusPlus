#nullable enable
namespace BazaarPlusPlus.Game.BilingualItemNames;

public static class BilingualItemNamePresentation
{
    public static string? TryBuildSubtitle(string? primaryTitle, string? secondaryTitle)
    {
        if (
            string.IsNullOrWhiteSpace(primaryTitle)
            || string.IsNullOrWhiteSpace(secondaryTitle)
            || string.Equals(primaryTitle.Trim(), secondaryTitle.Trim(), StringComparison.Ordinal)
        )
            return null;

        return secondaryTitle.Trim();
    }
}

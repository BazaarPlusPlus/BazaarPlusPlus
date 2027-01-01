#nullable enable

namespace BazaarPlusPlus.Core.Cards;

public static class AtlasStampCategories
{
    // The Atlas groups events and pedestals together, but tracks combat encounters as monsters.
    private static readonly Dictionary<CardType, string> Categories = new()
    {
        [CardType.Item] = "Item",
        [CardType.Skill] = "Skill",
        [CardType.CombatEncounter] = "Monster",
        [CardType.EventEncounter] = "Encounter",
        [CardType.PedestalEncounter] = "Encounter",
    };

    public static IReadOnlyList<string> All { get; } = Categories.Values.Distinct().ToArray();

    public static string? For(CardType type) =>
        Categories.TryGetValue(type, out var category) ? category : null;
}

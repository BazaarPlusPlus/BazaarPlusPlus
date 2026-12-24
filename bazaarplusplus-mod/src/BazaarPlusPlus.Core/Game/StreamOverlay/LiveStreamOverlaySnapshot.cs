#nullable enable
using System.Collections.ObjectModel;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace BazaarPlusPlus.Game.StreamOverlay;

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed record LiveStreamOverlaySnapshot
{
    public static LiveStreamOverlaySnapshot Inactive { get; } =
        new() { InRun = false, UnlockedStashSocketsMask = 0 };

    public int SchemaVersion => 1;

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public long? UpdatedAtMs { get; internal init; }
    public bool InRun { get; init; } = true;
    public bool InPvpCombat { get; init; }
    public string? ActivePvpBattleId { get; init; }
    public int? ActivePvpDay { get; init; }
    public string? RunId { get; init; }
    public string? Hero { get; init; }
    public string? GameMode { get; init; }
    public int? Day { get; init; }
    public int? Hour { get; init; }
    public int? Victories { get; init; }
    public int? Losses { get; init; }
    public int? Prestige { get; init; }
    public int? Level { get; init; }
    public int? Gold { get; init; }
    public int? Income { get; init; }
    public string? PlayerRank { get; init; }
    public int? PlayerRating { get; init; }
    public int UnlockedStashSocketsMask { get; init; } = 0x3FF;

    private readonly IReadOnlyList<LiveStreamOverlayCard> _cards =
        Array.Empty<LiveStreamOverlayCard>();
    public IReadOnlyList<LiveStreamOverlayCard> StashCards
    {
        get => _cards;
        init =>
            _cards = Array.AsReadOnly(
                value
                    .OrderBy(card => card.Slot ?? 99)
                    .ThenBy(card => card.InstanceId, StringComparer.Ordinal)
                    .ToArray()
            );
    }
}

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed class LiveStreamOverlayCard(
    string instanceId,
    string templateId,
    string? name,
    int size,
    int? slot,
    string? tier,
    string? enchant,
    IEnumerable<KeyValuePair<string, int>>? attributes
)
{
    public string InstanceId { get; } = instanceId;
    public string TemplateId { get; } = templateId;
    public string? Name { get; } = name;
    public int Size { get; } = size;
    public int? Slot { get; } = slot;
    public string? Tier { get; } = tier;
    public string? Enchant { get; } =
        string.IsNullOrWhiteSpace(enchant) || enchant == "None" ? null : enchant;
    public IReadOnlyDictionary<string, int> Attributes { get; } =
        LiveStreamOverlayAttributeFilter.Filter(attributes);
}

public static class LiveStreamOverlayAttributeFilter
{
    private static readonly HashSet<string> DisplayAttributes = new(StringComparer.Ordinal)
    {
        "DamageAmount",
        "Lifesteal",
        "HealAmount",
        "ShieldApplyAmount",
        "BurnApplyAmount",
        "PoisonApplyAmount",
        "RegenApplyAmount",
        "Multicast",
        "AmmoMax",
        "CritChance",
        "CooldownMax",
        "SellPrice",
    };

    public static IReadOnlyDictionary<string, int> Filter(
        IEnumerable<KeyValuePair<string, int>>? attributes
    )
    {
        var result = new SortedDictionary<string, int>(StringComparer.Ordinal);
        if (attributes != null)
        {
            int? ammo = null;
            foreach (var (name, value) in attributes)
            {
                if (name == "Ammo")
                    ammo = value;
                else if (value > 0 && DisplayAttributes.Contains(name))
                    result[name] = value;
            }

            if (ammo is { } count && (count > 0 || result.ContainsKey("AmmoMax")))
                result["Ammo"] = count;
        }
        return new ReadOnlyDictionary<string, int>(result);
    }
}

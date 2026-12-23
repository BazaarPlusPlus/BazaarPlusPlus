#nullable enable
namespace BazaarPlusPlus.Core.GameState;

public sealed class RankSnapshot
{
    public string? Rank { get; set; }

    public int? Rating { get; set; }

    public int? PeakRating { get; set; }

    public static string? SdkHeroName(string? hero) =>
        hero?.Trim().ToLowerInvariant() switch
        {
            "vanessa" => "Vanessa",
            "pygmalien" or "pygmalion" => "Pygmalien",
            "dooley" => "Dooley",
            "mak" => "Mak",
            "stelle" => "Stelle",
            "jules" => "Jules",
            "karnok" => "Karnok",
            "thedragons" or "hero8" => TheDragonsHeroId.CanonicalId,
            _ => null,
        };
}

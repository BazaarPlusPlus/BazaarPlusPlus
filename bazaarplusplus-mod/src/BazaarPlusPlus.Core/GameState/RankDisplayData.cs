#nullable enable
namespace BazaarPlusPlus.Core.GameState;

public sealed record HeroRankingRecord(string HeroId, int Score, int? Position);

public sealed record RankDisplayData(
    string? Rank,
    int Division,
    int? OverallPosition,
    int? OverallPeakScore,
    string? SelectedHeroId,
    HeroRankingRecord? SelectedHero,
    IReadOnlyList<HeroRankingRecord> AllHeroes,
    bool IsRandomHero = false
)
{
    public bool IsLegendary =>
        string.Equals(Rank?.Trim(), "Legendary", StringComparison.OrdinalIgnoreCase);
}

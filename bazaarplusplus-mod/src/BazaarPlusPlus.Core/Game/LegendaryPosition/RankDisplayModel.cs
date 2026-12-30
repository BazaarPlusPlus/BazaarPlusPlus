#nullable enable
using System.Globalization;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.GameState;

namespace BazaarPlusPlus.Game.LegendaryPosition;

public sealed record HeroRosterRow(string HeroId, int Score, int? Position, bool IsSelected);

public sealed record DualEmblemPlaqueModel(
    string? Rank,
    string OverallText,
    string HeroText,
    string? HeroId,
    bool HasHeroEmblem,
    int? OverallScore,
    int? OverallPosition,
    int Division,
    bool IsLegendary,
    IReadOnlyList<HeroRosterRow> RosterRows
);

public static class RankDisplayFormatter
{
    public static THero ResolveHero<THero>(THero? runHero, THero common, Func<THero> selected)
        where THero : struct, Enum =>
        runHero is { } hero && !hero.Equals(common) ? hero : selected();

    public const string EmptyValue = "—";

    public static string ToRoman(int division) =>
        division switch
        {
            1 => "I",
            2 => "II",
            3 => "III",
            4 => "IV",
            5 => "V",
            _ => string.Empty,
        };

    public static string FormatBannerLabel(
        LegendaryPositionDisplayMode mode,
        RankDisplayData? data,
        string? currentText,
        int? fallbackPosition,
        int fallbackDivision,
        bool isLegendary
    )
    {
        var original = DefaultLabel(currentText, fallbackPosition, fallbackDivision, isLegendary);
        return mode switch
        {
            LegendaryPositionDisplayMode.Blank => string.Empty,
            LegendaryPositionDisplayMode.Fixed999999 => isLegendary ? "999999" : original,
            LegendaryPositionDisplayMode.PositionWithRating => FormatOverallPipe(
                data,
                original,
                fallbackPosition,
                fallbackDivision,
                isLegendary
            ),
            LegendaryPositionDisplayMode.HeroPositionWithRating => FormatHeroPipe(data, original),
            LegendaryPositionDisplayMode.DualEmblemBar => original,
            _ => original,
        };
    }

    public static string FormatEndOfRunLabel(
        LegendaryPositionDisplayMode mode,
        RankDisplayData? data,
        string? currentText,
        int? fallbackPosition,
        int fallbackDivision,
        bool isLegendary
    )
    {
        var original = DefaultLabel(currentText, fallbackPosition, fallbackDivision, isLegendary);
        return mode switch
        {
            LegendaryPositionDisplayMode.Blank => string.Empty,
            LegendaryPositionDisplayMode.Fixed999999 => isLegendary ? "999999" : original,
            LegendaryPositionDisplayMode.PositionWithRating => FormatOverallPipe(
                data,
                original,
                fallbackPosition,
                fallbackDivision,
                isLegendary
            ),
            LegendaryPositionDisplayMode.HeroPositionWithRating
            or LegendaryPositionDisplayMode.DualEmblemBar => FormatHeroPipe(
                data,
                FormatOverallPipe(data, original, fallbackPosition, fallbackDivision, isLegendary)
            ),
            _ => original,
        };
    }

    public static bool ShouldShowRankLabel(
        LegendaryPositionDisplayMode mode,
        string formattedText
    ) => mode != LegendaryPositionDisplayMode.Blank && !string.IsNullOrEmpty(formattedText);

    public static DualEmblemPlaqueModel BuildDualEmblemPlaque(RankDisplayData data)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));

        var overall = FormatOverallCompact(data);
        var (heroText, hasEmblem) = FormatHeroCompact(data);
        var roster = BuildRoster(data);

        return new DualEmblemPlaqueModel(
            data.Rank,
            overall,
            heroText,
            hasEmblem ? data.SelectedHeroId : null,
            hasEmblem,
            data.OverallPeakScore is > 0 ? data.OverallPeakScore : null,
            data.OverallPosition is > 0 ? data.OverallPosition : null,
            data.Division,
            data.IsLegendary,
            roster
        );
    }

    public static string FormatOverallCompact(RankDisplayData data)
    {
        var peak = data.OverallPeakScore is > 0 ? data.OverallPeakScore : null;
        if (data.IsLegendary)
        {
            var pos = data.OverallPosition is > 0 ? data.OverallPosition : null;
            if (pos.HasValue && peak.HasValue)
                return $"#{pos.Value.ToString(CultureInfo.InvariantCulture)} · {peak.Value.ToString(CultureInfo.InvariantCulture)}";
            if (pos.HasValue)
                return $"#{pos.Value.ToString(CultureInfo.InvariantCulture)}";
            if (peak.HasValue)
                return peak.Value.ToString(CultureInfo.InvariantCulture);
            return EmptyValue;
        }

        var roman = ToRoman(data.Division);
        if (roman.Length > 0 && peak.HasValue)
            return $"{roman} · {peak.Value.ToString(CultureInfo.InvariantCulture)}";
        if (peak.HasValue)
            return peak.Value.ToString(CultureInfo.InvariantCulture);
        if (roman.Length > 0)
            return roman;
        return EmptyValue;
    }

    public static (string Text, bool HasHeroEmblem) FormatHeroCompact(RankDisplayData data)
    {
        if (data.IsRandomHero || string.IsNullOrWhiteSpace(data.SelectedHeroId))
            return (EmptyValue, false);

        var hero = data.SelectedHero;
        if (hero == null || hero.Score <= 0)
            return (EmptyValue, true);

        var scoreText = hero.Score.ToString(CultureInfo.InvariantCulture);
        var text = hero.Position is > 0
            ? $"#{hero.Position.Value.ToString(CultureInfo.InvariantCulture)} · {scoreText}"
            : scoreText;
        return (text, true);
    }

    public static IReadOnlyList<HeroRosterRow> BuildRoster(RankDisplayData data)
    {
        if (data.AllHeroes == null || data.AllHeroes.Count == 0)
            return Array.Empty<HeroRosterRow>();

        var rows = new List<HeroRosterRow>(data.AllHeroes.Count);
        foreach (var entry in data.AllHeroes)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.HeroId) || entry.Score <= 0)
                continue;
            var isSelected =
                !data.IsRandomHero
                && !string.IsNullOrWhiteSpace(data.SelectedHeroId)
                && string.Equals(
                    entry.HeroId,
                    data.SelectedHeroId,
                    StringComparison.OrdinalIgnoreCase
                );
            rows.Add(
                new HeroRosterRow(
                    entry.HeroId,
                    entry.Score,
                    entry.Position is > 0 ? entry.Position : null,
                    isSelected
                )
            );
        }

        rows.Sort(
            static (a, b) =>
            {
                var scoreOrder = b.Score.CompareTo(a.Score);
                if (scoreOrder != 0)
                    return scoreOrder;
                var posA = a.Position ?? int.MaxValue;
                var posB = b.Position ?? int.MaxValue;
                var posOrder = posA.CompareTo(posB);
                if (posOrder != 0)
                    return posOrder;
                return StringComparer.OrdinalIgnoreCase.Compare(a.HeroId, b.HeroId);
            }
        );
        return rows;
    }

    private static string DefaultLabel(
        string? currentText,
        int? fallbackPosition,
        int fallbackDivision,
        bool isLegendary
    )
    {
        if (!string.IsNullOrEmpty(currentText))
            return currentText!;
        if (isLegendary)
            return fallbackPosition is > 0
                ? fallbackPosition.Value.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        return ToRoman(fallbackDivision);
    }

    private static string FormatOverallPipe(
        RankDisplayData? data,
        string fallback,
        int? fallbackPosition,
        int fallbackDivision,
        bool isLegendary
    )
    {
        var peak = data?.OverallPeakScore is > 0 ? data.OverallPeakScore : null;
        if (!peak.HasValue)
            return fallback;

        var peakText = peak.Value.ToString(CultureInfo.InvariantCulture);
        if (isLegendary)
        {
            var position =
                data?.OverallPosition is > 0 ? data.OverallPosition
                : fallbackPosition is > 0 ? fallbackPosition
                : null;
            return position.HasValue
                ? $"#{position.Value.ToString(CultureInfo.InvariantCulture)} | {peakText}"
                : peakText;
        }

        var division = data?.Division is > 0 ? data.Division : fallbackDivision;
        var roman = ToRoman(division);
        return roman.Length > 0 ? $"{roman} | {peakText}" : peakText;
    }

    private static string FormatHeroPipe(RankDisplayData? data, string fallback)
    {
        if (data == null || data.IsRandomHero)
            return fallback;
        var hero = data.SelectedHero;
        if (hero == null || hero.Score <= 0)
            return fallback;

        var scoreText = hero.Score.ToString(CultureInfo.InvariantCulture);
        return hero.Position is > 0
            ? $"#{hero.Position.Value.ToString(CultureInfo.InvariantCulture)} | {scoreText}"
            : scoreText;
    }
}

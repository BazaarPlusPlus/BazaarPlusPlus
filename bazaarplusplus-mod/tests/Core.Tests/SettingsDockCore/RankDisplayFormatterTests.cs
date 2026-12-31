#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Game.LegendaryPosition;
using Xunit;

namespace BazaarPlusPlus.Tests.SettingsDockCore;

public sealed class RankDisplayFormatterTests
{
    [Fact]
    public void Enum_integer_values_remain_backward_compatible()
    {
        Assert.Equal(0, (int)LegendaryPositionDisplayMode.Default);
        Assert.Equal(1, (int)LegendaryPositionDisplayMode.Blank);
        Assert.Equal(2, (int)LegendaryPositionDisplayMode.Fixed999999);
        Assert.Equal(3, (int)LegendaryPositionDisplayMode.PositionWithRating);
        Assert.Equal(4, (int)LegendaryPositionDisplayMode.HeroPositionWithRating);
        Assert.Equal(5, (int)LegendaryPositionDisplayMode.DualEmblemBar);
    }

    [Fact]
    public void DualEmblemPlaque_formats_legendary_overall_and_selected_hero_live_score()
    {
        var heroes = new[]
        {
            new HeroRankingRecord("Vanessa", 938, 12),
            new HeroRankingRecord("Dooley", 974, 1),
            new HeroRankingRecord("Mak", 859, 44),
            new HeroRankingRecord("Stelle", 0, null),
        };
        var data = new RankDisplayData(
            Rank: "Legendary",
            Division: 0,
            OverallPosition: 1,
            OverallPeakScore: 974,
            SelectedHeroId: "Vanessa",
            SelectedHero: heroes[0],
            AllHeroes: heroes
        );

        var plaque = RankDisplayFormatter.BuildDualEmblemPlaque(data);

        Assert.Equal("#1 · 974", plaque.OverallText);
        Assert.Equal("#12 · 938", plaque.HeroText);
        Assert.True(plaque.HasHeroEmblem);
        Assert.Equal("Vanessa", plaque.HeroId);

        Assert.Equal(3, plaque.RosterRows.Count);
        Assert.Equal("Dooley", plaque.RosterRows[0].HeroId);
        Assert.False(plaque.RosterRows[0].IsSelected);
        Assert.Equal("Vanessa", plaque.RosterRows[1].HeroId);
        Assert.True(plaque.RosterRows[1].IsSelected);
        Assert.Equal("Mak", plaque.RosterRows[2].HeroId);
        Assert.Equal(859, plaque.RosterRows[2].Score);
    }

    [Fact]
    public void DualEmblemPlaque_handles_below_legendary_unplayed_and_random()
    {
        var hero = new HeroRankingRecord("Dooley", 974, 1);
        var legendary = RankDisplayFormatter.BuildDualEmblemPlaque(
            new RankDisplayData("Legendary", 0, 1, 974, "Dooley", hero, [hero])
        );
        Assert.Equal("#1 · 974", legendary.HeroText);

        var diamondHero = new HeroRankingRecord("Stelle", 795, null);
        var diamond = RankDisplayFormatter.BuildDualEmblemPlaque(
            new RankDisplayData("Diamond", 2, null, 795, "Stelle", diamondHero, [diamondHero])
        );
        Assert.Equal("II · 795", diamond.OverallText);
        Assert.Equal("795", diamond.HeroText);
        Assert.False(diamond.IsLegendary);

        var unplayed = RankDisplayFormatter.BuildDualEmblemPlaque(
            new RankDisplayData("Gold", 3, null, 680, "Karnok", null, [])
        );
        Assert.Equal("III · 680", unplayed.OverallText);
        Assert.Equal(RankDisplayFormatter.EmptyValue, unplayed.HeroText);
        Assert.True(unplayed.HasHeroEmblem);

        var random = RankDisplayFormatter.BuildDualEmblemPlaque(
            new RankDisplayData("Legendary", 0, 5, 960, "Vanessa", null, [], IsRandomHero: true)
        );
        Assert.Equal("#5 · 960", random.OverallText);
        Assert.Equal(RankDisplayFormatter.EmptyValue, random.HeroText);
        Assert.False(random.HasHeroEmblem);
    }

    [Fact]
    public void Banner_and_end_of_run_labels_cover_all_modes_for_legendary_and_below_legendary()
    {
        var legendaryData = new RankDisplayData(
            "Legendary",
            0,
            1,
            974,
            "Vanessa",
            new HeroRankingRecord("Vanessa", 938, 12),
            []
        );
        Assert.Equal(
            "1",
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.Default,
                legendaryData,
                "1",
                1,
                0,
                isLegendary: true
            )
        );
        Assert.Equal(
            string.Empty,
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.Blank,
                legendaryData,
                "1",
                1,
                0,
                isLegendary: true
            )
        );
        Assert.Equal(
            "999999",
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.Fixed999999,
                legendaryData,
                "1",
                1,
                0,
                isLegendary: true
            )
        );
        Assert.Equal(
            "#1 | 974",
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.PositionWithRating,
                legendaryData,
                "1",
                1,
                0,
                isLegendary: true
            )
        );
        Assert.Equal(
            "#12 | 938",
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.HeroPositionWithRating,
                legendaryData,
                "1",
                1,
                0,
                isLegendary: true
            )
        );
        Assert.Equal(
            "1",
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.DualEmblemBar,
                legendaryData,
                "1",
                1,
                0,
                isLegendary: true
            )
        );
        Assert.Equal(
            "#12 | 938",
            RankDisplayFormatter.FormatEndOfRunLabel(
                LegendaryPositionDisplayMode.DualEmblemBar,
                legendaryData,
                null,
                1,
                0,
                isLegendary: true
            )
        );

        var diamondData = new RankDisplayData(
            "Diamond",
            2,
            null,
            795,
            "Stelle",
            new HeroRankingRecord("Stelle", 780, null),
            []
        );
        Assert.Equal(
            "II | 795",
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.PositionWithRating,
                diamondData,
                "II",
                null,
                2,
                isLegendary: false
            )
        );
        Assert.Equal(
            "780",
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.HeroPositionWithRating,
                diamondData,
                "II",
                null,
                2,
                isLegendary: false
            )
        );
        Assert.Equal(
            "II",
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.Fixed999999,
                diamondData,
                "II",
                null,
                2,
                isLegendary: false
            )
        );
        Assert.Equal(
            string.Empty,
            RankDisplayFormatter.FormatBannerLabel(
                LegendaryPositionDisplayMode.Blank,
                diamondData,
                "II",
                null,
                2,
                isLegendary: false
            )
        );
        Assert.Equal(
            "780",
            RankDisplayFormatter.FormatEndOfRunLabel(
                LegendaryPositionDisplayMode.DualEmblemBar,
                diamondData,
                null,
                null,
                2,
                isLegendary: false
            )
        );
    }
}

using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Localization;
using Xunit;
using Mode = BazaarPlusPlus.Core.Ui.CollectionOwnershipFilterMode;
using Rules = BazaarPlusPlus.Core.Ui.CollectionOwnershipFilterRules;

namespace SettingsDockCore.Tests;

public sealed class CollectionOwnershipFilterTests
{
    [Theory]
    [InlineData(Mode.All, 6, "All", "全部", "全部")]
    [InlineData(Mode.Unowned, 3, "Unowned", "未拥有", "未擁有")]
    [InlineData(Mode.Owned, 2, "Owned", "已拥有", "已擁有")]
    public void Dropdown_options_match_their_count_and_labels(
        Mode mode,
        int expected,
        string english,
        string simplified,
        string traditional
    )
    {
        int[] costs = [0, 100, 0, 1, 50, -1];
        var counts = Rules.Count(costs);
        Assert.Equal((6, 2, 3), counts);
        Assert.Equal(expected, Rules.CountForMode(counts, mode));
        Assert.Equal(expected, costs.Count(cost => Rules.Matches(cost, mode)));
        var label = CollectionOwnershipFilterText.Label(mode);
        Assert.Equal(english, label.Resolve("en", BppChineseLocaleMode.Mainland));
        Assert.Equal(simplified, label.Resolve("zh-Hans", BppChineseLocaleMode.Mainland));
        Assert.Equal(traditional, label.Resolve("zh-Hant", BppChineseLocaleMode.Taiwan));
    }

    [Fact]
    public void Purchase_changes_the_count_without_changing_the_selected_mode()
    {
        Assert.Equal((0, 0, 0), Rules.Count([]));
        Assert.Equal(1, Rules.CountForMode(Rules.Count([0, 100]), Mode.Unowned));
        Assert.Equal(0, Rules.CountForMode(Rules.Count([0, 0]), Mode.Unowned));
    }

    [Theory]
    [InlineData(Mode.Owned)]
    [InlineData(Mode.Unowned)]
    [InlineData(Mode.All)]
    public void Only_fall_back_if_no_tab_can_be_selected(Mode mode)
    {
        Assert.Equal(mode, Rules.ResolveMode(mode, anyTabAvailable: true));
        Assert.Equal(Mode.All, Rules.ResolveMode(mode, anyTabAvailable: false));
    }

    [Fact]
    public void Follows_hero_or_takes_its_slot_and_stays_clear_of_gems()
    {
        Assert.Equal((422f, 1f, false), Rules.Placement(true, 400, 0.5f, 900));
        Assert.Equal((0f, 1f, false), Rules.Placement(false, 400, 0.5f, 900));
        var (offset, scale, belowHero) = Rules.Placement(true, 400, 0.5f, 444);
        Assert.False(belowHero);
        Assert.Equal(222f, offset - 200 * scale);
        Assert.Equal(444f - 22, offset + 200 * scale);
    }

    [Fact]
    public void Wraps_below_hero_before_the_control_becomes_unreadable()
    {
        Assert.Equal((78f, 1f, true), Rules.Placement(true, 400, 0.5f, 300));
        Assert.Equal((-100f, 0.5f, true), Rules.Placement(true, 400, 0.5f, 22));
        Assert.Equal(0f, Rules.Placement(true, 400, 0.5f, 21).Scale);
        Assert.Equal(0f, Rules.Placement(false, 400, 0.5f, float.NaN).Scale);
        Assert.Equal(0f, Rules.Placement(false, 0, 0.5f, 900).Scale);
    }
}

using BazaarPlusPlus.Game.LegendaryPosition;
using BazaarPlusPlus.Game.NameOverride;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class BannerRefreshTests
{
    [Fact]
    public void Rank_and_name_callbacks_share_one_scan_and_leave_opponents_untouched()
    {
        var scans = 0;
        HashSet<int> Collect()
        {
            scans++;
            return [2, 4];
        }

        var ranks = new List<int>();
        var names = new List<int>();
        using (new BannerRefreshPass())
        {
            foreach (var id in new[] { 1, 2, 3, 4 })
            {
                if (!BannerRefreshPass.IsOpponent(id, Collect))
                    ranks.Add(id);
                if (
                    NameOverrideRules.ShouldRefreshBanner(
                        BannerRefreshPass.IsOpponent(id, Collect),
                        "Player",
                        "Anonymous",
                        "******"
                    )
                )
                    names.Add(id);
            }
            Assert.Equal(1, scans);
        }
        Assert.Equal([1, 3], ranks);
        Assert.Equal([1, 3], names);
        Assert.False(BannerRefreshPass.IsOpponent(2, () => []));
        using var next = new BannerRefreshPass();
        Assert.True(BannerRefreshPass.IsOpponent(3, () => [3]));
    }

    [Fact]
    public void Subscription_attempts_start_immediately_then_wait_one_unscaled_second()
    {
        var retry = new RankSubscriptionRetry();
        Assert.True(retry.TryStart(0));
        Assert.False(retry.TryStart(0));
        Assert.False(retry.TryStart(.999f));
        Assert.True(retry.TryStart(1));
        Assert.False(retry.TryStart(1.5f));
        retry.Reset();
        Assert.True(retry.TryStart(1.5f));
    }
}

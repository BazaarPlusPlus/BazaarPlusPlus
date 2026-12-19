using BazaarPlusPlus.Android.Game.HeroPortraits;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidHeroPortraitTests
{
    [Fact]
    public void Motion_suppression_is_sampled_on_refresh_and_reported_once()
    {
        var motion = true;
        var reads = 0;
        var reports = 0;
        var policy = new PortraitPlaybackPolicy(
            () =>
            {
                reads++;
                return motion;
            },
            () => reports++
        );

        Assert.False(policy.Allows(false, 0));
        Assert.Equal(0, reads);
        Assert.True(policy.Allows(true, 1));
        motion = false;
        Assert.True(policy.Allows(true, 1.1f));
        Assert.Equal(1, reads);
        Assert.False(policy.Allows(true, 1.25f));
        Assert.False(policy.Allows(true, 2));
        motion = true;
        Assert.True(policy.Allows(true, 3));
        motion = false;
        Assert.False(policy.Allows(true, 4));
        Assert.Equal(1, reports);
    }

    [Fact]
    public void Disabling_takes_effect_immediately_and_reenabling_rechecks_motion()
    {
        var motion = true;
        var policy = new PortraitPlaybackPolicy(() => motion, () => { });
        Assert.True(policy.Allows(true, 2));
        Assert.False(policy.Allows(false, 2));
        motion = false;
        Assert.False(policy.Allows(true, 2));
    }

    [Fact]
    public void A_new_wrapper_for_the_same_id_replaces_the_old_entry()
    {
        var index = new PortraitIndex<Wrapper>(item => item.Live);
        var original = new Wrapper();
        var replacement = new Wrapper();
        index.Set(-1, original);
        index.Set(-1, replacement);
        original.Live = false;
        index.Prune();

        Assert.Same(replacement, Assert.Single(index.Values));
        Assert.True(index.TryGet(-1, out var result));
        Assert.Same(replacement, result);
    }

    [Fact]
    public void Dead_entries_are_evicted_on_read_or_discovery_and_scenes_release_live_entries()
    {
        var index = new PortraitIndex<Wrapper>(item => item.Live);
        var first = new Wrapper();
        var second = new Wrapper();
        var survivor = new Wrapper();
        index.Set(1, first);
        index.Set(2, second);
        index.Set(3, survivor);
        first.Live = second.Live = false;

        Assert.False(index.TryGet(1, out _));
        Assert.Equal(2, index.Values.Count);
        index.Prune();
        Assert.Same(survivor, Assert.Single(index.Values));
        index.Clear();
        Assert.Empty(index.Values);
        Assert.False(index.TryGet(3, out _));
    }

    private sealed class Wrapper
    {
        internal bool Live = true;
    }
}

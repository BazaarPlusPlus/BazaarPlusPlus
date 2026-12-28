using BazaarPlusPlus.Core.Ui;
using Xunit;

public sealed class SceneProbeTests
{
    [Fact]
    public void Missing_anchor_backs_off_until_success_or_scene_change()
    {
        var probe = new SceneProbe(0.5f, 2f);
        Assert.True(probe.TryStart(1, 0));
        Assert.False(probe.TryStart(1, 0.49f));
        Assert.True(probe.TryStart(1, 0.5f));
        Assert.False(probe.TryStart(1, 1));
        Assert.True(probe.TryStart(1, 1.5f));
        Assert.False(probe.TryStart(1, 3));
        Assert.True(probe.TryStart(1, 3.5f));
        Assert.True(probe.TryStart(1, 5.5f));
        Assert.True(probe.TryStart(2, 5.5f));
        Assert.True(probe.TryStart(2, 6));
        probe.Reset();
        Assert.True(probe.TryStart(2, 6));
    }

    [Fact]
    public void Missing_rank_view_probes_at_one_hertz()
    {
        var probe = new SceneProbe(1, 1);
        Assert.True(probe.TryStart(1, 0));
        Assert.False(probe.TryStart(1, 0.9f));
        Assert.True(probe.TryStart(1, 1));
        Assert.True(probe.TryStart(1, 2));
    }
}

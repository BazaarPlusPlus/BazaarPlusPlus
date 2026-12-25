using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidMobilePlatformTests
{
    [Fact]
    public void Snapshot_refreshes_on_frame_scene_and_panel_transitions()
    {
        var snapshot = new FrameSnapshot<int>();
        int reads = 0;
        int Capture() => ++reads;
        Assert.Equal(1, snapshot.Read(0, 1, null, Capture));
        Assert.Equal(1, snapshot.Read(0, 1, null, Capture));
        Assert.Equal(2, snapshot.Read(1, 1, null, Capture));
        Assert.Equal(3, snapshot.Read(1, 2, null, Capture));
        Assert.Equal(4, snapshot.Read(1, 2, "history", Capture));
        Assert.Equal(5, snapshot.Read(1, 2, null, Capture));
    }

    [Fact]
    public void Fight_menu_only_exists_in_run()
    {
        Assert.False(AndroidNativeHud.InRun((int)Il2CppTheBazaar.SceneID.HeroSelectScene));
        Assert.False(AndroidNativeHud.InRun(-1));
        Assert.True(AndroidNativeHud.InRun((int)Il2CppTheBazaar.SceneID.GameScene));
    }

    [Fact]
    public void Only_active_button_wins_regardless_of_unsorted_view_order()
    {
        var views = new[] { (Main: "hidden", Hero: "hidden"), (Main: "hidden", Hero: "live") };
        foreach (var order in new[] { views, views.Reverse() })
            Assert.Equal(
                "live",
                AndroidNativeHud.FirstActive(order, v => v.Main, b => b == "live", v => v.Hero)
            );
        Assert.Null(AndroidNativeHud.FirstActive(views, v => v.Main, b => b == "live"));
    }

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

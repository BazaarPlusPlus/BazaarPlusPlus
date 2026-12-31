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
}

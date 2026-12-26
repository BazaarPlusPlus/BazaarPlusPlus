using BazaarPlusPlus.Game.Settings;
using Xunit;

namespace BazaarPlusPlus.Tests.SettingsDockRegistry;

public class BppDockLayoutSyncTrackerTests
{
    [Fact]
    public void Dimensions_changes_coalesce_with_each_other_and_scheduled_probes()
    {
        var tracker = new BppDockLayoutSyncTracker(1);
        Assert.True(tracker.ShouldSync("Lobby", 0));
        tracker.MarkDimensionsChanged();
        tracker.MarkDimensionsChanged();
        Assert.True(tracker.ShouldSync("Lobby", .1f));
        Assert.False(tracker.ShouldSync("Lobby", .11f));
        tracker.MarkDimensionsChanged();
        Assert.True(tracker.ShouldSync("Lobby", .25f));
        Assert.False(tracker.ShouldSync("Lobby", .26f));
    }

    [Fact]
    public void Scene_name_change_restarts_immediate_sync_window()
    {
        var tracker = new BppDockLayoutSyncTracker(immediateSyncFrameCount: 2);

        Assert.True(tracker.ShouldSync(sceneName: "MainMenu", realtimeSeconds: 0f));
        Assert.True(tracker.ShouldSync(sceneName: "MainMenu", realtimeSeconds: 0.1f));
        Assert.False(tracker.ShouldSync(sceneName: "MainMenu", realtimeSeconds: 0.2f));
        Assert.True(tracker.ShouldSync(sceneName: "MarketplaceScene", realtimeSeconds: 0.2f));
        Assert.True(tracker.ShouldSync(sceneName: "MarketplaceScene", realtimeSeconds: 0.3f));
    }

    [Fact]
    public void Delayed_and_steady_probes_continue_for_async_store_content()
    {
        var tracker = new BppDockLayoutSyncTracker(immediateSyncFrameCount: 1);

        Assert.True(tracker.ShouldSync(sceneName: "MarketplaceScene", realtimeSeconds: 0f));
        Assert.False(tracker.ShouldSync(sceneName: "MarketplaceScene", realtimeSeconds: 0.1f));
        Assert.True(tracker.ShouldSync(sceneName: "MarketplaceScene", realtimeSeconds: 0.25f));
        Assert.True(tracker.ShouldSync(sceneName: "MarketplaceScene", realtimeSeconds: 8f));
        Assert.False(tracker.ShouldSync(sceneName: "MarketplaceScene", realtimeSeconds: 9f));
        Assert.True(tracker.ShouldSync(sceneName: "MarketplaceScene", realtimeSeconds: 10f));
        Assert.False(tracker.ShouldSync(sceneName: "MarketplaceScene", realtimeSeconds: 11f));
        Assert.False(tracker.ShouldSync("MarketplaceScene", 12f));
        Assert.True(tracker.ShouldSync("MarketplaceScene", 14f));
        Assert.False(tracker.ShouldSync("MarketplaceScene", 18f));
        Assert.True(tracker.ShouldSync("MarketplaceScene", 22f));
        tracker.ObserveLayout(10, 20, true, true, 22f, (40, 20));
        Assert.True(tracker.ShouldSync("MarketplaceScene", 24f));
        tracker.ObserveLayout(10, 20, true, true, 24f, (40, 20));
        Assert.False(tracker.ShouldSync("MarketplaceScene", 26f));
        Assert.True(tracker.ShouldSync("MarketplaceScene", 28f));
        tracker.ObserveLayout(10, 20, true, true, 28f, (45, 20));
        Assert.True(tracker.ShouldSync("MarketplaceScene", 30f));
    }
}

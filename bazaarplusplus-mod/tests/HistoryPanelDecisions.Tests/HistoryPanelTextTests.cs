using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Tests;
using Xunit;

public sealed class HistoryPanelTextTests : IDisposable
{
    public void Dispose() => LocalizationTestBootstrap.Install();

    [Fact]
    public void UnavailableMessagesInSimplifiedChinese()
    {
        L.Install(() => "zh-Hans", () => BppChineseLocaleMode.Mainland);

        Assert.Equal("进行中的对局不能删除。", HistoryPanelText.ActiveRunDeleteUnavailable());
        Assert.Equal(
            "当前正在进行的对局不能删除。",
            HistoryPanelText.CurrentGameplayRunDeleteUnavailable()
        );
        Assert.Equal("对局记录仓库不可用。", HistoryPanelText.RunLogRepositoryUnavailable());
        Assert.Equal(
            "战斗 B17 的幽灵回放清单不可用。",
            HistoryPanelText.GhostManifestUnavailable("B17")
        );
        Assert.Equal(
            "PTR 和测试服版本不支持 BazaarDB 上传和账号绑定。",
            HistoryPanelText.AccountLink.PtrUnavailable()
        );
    }

    [Fact]
    public void UnavailableMessagesInTraditionalChinese()
    {
        L.Install(() => "zh-Hans", () => BppChineseLocaleMode.Taiwan);

        Assert.Equal("進行中的對局不能刪除。", HistoryPanelText.ActiveRunDeleteUnavailable());
        Assert.Equal(
            "當前正在進行的對局不能刪除。",
            HistoryPanelText.CurrentGameplayRunDeleteUnavailable()
        );
        Assert.Equal("對局記錄倉庫不可用。", HistoryPanelText.RunLogRepositoryUnavailable());
        Assert.Equal(
            "戰鬥 B17 的幽靈回放清單不可用。",
            HistoryPanelText.GhostManifestUnavailable("B17")
        );
        Assert.Equal(
            "PTR 和測試服版本不支援 BazaarDB 上傳與帳號綁定。",
            HistoryPanelText.AccountLink.PtrUnavailable()
        );
    }
}

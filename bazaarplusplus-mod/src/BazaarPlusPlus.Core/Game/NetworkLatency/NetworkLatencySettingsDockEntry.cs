#nullable enable
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.NetworkLatency;

public static class NetworkLatencySettingsDockEntry
{
    public static readonly LocalizedTextSet Labels = new("Network Latency", "网络延迟", "網路延遲");

    public static CyclingSettingsDockEntry<bool> Create(Action<bool>? onChanged = null) =>
        CyclingSettingsDockEntry<bool>.Toggle(
            BppSettingsDockOrder.NetworkLatency,
            "ShowNetworkLatency",
            language => Labels.Resolve(language, L.CurrentMode),
            config => config.ShowNetworkLatencyConfig.Value,
            (config, enabled) => config.ShowNetworkLatencyConfig.Value = enabled,
            onChanged
        );
}

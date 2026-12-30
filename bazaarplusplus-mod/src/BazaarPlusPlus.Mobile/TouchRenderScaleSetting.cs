using System.Globalization;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Mobile;

internal static class TouchRenderScaleSetting
{
    public const int NativePercent = 100;
    public const int IosDefaultPercent = 67;
    private static readonly LocalizedTextSet Label = new("Render scale", "渲染比例", "渲染比例");
    private static readonly int[] Ladder = { NativePercent, 80, IosDefaultPercent, 50 };

    public static ISetting<int> Bind(IBppSettingsStore store, int defaultPercent = NativePercent) =>
        store.Bind(
            "Graphics",
            "RenderScale",
            defaultPercent,
            "Resolution the game's cameras render at, as a percent of the screen per axis. Lower values draw fewer pixels and can raise the frame rate on a slow GPU. 100 uses the default cap for the display.",
            new SettingRange<int>(50, NativePercent)
        );

    public static CyclingSettingsDockEntry<int> DockEntry(
        ISetting<int> setting,
        Action<int>? onChanged = null
    ) =>
        new(
            BppSettingsDockOrder.RenderScale,
            "RenderScale",
            languageCode => Label.Resolve(languageCode, L.CurrentMode),
            Ladder,
            _ => setting.Value,
            (_, percent) => setting.Value = percent,
            percent => percent != NativePercent,
            (percent, _) => percent.ToString(CultureInfo.InvariantCulture) + "%",
            onChanged
        );
}

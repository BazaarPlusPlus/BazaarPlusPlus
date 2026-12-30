using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Mobile;

namespace BazaarPlusPlus.Android.Host;

internal sealed class AndroidSettings
{
    public AndroidSettings(IBppSettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        DevReleaseManifestPort = store.Bind(
            "Dev",
            "ReleaseManifestPort",
            0,
            "Developer device tests only; leave 0. A port above 0 reads the release manifest from http://127.0.0.1:<port>/latest/android-aarch64.json (a local server reached through adb reverse) instead of the published one."
        );
        FrameRatePriority = store.Bind(
            "Graphics",
            "FrameRatePriority",
            true,
            "Keep the game at its own frame-rate setting under load. The game then lowers only the render resolution, as it does without BazaarPlusPlus. On by default to avoid single-frame spikes triggering native dynamic frame capping; turn off to restore the game's own frame-rate scaling."
        );
        FrameRateMode = store.Bind(
            "Graphics",
            "FrameRateMode",
            "Game",
            "Game, 30, Auto (60 on input and 30 at rest), or 60."
        );
        KeepScreenAwake = store.Bind(
            "Graphics",
            "KeepScreenAwake",
            false,
            "Prevent automatic screen lock while the game is open."
        );
        RenderScale = TouchRenderScaleSetting.Bind(store);
    }

    public ISetting<bool> FrameRatePriority { get; }

    public ISetting<string> FrameRateMode { get; }
    public ISetting<bool> KeepScreenAwake { get; }

    public ISetting<int> RenderScale { get; }

    public ISetting<int> DevReleaseManifestPort { get; }
}

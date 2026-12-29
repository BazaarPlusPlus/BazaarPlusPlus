#nullable enable
using BazaarPlusPlus.Host;
using BepInEx;
using BepInEx.Configuration;

namespace BazaarPlusPlus;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    private DesktopHostRuntime? _host;

    protected virtual void Awake()
    {
        var paths = new BepInExPathProvider();
        paths.Initialize();
        _host = new DesktopHostRuntime(
            this,
            new MonoHostOptions(
                new BepInExLogSink(Logger),
                () =>
                    new BepInExSettingsStore(
                        new ConfigFile(Path.Combine(Paths.ConfigPath, "BazaarPlusPlus.cfg"), true)
                    ),
                paths,
                Info.Location,
                selfUpdate: true
            )
        );
        _host.Start();
    }

    private void Update() => _host?.Tick();

    private void OnApplicationPause(bool paused) => _host?.OnApplicationPause(paused);

    private void OnApplicationFocus(bool focused) => _host?.OnApplicationFocus(focused);

    protected virtual void OnDestroy()
    {
        _host?.Stop();
    }
}

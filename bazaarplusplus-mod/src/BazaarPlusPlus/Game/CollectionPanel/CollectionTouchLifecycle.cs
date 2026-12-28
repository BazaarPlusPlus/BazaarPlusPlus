#nullable enable
using BazaarPlusPlus.Game.CollectionPanel.Data;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Mobile;
using BazaarPlusPlus.Mobile.Collection;
using UnityEngine;

namespace BazaarPlusPlus.Game.CollectionPanel;

/// <summary>
/// Warms the closed touch Collection between fights and writes a staged hero choice when
/// the app leaves the foreground. The open panel advances its own catalog build.
/// </summary>
internal sealed class CollectionTouchLifecycle : MonoBehaviour
{
    private TouchCollectionEntry? _entry;
    private DesktopCollectionCardCatalog? _catalog;
    private bool _memoryPressurePaused;

    public void Initialize(TouchCollectionEntry entry, DesktopCollectionCardCatalog catalog)
    {
        _entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _memoryPressurePaused = false;
    }

    internal void PauseWarmupForMemoryPressure() => _memoryPressurePaused = true;

    private void Update()
    {
        if (
            _catalog is { IsBuilding: true }
            && _entry is { IsVisible: false }
            && CanWarm(
                MobilePlatform.Port.PlayState().IsPlaying,
                Time.unscaledDeltaTime,
                MobilePowerSignals.LowPowerMode,
                _memoryPressurePaused,
                HostPlatformKey.IsIos
            )
        )
            _catalog.Warm();
    }

    // Allow normal 30 fps frames (33.3 ms) and yield after a slow frame.
    // On iOS, defer closed-panel catalog warmup until the Collection panel is opened so gameplay
    // and main menu frames avoid background metadata churn and Boehm GC pauses.
    internal static bool CanWarm(
        bool playing,
        float frameSeconds,
        bool lowPower = false,
        bool memoryPressurePaused = false,
        bool isIos = false
    ) => !isIos && !memoryPressurePaused && !lowPower && !playing && frameSeconds <= 0.040f;

    private void OnApplicationPause(bool paused)
    {
        if (paused)
            _entry?.FlushHeroPreference();
    }
}

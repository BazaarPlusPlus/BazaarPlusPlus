using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.GameInterop.GraphicsUpscaling;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile;
using TheBazaar.QualityFramework;
using UnityEngine;
using UnityEngine.Rendering;

namespace BazaarPlusPlus.Host;

internal sealed class TouchGraphicsSettings(IBppSettingsStore store)
{
    private static readonly LocalizedTextSet FrameRate = new("Frame rate", "帧率", "幀率");
    private static readonly LocalizedTextSet Battery = new(
        "30 FPS · Battery saver",
        "30 帧 · 省电",
        "30 幀 · 省電"
    );
    private static readonly LocalizedTextSet Smooth = new(
        "60 FPS · Smooth",
        "60 帧 · 流畅",
        "60 幀 · 流暢"
    );
    private readonly ISetting<bool> _smooth = store.Bind(
        "Graphics",
        "FrameRatePriority",
        false,
        "Use 60 FPS for smoother motion or 30 FPS to reduce power consumption."
    );
    private readonly ISetting<int> _renderScale = TouchRenderScaleSetting.Bind(store);

    internal int TargetFrameRate => _smooth.Value ? 60 : 30;
    internal float? RenderScale =>
        _renderScale.Value == TouchRenderScaleSetting.NativePercent
            ? null
            : _renderScale.Value / 100f;

    internal void Register(SettingsDockEntryRegistry registry)
    {
        registry.Register(
            new CyclingSettingsDockEntry<bool>(
                BppSettingsDockOrder.FrameRatePriority,
                "FrameRatePriority",
                language => FrameRate.Resolve(language, L.CurrentMode),
                [false, true],
                _ => _smooth.Value,
                (_, enabled) => _smooth.Value = enabled,
                enabled => enabled,
                (enabled, language) => (enabled ? Smooth : Battery).Resolve(language, L.CurrentMode)
            )
        );
        registry.Register(TouchRenderScaleSetting.DockEntry(_renderScale));
    }
}

// Only change URP's camera scale. Screen space stays native for UI layout and input.
internal sealed class TouchGraphics(TouchGraphicsSettings settings) : IDisposable
{
    private readonly int _originalRate = Application.targetFrameRate;
    private UrpUpscalingAdapter.UrpAssetSurface? _asset;
    private float _originalScale;
    private float _nextCheck;
    private PerformanceController? _controller;
    private float? _originalFrameTime;
    private readonly List<QualitySettingsSO.QualitySettings> _held = new();

    public void Tick(float now)
    {
        if (now < _nextCheck)
            return;
        _nextCheck = now + 1f;
        ApplyFrameRate(settings.TargetFrameRate);

        if (settings.RenderScale is not { } target)
        {
            RestoreScale();
            return;
        }
        var current = GraphicsSettings.currentRenderPipeline;
        if (
            _asset == null
            || !_asset.IsAlive
            || current == null
            || _asset.InstanceId != current.GetInstanceID()
        )
        {
            RestoreScale();
            _asset = UrpUpscalingAdapter.UrpAssetSurface.TryCreate(current);
            if (_asset == null)
                return;
            _originalScale = _asset.RenderScale;
        }
        if (!Mathf.Approximately(_asset.RenderScale, target))
            _asset.RenderScale = target;
    }

    private void ApplyFrameRate(int fps)
    {
        if (_controller == null)
        {
            _controller = UnityEngine.Object.FindFirstObjectByType<PerformanceController>();
            _originalFrameTime = null;
        }
        // The game's frame scaler writes targetFrameRate under load. Leave its resolution
        // scaler running, with the frame budget of the selected 30 or 60 FPS mode.
        if (
            _controller != null
            && _controller._isInitialized
            && !_controller._adaptivePerformanceIsActive
        )
        {
            _originalFrameTime ??= _controller._targetFrameTimeing;
            if (_controller._currentQualitySetting is { DynamicFrameCapping: true } quality)
            {
                quality.DynamicFrameCapping = false;
                if (!_held.Contains(quality))
                    _held.Add(quality);
                _controller.ApplySettings();
            }
            _controller._targetFrameTimeing = 1000f / fps;
        }
        if (Application.targetFrameRate != fps)
            Application.targetFrameRate = fps;
    }

    private void RestoreScale()
    {
        if (_asset is { IsAlive: true })
            _asset.RenderScale = _originalScale;
        _asset = null;
    }

    public void Dispose()
    {
        RestoreScale();
        foreach (var quality in _held)
            quality.DynamicFrameCapping = true;
        if (_controller != null && _held.Count != 0)
            _controller.ApplySettings();
        if (_controller != null && _originalFrameTime is { } original)
            _controller._targetFrameTimeing = original;
        Application.targetFrameRate = _originalRate;
    }
}

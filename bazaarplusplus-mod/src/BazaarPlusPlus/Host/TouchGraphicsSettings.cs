using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile;
using TheBazaar.QualityFramework;

namespace BazaarPlusPlus.Host;

internal enum TouchFrameRateMode
{
    Battery30,
    Auto,
    Smooth60,
    Game,
}

internal sealed class TouchGraphicsSettings(IBppSettingsStore store)
{
    private static readonly LocalizedTextSet KeepAwake = new(
        "Keep Screen Awake",
        "保持屏幕常亮",
        "保持螢幕常亮"
    );
    private static readonly LocalizedTextSet FrameRate = new("Frame rate", "帧率", "幀率");
    private static readonly LocalizedTextSet Battery = new(
        "30 FPS · Battery saver",
        "30 帧 · 省电",
        "30 幀 · 省電"
    );
    private static readonly LocalizedTextSet Auto = new(
        "Auto · Adaptive",
        "自动 · 自适应",
        "自動 · 自適應"
    );
    private static readonly LocalizedTextSet Smooth = new(
        "60 FPS · Smooth",
        "60 帧 · 流畅",
        "60 幀 · 流暢"
    );
    private static readonly LocalizedTextSet Game = new("Follow game", "跟随游戏", "跟隨遊戲");
    private static readonly TouchFrameRateMode[] FrameRateLadder =
    [
        TouchFrameRateMode.Battery30,
        TouchFrameRateMode.Auto,
        TouchFrameRateMode.Smooth60,
        TouchFrameRateMode.Game,
    ];

    private readonly ISetting<string> _frameRate = store.Bind(
        "Graphics",
        "FrameRatePriority",
        SerializeFrameRateMode(TouchFrameRateMode.Battery30),
        "Frame rate mode: 30 (battery saver), Auto (60 FPS on touch, 30 FPS steady), 60 (smooth), or Game (follow native game FPS)."
    );
    private readonly ISetting<int> _renderScale = TouchRenderScaleSetting.Bind(
        store,
        HostPlatformKey.IsIos
            ? TouchRenderScaleSetting.IosDefaultPercent
            : TouchRenderScaleSetting.NativePercent
    );
    private readonly ISetting<bool> _keepScreenAwake = store.Bind(
        "Graphics",
        "KeepScreenAwake",
        false,
        "Prevent automatic screen lock while the game is open."
    );

    private string? _cachedFrameRateRaw;
    private TouchFrameRateMode _cachedFrameRateMode;
    private bool _hasCachedFrameRate;

    internal TouchFrameRateMode FrameRateMode
    {
        get
        {
            var raw = _frameRate.Value;
            if (
                _hasCachedFrameRate
                && (
                    ReferenceEquals(raw, _cachedFrameRateRaw)
                    || string.Equals(raw, _cachedFrameRateRaw, StringComparison.Ordinal)
                )
            )
            {
                return _cachedFrameRateMode;
            }
            _cachedFrameRateRaw = raw;
            _cachedFrameRateMode = ParseFrameRateMode(raw);
            _hasCachedFrameRate = true;
            return _cachedFrameRateMode;
        }
    }
    internal bool KeepScreenAwake => _keepScreenAwake.Value;
    internal bool IsDefaultIosRenderScale =>
        HostPlatformKey.IsIos && _renderScale.Value == TouchRenderScaleSetting.IosDefaultPercent;
    internal float? RenderScale =>
        _renderScale.Value == TouchRenderScaleSetting.NativePercent
            ? null
            : _renderScale.Value / 100f;

    internal void SetFrameRateMode(TouchFrameRateMode mode) =>
        _frameRate.Value = SerializeFrameRateMode(mode);

    internal static TouchFrameRateMode ModeForGamePreference(
        int targetFramerate,
        bool videoSynchronization
    )
    {
        if (videoSynchronization || targetFramerate > 60)
            return TouchFrameRateMode.Game;
        return targetFramerate >= 60 ? TouchFrameRateMode.Smooth60 : TouchFrameRateMode.Battery30;
    }

    internal static int ResolveGamePreferredFrameRate(
        int targetFramerate,
        bool videoSynchronization,
        int screenRefreshRate
    )
    {
        var preferred = MobilePerformancePolicy.PreferredTargetFrameRate(
            videoSynchronization,
            targetFramerate,
            screenRefreshRate
        );
        return preferred <= 0 ? 60 : Math.Clamp(preferred, 30, 120);
    }

    internal static TouchFrameRateMode ParseFrameRateMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return TouchFrameRateMode.Battery30;
        var trimmed = value.Trim();
        if (
            trimmed.Equals("game", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("follow", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("120", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("90", StringComparison.OrdinalIgnoreCase)
        )
            return TouchFrameRateMode.Game;
        if (
            trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("60", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("smooth", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("smooth60", StringComparison.OrdinalIgnoreCase)
        )
            return TouchFrameRateMode.Smooth60;
        if (
            trimmed.Equals("auto", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("adaptive", StringComparison.OrdinalIgnoreCase)
        )
            return TouchFrameRateMode.Auto;
        return TouchFrameRateMode.Battery30;
    }

    internal static string SerializeFrameRateMode(TouchFrameRateMode mode) =>
        mode switch
        {
            TouchFrameRateMode.Auto => "Auto",
            TouchFrameRateMode.Smooth60 => "60",
            TouchFrameRateMode.Game => "Game",
            _ => "30",
        };

    internal void Register(SettingsDockEntryRegistry registry)
    {
        registry.Register(
            new CyclingSettingsDockEntry<TouchFrameRateMode>(
                BppSettingsDockOrder.FrameRatePriority,
                "FrameRatePriority",
                language => FrameRate.Resolve(language, L.CurrentMode),
                FrameRateLadder,
                _ => FrameRateMode,
                (_, mode) => _frameRate.Value = SerializeFrameRateMode(mode),
                mode => mode != TouchFrameRateMode.Battery30,
                (mode, language) =>
                    (
                        mode switch
                        {
                            TouchFrameRateMode.Auto => Auto,
                            TouchFrameRateMode.Smooth60 => Smooth,
                            TouchFrameRateMode.Game => Game,
                            _ => Battery,
                        }
                    ).Resolve(language, L.CurrentMode)
            )
        );
        registry.Register(TouchRenderScaleSetting.DockEntry(_renderScale));
        registry.Register(
            CyclingSettingsDockEntry<bool>.Toggle(
                BppSettingsDockOrder.KeepScreenAwake,
                "KeepScreenAwake",
                language => KeepAwake.Resolve(language, L.CurrentMode),
                _ => _keepScreenAwake.Value,
                (_, enabled) => _keepScreenAwake.Value = enabled
            )
        );
    }
}

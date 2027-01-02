#nullable enable
using BazaarPlusPlus.Core.Ui;
using TheBazaar;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.GameInterop.Touch;

/// <summary>
/// The native HUD state that hides touch surfaces (an open popup or an inspected card), and its
/// anchors projected into the height-scaled touch canvas.
/// </summary>
internal static class TouchNativeHud
{
    private static TheBazaar.PopupManager? _popup;
    private static TheBazaar.UI.GemHUDViewComponent? _gemHud;
    private static TheBazaar.UI.GamePlayScene.RealWorldClockView? _wallClock;
    private static TMP_Text? _wallClockText;
    private static int _wallClockScene = int.MinValue;
    private static readonly SceneProbe PopupProbe = new(0.5f, 0.5f);
    private static readonly SceneProbe SettingsProbe = new(0.5f, 2f);
    private static readonly SceneProbe CurrencyProbe = new(0.5f, 2f);
    private static readonly SceneProbe WallClockProbe = new(0.5f, 2f);

    // One buffer for every read: main thread only, and GetWorldCorners overwrites all four.
    private static readonly Vector3[] Corners = new Vector3[4];

    /// <summary>The game's popup manager, once its scene has made one.</summary>
    public static TheBazaar.PopupManager? Popups
    {
        get
        {
            if (_popup != null)
                return _popup;
            if (!PopupProbe.TryStart(Scene, Time.unscaledTime))
                return null;
            _popup = UnityEngine.Object.FindFirstObjectByType<TheBazaar.PopupManager>();
            return _popup;
        }
    }

    /// <summary>The game scene that keys each search's pace; -1 when it cannot be read.</summary>
    internal static int Scene
    {
        get
        {
            try
            {
                return (int)global::SceneLoader.ActiveScene;
            }
            catch
            {
                return -1;
            }
        }
    }

    public static bool HasPopup =>
        Popups is { } popup && (popup.IsAnyPopupOpen || popup.IsSettingsOpen);

    /// <summary>Whether the native card drawer is showing an inspected card.</summary>
    public static bool IsInspectingCard =>
        TheBazaar.Data.TooltipParentComponent?.CardTooltipController?.CurrentCard != null;

    public static bool IsCoveredByTransition
    {
        get
        {
            try
            {
                return global::SearchOpponentTransition.IsInTransition
                    || TheBazaar.Data.NewDayTransitionController?.IsActive == true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Whether a scene transition or loading screen currently covers the HUD.</summary>
    public static bool IsChangingScene
    {
        get
        {
            try
            {
                if (global::SceneLoader.IsTransitioning)
                    return true;
                var loading =
                    TheBazaar.Data.LoadingScreenController as TheBazaar.LoadingScreenController;
                return loading != null && loading.isActiveAndEnabled && loading.FadeAlpha < 1f;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// <see cref="FindSettingsButton"/> for the touch HUD, which polls while no button is active:
    /// misses back off from 0.5 s to 2 s until a button appears or the scene changes.
    /// </summary>
    public static Button? ProbeSettingsButton(out bool inRun)
    {
        inRun = false;
        if (!SettingsProbe.TryStart(Scene, Time.unscaledTime))
            return null;
        var button = FindSettingsButton(out inRun);
        if (button != null)
            SettingsProbe.Reset();
        return button;
    }

    /// <summary>
    /// The active settings button; <paramref name="inRun"/> when it is the run's. Searches the
    /// scene on every call: the desktop replay HUD paces its own.
    /// </summary>
    public static Button? FindSettingsButton(out bool inRun)
    {
        // Scene objects only, inactive ones included: an asset is never active in a hierarchy.
        inRun = true;
        foreach (
            var fight in UnityEngine.Object.FindObjectsByType<global::FightMenuDialog>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.InstanceID
            )
        )
        {
            var button = fight.SettingButton != null ? fight.SettingButton.GetButton() : null;
            if (Active(button))
                return button;
        }
        inRun = false;
        foreach (
            var view in UnityEngine.Object.FindObjectsByType<global::SettingDialogsView>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.InstanceID
            )
        )
        {
            var mainMenu = view.MainMenuSettingOptionButton;
            if (Active(mainMenu))
                return mainMenu;
            var heroSelect = view.HeroSelectSettingOptionButton;
            if (Active(heroSelect))
                return heroSelect;
        }
        return null;
    }

    public static bool TryReadInRunWallClock(float referenceHeight, out TouchWallClockAnchor clock)
    {
        clock = default;
        if (Screen.height <= 0)
            return false;

        var scene = Scene;
        if (scene != _wallClockScene)
        {
            _wallClockScene = scene;
            _wallClock = null;
            _wallClockText = null;
            WallClockProbe.Reset();
        }

        if (
            (_wallClock == null || !_wallClock.gameObject.activeInHierarchy)
            && WallClockProbe.TryStart(scene, Time.unscaledTime)
        )
        {
            var clocks =
                UnityEngine.Object.FindObjectsByType<TheBazaar.UI.GamePlayScene.RealWorldClockView>(
                    FindObjectsInactive.Include,
                    FindObjectsSortMode.None
                );
            TheBazaar.UI.GamePlayScene.RealWorldClockView? chosen = null;
            for (var i = 0; i < clocks.Length; i++)
            {
                var candidate = clocks[i];
                if (candidate == null)
                    continue;
                if (candidate.gameObject.activeInHierarchy)
                {
                    chosen = candidate;
                    break;
                }
                chosen ??= candidate;
            }
            if (!ReferenceEquals(chosen, _wallClock))
            {
                _wallClock = chosen;
                _wallClockText = chosen?.GetComponentInChildren<TMP_Text>(includeInactive: true);
            }
            if (_wallClock != null && _wallClock.gameObject.activeInHierarchy)
                WallClockProbe.Reset();
        }

        if (_wallClock == null)
            return false;

        if (!_wallClock.gameObject.activeInHierarchy)
        {
            clock = new TouchWallClockAnchor(Visible: false, 0f, 0f);
            return true;
        }

        if (_wallClockText == null)
            _wallClockText = _wallClock.GetComponentInChildren<TMP_Text>(includeInactive: true);

        if (
            _wallClockText == null
            || !_wallClockText.enabled
            || !_wallClockText.gameObject.activeInHierarchy
            || string.IsNullOrWhiteSpace(_wallClockText.text)
        )
        {
            clock = new TouchWallClockAnchor(Visible: false, 0f, 0f);
            return true;
        }

        var rootCanvas = _wallClockText.rectTransform.GetComponentInParent<Canvas>()?.rootCanvas;
        if (rootCanvas == null)
            return false;

        var bounds = _wallClockText.textBounds;
        if (bounds.size.x <= 0.01f || bounds.size.y <= 0.01f)
            return false;

        var camera =
            rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : rootCanvas.worldCamera;
        var a = RectTransformUtility.WorldToScreenPoint(
            camera,
            _wallClockText.transform.TransformPoint(bounds.min)
        );
        var b = RectTransformUtility.WorldToScreenPoint(
            camera,
            _wallClockText.transform.TransformPoint(bounds.max)
        );
        var scale = referenceHeight / Screen.height;
        var left = MathF.Min(a.x, b.x) * scale;
        var top = (Screen.height - MathF.Max(a.y, b.y)) * scale;
        var bottom = (Screen.height - MathF.Min(a.y, b.y)) * scale;
        var centerY = (top + bottom) * 0.5f;
        if (!float.IsFinite(left) || !float.IsFinite(centerY) || left < 0f)
            return false;

        clock = new TouchWallClockAnchor(Visible: true, left, centerY);
        return true;
    }

    public static bool TryReadMainMenuCurrencyLeft(float referenceHeight, out float left) =>
        TryReadMainMenuCurrencyAnchor(referenceHeight, out left, out _);

    public static bool TryReadMainMenuCurrencyAnchor(
        float referenceHeight,
        out float left,
        out float? textCenterY
    )
    {
        left = 0f;
        textCenterY = null;
        if (_gemHud == null || !_gemHud.gameObject.activeInHierarchy)
        {
            if (!CurrencyProbe.TryStart(Scene, Time.unscaledTime))
                return false;
            _gemHud = UnityEngine.Object.FindFirstObjectByType<TheBazaar.UI.GemHUDViewComponent>();
            if (_gemHud != null)
                CurrencyProbe.Reset();
        }

        if (_gemHud == null || !_gemHud.gameObject.activeInHierarchy)
            return false;

        var rect = _gemHud.GetComponent<RectTransform>();
        var rootCanvas = rect != null ? rect.GetComponentInParent<Canvas>()?.rootCanvas : null;
        if (rect == null || rootCanvas == null)
            return false;

        var minLeft = ScreenBounds(rect, rootCanvas, referenceHeight).Left;
        var graphics = _gemHud.GetComponentsInChildren<Graphic>(includeInactive: false);
        for (var i = 0; i < graphics.Length; i++)
        {
            var graphic = graphics[i];
            if (graphic == null || !graphic.isActiveAndEnabled)
                continue;
            var bounds = ScreenBounds(graphic.rectTransform, rootCanvas, referenceHeight);
            if (bounds.Width > 0.5f && bounds.Height > 0.5f && bounds.Left < minLeft)
                minLeft = bounds.Left;
            if (
                textCenterY == null
                && graphic is TMP_Text
                && bounds.Height > 0.5f
                && float.IsFinite(bounds.CenterY)
            )
                textCenterY = bounds.CenterY;
        }

        if (!float.IsFinite(minLeft))
            return false;
        left = minLeft;
        return true;
    }

    private static bool Active(Button? button) =>
        button != null && button.gameObject.activeInHierarchy;

    /// <summary>
    /// <paramref name="rect"/>'s screen rect, scaled to <paramref name="referenceHeight"/>; the
    /// caller resolves the rect's <paramref name="rootCanvas"/> once and keeps it.
    /// </summary>
    public static TouchRect ScreenBounds(
        RectTransform rect,
        Canvas rootCanvas,
        float referenceHeight
    )
    {
        var camera =
            rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : rootCanvas.worldCamera;
        rect.GetWorldCorners(Corners);
        var bottom = RectTransformUtility.WorldToScreenPoint(camera, Corners[0]);
        var top = RectTransformUtility.WorldToScreenPoint(camera, Corners[2]);
        var scale = referenceHeight / Screen.height;
        return new(
            bottom.x * scale,
            (Screen.height - top.y) * scale,
            (top.x - bottom.x) * scale,
            (top.y - bottom.y) * scale
        );
    }

    internal static NativeHudState ReadFailClosed()
    {
        var hasPopup = true;
        var inspecting = true;
        var endOfRun = true;
        var changingScene = true;
        var covered = true;
        try
        {
            hasPopup = HasPopup;
        }
        catch { }
        try
        {
            inspecting = IsInspectingCard;
        }
        catch { }
        try
        {
            endOfRun = AppState.CurrentState is { } state && state.IsEndOfRunState();
        }
        catch { }
        try
        {
            changingScene =
                global::SceneLoader.IsTransitioning
                || (
                    TheBazaar.Data.LoadingScreenController is TheBazaar.LoadingScreenController load
                    && load.isActiveAndEnabled
                    && load.FadeAlpha < 1f
                );
        }
        catch { }
        try
        {
            covered =
                global::SearchOpponentTransition.IsInTransition
                || TheBazaar.Data.NewDayTransitionController?.IsActive == true;
        }
        catch { }
        return new NativeHudState(hasPopup, inspecting, endOfRun, changingScene, covered);
    }
}

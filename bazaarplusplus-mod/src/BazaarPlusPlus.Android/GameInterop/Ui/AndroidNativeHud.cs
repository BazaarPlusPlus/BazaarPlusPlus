using BazaarPlusPlus.Core.Ui;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.GameInterop;

internal static class AndroidNativeHud
{
    private static Il2CppTheBazaar.PopupManager? _popup;
    private static float _nextPopupCheck;
    private static Il2CppTheBazaar.UI.GamePlayScene.RealWorldClockView? _wallClock;
    private static TMP_Text? _wallClockText;
    private static int _wallClockScene = int.MinValue;
    private static readonly SceneProbe WallClockProbe = new(0.5f, 2f);

    // One buffer for every read: main thread only, and GetWorldCorners overwrites all four.
    private static Il2CppStructArray<Vector3>? _corners;

    public static Il2CppTheBazaar.PopupManager? Popups
    {
        get
        {
            if (_popup != null)
                return _popup;
            var now = Time.unscaledTime;
            if (now < _nextPopupCheck)
                return null;
            _popup = UnityEngine.Object.FindFirstObjectByType<Il2CppTheBazaar.PopupManager>();
            if (_popup == null)
                _nextPopupCheck = now + 0.5f;
            return _popup;
        }
    }

    public static bool HasPopup =>
        Popups is { } popup && (popup.IsAnyPopupOpen || popup.IsSettingsOpen);

    public static bool IsInspectingCard =>
        Il2CppTheBazaar.Data.TooltipParentComponent?.CardTooltipController?.CurrentCard != null;

    public static bool IsCoveredByTransition
    {
        get
        {
            try
            {
                return Il2Cpp.SearchOpponentTransition.IsInTransition
                    || Il2CppTheBazaar.Data.NewDayTransitionController?.IsActive == true;
            }
            catch
            {
                return false;
            }
        }
    }

    // SceneLoader can finish transitioning while the gameplay loading screen still covers the live
    // settings button.
    public static bool IsChangingScene
    {
        get
        {
            try
            {
                if (Il2Cpp.SceneLoader.IsTransitioning)
                    return true;
                var loading =
                    Il2CppTheBazaar.Data.LoadingScreenController?.TryCast<Il2CppTheBazaar.LoadingScreenController>();
                return loading != null && loading.isActiveAndEnabled && loading.FadeAlpha < 1f;
            }
            catch
            {
                return false;
            }
        }
    }

    internal static int Scene
    {
        get
        {
            try
            {
                return (int)Il2Cpp.SceneLoader.ActiveScene;
            }
            catch
            {
                return -1;
            }
        }
    }

    internal static bool InRun(int scene) => scene == (int)Il2CppTheBazaar.SceneID.GameScene;

    private static readonly SceneProbe AnchorProbe = new(0.5f, 2f);

    public static Button? FindSettingsButton(out bool inRun)
    {
        var scene = Scene;
        inRun = InRun(scene);
        if (!inRun && scene != (int)AndroidLobbyScene.Lobby)
        {
            AnchorProbe.Reset();
            return null;
        }
        if (!AnchorProbe.TryStart(scene, Time.unscaledTime))
            return null;
        var button = inRun ? FightButton() : MenuButton();
        if (button != null)
            AnchorProbe.Reset();
        return button;
    }

    private static Button? FightButton() =>
        FirstActive(
            UnityEngine.Object.FindObjectsByType<Il2Cpp.FightMenuDialog>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None
            ),
            static fight => fight.SettingButton?.GetButton(),
            Active
        );

    private static Button? MenuButton() =>
        FirstActive(
            UnityEngine.Object.FindObjectsByType<Il2Cpp.SettingDialogsView>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None
            ),
            static view => view.MainMenuSettingOptionButton,
            Active,
            static view => view.HeroSelectSettingOptionButton
        );

    // The settings view may be inactive while its button is live. Filter the buttons themselves.
    internal static TButton? FirstActive<TView, TButton>(
        IEnumerable<TView> views,
        Func<TView, TButton?> primary,
        Func<TButton?, bool> active,
        Func<TView, TButton?>? secondary = null
    )
        where TButton : class
    {
        foreach (var view in views)
        {
            var button = primary(view);
            if (active(button))
                return button;
            if (secondary != null)
            {
                button = secondary(view);
                if (active(button))
                    return button;
            }
        }
        return null;
    }

    private static bool Active(Button? button) =>
        button != null && button.gameObject.activeInHierarchy;

    private static bool IsLive(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase? obj) =>
        obj is { WasCollected: false } && obj is UnityEngine.Object unityObj && unityObj != null;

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

        if (!IsLive(_wallClock))
        {
            _wallClock = null;
            _wallClockText = null;
        }
        if (!IsLive(_wallClockText))
            _wallClockText = null;

        if (
            (_wallClock == null || !_wallClock.gameObject.activeInHierarchy)
            && WallClockProbe.TryStart(scene, Time.unscaledTime)
        )
        {
            var clocks =
                UnityEngine.Object.FindObjectsByType<Il2CppTheBazaar.UI.GamePlayScene.RealWorldClockView>(
                    FindObjectsInactive.Include,
                    FindObjectsSortMode.None
                );
            Il2CppTheBazaar.UI.GamePlayScene.RealWorldClockView? chosen = null;
            for (var i = 0; i < clocks.Length; i++)
            {
                var candidate = clocks[i];
                if (!IsLive(candidate))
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
                _wallClockText = chosen?.GetComponentInChildren<TMP_Text>(true);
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
            _wallClockText = _wallClock.GetComponentInChildren<TMP_Text>(true);

        if (
            !IsLive(_wallClockText)
            || !_wallClockText!.enabled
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

    public static TouchRect ScreenBounds(
        RectTransform rect,
        Canvas rootCanvas,
        float referenceHeight
    )
    {
        var camera =
            rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : rootCanvas.worldCamera;
        var corners = _corners ??= new Il2CppStructArray<Vector3>(4L);
        rect.GetWorldCorners(corners);
        var bottom = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
        var top = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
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
            // Read raw card inspection directly without the left-docked tooltip exemption used for run shortcuts.
            inspecting = IsInspectingCard;
        }
        catch { }
        try
        {
            endOfRun =
                Il2CppTheBazaar.AppState.CurrentState is { } state
                && Il2CppTheBazaar.DataExtensions.IsEndOfRunState(state);
        }
        catch { }
        try
        {
            var loading =
                Il2CppTheBazaar.Data.LoadingScreenController?.TryCast<Il2CppTheBazaar.LoadingScreenController>();
            changingScene =
                Il2Cpp.SceneLoader.IsTransitioning
                || (loading != null && loading.isActiveAndEnabled && loading.FadeAlpha < 1f);
        }
        catch { }
        try
        {
            covered =
                Il2Cpp.SearchOpponentTransition.IsInTransition
                || Il2CppTheBazaar.Data.NewDayTransitionController?.IsActive == true;
        }
        catch { }
        return new NativeHudState(hasPopup, inspecting, endOfRun, changingScene, covered);
    }
}

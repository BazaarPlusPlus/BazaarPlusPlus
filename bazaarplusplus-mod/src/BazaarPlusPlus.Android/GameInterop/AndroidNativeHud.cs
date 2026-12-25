using BazaarPlusPlus.Core.Ui;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.GameInterop;

internal static class AndroidNativeHud
{
    private static Il2CppTheBazaar.PopupManager? _popup;
    private static float _nextPopupCheck;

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
}

internal sealed class SceneProbe(float initial, float maximum)
{
    private int? _scene;
    private float _next;
    private float _delay;

    public void Reset() => _scene = null;

    public bool TryStart(int scene, float now)
    {
        if (_scene != scene)
        {
            _scene = scene;
            _delay = initial;
        }
        else if (now < _next)
            return false;
        _next = now + _delay;
        _delay = Math.Min(maximum, _delay * 2);
        return true;
    }
}

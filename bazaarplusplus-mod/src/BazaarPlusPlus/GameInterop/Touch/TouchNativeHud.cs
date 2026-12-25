#nullable enable
using BazaarPlusPlus.Core.Ui;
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

    // One buffer for every read: main thread only, and GetWorldCorners overwrites all four.
    private static readonly Vector3[] Corners = new Vector3[4];

    /// <summary>The game's popup manager, once its scene has made one.</summary>
    public static TheBazaar.PopupManager? Popups
    {
        get
        {
            if (_popup == null)
                _popup = UnityEngine.Object.FindFirstObjectByType<TheBazaar.PopupManager>();
            return _popup;
        }
    }

    public static bool HasPopup =>
        Popups is { } popup && (popup.IsAnyPopupOpen || popup.IsSettingsOpen);

    /// <summary>Whether the native card drawer is showing an inspected card.</summary>
    public static bool IsInspectingCard =>
        TheBazaar.Data.TooltipParentComponent?.CardTooltipController?.CurrentCard != null;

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

    /// <summary>The active settings button; <paramref name="inRun"/> when it is the run's.</summary>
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
}

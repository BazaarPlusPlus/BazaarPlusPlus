#nullable enable
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;

namespace BazaarPlusPlus.Android.Patches;

/// <summary>Resolve native tooltip controls from the host without scanning the scene.</summary>
internal static class TooltipSceneRegistry
{
    // Reused buffers so the O(1) reads below allocate nothing on the frame path. The list is only
    // ever consumed by an immediate foreach; callers never hold them past the loop.
    private static readonly List<CardTooltipController> _controllers = new(2);

    /// <summary>The host's primary and secondary tooltip columns. O(1), no scene scan, no allocation.</summary>
    public static IReadOnlyList<CardTooltipController> Controllers()
    {
        _controllers.Clear();
        try
        {
            var host = Il2CppTheBazaar.Data.TooltipParentComponent;
            if (host != null)
            {
                if (host.CardTooltipController != null)
                    _controllers.Add(host.CardTooltipController);
                if (host.SecondaryCardTooltipController != null)
                    _controllers.Add(host.SecondaryCardTooltipController);
            }
        }
        catch (System.Exception)
        {
            // The host is not up yet: an empty list is the honest answer, not a scan of the scene.
        }
        return _controllers;
    }

    /// <summary>
    /// The open lock panel. <see cref="CardLockVariantPanel.Active"/> is the canonical handle, but the
    /// panel sets it for itself only once it enables; the controller's lock container yields the same
    /// panel a frame earlier, which is what lets the rows be moved before the player sees them on the
    /// native left edge.
    /// </summary>
    internal static CardLockVariantPanel? FindPanel()
    {
        var active = CardLockVariantPanel.Active;
        if (active != null)
            return active;
        foreach (var controller in Controllers())
        {
            try
            {
                var container = controller != null ? controller.LockModeContainer : null;
                if (container == null)
                    continue;
                var panel = container.GetComponent<CardLockVariantPanel>();
                if (panel != null)
                    return panel;
            }
            catch (System.Exception)
            {
                // A controller without a readable lock container simply has no panel.
            }
        }
        return null;
    }

    /// <summary>Finds the first descendant with the given name.</summary>
    internal static RectTransform? FindNamed(RectTransform root, string name)
    {
        foreach (var node in root.GetComponentsInChildren<RectTransform>(true))
        {
            if (node != null && node.name == name)
                return node;
        }
        return null;
    }
}

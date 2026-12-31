using BazaarPlusPlus.Game.FullRunReplay;
using UnityEngine;
using PanelBounds = BazaarPlusPlus.Game.FullRunReplay.FullRunBoardButtonAnchor.Bounds;

namespace BazaarPlusPlus.Mobile.FullRunReplay;

internal static class BoardButtonFocus
{
    private const string AnchorName = "BPP.FocusAnchor";

    public static Transform? Find(Component button) => button.transform.Find(AnchorName);

    private static PanelBounds Measure(Bounds bounds) =>
        new(bounds.min.x, bounds.max.x, bounds.center.y, bounds.min.z, bounds.max.z);

    private static PanelBounds Stall(Component button)
    {
        var collider = button.GetComponent<Collider>();
        if (collider != null)
            return Measure(collider.bounds);
        var renderer = button.GetComponentInChildren<Renderer>();
        return Measure(
            renderer != null ? renderer.bounds : new Bounds(button.transform.position, Vector3.zero)
        );
    }

    public static Bounds? Localized(Renderer? renderer, PanelBounds stall)
    {
        if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
            return null;
        var bounds = renderer.bounds;
        return Measure(bounds).IsLocalizedIn(stall) ? bounds : null;
    }

    public static void IncludeHighlight(ref Bounds? icon, GameObject highlight, PanelBounds stall)
    {
        if (highlight == null || !highlight.activeInHierarchy)
            return;
        foreach (var renderer in highlight.GetComponentsInChildren<Renderer>())
        {
            if (Localized(renderer, stall) is not { } local)
                continue;
            var combined = icon ?? local;
            combined.Encapsulate(local);
            icon = combined;
        }
    }

    public static Transform Place(
        Component button,
        FullRunReplayStepKind kind,
        Func<Component, PanelBounds, Bounds?> readIcon
    )
    {
        var stall = Stall(button);
        PanelBounds? icon = null;
        try
        {
            if (readIcon(button, stall) is { } bounds)
                icon = Measure(bounds);
        }
        catch (Exception)
        {
            // Serialized icon fields vary between game builds. Use the panel geometry.
        }
        var point = FullRunBoardButtonAnchor.Position(kind, stall, icon);
        var anchor = Find(button);
        if (anchor == null)
        {
            anchor = new GameObject(AnchorName).transform;
            anchor.SetParent(button.transform, false);
        }
        anchor.position = new Vector3(point.X, point.Y, point.Z);
        return anchor;
    }
}

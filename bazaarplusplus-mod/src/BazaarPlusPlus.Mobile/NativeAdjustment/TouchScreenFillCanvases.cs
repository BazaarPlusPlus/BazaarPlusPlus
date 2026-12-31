using BazaarPlusPlus.Core.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.NativeAdjustment;

// Height-scaled game canvases get too narrow for native layouts below the game's
// design aspect. Adjust their scale to preserve the layout width.
internal sealed class TouchScreenFillCanvases
{
    private readonly IScreenFillHost _host;

    private readonly Dictionary<
        int,
        (CanvasScaler Scaler, float Original, float Written)
    > _original = new();
    private readonly Dictionary<int, CanvasScaler> _rejected = new();
    private readonly List<int> _destroyed = new();
    private readonly List<(int Id, CanvasScaler Scaler, float Original, float Written)> _updated =
        new();

    public TouchScreenFillCanvases(IScreenFillHost host) => _host = host;

    public bool Apply(float aspect)
    {
        var activeChanged = false;
        if (!ScreenFill.Fills(aspect))
        {
            // A popup can be hidden while the screen widens. Restore retained objects directly,
            // including inactive canvases, before stopping scene searches on a wide screen.
            foreach (var (scaler, original, written) in _original.Values)
            {
                if (
                    MobilePlatform.Port.IsAlive(scaler)
                    && Math.Abs(scaler.matchWidthOrHeight - written) <= 0.001f
                    && Math.Abs(scaler.matchWidthOrHeight - original) > 0.001f
                )
                {
                    scaler.matchWidthOrHeight = original;
                    if (IsActiveMatchScaler(scaler))
                        activeChanged = true;
                }
            }
            _original.Clear();
            _rejected.Clear();
            return activeChanged;
        }
        foreach (var (id, retained) in _original)
        {
            if (!MobilePlatform.Port.IsAlive(retained.Scaler))
            {
                _destroyed.Add(id);
                continue;
            }
            if (!IsEligibleCanvasScaler(retained.Scaler))
            {
                _destroyed.Add(id);
                continue;
            }
            var current = retained.Scaler.matchWidthOrHeight;
            // Release ownership if the game itself wrote a custom match value other than our write
            // or the original height-scaled baseline.
            if (
                Math.Abs(current - retained.Written) > 0.001f
                && Math.Abs(current - retained.Original) > 0.001f
            )
            {
                _destroyed.Add(id);
                continue;
            }
            if (ApplyMatch(retained.Scaler, retained.Original, aspect, out var written))
            {
                _updated.Add((id, retained.Scaler, retained.Original, written));
                if (IsActiveMatchScaler(retained.Scaler))
                    activeChanged = true;
            }
        }
        foreach (var id in _destroyed)
            _original.Remove(id);
        _destroyed.Clear();
        foreach (var item in _updated)
            _original[item.Id] = (item.Scaler, item.Original, item.Written);
        _updated.Clear();
        foreach (var (id, scaler) in _rejected)
            if (!MobilePlatform.Port.IsAlive(scaler))
                _destroyed.Add(id);
        foreach (var id in _destroyed)
            _rejected.Remove(id);
        _destroyed.Clear();

        foreach (var scaler in _host.CanvasScalers())
        {
            if (!MobilePlatform.Port.IsAlive(scaler))
                continue;
            var id = scaler.GetInstanceID();
            if (_original.ContainsKey(id) || _rejected.ContainsKey(id))
                continue;
            if (IsEligibleCanvasScaler(scaler))
            {
                var reference = scaler.referenceResolution;
                var original = scaler.matchWidthOrHeight;
                if (
                    reference.x == ScreenFill.CanvasReferenceWidth
                    && reference.y == ScreenFill.CanvasReferenceHeight
                    && original >= 0.99f
                    && ScreenFill.TakesCanvas(
                        reference.x,
                        reference.y,
                        original,
                        scaler.gameObject.name
                    )
                )
                {
                    var changed = ApplyMatch(scaler, original, aspect, out var written);
                    _original[id] = (scaler, original, written);
                    if (changed && IsActiveMatchScaler(scaler))
                        activeChanged = true;
                    continue;
                }
            }
            // Only cache rejections for active canvases so inactive ones can still initialize later.
            if (scaler.gameObject.activeInHierarchy)
                _rejected[id] = scaler;
        }
        return activeChanged;
    }

    private static bool IsEligibleCanvasScaler(CanvasScaler scaler)
    {
        if (
            scaler.uiScaleMode != CanvasScaler.ScaleMode.ScaleWithScreenSize
            || scaler.screenMatchMode != CanvasScaler.ScreenMatchMode.MatchWidthOrHeight
        )
            return false;
        var canvas = scaler.GetComponent<Canvas>();
        return MobilePlatform.Port.IsAlive(canvas)
            && canvas!.isRootCanvas
            && canvas.renderMode != RenderMode.WorldSpace;
    }

    private static bool IsActiveMatchScaler(CanvasScaler scaler) =>
        scaler.enabled && scaler.gameObject.activeInHierarchy;

    private static bool ApplyMatch(
        CanvasScaler scaler,
        float original,
        float aspect,
        out float written
    )
    {
        var match = ScreenFill.GameCanvasMatch(aspect, original);
        if (Math.Abs(scaler.matchWidthOrHeight - match) <= 0.001f)
        {
            written = scaler.matchWidthOrHeight;
            return false;
        }
        scaler.matchWidthOrHeight = match;
        written = match;
        return true;
    }
}

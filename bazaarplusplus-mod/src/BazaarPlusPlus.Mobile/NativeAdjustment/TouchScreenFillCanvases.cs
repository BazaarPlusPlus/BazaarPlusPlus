using BazaarPlusPlus.Core.Ui;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.NativeAdjustment;

// Height-scaled game canvases get too narrow for native layouts below the game's
// design aspect. Adjust their scale to preserve the layout width.
internal sealed class TouchScreenFillCanvases
{
    private readonly IScreenFillHost _host;

    private readonly Dictionary<int, (CanvasScaler Scaler, float Match)> _original = new();
    private readonly Dictionary<int, CanvasScaler> _rejected = new();
    private readonly List<int> _destroyed = new();

    public TouchScreenFillCanvases(IScreenFillHost host) => _host = host;

    public void Apply(float aspect)
    {
        if (!ScreenFill.Fills(aspect))
        {
            // A popup can be hidden while the screen widens. Restore retained objects directly,
            // including inactive canvases, before stopping scene searches on a wide screen.
            foreach (var (scaler, match) in _original.Values)
                if (
                    MobilePlatform.Port.IsAlive(scaler)
                    && Math.Abs(scaler.matchWidthOrHeight - match) > 0.001f
                )
                    scaler.matchWidthOrHeight = match;
            _original.Clear();
            _rejected.Clear();
            return;
        }
        foreach (var (id, retained) in _original)
        {
            if (!MobilePlatform.Port.IsAlive(retained.Scaler))
                _destroyed.Add(id);
            else
                ApplyMatch(retained.Scaler, retained.Match, aspect);
        }
        foreach (var id in _destroyed)
            _original.Remove(id);
        _destroyed.Clear();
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
            if (scaler.uiScaleMode == CanvasScaler.ScaleMode.ScaleWithScreenSize)
            {
                var reference = scaler.referenceResolution;
                var original = scaler.matchWidthOrHeight;
                if (
                    ScreenFill.TakesCanvas(
                        reference.x,
                        reference.y,
                        original,
                        scaler.gameObject.name
                    )
                )
                {
                    _original[id] = (scaler, original);
                    ApplyMatch(scaler, original, aspect);
                    continue;
                }
            }
            _rejected[id] = scaler;
        }
    }

    private static void ApplyMatch(CanvasScaler scaler, float original, float aspect)
    {
        var match = ScreenFill.GameCanvasMatch(aspect, original);
        if (Math.Abs(scaler.matchWidthOrHeight - match) > 0.001f)
            scaler.matchWidthOrHeight = match;
    }
}

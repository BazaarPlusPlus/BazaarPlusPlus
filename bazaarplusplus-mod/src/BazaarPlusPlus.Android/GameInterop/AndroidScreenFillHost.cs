using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Mobile.NativeAdjustment;
using Il2CppTheBazaar;
using Il2CppTheBazaar.UI;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.GameInterop;

// LetterBoxManager rereads the aspect floor only on a resize. Clear its cached screen size to
// refresh every listener.
internal sealed class AndroidScreenFillHost : IScreenFillHost
{
    public bool LowerLetterBox(Vector2Int floor, out Vector2Int previous)
    {
        previous = LetterBoxManager._minResolution;
        if (previous.x == floor.x && previous.y == floor.y)
            return false;
        LetterBoxManager._minResolution = floor;
        LetterBoxManager._lastScreenSize = Vector2Int.zero;
        return true;
    }

    private readonly SceneProbe _scan = new(0.5f, 2f);
    private int _width;
    private int _height;

    public void ResetCanvasScan() => _scan.Reset();

    public IEnumerable<CanvasScaler> CanvasScalers()
    {
        var width = Screen.width;
        var height = Screen.height;
        if (_width != width || _height != height)
        {
            _width = width;
            _height = height;
            _scan.Reset();
        }
        return _scan.TryStart(AndroidNativeHud.Scene, Time.unscaledTime)
            ? UnityEngine.Object.FindObjectsByType<CanvasScaler>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None
            )
            : Array.Empty<CanvasScaler>();
    }

    public Transform? BoardCenter() => Il2Cpp.BoardManager.Instance?.boardCenter;

    public Transform? FindDayClock()
    {
        var view = UnityEngine.Object.FindObjectOfType<ClockViewController>();
        return view != null ? view.transform : null;
    }

    public Transform? FindDayChangeOverlay()
    {
        var view = UnityEngine.Object.FindObjectOfType<Il2Cpp.NewDayTransition>(true);
        var root = view != null ? view.rootGameObject : null;
        return root != null ? root.transform : null;
    }
}

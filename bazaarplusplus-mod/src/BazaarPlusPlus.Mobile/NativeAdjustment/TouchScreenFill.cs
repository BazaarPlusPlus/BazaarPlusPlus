using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.NativeAdjustment;

// Reapply the letterbox floor each frame because the game's static initializer can overwrite it.
internal sealed class TouchScreenFill
{
    private const int LoggedFailures = 5;

    private static readonly Vector2Int Floor = new(ScreenFill.FloorWidth, ScreenFill.FloorHeight);

    private readonly IScreenFillHost _host;
    private readonly ScreenFillCanvasCadence _canvasCadence = new();
    private readonly TouchScreenFillCanvases _canvases;
    private readonly TouchDayClock _clock;
    private readonly TouchDayChangeOverlay _dayChange;

    private readonly Dictionary<int, float> _widened = new();
    private readonly Dictionary<int, float> _gameFieldOfView = new();
    private readonly Dictionary<int, (float Aspect, bool Above)> _widenedShape = new();
    private readonly Dictionary<int, Vector3> _raised = new();
    private readonly Dictionary<int, Vector3> _lift = new();
    private readonly Dictionary<int, (int Width, int Height, float SafeBottom)> _raisedViewport =
        new();
    private bool _hasBoardTopCache;
    private BoardTopCacheKey _boardTopKey;
    private Vector2 _cachedBoardTop;
    private bool _hasLiftCache;
    private LiftCacheKey _liftKey;
    private Vector3 _cachedLift;
    private float _cachedDrop;

    private readonly record struct LiftCacheKey(
        int CameraId,
        Matrix4x4 WorldToCameraMatrix,
        Matrix4x4 ProjectionMatrix,
        Rect PixelRect,
        int Width,
        int Height,
        float SafeBottom,
        float FieldOfView,
        Vector3 CameraUp,
        int CenterId,
        Vector3 CenterPosition,
        TouchRect Vault
    );

    private readonly record struct BoardTopCacheKey(
        int CameraId,
        Matrix4x4 WorldToCameraMatrix,
        Matrix4x4 ProjectionMatrix,
        Rect PixelRect,
        int Width,
        int Height,
        float SafeBottom,
        int CenterId,
        Vector3 CenterPosition,
        TouchRect Vault
    );

    private bool _hasLastNativeHud;
    private NativeHudState _lastNativeHud;
    private bool _logged;
    private int _tickFailures;
    private int _cameraFailures;

    public TouchScreenFill(IScreenFillHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _canvases = new TouchScreenFillCanvases(host);
        _clock = new TouchDayClock(host);
        _dayChange = new TouchDayChangeOverlay(host);
    }

    // Screen pixels measured down from the top, for the HUD band above the board.
    public float? BoardTop { get; private set; }

    public bool CanvasChangedThisFrame { get; private set; }

    public void OnSceneChanged()
    {
        _hasLastNativeHud = false;
        _canvasCadence.NotifyTransition(Time.unscaledTime);
        _clock.ResetSearch();
        _dayChange.ResetSearch();
    }

    public void Tick()
    {
        CanvasChangedThisFrame = false;
        try
        {
            var width = Screen.width;
            var height = Screen.height;
            var aspect = ScreenFill.Aspect(width, height);
            var now = Time.unscaledTime;
            if (ScreenFill.Fills(aspect))
                ObserveNativeUiTransitions(now);
            else
                _hasLastNativeHud = false;

            if (_canvasCadence.ShouldApply(width, height, now, out var resetHostProbe))
            {
                if (resetHostProbe)
                    _host.ResetCanvasScan();
                CanvasChangedThisFrame = _canvases.Apply(aspect);
            }
            if (!_host.LowerLetterBox(Floor, out var previous))
                return;
            _canvasCadence.NotifyTransition(now);
            if (_logged)
                return;
            _logged = true;
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Touch, "touch.screen_fill.applied"),
                ("previous_floor", $"{previous.x}:{previous.y}"),
                ("screen", $"{width}x{height}")
            );
        }
        catch (Exception exception)
        {
            if (++_tickFailures <= LoggedFailures)
                BppLog.WarnEvent(
                    new BppLogEvent(BppLogFeatureScope.Touch, "touch.screen_fill.tick_failed"),
                    exception
                );
        }
    }

    private void ObserveNativeUiTransitions(float now)
    {
        try
        {
            var native = MobilePlatform.Port.ReadNativeHud();
            if (_hasLastNativeHud)
            {
                var sceneRevealed = _lastNativeHud.IsChangingScene && !native.IsChangingScene;
                var modalEntered =
                    (!_lastNativeHud.HasPopup && native.HasPopup)
                    || (!_lastNativeHud.IsEndOfRun && native.IsEndOfRun);
                if (sceneRevealed || modalEntered)
                    _canvasCadence.NotifyTransition(now);
                if (sceneRevealed)
                {
                    _clock.ResetSearch();
                    _dayChange.ResetSearch();
                }
            }
            _lastNativeHud = native;
            _hasLastNativeHud = true;
        }
        catch
        {
            _hasLastNativeHud = false;
        }
    }

    // Cinemachine may skip a frame and leave our last lens and position in place.
    // Reuse those values so the adjustment cannot compound.
    public void AfterCameraUpdate(Camera? camera)
    {
        if (!MobilePlatform.Port.IsAlive(camera))
            return;
        try
        {
            Vector2? corner =
                Widen(camera!) && TryLowerBoard(camera!, out var topLeft) ? topLeft : null;
            BoardTop = corner?.y;
            _clock.Place(camera!, corner);
            _dayChange.Place(camera!, Lift(camera!), Stretch(camera!));
        }
        catch (Exception exception)
        {
            BoardTop = null;
            if (++_cameraFailures <= LoggedFailures)
                BppLog.WarnEvent(
                    new BppLogEvent(BppLogFeatureScope.Touch, "touch.screen_fill.camera_failed"),
                    exception
                );
        }
    }

    private bool Widen(Camera camera)
    {
        if (camera.orthographic || camera.usePhysicalProperties)
            return false;
        var aspect = camera.aspect;
        var key = camera.GetInstanceID();
        if (!ScreenFill.Fills(aspect))
        {
            RestoreCameraIfUnmodified(camera, key);
            return false;
        }
        var fieldOfView = camera.fieldOfView;
        var above = ScreenFill.GathersHudAbove(aspect);
        if (!above)
            RestoreLiftIfUnmodified(camera, key);
        if (_widened.TryGetValue(key, out var written) && written == fieldOfView)
        {
            if (
                _widenedShape.TryGetValue(key, out var cachedShape)
                && cachedShape.Above == above
                && Math.Abs(cachedShape.Aspect - aspect) <= 0.001f
            )
                return above;
            if (_gameFieldOfView.TryGetValue(key, out var originalFov))
                fieldOfView = originalFov;
        }
        camera.fieldOfView = ScreenFill.WidenedFieldOfView(fieldOfView, aspect);
        // Read back: the camera clamps the value it stores.
        _widened[key] = camera.fieldOfView;
        _gameFieldOfView[key] = fieldOfView;
        _widenedShape[key] = (aspect, above);
        return above;
    }

    private void RestoreCameraIfUnmodified(Camera camera, int key)
    {
        if (
            _widened.TryGetValue(key, out var writtenFov)
            && writtenFov == camera.fieldOfView
            && _gameFieldOfView.TryGetValue(key, out var originalFov)
        )
            camera.fieldOfView = originalFov;
        _widened.Remove(key);
        _gameFieldOfView.Remove(key);
        _widenedShape.Remove(key);
        RestoreLiftIfUnmodified(camera, key);
    }

    private void RestoreLiftIfUnmodified(Camera camera, int key)
    {
        if (
            _raised.TryGetValue(key, out var writtenPosition)
            && writtenPosition == camera.transform.position
            && _lift.TryGetValue(key, out var previousLift)
        )
            camera.transform.position -= previousLift;
        _raised.Remove(key);
        _lift.Remove(key);
        _raisedViewport.Remove(key);
    }

    private float Stretch(Camera camera)
    {
        var key = camera.GetInstanceID();
        return
            _widened.TryGetValue(key, out var written)
            && written == camera.fieldOfView
            && _gameFieldOfView.TryGetValue(key, out var game)
            ? ScreenFill.ViewStretch(game, written)
            : 1f;
    }

    private Vector3 Lift(Camera camera)
    {
        var key = camera.GetInstanceID();
        return
            _raised.TryGetValue(key, out var written)
            && written == camera.transform.position
            && _lift.TryGetValue(key, out var lift)
            ? lift
            : Vector3.zero;
    }

    // Recover the board's top-left by mirroring the vault's bottom-right through its centre.
    private bool TryLowerBoard(Camera camera, out Vector2 topLeft)
    {
        topLeft = default;
        var transform = camera.transform;
        var key = camera.GetInstanceID();
        var width = Screen.width;
        var height = Screen.height;
        var safeBottom = Screen.safeArea.yMin;
        var viewport = (width, height, safeBottom);
        var camPosition = transform.position;
        var hasCachedRaise = _raised.TryGetValue(key, out var written) && written == camPosition;
        var viewportChanged =
            !_raisedViewport.TryGetValue(key, out var cachedViewport) || cachedViewport != viewport;
        if (hasCachedRaise && viewportChanged)
        {
            RestoreLiftIfUnmodified(camera, key);
            camPosition = transform.position;
            hasCachedRaise = false;
        }
        var port = MobilePlatform.Port;
        var center = _host.BoardCenter();
        if (!MobilePlatform.Port.IsAlive(center) || !port.TryReadVault(height, out var vault))
        {
            _hasBoardTopCache = false;
            _hasLiftCache = false;
            return false;
        }
        var centerPosition = center!.position;
        if (!hasCachedRaise || viewportChanged)
        {
            var fov = camera.fieldOfView;
            var camUp = transform.up;
            var liftKey = new LiftCacheKey(
                key,
                camera.worldToCameraMatrix,
                camera.projectionMatrix,
                camera.pixelRect,
                width,
                height,
                safeBottom,
                fov,
                camUp,
                center.GetInstanceID(),
                centerPosition,
                vault
            );
            float drop;
            Vector3 lift;
            if (_hasLiftCache && liftKey == _liftKey)
            {
                drop = _cachedDrop;
                lift = _cachedLift;
            }
            else
            {
                var depth = camera.WorldToScreenPoint(centerPosition).z;
                if (depth <= 0f)
                {
                    _hasBoardTopCache = false;
                    _hasLiftCache = false;
                    return false;
                }
                drop = ScreenFill.BoardDrop(height, safeBottom, vault.Bottom);
                lift =
                    drop > 0f
                        ? camUp * (drop * ScreenFill.WorldUnitsPerPixel(depth, fov, height))
                        : Vector3.zero;
                _liftKey = liftKey;
                _cachedDrop = drop;
                _cachedLift = lift;
                _hasLiftCache = true;
            }
            if (drop > 0f)
            {
                transform.position += lift;
                camPosition = transform.position;
            }
            _raised[key] = camPosition;
            _lift[key] = lift;
            _raisedViewport[key] = viewport;
            if (drop > 0f && !port.TryReadVault(height, out vault))
            {
                _hasBoardTopCache = false;
                return false;
            }
        }

        var topKey = new BoardTopCacheKey(
            key,
            camera.worldToCameraMatrix,
            camera.projectionMatrix,
            camera.pixelRect,
            width,
            height,
            safeBottom,
            center.GetInstanceID(),
            centerPosition,
            vault
        );
        if (_hasBoardTopCache && topKey == _boardTopKey)
        {
            topLeft = _cachedBoardTop;
            return true;
        }

        var middle = camera.WorldToScreenPoint(centerPosition);
        if (middle.z <= 0f)
        {
            _hasBoardTopCache = false;
            return false;
        }
        var (x, y) = ScreenFill.BoardTopLeft(
            middle.x,
            height - middle.y,
            vault.Right,
            vault.Bottom
        );
        topLeft = new Vector2(x, y);
        _boardTopKey = topKey;
        _cachedBoardTop = topLeft;
        _hasBoardTopCache = true;
        return true;
    }
}

using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Android.GameInterop;

internal sealed class AndroidPlayerBoardBounds
{
    private readonly record struct CameraKey(
        int Id,
        Matrix4x4 View,
        Matrix4x4 Projection,
        Rect Pixels
    );

    private readonly record struct SocketKey(Matrix4x4 Transform, Vector3 Center, Vector3 Size);

    private readonly SocketKey?[] _keys = new SocketKey?[10];
    private readonly BoxCollider?[] _boxes = new BoxCollider?[10];
    private Il2Cpp.BoardManager? _manager;
    private CameraKey? _camera;
    private PlayerBoardBounds _pixels;

    internal bool TryRead(float referenceHeight, out TouchRect board)
    {
        board = default;
        var manager = Il2Cpp.BoardManager.Instance;
        var camera = Camera.main;
        if (
            manager is not { WasCollected: false }
            || manager == null
            || camera is not { WasCollected: false }
            || camera == null
            || manager.playerItemSockets is not { WasCollected: false, Length: 10 } sockets
        )
            return false;
        if (_manager is not { WasCollected: false } || _manager != manager)
        {
            _manager = manager;
            Array.Clear(_boxes);
            _camera = null;
        }
        var key = new CameraKey(
            camera.GetInstanceID(),
            camera.worldToCameraMatrix,
            camera.projectionMatrix,
            camera.pixelRect
        );
        var changed = key != _camera;
        _camera = null;
        for (var i = 0; i < _boxes.Length; i++)
        {
            var socket = sockets[i];
            var box = _boxes[i];
            if (socket is not { WasCollected: false } || socket == null)
                box = null;
            else if (box is not { WasCollected: false } || box == null)
                box = socket.GetComponent<BoxCollider>();
            SocketKey? state = null;
            if (box is { WasCollected: false } && box != null)
                state = new(box.transform.localToWorldMatrix, box.center, box.size);
            _boxes[i] = state.HasValue ? box : null;
            changed |= state != _keys[i];
            _keys[i] = state;
        }
        if (changed && !PlayerBoardProjection.TryProject(_boxes, camera, out _pixels))
            return false;
        _camera = key;
        board = PlayerBoardProjection.ToTouch(_pixels, referenceHeight);
        return true;
    }
}

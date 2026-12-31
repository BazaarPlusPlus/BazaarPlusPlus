#nullable enable
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;

namespace BazaarPlusPlus.GameInterop.Touch;

internal sealed class NativePlayerBoardBounds
{
    private global::BoardManager? _manager;
    private readonly BoxCollider?[] _boxes = new BoxCollider?[10];

    internal bool TryRead(out PlayerBoardBounds board, out Rect viewport)
    {
        board = default;
        viewport = Screen.safeArea;
        var camera = Camera.main;
        if (camera == null)
            return false;
        var pixels = camera.pixelRect;
        viewport = Rect.MinMaxRect(
            Math.Max(viewport.xMin, pixels.xMin),
            Math.Max(viewport.yMin, pixels.yMin),
            Math.Min(viewport.xMax, pixels.xMax),
            Math.Min(viewport.yMax, pixels.yMax)
        );
        var manager = global::BoardManager.Instance;
        if (manager == null || manager.playerItemSockets is not { Length: 10 } sockets)
            return false;
        if (_manager != manager)
        {
            _manager = manager;
            Array.Clear(_boxes, 0, _boxes.Length);
        }
        for (var i = 0; i < sockets.Length; i++)
        {
            var socket = sockets[i];
            if (socket == null)
                _boxes[i] = null;
            else if (_boxes[i] == null)
                _boxes[i] = socket.GetComponent<BoxCollider>();
        }
        return PlayerBoardProjection.TryProject(_boxes, camera, out board);
    }

    internal bool TryReadTouch(float referenceHeight, out TouchRect board)
    {
        board = default;
        if (!TryRead(out var pixels, out _))
            return false;
        board = PlayerBoardProjection.ToTouch(pixels, referenceHeight);
        return true;
    }
}

using BazaarPlusPlus.Core.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.Ui;

internal static class PlayerBoardProjection
{
    internal static bool TryProject(
        BoxCollider?[] boxes,
        Camera camera,
        out PlayerBoardBounds board
    )
    {
        board = default;
        // Both ends define the tray span even if an interior socket is missing.
        if (boxes[0] is null || boxes[^1] is null)
            return false;
        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        foreach (var box in boxes)
            if (box is not null && !Add(box, camera, ref min, ref max))
                return false;
        board = new(min.x, min.y, max.x, max.y);
        return board.IsValid;
    }

    // Collider.bounds is empty for disabled sockets. Project the local box even during playback.
    private static bool Add(BoxCollider box, Camera camera, ref Vector2 min, ref Vector2 max)
    {
        var center = box.center;
        var half = box.size * .5f;
        var transform = box.transform;
        for (var i = 0; i < 8; i++)
        {
            var local =
                center
                + new Vector3(
                    (i & 1) == 0 ? -half.x : half.x,
                    (i & 2) == 0 ? -half.y : half.y,
                    (i & 4) == 0 ? -half.z : half.z
                );
            var point = camera.WorldToScreenPoint(transform.TransformPoint(local));
            if (
                point.z <= 0
                || !float.IsFinite(point.z)
                || !float.IsFinite(point.x)
                || !float.IsFinite(point.y)
            )
                return false;
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        return true;
    }

    internal static TouchRect ToTouch(PlayerBoardBounds board, float referenceHeight)
    {
        var height = Screen.height;
        var scale = referenceHeight / height;
        return new(
            board.Left * scale,
            (height - board.Top) * scale,
            board.Width * scale,
            board.Height * scale
        );
    }
}

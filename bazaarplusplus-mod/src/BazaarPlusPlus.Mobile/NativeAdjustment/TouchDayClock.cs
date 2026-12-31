using BazaarPlusPlus.Core.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.NativeAdjustment;

// The wider view crops the clock's original scenery. The clock is the encounter
// prefab with ClockViewController, separate from the empty playerClockAnchor.
internal sealed class TouchDayClock
{
    private const int SearchEvery = 30;

    private readonly IScreenFillHost _host;
    private Transform? _found;
    private int _searchCooldown;
    private Transform? _anchor;
    private Vector3 _originalPosition;
    private Vector3 _originalScale;
    private Vector3 _writtenPosition;
    private Vector3 _writtenScale;
    private Quaternion _writtenRotation;
    private MeshRenderer[] _clock = [];
    private Bounds[] _cachedBounds = [];
    private int _cachedBoundsCount;
    private bool _adjusted;
    private bool _hasPlacementCache;
    private PlacementCacheKey _placementKey;

    private readonly record struct PlacementCacheKey(
        int CameraId,
        Matrix4x4 WorldToCameraMatrix,
        Matrix4x4 ProjectionMatrix,
        Rect PixelRect,
        int ScreenWidth,
        int ScreenHeight,
        float SafeXMin,
        float SafeYMax,
        Vector2 BoardCorner,
        int ParentId,
        Vector3 ParentPosition,
        Quaternion ParentRotation,
        Vector3 ParentLossyScale,
        ulong VisibleMeshMask
    );

    public TouchDayClock(IScreenFillHost host) => _host = host;

    public void ResetSearch() => _searchCooldown = 0;

    public void Place(Camera camera, Vector2? board)
    {
        if (board is not { } corner)
        {
            Restore();
            return;
        }
        var anchor = Find();
        if (anchor == null)
            return;
        var sameAnchor = anchor == _anchor;
        if (!sameAnchor)
        {
            _anchor = anchor;
            _originalPosition = _writtenPosition = anchor.localPosition;
            _originalScale = _writtenScale = anchor.localScale;
            _writtenRotation = anchor.localRotation;
            _clock = anchor.GetComponentsInChildren<MeshRenderer>(false);
            _adjusted = false;
            _hasPlacementCache = false;
            _cachedBoundsCount = 0;
        }
        var active = anchor.gameObject.activeInHierarchy;
        if (!active)
        {
            if (_adjusted)
            {
                if (
                    anchor.localPosition == _writtenPosition
                    && _writtenPosition != _originalPosition
                )
                    anchor.localPosition = _originalPosition;
                if (anchor.localScale == _writtenScale && _writtenScale != _originalScale)
                    anchor.localScale = _originalScale;
                _adjusted = false;
                _writtenPosition = _originalPosition;
                _writtenScale = _originalScale;
            }
            _hasPlacementCache = false;
            _cachedBoundsCount = 0;
            return;
        }

        var localPos = anchor.localPosition;
        var localScale = anchor.localScale;
        var localRot = anchor.localRotation;
        var safe = Screen.safeArea;
        var parent = anchor.parent;
        var hasParent = MobilePlatform.Port.IsAlive(parent);
        var visibleMask = ComputeVisibleMask(_clock);
        var cacheKey = new PlacementCacheKey(
            camera.GetInstanceID(),
            camera.worldToCameraMatrix,
            camera.projectionMatrix,
            camera.pixelRect,
            Screen.width,
            Screen.height,
            safe.xMin,
            safe.yMax,
            corner,
            hasParent ? parent!.GetInstanceID() : 0,
            hasParent ? parent!.position : Vector3.zero,
            hasParent ? parent!.rotation : Quaternion.identity,
            hasParent ? parent!.lossyScale : Vector3.one,
            visibleMask
        );

        if (
            sameAnchor
            && _adjusted
            && _hasPlacementCache
            && _clock.Length <= 64
            && localPos == _writtenPosition
            && localScale == _writtenScale
            && localRot == _writtenRotation
            && cacheKey == _placementKey
            && MatchesVisibleBounds(_clock, _cachedBounds, _cachedBoundsCount)
        )
            return;

        if (sameAnchor)
        {
            if (localPos != _writtenPosition)
                _originalPosition = localPos;
            if (localScale != _writtenScale)
                _originalScale = localScale;
        }
        if (localPos != _originalPosition)
            anchor.localPosition = _originalPosition;
        if (localScale != _originalScale)
            anchor.localScale = _originalScale;
        _adjusted = false;
        _hasPlacementCache = false;
        _cachedBoundsCount = 0;
        _writtenPosition = _originalPosition;
        _writtenScale = _originalScale;
        if (!TryScreenBox(_clock, camera, out var clock))
            return;
        var pivot = camera.WorldToScreenPoint(anchor.position);
        if (pivot.z <= 0f)
            return;
        if (
            ScreenFill.PlaceDayClock(
                cacheKey.ScreenHeight,
                safe.xMin,
                safe.yMax,
                corner.x,
                corner.y,
                clock,
                pivot.x,
                pivot.y
            )
            is not { } placement
        )
            return;
        anchor.position = camera.ScreenToWorldPoint(
            new Vector3(placement.PivotX, placement.PivotY, pivot.z * ScreenFill.ClockNearer)
        );
        anchor.localScale = _originalScale * (placement.Scale * ScreenFill.ClockNearer);
        _writtenPosition = anchor.localPosition;
        _writtenScale = anchor.localScale;
        _writtenRotation = anchor.localRotation;
        _adjusted = true;
        if (_clock.Length <= 64)
        {
            SnapshotVisibleBounds(_clock, ref _cachedBounds, out _cachedBoundsCount);
            _placementKey = cacheKey;
            _hasPlacementCache = true;
        }
    }

    private static ulong ComputeVisibleMask(MeshRenderer[] renderers)
    {
        if (renderers.Length > 64)
            return ulong.MaxValue;
        ulong mask = 0;
        for (var i = 0; i < renderers.Length; i++)
        {
            var renderer = renderers[i];
            if (
                MobilePlatform.Port.IsAlive(renderer)
                && renderer.enabled
                && renderer.gameObject.activeInHierarchy
            )
                mask |= 1UL << i;
        }
        return mask;
    }

    private static void SnapshotVisibleBounds(
        MeshRenderer[] renderers,
        ref Bounds[] buffer,
        out int count
    )
    {
        if (buffer.Length < renderers.Length)
            buffer = new Bounds[renderers.Length];
        count = 0;
        for (var i = 0; i < renderers.Length; i++)
        {
            var renderer = renderers[i];
            if (
                !MobilePlatform.Port.IsAlive(renderer)
                || !renderer.enabled
                || !renderer.gameObject.activeInHierarchy
            )
                continue;
            buffer[count++] = renderer.bounds;
        }
    }

    private static bool MatchesVisibleBounds(
        MeshRenderer[] renderers,
        Bounds[] snapshot,
        int expectedCount
    )
    {
        var index = 0;
        for (var i = 0; i < renderers.Length; i++)
        {
            var renderer = renderers[i];
            if (
                !MobilePlatform.Port.IsAlive(renderer)
                || !renderer.enabled
                || !renderer.gameObject.activeInHierarchy
            )
                continue;
            if (index >= expectedCount)
                return false;
            var current = renderer.bounds;
            var saved = snapshot[index++];
            if (
                !SameVector(current.center, saved.center)
                || !SameVector(current.extents, saved.extents)
            )
                return false;
        }
        return index == expectedCount;
    }

    private static bool SameVector(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;

    private void Restore()
    {
        _hasPlacementCache = false;
        _cachedBoundsCount = 0;
        if (!_adjusted)
            return;
        if (MobilePlatform.Port.IsAlive(_anchor))
        {
            // An animation's newer value belongs to the game; restore only our own writes.
            if (_anchor.localPosition == _writtenPosition && _writtenPosition != _originalPosition)
                _anchor.localPosition = _originalPosition;
            if (_anchor.localScale == _writtenScale && _writtenScale != _originalScale)
                _anchor.localScale = _originalScale;
        }
        _adjusted = false;
    }

    private Transform? Find()
    {
        if (MobilePlatform.Port.IsAlive(_found))
            return _found;
        _found = null;
        _anchor = null;
        _hasPlacementCache = false;
        _cachedBoundsCount = 0;
        if (_searchCooldown-- > 0)
            return null;
        _searchCooldown = SearchEvery;
        _found = _host.FindDayClock();
        return MobilePlatform.Port.IsAlive(_found) ? _found : null;
    }

    private static bool TryScreenBox(MeshRenderer[] renderers, Camera camera, out ScreenBox box)
    {
        box = default;
        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        foreach (var renderer in renderers)
        {
            if (
                !MobilePlatform.Port.IsAlive(renderer)
                || !renderer.enabled
                || !renderer.gameObject.activeInHierarchy
            )
                continue;
            var bounds = renderer.bounds;
            for (var i = 0; i < 8; i++)
            {
                var corner =
                    bounds.center
                    + Vector3.Scale(
                        bounds.extents,
                        new Vector3(
                            (i & 1) == 0 ? -1f : 1f,
                            (i & 2) == 0 ? -1f : 1f,
                            (i & 4) == 0 ? -1f : 1f
                        )
                    );
                var point = camera.WorldToScreenPoint(corner);
                if (point.z <= 0f)
                    return false;
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
        }
        if (!float.IsFinite(min.x) || max.x <= min.x || max.y <= min.y)
            return false;
        box = new ScreenBox(min.x, min.y, max.x - min.x, max.y - min.y);
        return true;
    }
}

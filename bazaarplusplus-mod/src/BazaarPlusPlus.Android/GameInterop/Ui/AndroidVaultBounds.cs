using BazaarPlusPlus.Core.Ui;
using Il2CppTheBazaar;
using UnityEngine;

namespace BazaarPlusPlus.Android.GameInterop;

// Project the framed platform because the coin pile changes size with the player's gold.
internal sealed class AndroidVaultBounds
{
    private Transform? _anchor;
    private BankToyController? _bank;
    private Renderer? _platform;
    private bool _hasCache0;
    private VaultCacheKey _cacheKey0;
    private TouchRect _cachedVault0;
    private bool _hasCache1;
    private VaultCacheKey _cacheKey1;
    private TouchRect _cachedVault1;
    private int _nextCacheSlot;

    private readonly record struct VaultCacheKey(
        int CameraId,
        Matrix4x4 WorldToCameraMatrix,
        Matrix4x4 ProjectionMatrix,
        Rect PixelRect,
        int ScreenHeight,
        int PlatformId,
        Vector3 BoundsCenter,
        Vector3 BoundsExtents
    );

    public bool TryRead(float referenceHeight, out TouchRect vault)
    {
        vault = default;
        var anchor = Il2Cpp.BoardManager.Instance?.playerBankAnchor;
        if (anchor == null || !anchor.gameObject.activeInHierarchy)
        {
            ClearCache();
            return false;
        }
        var camera = Camera.main;
        if (camera == null)
        {
            ClearCache();
            return false;
        }
        if (_anchor != anchor || _bank == null)
        {
            _anchor = anchor;
            _bank = anchor.GetComponentInChildren<BankToyController>();
            _platform = null;
            ClearCache();
            if (_bank != null)
                foreach (var renderer in _bank.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var name = renderer.gameObject.name;
                    if (
                        name.Contains("Platform", StringComparison.Ordinal)
                        && !name.Contains("Shadow", StringComparison.Ordinal)
                    )
                    {
                        _platform = renderer;
                        break;
                    }
                }
        }
        var bank = _bank;
        if (bank == null || !bank.gameObject.activeInHierarchy)
        {
            ClearCache();
            return false;
        }
        var screenHeight = Screen.height;
        var platform = _platform;
        var usePlatform =
            platform != null && platform.enabled && platform.gameObject.activeInHierarchy;
        VaultCacheKey key = default;
        Bounds platformBounds = default;
        if (usePlatform)
        {
            platformBounds = platform!.bounds;
            key = new VaultCacheKey(
                camera.GetInstanceID(),
                camera.worldToCameraMatrix,
                camera.projectionMatrix,
                camera.pixelRect,
                screenHeight,
                platform.GetInstanceID(),
                platformBounds.center,
                platformBounds.extents
            );
            var hitScale = referenceHeight / screenHeight;
            if (_hasCache0 && key == _cacheKey0)
            {
                vault = Scale(_cachedVault0, hitScale);
                return true;
            }
            if (_hasCache1 && key == _cacheKey1)
            {
                vault = Scale(_cachedVault1, hitScale);
                return true;
            }
        }
        else
        {
            ClearCache();
        }

        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        if (usePlatform)
        {
            if (!Add(platformBounds.center, platformBounds.extents, null, camera, ref min, ref max))
            {
                ClearCache();
                return false;
            }
        }
        else if (
            !Add(bank._bankCollider, camera, ref min, ref max)
            || !Add(bank.incomeCollider, camera, ref min, ref max)
            || !Add(bank.goldCollider, camera, ref min, ref max)
        )
            return false;
        if (!float.IsFinite(min.x) || max.x <= min.x || max.y <= min.y)
        {
            ClearCache();
            return false;
        }
        // Screen pixels run up from the bottom; the canvas runs down from the top.
        var pixelRect = new TouchRect(min.x, screenHeight - max.y, max.x - min.x, max.y - min.y);
        if (usePlatform)
        {
            if (_nextCacheSlot == 0)
            {
                _cacheKey0 = key;
                _cachedVault0 = pixelRect;
                _hasCache0 = true;
            }
            else
            {
                _cacheKey1 = key;
                _cachedVault1 = pixelRect;
                _hasCache1 = true;
            }
            _nextCacheSlot ^= 1;
        }
        vault = Scale(pixelRect, referenceHeight / screenHeight);
        return true;
    }

    private static TouchRect Scale(TouchRect rect, float scale) =>
        new(rect.Left * scale, rect.Top * scale, rect.Width * scale, rect.Height * scale);

    private void ClearCache()
    {
        _hasCache0 = false;
        _hasCache1 = false;
        _nextCacheSlot = 0;
    }

    // Collider.bounds is empty while the collider is disabled, so project its local corners
    // directly.
    private static bool Add(BoxCollider? box, Camera camera, ref Vector2 min, ref Vector2 max)
    {
        if (box == null || !box.gameObject.activeInHierarchy)
            return true;
        return Add(box.center, box.size / 2, box.transform, camera, ref min, ref max);
    }

    private static bool Add(
        Vector3 center,
        Vector3 half,
        Transform? space,
        Camera camera,
        ref Vector2 min,
        ref Vector2 max
    )
    {
        for (var i = 0; i < 8; i++)
        {
            var local =
                center
                + Vector3.Scale(
                    half,
                    new Vector3(
                        (i & 1) == 0 ? -1f : 1f,
                        (i & 2) == 0 ? -1f : 1f,
                        (i & 4) == 0 ? -1f : 1f
                    )
                );
            var point = camera.WorldToScreenPoint(
                space != null ? space.TransformPoint(local) : local
            );
            if (point.z <= 0f)
                return false;
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        return true;
    }
}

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
    private bool _hasCache;
    private VaultCacheKey _cacheKey;
    private TouchRect _cachedVault;

    private readonly record struct VaultCacheKey(
        int CameraId,
        Vector3 CameraPosition,
        Quaternion CameraRotation,
        float FieldOfView,
        float Aspect,
        Rect PixelRect,
        int ScreenWidth,
        int ScreenHeight,
        float ReferenceHeight,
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
            _hasCache = false;
            return false;
        }
        var camera = Camera.main;
        if (camera == null)
        {
            _hasCache = false;
            return false;
        }
        if (_anchor != anchor || _bank == null)
        {
            _anchor = anchor;
            _bank = anchor.GetComponentInChildren<BankToyController>();
            _platform = null;
            _hasCache = false;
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
            _hasCache = false;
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
            var camTransform = camera.transform;
            key = new VaultCacheKey(
                camera.GetInstanceID(),
                camTransform.position,
                camTransform.rotation,
                camera.fieldOfView,
                camera.aspect,
                camera.pixelRect,
                Screen.width,
                screenHeight,
                referenceHeight,
                platform.GetInstanceID(),
                platformBounds.center,
                platformBounds.extents
            );
            if (_hasCache && key == _cacheKey)
            {
                vault = _cachedVault;
                return true;
            }
        }
        else
        {
            _hasCache = false;
        }

        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        if (usePlatform)
        {
            if (!Add(platformBounds.center, platformBounds.extents, null, camera, ref min, ref max))
            {
                _hasCache = false;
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
            _hasCache = false;
            return false;
        }
        // Screen pixels run up from the bottom; the canvas runs down from the top.
        var scale = referenceHeight / screenHeight;
        vault = new(
            min.x * scale,
            (screenHeight - max.y) * scale,
            (max.x - min.x) * scale,
            (max.y - min.y) * scale
        );
        if (usePlatform)
        {
            _cacheKey = key;
            _cachedVault = vault;
            _hasCache = true;
        }
        return true;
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

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Il2CppInterop.Runtime;
using Il2CppSpine.Unity;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using NativeCollections = Il2CppSystem.Collections.Generic;

namespace BazaarPlusPlus.Android.GameInterop.HeroPortraits;

internal static class AndroidPortraitResourceIdentity
{
    internal static string? Capture(AndroidHeroPortraitSkin skin, Sprite sprite)
    {
        try
        {
            return CaptureCore(skin, sprite);
        }
        catch (Exception)
        {
            // Optional cache metadata must never prevent the normal native load path.
            return null;
        }
    }

    private static string? CaptureCore(AndroidHeroPortraitSkin skin, Sprite sprite)
    {
        if (
            skin.CharacterPrefab == null
            || string.IsNullOrEmpty(skin.PortraitKey)
            || !PortraitObject.Alive(sprite)
            || sprite.packed
        )
            return null;
        var entries = new List<string>();
        if (
            !Describe(
                skin.CharacterPrefab.RuntimeKey.ToString()!,
                Il2CppType.Of<GameObject>(),
                entries
            ) || !Describe(skin.PortraitKey, Il2CppType.Of<Sprite>(), entries)
        )
            return null;
        entries.Sort(StringComparer.Ordinal);
        var rect = sprite.rect;
        var text =
            string.Join("\n", entries)
            + "\n"
            + string.Join(
                "|",
                Application.version,
                skin.CharacterPrefab.RuntimeKey.ToString(),
                skin.PortraitKey,
                skin.IdleAnimation,
                rect.x.ToString("R", CultureInfo.InvariantCulture),
                rect.y.ToString("R", CultureInfo.InvariantCulture),
                rect.width.ToString("R", CultureInfo.InvariantCulture),
                rect.height.ToString("R", CultureInfo.InvariantCulture),
                sprite.texture.width,
                sprite.texture.height
            );
        return Hash(Encoding.UTF8.GetBytes(text));
    }

    private static bool Describe(string key, Il2CppSystem.Type type, List<string> entries)
    {
        var enumerator = Addressables.ResourceLocators.GetEnumerator();
        try
        {
            var iterator = enumerator.TryCast<Il2CppSystem.Collections.IEnumerator>();
            if (iterator == null)
                return false;
            while (iterator.MoveNext())
            {
                var locator = enumerator.Current;
                var pending = new Stack<IResourceLocation>();
                if (
                    locator == null
                    || !locator.Locate(key, type, out var locations)
                    || !Push(locations, pending)
                )
                    continue;
                var visited = new HashSet<IntPtr>();
                var bundles = 0;
                while (pending.Count != 0)
                {
                    var location = pending.Pop();
                    if (!visited.Add(location.Pointer))
                        continue;
                    if (visited.Count > 256)
                        return false;
                    entries.Add(location.ProviderId + "|" + location.InternalId);
                    var bundle = location.Data?.TryCast<AssetBundleRequestOptions>();
                    if (bundle != null)
                    {
                        if (
                            (string.IsNullOrEmpty(bundle.Hash) || bundle.Hash.All(c => c == '0'))
                            && (bundle.Crc == 0 || bundle.BundleSize <= 0)
                        )
                            return false;
                        entries.Add(
                            string.Join(
                                "|",
                                bundle.BundleName,
                                bundle.Hash,
                                bundle.Crc.ToString(CultureInfo.InvariantCulture),
                                bundle.BundleSize.ToString(CultureInfo.InvariantCulture)
                            )
                        );
                        bundles++;
                    }
                    if (!Push(location.Dependencies, pending) && bundle == null)
                        return false;
                }
                return bundles != 0;
            }
            return false;
        }
        finally
        {
            enumerator.TryCast<Il2CppSystem.IDisposable>()?.Dispose();
        }
    }

    // Interop IList does not inherit the ICollection count accessor.
    private static bool Push(
        NativeCollections.IList<IResourceLocation>? list,
        Stack<IResourceLocation> pending
    )
    {
        var count = list?.TryCast<NativeCollections.ICollection<IResourceLocation>>()?.Count ?? 0;
        for (var i = count - 1; i >= 0; i--)
            pending.Push(list![i]);
        return count != 0;
    }

    internal static string Source(SkeletonAnimation source, string animation)
    {
        var asset = source.skeletonDataAsset;
        if (asset.skeletonJSON == null)
            return "";
        var data = asset.GetSkeletonData(false);
        var resolved =
            data.FindAnimation(animation)
            ?? data.FindAnimation("idle")
            ?? data.FindAnimation(source.AnimationName ?? "");
        return string.Join(
            "|",
            Hash(asset.skeletonJSON.bytes.ToArray()),
            asset.scale.ToString("R", CultureInfo.InvariantCulture),
            resolved?.Name ?? animation,
            source.initialSkinName,
            source.initialFlipX,
            source.initialFlipY
        );
    }

    private static string Hash(byte[] bytes)
    {
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }
}

#nullable enable
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar.Utilities.Shaders;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Game.SkillAnimations;

// The native PremiumCard forward pass animates from Unity's clock. Shared noise
// maps have distinct sampling requirements for color, UVs and signed displacement.
internal sealed class PremiumSkillMaterial : IDisposable
{
    private readonly Dictionary<(int, bool, bool), Texture2D> _shared = new();
    private Shader? _board,
        _detail;
    private float _boardRetry,
        _detailRetry;
    private AsyncOperationHandle<Shader> _detailLoad;
    internal readonly SkillDistortionComposer Composer = new();

    internal Shader? Resolve(float now, bool detail)
    {
        ref var cached = ref (detail ? ref _detail : ref _board);
        ref var retry = ref (detail ? ref _detailRetry : ref _boardRetry);
        if (cached)
            return cached;
        if (now < retry)
            return null;
        bool first = retry == 0;
        retry = now + 2;
        const string asset = "PremiumCard_Transparent_UIStencil";
        string name = detail ? "The Bazaar/" + asset : "The Bazaar/PremiumCard";
        var shader = Shader.Find(name);
        if (!shader)
            shader = Resources.FindObjectsOfTypeAll<Shader>().FirstOrDefault(s => s.name == name);
        // The UI shader lives in a separate Addressables bundle. A player can
        // open skill details before opening any item preview.
        if (detail && !shader)
        {
            if (!_detailLoad.IsValid())
            {
                foreach (var locator in Addressables.ResourceLocators)
                {
                    if (
                        !locator.Locate(asset, typeof(Shader), out var locations)
                        || locations.Count == 0
                    )
                        continue;
                    _detailLoad = Addressables.LoadAssetAsync<Shader>(locations[0]);
                    break;
                }
            }
            if (_detailLoad.IsValid())
            {
                if (!_detailLoad.IsDone)
                {
                    retry = now + 0.15f;
                    return null;
                }
                if (_detailLoad.Status == AsyncOperationStatus.Succeeded)
                    shader = _detailLoad.Result;
            }
        }
        if (shader && shader.isSupported && shader.name == name)
        {
            cached = shader;
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Plugin, "plugin.skill_animation.shader_ready"),
                ("shader", name)
            );
        }
        else if (first)
            BppLog.WarnEvent(
                new BppLogEvent(BppLogFeatureScope.Plugin, "plugin.skill_animation.shader_pending"),
                ("shader", name)
            );
        return cached;
    }

    internal static void DestroyTexture(Texture? texture)
    {
        if (!texture)
            return;
        if (texture is RenderTexture target)
            target.Release();
        Object.Destroy(texture);
    }

    internal static Texture2D Upload(
        int width,
        int height,
        TextureFormat format,
        byte[] bytes,
        bool linear,
        TextureWrapMode wrap = TextureWrapMode.Clamp
    )
    {
        var texture = new Texture2D(width, height, format, false, linear)
        {
            hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        try
        {
            texture.wrapMode = wrap;
            texture.filterMode = FilterMode.Bilinear;
            texture.LoadRawTextureData(bytes);
            texture.Apply(false, true);
            return texture;
        }
        catch
        {
            Object.Destroy(texture);
            throw;
        }
    }

    private Texture2D Shared(
        SkillMotionLibrary library,
        int index,
        bool noise = false,
        bool centered = false
    )
    {
        var key = (index, noise, centered);
        if (_shared.TryGetValue(key, out var texture) && texture)
            return texture;
        const int side = 128;
        byte[] rgb;
        if (index < 0)
        {
            rgb = new byte[side * side * 3];
            for (int p = 0; p < side * side; p++)
            {
                float phase = (p % side + 0.4f * (p / side)) / side;
                float d = (phase - MathF.Round(phase)) * 6;
                rgb[p * 3] =
                    rgb[p * 3 + 1] =
                    rgb[p * 3 + 2] =
                        (byte)(255 * MathF.Max(0, 1 - d * d));
            }
        }
        else
            rgb = library.Texture(index);
        if (centered)
        {
            // Native displacement uses the sampled RG values verbatim, so bake
            // the workbench's [0,1] -> [-1,1] conversion into a signed map.
            var rg = new float[side * side * 2];
            for (int i = 0; i < rg.Length; i++)
                rg[i] = rgb[i / 2 * 3 + i % 2] * (2f / 255) - 1;
            var bytes = new byte[rg.Length * sizeof(float)];
            Buffer.BlockCopy(rg, 0, bytes, 0, bytes.Length);
            texture = Upload(
                side,
                side,
                TextureFormat.RGFloat,
                bytes,
                true,
                TextureWrapMode.Repeat
            );
        }
        else
            texture = Upload(side, side, TextureFormat.RGB24, rgb, noise, TextureWrapMode.Repeat);
        _shared[key] = texture;
        return texture;
    }

    // Property names are serialized in the game's shader, including its spelling of Strenght.
    private static readonly (
        string Map,
        string Color,
        string Blend,
        string Mode,
        string Angle,
        string U,
        string V
    )[] Slots =
    [
        (
            "_Layer1Map",
            "_Layer1Color",
            "_Float25",
            "_Float24",
            "_InitialRotation",
            "_Float6",
            "_Float7"
        ),
        ("_Layer1Map1", "_Layer2Color", "_Float26", "_Float27", "_Float38", "_Float9", "_Float8"),
        ("_LayerMap2", "_Layer2Color1", "_Float30", "_Float28", "_Float40", "_Float15", "_Float11"),
        ("_LayerMap3", "_Layer2Color2", "_Float31", "_Float32", "_Float45", "_Float17", "_Float18"),
    ];

    internal static void EnableAnimation(Material material)
    {
        material.EnableKeyword("_CRDSIZE_MEDIUM");
        material.EnableKeyword("_DEBUG_OFF");
        material.EnableKeyword(CardArtShaderVariables.UnenchantedShaderKeyword);
        material.EnableKeyword(CardArtShaderVariables.PremiumShaderKeyword);
        material.SetFloat(CardArtShaderVariables.PremiumShaderId, 1);
    }

    internal void Configure(
        Material material,
        SkillMotionLibrary library,
        SkillMotion motion,
        Texture art,
        List<Texture> owned
    )
    {
        Texture Own(Texture texture)
        {
            owned.Add(texture);
            return texture;
        }
        void Map(string property, Texture texture, SkillMotion.Layer layer)
        {
            material.SetTexture(property, texture);
            material.SetTextureScale(property, new Vector2(layer.Sx, layer.Sy));
            material.SetTextureOffset(property, new Vector2(layer.Tx, layer.Ty));
        }
        EnableAnimation(material);
        material.SetTexture("_MainTex", art);
        int side = motion.Side;
        material.SetTexture(
            "_FXMask",
            Own(Upload(side, side, TextureFormat.RGBA32, motion.Mask, true))
        );
        if (motion.Distortion is { Strength: > 0 } d)
        {
            Map("_DistortionNoise", Shared(library, d.Texture, true, d.Centered), d);
            material.SetFloat("_DistortionUVMode", 1);
            material.SetVector("_DistortionSpeed", new Vector4(d.Dx, d.Dy, 0, 0));
            material.SetFloat("_DistortionStrenght", d.Strength);
            material.SetFloat("_EnableDIstortionFlicker", 1);
        }
        for (int i = 0; i < motion.Layers.Length; i++)
        {
            var layer = motion.Layers[i];
            var slot = Slots[i];
            string suffix =
                i == 0 ? "" : i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Map(slot.Map, Shared(library, layer.Texture), layer);
            material.SetVector(slot.Color, new Vector4(layer.R, layer.G, layer.B, 1));
            material.SetFloat(slot.Blend, layer.Strength < 0 ? 2 : 0);
            material.SetFloat("_Layer" + (i + 1) + "Intensity", Math.Abs(layer.Strength));
            material.SetFloat(slot.Mode, layer.Mode);
            material.SetFloat(slot.Angle, layer.Angle);
            material.SetFloat(slot.U, layer.Cx);
            material.SetFloat(slot.V, layer.Cy);
            material.SetVector("_Scale" + suffix, new Vector4(layer.Kx, layer.Ky, 0, 0));
            material.SetVector("_Offset" + suffix, new Vector4(layer.Ox, layer.Oy, 0, 0));
            material.SetFloat("_EnableFlicker" + suffix, 1);
            float dx = layer.Dx,
                dy = layer.Dy;
            if (layer.Flow != null)
            {
                material.SetTexture(
                    i == 0 ? "_Flowmap_Float243" : "_Flowmap_Float273",
                    Own(Upload(side, side, TextureFormat.RG16, layer.Flow, true))
                );
                material.SetFloat(
                    i == 0 ? "_FlowmapStrenght1" : "FlowmapStrenghtL2",
                    layer.FlowStrength
                );
                // PremiumCard scales the time offset along with the flow coordinates.
                dx = layer.Kx == 0 ? 0 : dx / layer.Kx;
                dy = layer.Ky == 0 ? 0 : dy / layer.Ky;
            }
            material.SetVector("_PannerSpeed" + suffix, new Vector4(dx, dy, 0, 0));
        }
    }

    public void Dispose()
    {
        if (_detailLoad.IsValid())
            Addressables.Release(_detailLoad);
        Composer.Dispose();
        ClearSharedTextures();
    }

    internal void ClearSharedTextures()
    {
        foreach (var texture in _shared.Values)
            Object.Destroy(texture);
        _shared.Clear();
    }
}

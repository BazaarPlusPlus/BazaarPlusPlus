#nullable enable
using UnityEngine;

namespace BazaarPlusPlus.Game.NetworkLatency;

internal readonly record struct NetworkLatencySignalSet(
    Sprite Halo,
    Sprite Track,
    Sprite Lit1,
    Sprite Lit2,
    Sprite Lit3
)
{
    public Sprite? LitFor(int bars) =>
        bars switch
        {
            1 => Lit1,
            2 => Lit2,
            >= 3 => Lit3,
            _ => null,
        };
}

internal static class NetworkLatencySignalSprites
{
    private const string Prefix = "BazaarPlusPlus.Resources.NetworkLatency.";

    private static Sprite? _halo;
    private static Sprite? _track;
    private static Sprite? _lit1;
    private static Sprite? _lit2;
    private static Sprite? _lit3;

    internal static bool TryGet(out NetworkLatencySignalSet set)
    {
        if (_halo == null)
            _halo = LoadSprite(Prefix + "signal-halo.png", "SignalHalo");
        if (_track == null)
            _track = LoadSprite(Prefix + "signal-track.png", "SignalTrack");
        if (_lit1 == null)
            _lit1 = LoadSprite(Prefix + "signal-lit-1.png", "SignalLit1");
        if (_lit2 == null)
            _lit2 = LoadSprite(Prefix + "signal-lit-2.png", "SignalLit2");
        if (_lit3 == null)
            _lit3 = LoadSprite(Prefix + "signal-lit-3.png", "SignalLit3");

        if (_halo == null || _track == null || _lit1 == null || _lit2 == null || _lit3 == null)
        {
            set = default;
            return false;
        }

        set = new NetworkLatencySignalSet(_halo, _track, _lit1, _lit2, _lit3);
        return true;
    }

    private static Sprite? LoadSprite(string resourceName, string spriteName)
    {
        using var stream = typeof(NetworkLatencySignalSprites).Assembly.GetManifestResourceStream(
            resourceName
        );
        if (stream == null)
            return null;

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);

        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false)
        {
            name = "BPP_NetworkLatency_" + spriteName,
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        if (!texture.LoadImage(buffer.ToArray(), markNonReadable: false))
        {
            UnityEngine.Object.Destroy(texture);
            return null;
        }

        var sprite = Sprite.Create(
            texture,
            new Rect(0f, 0f, texture.width, texture.height),
            new Vector2(0.5f, 0.5f),
            100f,
            0u,
            SpriteMeshType.FullRect
        );
        sprite.name = "BPP_NetworkLatency_" + spriteName + "_Sprite";
        sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
        texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
        return sprite;
    }
}

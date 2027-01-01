#nullable enable
using BazaarPlusPlus.GameInterop.NativeSkin;
using UnityEngine;

namespace BazaarPlusPlus.Game.NetworkLatency;

internal readonly record struct NetworkLatencySignalSet(
    Sprite Halo,
    Sprite Track,
    Sprite Lit1,
    Sprite Lit2,
    Sprite Lit3,
    Sprite ErrorHalo,
    Sprite ErrorTrack,
    Sprite ErrorMark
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
    private static Sprite? _errorHalo;
    private static Sprite? _errorTrack;
    private static Sprite? _errorMark;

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
        if (_errorHalo == null)
            _errorHalo = LoadSprite(Prefix + "signal-error-halo.png", "SignalErrorHalo");
        if (_errorTrack == null)
            _errorTrack = LoadSprite(Prefix + "signal-error-track.png", "SignalErrorTrack");
        if (_errorMark == null)
            _errorMark = LoadSprite(Prefix + "signal-error-mark.png", "SignalErrorMark");

        if (
            _halo == null
            || _track == null
            || _lit1 == null
            || _lit2 == null
            || _lit3 == null
            || _errorHalo == null
            || _errorTrack == null
            || _errorMark == null
        )
        {
            set = default;
            return false;
        }

        set = new NetworkLatencySignalSet(
            _halo,
            _track,
            _lit1,
            _lit2,
            _lit3,
            _errorHalo,
            _errorTrack,
            _errorMark
        );
        return true;
    }

    private static Sprite? LoadSprite(string resourceName, string spriteName)
    {
        using var stream = typeof(NetworkLatencySignalSprites).Assembly.GetManifestResourceStream(
            resourceName
        );
        if (stream == null)
            return null;

        var sprite = DesktopNativeSkin.DecodeSprite(stream, "BPP_NetworkLatency_" + spriteName);
        if (sprite != null)
            sprite.name = "BPP_NetworkLatency_" + spriteName + "_Sprite";
        return sprite;
    }
}

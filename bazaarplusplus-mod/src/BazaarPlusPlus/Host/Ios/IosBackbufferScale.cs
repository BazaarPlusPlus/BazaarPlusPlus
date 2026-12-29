#nullable enable
using System.Runtime.InteropServices;
using UnityEngine;

namespace BazaarPlusPlus.Host.Ios;

internal static class IosBackbufferScale
{
    private static bool _nativeUnavailable;

    internal static Func<float>? RatioOverride { get; set; }

    internal static float GetScaleRatio()
    {
        if (RatioOverride is { } overrideReader)
            return Sanitize(overrideReader());

        if (_nativeUnavailable || !HostPlatformKey.IsIos)
            return 1f;

        try
        {
            if (Application.platform != RuntimePlatform.IPhonePlayer)
                return 1f;
            return Sanitize(bpp_ios_backbuffer_scale_ratio());
        }
        catch (EntryPointNotFoundException)
        {
            _nativeUnavailable = true;
            return 1f;
        }
        catch (DllNotFoundException)
        {
            _nativeUnavailable = true;
            return 1f;
        }
        catch (Exception)
        {
            return 1f;
        }
    }

    internal static float Sanitize(float ratio) =>
        ratio > 0f && ratio <= 1f && !float.IsNaN(ratio) && !float.IsInfinity(ratio) ? ratio : 1f;

    [DllImport("__Internal", EntryPoint = "bpp_ios_backbuffer_scale_ratio")]
    private static extern float bpp_ios_backbuffer_scale_ratio();
}

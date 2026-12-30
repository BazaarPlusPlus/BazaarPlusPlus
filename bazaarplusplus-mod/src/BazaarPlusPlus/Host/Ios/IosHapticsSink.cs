#nullable enable
using System.Runtime.InteropServices;
using BazaarPlusPlus.Game.Haptics;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;

namespace BazaarPlusPlus.Host.Ios;

internal sealed class IosHapticsSink : IHapticFeedbackSink
{
    private bool _nativeUnavailable;
    private bool _scaledUnavailable;
    private bool _loggedUnavailable;

    public bool IsAvailable =>
        !_nativeUnavailable
        && HostPlatformKey.IsIos
        && Application.platform == RuntimePlatform.IPhonePlayer;

    public void Prepare(HapticCue cue)
    {
        if (!IsAvailable)
            return;
        try
        {
            bpp_ios_haptic_prepare((int)cue);
        }
        catch (EntryPointNotFoundException)
        {
            MarkUnavailable();
        }
        catch (DllNotFoundException)
        {
            MarkUnavailable();
        }
        catch (Exception) { }
    }

    public void Trigger(HapticCue cue, float intensityScale = 1f, float sharpnessBias = 0f)
    {
        if (!IsAvailable)
            return;

        if (!_scaledUnavailable)
        {
            try
            {
                bpp_ios_haptic_scaled((int)cue, intensityScale, sharpnessBias);
                return;
            }
            catch (EntryPointNotFoundException)
            {
                _scaledUnavailable = true;
            }
            catch (DllNotFoundException)
            {
                MarkUnavailable();
                return;
            }
            catch (Exception)
            {
                return;
            }
        }

        try
        {
            bpp_ios_haptic((int)cue);
        }
        catch (EntryPointNotFoundException)
        {
            MarkUnavailable();
        }
        catch (DllNotFoundException)
        {
            MarkUnavailable();
        }
        catch (Exception) { }
    }

    private void MarkUnavailable()
    {
        _nativeUnavailable = true;
        if (_loggedUnavailable)
            return;
        _loggedUnavailable = true;
        BppLog.WarnEvent(
            new BppLogEvent(BppLogFeatureScope.Touch, "touch.haptics.ios_unavailable")
        );
    }

    [DllImport("__Internal", EntryPoint = "bpp_ios_haptic")]
    private static extern void bpp_ios_haptic(int cue);

    [DllImport("__Internal", EntryPoint = "bpp_ios_haptic_scaled")]
    private static extern void bpp_ios_haptic_scaled(
        int cue,
        float intensityScale,
        float sharpnessBias
    );

    [DllImport("__Internal", EntryPoint = "bpp_ios_haptic_prepare")]
    private static extern void bpp_ios_haptic_prepare(int cue);
}

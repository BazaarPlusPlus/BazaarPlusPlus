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
    private bool _loggedUnavailable;

    public bool IsAvailable =>
        !_nativeUnavailable
        && HostPlatformKey.IsIos
        && Application.platform == RuntimePlatform.IPhonePlayer;

    public void Prepare(HapticCue cue)
    {
        if (!IsAvailable)
            return;
        InvokeNative(() => bpp_ios_haptic_prepare((int)cue));
    }

    public void Trigger(HapticCue cue)
    {
        if (!IsAvailable)
            return;
        InvokeNative(() => bpp_ios_haptic((int)cue));
    }

    private void InvokeNative(Action call)
    {
        try
        {
            call();
        }
        catch (EntryPointNotFoundException)
        {
            MarkUnavailable();
        }
        catch (DllNotFoundException)
        {
            MarkUnavailable();
        }
        catch (Exception)
        {
            // Keep gameplay unaffected if iOS UIKit haptics cannot fire on this frame.
        }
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

    [DllImport("__Internal", EntryPoint = "bpp_ios_haptic_prepare")]
    private static extern void bpp_ios_haptic_prepare(int cue);
}

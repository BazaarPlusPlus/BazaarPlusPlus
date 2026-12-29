#nullable enable
using BazaarPlusPlus.Game.Haptics;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BazaarPlusPlus.Android.Host;

internal sealed class AndroidHapticsSink : IHapticFeedbackSink
{
    private const string BridgeClassName = "com/bazaarplusplus/android/game/HapticsBridge";
    private const string TriggerMethodName = "tryHaptic";
    private const string TriggerMethodSignature = "(I)Z";

    private bool _probed;
    private bool _available;
    private bool _loggedUnavailable;

    public bool IsAvailable
    {
        get
        {
            EnsureProbed();
            return _available;
        }
    }

    public void Prepare(HapticCue cue) { }

    public void Trigger(HapticCue cue)
    {
        if (!IsAvailable)
            return;

        var bridge = IntPtr.Zero;
        try
        {
            bridge = AndroidJNISafe.FindClass(BridgeClassName);
            if (bridge == IntPtr.Zero)
            {
                MarkUnavailable("class_missing");
                return;
            }
            var method = AndroidJNISafe.GetStaticMethodID(
                bridge,
                TriggerMethodName,
                TriggerMethodSignature
            );
            if (method == IntPtr.Zero)
            {
                MarkUnavailable("method_missing");
                return;
            }
            var args = new Il2CppStructArray<jvalue>(1L);
            args[0] = new jvalue { i = (int)cue };
            _ = AndroidJNISafe.CallStaticBooleanMethod(bridge, method, args);
        }
        catch (Exception)
        {
            MarkUnavailable("jni_failed");
        }
        finally
        {
            if (bridge != IntPtr.Zero)
                AndroidJNISafe.DeleteLocalRef(bridge);
        }
    }

    private void EnsureProbed()
    {
        if (_probed)
            return;
        _probed = true;

        var bridge = IntPtr.Zero;
        try
        {
            bridge = AndroidJNISafe.FindClass(BridgeClassName);
            if (bridge == IntPtr.Zero)
            {
                MarkUnavailable("class_missing");
                return;
            }
            var method = AndroidJNISafe.GetStaticMethodID(
                bridge,
                TriggerMethodName,
                TriggerMethodSignature
            );
            if (method == IntPtr.Zero)
            {
                MarkUnavailable("method_missing");
                return;
            }
            _available = true;
        }
        catch (Exception)
        {
            MarkUnavailable("probe_failed");
        }
        finally
        {
            if (bridge != IntPtr.Zero)
                AndroidJNISafe.DeleteLocalRef(bridge);
        }
    }

    private void MarkUnavailable(string reason)
    {
        _available = false;
        if (_loggedUnavailable)
            return;
        _loggedUnavailable = true;
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.haptics.bridge_unavailable"),
            ("reason", reason)
        );
    }
}

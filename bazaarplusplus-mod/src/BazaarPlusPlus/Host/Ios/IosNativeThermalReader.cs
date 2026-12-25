#nullable enable
using System.Runtime.InteropServices;
using UnityEngine;

namespace BazaarPlusPlus.Host.Ios;

/// <summary>
/// Reads Apple Foundation <c>NSProcessInfo.processInfo</c> thermal state and Low Power Mode on iOS
/// via the Objective-C runtime. Safe no-op (<c>-1</c>) on non-iOS hosts or if unavailable.
/// </summary>
internal static class IosNativeThermalReader
{
    private const string ObjCLib = "/usr/lib/libobjc.A.dylib";

    private static readonly object InitLock = new();
    private static bool _initialized;
    private static IntPtr _nsProcessInfoClass;
    private static IntPtr _processInfoSel;
    private static IntPtr _thermalStateSel;
    private static IntPtr _lowPowerModeSel;

    internal static Func<int>? ThermalStateOverride { get; set; }
    internal static Func<int>? LowPowerModeOverride { get; set; }

    internal static int GetThermalState()
    {
        if (ThermalStateOverride is { } overrideReader)
            return overrideReader();

        if (!HostPlatformKey.IsIos || Application.platform != RuntimePlatform.IPhonePlayer)
            return -1;

        try
        {
            var processInfo = GetProcessInfo();
            if (processInfo == IntPtr.Zero || _thermalStateSel == IntPtr.Zero)
                return -1;

            var state = objc_msgSend_Int64(processInfo, _thermalStateSel);
            if (state < 0 || state > 3)
                return -1;
            return (int)state;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    internal static int GetLowPowerMode()
    {
        if (LowPowerModeOverride is { } overrideReader)
            return overrideReader();

        if (!HostPlatformKey.IsIos || Application.platform != RuntimePlatform.IPhonePlayer)
            return -1;

        try
        {
            var processInfo = GetProcessInfo();
            if (processInfo == IntPtr.Zero || _lowPowerModeSel == IntPtr.Zero)
                return -1;

            return objc_msgSend_Byte(processInfo, _lowPowerModeSel) != 0 ? 1 : 0;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static IntPtr GetProcessInfo()
    {
        EnsureSelectors();
        if (_nsProcessInfoClass == IntPtr.Zero || _processInfoSel == IntPtr.Zero)
            return IntPtr.Zero;
        return objc_msgSend_IntPtr(_nsProcessInfoClass, _processInfoSel);
    }

    private static void EnsureSelectors()
    {
        if (_initialized)
            return;
        lock (InitLock)
        {
            if (_initialized)
                return;
            _nsProcessInfoClass = objc_getClass("NSProcessInfo");
            _processInfoSel = sel_registerName("processInfo");
            _thermalStateSel = sel_registerName("thermalState");
            _lowPowerModeSel = sel_registerName("isLowPowerModeEnabled");
            _initialized = true;
        }
    }

    [DllImport(ObjCLib, EntryPoint = "objc_getClass")]
    private static extern IntPtr objc_getClass(string name);

    [DllImport(ObjCLib, EntryPoint = "sel_registerName")]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend_IntPtr(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern long objc_msgSend_Int64(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern byte objc_msgSend_Byte(IntPtr receiver, IntPtr selector);
}

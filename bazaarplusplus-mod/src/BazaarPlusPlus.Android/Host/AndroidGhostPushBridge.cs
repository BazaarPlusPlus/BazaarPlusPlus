#nullable enable
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BazaarPlusPlus.Android.Host;

internal enum GhostAndroidSessionKind
{
    Unavailable = 0,
    SignedOut = 1,
    SignedIn = 2,
}

internal readonly record struct GhostAndroidSessionSnapshot(
    GhostAndroidSessionKind Kind,
    string? AccountId = null,
    string? GameToken = null,
    string AuthProvider = "sdk",
    string? Platform = null,
    string? Flavor = null
);

internal sealed record GhostAndroidTap(
    string TapId,
    string Locator,
    string? AccountId,
    long ExpiresAtMs,
    long TappedAtMs
);

internal enum GhostAndroidTapPeekStatus
{
    Unavailable = 0,
    None = 1,
    Present = 2,
}

internal readonly record struct GhostAndroidTapPeek(
    GhostAndroidTapPeekStatus Status,
    GhostAndroidTap? Tap = null
);

internal interface IAndroidGhostPushBridge
{
    bool IsAvailable { get; }

    GhostPushUiState ReadUiState(string? currentAccountId);

    bool SetEnabled(bool enable, bool replace);

    bool SyncSession(GhostAndroidSessionSnapshot session);

    GhostAndroidTapPeek PeekTap();

    bool TryAckTap(string tapId);
}

/// <summary>
/// Non-blocking JNI v1 client to <c>com.bazaarplusplus.android.game.GhostPushBridge</c>.
/// The Android Java single-writer owns registration, renewal, revocation, credentials, cursor, and
/// notifications; managed code only forwards session/toggle intent and consumes tapped locators.
/// </summary>
internal sealed class AndroidGhostPushBridge : IAndroidGhostPushBridge
{
    private const string BridgeClassName = "com/bazaarplusplus/android/game/GhostPushBridge";
    private const int ExpectedApiVersion = 1;

    private const long ProbeRetryCooldownMs = 5_000L;

    private bool _permanentlyUnavailable;
    private long _nextProbeAtTickMs;
    private bool _available;
    private bool _loggedUnavailable;
    private IntPtr _apiVersionMethod;
    private IntPtr _isLoadedMethod;
    private IntPtr _uiStateMethod;
    private IntPtr _setEnabledModeMethod;
    private IntPtr _syncSessionJsonMethod;
    private IntPtr _peekTapJsonMethod;
    private IntPtr _ackTapMethod;
    private Il2CppStructArray<jvalue>? _noArgs;
    private Il2CppStructArray<jvalue>? _oneArg;

    public bool IsAvailable
    {
        get
        {
            EnsureProbed();
            return _available;
        }
    }

    public GhostPushUiState ReadUiState(string? currentAccountId)
    {
        if (!IsAvailable)
            return GhostPushUiState.Unavailable;
        var code = CallStaticIntWithString(
            _uiStateMethod,
            currentAccountId?.Trim() ?? string.Empty,
            fallback: 0
        );
        return MapUiStateCode(code);
    }

    public bool SetEnabled(bool enable, bool replace)
    {
        if (!IsAvailable)
            return false;
        var mode = !enable ? 0 : (replace ? 2 : 1);
        return CallStaticBoolWithInt(_setEnabledModeMethod, mode);
    }

    public bool SyncSession(GhostAndroidSessionSnapshot session)
    {
        if (!IsAvailable)
            return false;
        var json = SerializeSessionJson(session);
        return CallStaticBoolWithString(_syncSessionJsonMethod, json);
    }

    public GhostAndroidTapPeek PeekTap()
    {
        if (!IsAvailable)
            return new GhostAndroidTapPeek(GhostAndroidTapPeekStatus.Unavailable);
        if (
            !TryCallStaticBoolean(_isLoadedMethod, out var loaded)
            || !loaded
            || !TryCallStaticString(_peekTapJsonMethod, out var rawJson)
        )
        {
            return new GhostAndroidTapPeek(GhostAndroidTapPeekStatus.Unavailable);
        }
        if (string.IsNullOrWhiteSpace(rawJson))
            return new GhostAndroidTapPeek(GhostAndroidTapPeekStatus.None);
        var parsed = ParseTapJson(rawJson);
        return parsed == null
            ? new GhostAndroidTapPeek(GhostAndroidTapPeekStatus.None)
            : new GhostAndroidTapPeek(GhostAndroidTapPeekStatus.Present, parsed);
    }

    public bool TryAckTap(string tapId)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(tapId))
            return false;
        return CallStaticBoolWithString(_ackTapMethod, tapId.Trim());
    }

    internal static GhostPushUiState MapUiStateCode(int code) =>
        code switch
        {
            1 => GhostPushUiState.SignInRequired,
            2 => GhostPushUiState.Enabling,
            3 => GhostPushUiState.Disabling,
            4 => GhostPushUiState.ConflictOtherDevice,
            5 => GhostPushUiState.PermissionDenied,
            6 => GhostPushUiState.Enabled,
            7 => GhostPushUiState.Disabled,
            _ => GhostPushUiState.Unavailable,
        };

    internal static string SerializeSessionJson(GhostAndroidSessionSnapshot session)
    {
        var state = session.Kind switch
        {
            GhostAndroidSessionKind.SignedIn => "signed_in",
            GhostAndroidSessionKind.SignedOut => "signed_out",
            _ => "unavailable",
        };
        var obj = new JObject { ["state"] = state };
        if (session.Kind == GhostAndroidSessionKind.SignedIn)
        {
            obj["account_id"] = session.AccountId?.Trim() ?? string.Empty;
            obj["game_token"] = session.GameToken?.Trim() ?? string.Empty;
            obj["auth_provider"] = string.IsNullOrWhiteSpace(session.AuthProvider)
                ? "sdk"
                : session.AuthProvider.Trim();
            if (!string.IsNullOrWhiteSpace(session.Platform))
                obj["platform"] = session.Platform!.Trim();
            if (!string.IsNullOrWhiteSpace(session.Flavor))
                obj["flavor"] = session.Flavor!.Trim();
        }
        return obj.ToString(Formatting.None);
    }

    internal static GhostAndroidTap? ParseTapJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            var obj = JObject.Parse(json!);
            var tapId = ReadNonEmptyString(obj, "tap_id");
            var locator = ReadNonEmptyString(obj, "id");
            if (
                string.IsNullOrEmpty(tapId)
                || string.IsNullOrEmpty(locator)
                || !GhostBattleSyncService.IsValidLocator(locator)
            )
                return null;
            return new GhostAndroidTap(
                tapId!,
                locator!,
                ReadNonEmptyString(obj, "account_id"),
                ReadSafeLong(obj["expires_at_ms"]),
                ReadSafeLong(obj["tapped_at_ms"])
            );
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadNonEmptyString(JObject obj, string property)
    {
        var token = obj[property];
        if (token == null || token.Type != JTokenType.String)
            return null;
        var val = token.Value<string>()?.Trim();
        return string.IsNullOrEmpty(val) ? null : val;
    }

    private static long ReadSafeLong(JToken? token) =>
        token is { Type: JTokenType.Integer } ? token.Value<long>() : 0L;

    private void EnsureProbed()
    {
        if (_available || _permanentlyUnavailable)
            return;
        var nowTick = Environment.TickCount64;
        if (nowTick < _nextProbeAtTickMs)
            return;
        _nextProbeAtTickMs = nowTick + ProbeRetryCooldownMs;

        var bridge = IntPtr.Zero;
        try
        {
            bridge = AndroidJNISafe.FindClass(BridgeClassName);
            if (bridge == IntPtr.Zero)
            {
                MarkUnavailable("class_not_found");
                return;
            }

            _apiVersionMethod = AndroidJNISafe.GetStaticMethodID(bridge, "apiVersion", "()I");
            _isLoadedMethod = AndroidJNISafe.GetStaticMethodID(bridge, "isLoaded", "()Z");
            _uiStateMethod = AndroidJNISafe.GetStaticMethodID(
                bridge,
                "uiState",
                "(Ljava/lang/String;)I"
            );
            _setEnabledModeMethod = AndroidJNISafe.GetStaticMethodID(
                bridge,
                "setEnabledMode",
                "(I)Z"
            );
            _syncSessionJsonMethod = AndroidJNISafe.GetStaticMethodID(
                bridge,
                "syncSessionJson",
                "(Ljava/lang/String;)Z"
            );
            _peekTapJsonMethod = AndroidJNISafe.GetStaticMethodID(
                bridge,
                "peekTapJson",
                "()Ljava/lang/String;"
            );
            _ackTapMethod = AndroidJNISafe.GetStaticMethodID(
                bridge,
                "ackTap",
                "(Ljava/lang/String;)Z"
            );

            if (
                _apiVersionMethod == IntPtr.Zero
                || _isLoadedMethod == IntPtr.Zero
                || _uiStateMethod == IntPtr.Zero
                || _setEnabledModeMethod == IntPtr.Zero
                || _syncSessionJsonMethod == IntPtr.Zero
                || _peekTapJsonMethod == IntPtr.Zero
                || _ackTapMethod == IntPtr.Zero
            )
            {
                MarkUnavailable("method_missing");
                return;
            }

            _noArgs ??= new Il2CppStructArray<jvalue>(0L);
            var version = AndroidJNISafe.CallStaticIntMethod(bridge, _apiVersionMethod, _noArgs);
            if (version != ExpectedApiVersion)
            {
                _permanentlyUnavailable = true;
                MarkUnavailable("version_mismatch");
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

    private int CallStaticIntWithString(IntPtr method, string argument, int fallback)
    {
        var bridge = IntPtr.Zero;
        var jstr = IntPtr.Zero;
        try
        {
            bridge = AndroidJNISafe.FindClass(BridgeClassName);
            if (bridge == IntPtr.Zero)
                return fallback;
            jstr = AndroidJNISafe.NewString(argument);
            if (jstr == IntPtr.Zero)
                return fallback;
            _oneArg ??= new Il2CppStructArray<jvalue>(1L);
            _oneArg[0] = new jvalue { l = jstr };
            return AndroidJNISafe.CallStaticIntMethod(bridge, method, _oneArg);
        }
        catch (Exception)
        {
            return fallback;
        }
        finally
        {
            if (jstr != IntPtr.Zero)
                AndroidJNISafe.DeleteLocalRef(jstr);
            if (bridge != IntPtr.Zero)
                AndroidJNISafe.DeleteLocalRef(bridge);
        }
    }

    private bool CallStaticBoolWithInt(IntPtr method, int argument)
    {
        var bridge = IntPtr.Zero;
        try
        {
            bridge = AndroidJNISafe.FindClass(BridgeClassName);
            if (bridge == IntPtr.Zero)
                return false;
            _oneArg ??= new Il2CppStructArray<jvalue>(1L);
            _oneArg[0] = new jvalue { i = argument };
            return AndroidJNISafe.CallStaticBooleanMethod(bridge, method, _oneArg);
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (bridge != IntPtr.Zero)
                AndroidJNISafe.DeleteLocalRef(bridge);
        }
    }

    private bool TryCallStaticBoolean(IntPtr method, out bool result)
    {
        result = false;
        var bridge = IntPtr.Zero;
        try
        {
            bridge = AndroidJNISafe.FindClass(BridgeClassName);
            if (bridge == IntPtr.Zero)
                return false;
            _noArgs ??= new Il2CppStructArray<jvalue>(0L);
            result = AndroidJNISafe.CallStaticBooleanMethod(bridge, method, _noArgs);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (bridge != IntPtr.Zero)
                AndroidJNISafe.DeleteLocalRef(bridge);
        }
    }

    private bool TryCallStaticString(IntPtr method, out string? result)
    {
        result = null;
        var bridge = IntPtr.Zero;
        try
        {
            bridge = AndroidJNISafe.FindClass(BridgeClassName);
            if (bridge == IntPtr.Zero)
                return false;
            _noArgs ??= new Il2CppStructArray<jvalue>(0L);
            result = AndroidJNISafe.CallStaticStringMethod(bridge, method, _noArgs);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (bridge != IntPtr.Zero)
                AndroidJNISafe.DeleteLocalRef(bridge);
        }
    }

    private bool CallStaticBoolWithString(IntPtr method, string argument)
    {
        var bridge = IntPtr.Zero;
        var jstr = IntPtr.Zero;
        try
        {
            bridge = AndroidJNISafe.FindClass(BridgeClassName);
            if (bridge == IntPtr.Zero)
                return false;
            jstr = AndroidJNISafe.NewString(argument);
            if (jstr == IntPtr.Zero)
                return false;
            _oneArg ??= new Il2CppStructArray<jvalue>(1L);
            _oneArg[0] = new jvalue { l = jstr };
            return AndroidJNISafe.CallStaticBooleanMethod(bridge, method, _oneArg);
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (jstr != IntPtr.Zero)
                AndroidJNISafe.DeleteLocalRef(jstr);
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
            new BppLogEvent(BppLogFeatureScope.Android, "android.ghost_push.bridge_unavailable"),
            ("reason", reason)
        );
    }
}

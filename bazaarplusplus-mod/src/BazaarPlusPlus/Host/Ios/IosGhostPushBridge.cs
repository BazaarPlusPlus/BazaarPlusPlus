#nullable enable
using System.Runtime.InteropServices;
using System.Text;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BazaarPlusPlus.Host.Ios;

internal sealed class IosGhostPushBridge : IGhostPushPlatformBridge
{
    private const int TokenBufferBytes = 512;
    private const int LocatorBufferBytes = 128;
    private const int CredentialsBufferBytes = 4096;

    // Cache on main-thread construction so IsAvailable never reads Application.platform off-thread.
    private readonly bool _isIosPlayer;
    private bool _nativeUnavailable;
    private bool _loggedUnavailable;
    private bool _credentialsCacheLoaded;
    private GhostPushStoredCredentials? _cachedCredentials;

    public IosGhostPushBridge()
    {
        _isIosPlayer =
            HostPlatformKey.IsIos && Application.platform == RuntimePlatform.IPhonePlayer;
    }

    public bool IsAvailable
    {
        get
        {
            if (_nativeUnavailable || !_isIosPlayer)
                return false;
            return InvokeNative(() => bpp_ios_push_is_available() != 0, defaultValue: false);
        }
    }

    public GhostPushPermissionState GetPermissionState()
    {
        if (!IsAvailable)
            return GhostPushPermissionState.Unknown;
        var raw = InvokeNative(bpp_ios_push_get_permission_state, defaultValue: 0);
        return raw switch
        {
            1 => GhostPushPermissionState.Denied,
            2 => GhostPushPermissionState.Authorized,
            _ => GhostPushPermissionState.Unknown,
        };
    }

    public void RequestPermissionAndRegister()
    {
        if (!IsAvailable)
            return;
        InvokeNative(
            () =>
            {
                bpp_ios_push_request_permission();
                return true;
            },
            defaultValue: false
        );
    }

    public string? TryGetApnsTokenHex()
    {
        if (!IsAvailable)
            return null;
        return ReadUtf8Buffer(TokenBufferBytes, bpp_ios_push_copy_device_token);
    }

    public string? TryDequeuePendingLocator()
    {
        if (!IsAvailable)
            return null;
        return ReadUtf8Buffer(LocatorBufferBytes, bpp_ios_push_dequeue_locator);
    }

    public GhostPushStoredCredentials? LoadStoredCredentials()
    {
        if (!IsAvailable)
            return null;
        if (_credentialsCacheLoaded)
            return _cachedCredentials;
        var json = ReadUtf8Buffer(CredentialsBufferBytes, bpp_ios_push_load_credentials);
        if (string.IsNullOrWhiteSpace(json))
        {
            _cachedCredentials = null;
            _credentialsCacheLoaded = true;
            return null;
        }
        try
        {
            var obj = JObject.Parse(json!);
            var installationId = obj.Value<string>("installation_id");
            var generation = obj.Value<string>("generation");
            var revokeSecret = obj.Value<string>("revoke_secret");
            var accountId = obj.Value<string>("account_id");
            var tokenHash = obj.Value<string>("apns_token_hash");
            var expiresAtMs = obj.Value<long?>("expires_at_ms");
            var version = obj.Value<int?>("registration_version");
            if (
                string.IsNullOrWhiteSpace(installationId)
                || string.IsNullOrWhiteSpace(generation)
                || string.IsNullOrWhiteSpace(revokeSecret)
                || string.IsNullOrWhiteSpace(accountId)
                || string.IsNullOrWhiteSpace(tokenHash)
                || !expiresAtMs.HasValue
                || !version.HasValue
            )
            {
                _cachedCredentials = null;
                _credentialsCacheLoaded = true;
                return null;
            }
            _cachedCredentials = new GhostPushStoredCredentials(
                installationId!,
                generation!,
                revokeSecret!,
                accountId!,
                tokenHash!,
                expiresAtMs.Value,
                version.Value
            );
            _credentialsCacheLoaded = true;
            return _cachedCredentials;
        }
        catch
        {
            _cachedCredentials = null;
            _credentialsCacheLoaded = true;
            return null;
        }
    }

    public bool SaveStoredCredentials(GhostPushStoredCredentials credentials)
    {
        if (!IsAvailable || credentials == null)
            return false;
        var json = new JObject
        {
            ["installation_id"] = credentials.InstallationId,
            ["generation"] = credentials.Generation,
            ["revoke_secret"] = credentials.RevokeSecret,
            ["account_id"] = credentials.AccountId,
            ["apns_token_hash"] = credentials.ApnsTokenHash,
            ["expires_at_ms"] = credentials.ExpiresAtMs,
            ["registration_version"] = credentials.RegistrationVersion,
        }.ToString(Formatting.None);
        var bytes = Encoding.UTF8.GetBytes(json);
        var saved = InvokeNative(
            () => bpp_ios_push_save_credentials(bytes, bytes.Length) != 0,
            defaultValue: false
        );
        if (saved)
        {
            _cachedCredentials = credentials;
            _credentialsCacheLoaded = true;
        }
        return saved;
    }

    public bool ClearStoredCredentials()
    {
        if (!IsAvailable)
            return false;
        var cleared = InvokeNative(
            () => bpp_ios_push_clear_credentials() != 0,
            defaultValue: false
        );
        if (cleared)
        {
            _cachedCredentials = null;
            _credentialsCacheLoaded = true;
        }
        return cleared;
    }

    private string? ReadUtf8Buffer(int capacity, Func<byte[], int, int> reader)
    {
        var buffer = new byte[capacity];
        var written = InvokeNative(() => reader(buffer, buffer.Length), defaultValue: 0);
        if (written <= 0 || written > buffer.Length)
            return null;
        var text = Encoding.UTF8.GetString(buffer, 0, written).Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private T InvokeNative<T>(Func<T> call, T defaultValue)
    {
        try
        {
            return call();
        }
        catch (EntryPointNotFoundException)
        {
            MarkUnavailable();
            return defaultValue;
        }
        catch (DllNotFoundException)
        {
            MarkUnavailable();
            return defaultValue;
        }
        catch (Exception)
        {
            return defaultValue;
        }
    }

    private void MarkUnavailable()
    {
        _nativeUnavailable = true;
        if (_loggedUnavailable)
            return;
        _loggedUnavailable = true;
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.HistoryPanel,
                "history_panel.ghost_push.ios_unavailable"
            )
        );
    }

    [DllImport("__Internal", EntryPoint = "bpp_ios_push_is_available")]
    private static extern int bpp_ios_push_is_available();

    [DllImport("__Internal", EntryPoint = "bpp_ios_push_get_permission_state")]
    private static extern int bpp_ios_push_get_permission_state();

    [DllImport("__Internal", EntryPoint = "bpp_ios_push_request_permission")]
    private static extern void bpp_ios_push_request_permission();

    [DllImport("__Internal", EntryPoint = "bpp_ios_push_copy_device_token")]
    private static extern int bpp_ios_push_copy_device_token([Out] byte[] buffer, int capacity);

    [DllImport("__Internal", EntryPoint = "bpp_ios_push_dequeue_locator")]
    private static extern int bpp_ios_push_dequeue_locator([Out] byte[] buffer, int capacity);

    [DllImport("__Internal", EntryPoint = "bpp_ios_push_load_credentials")]
    private static extern int bpp_ios_push_load_credentials([Out] byte[] buffer, int capacity);

    [DllImport("__Internal", EntryPoint = "bpp_ios_push_save_credentials")]
    private static extern int bpp_ios_push_save_credentials(byte[] utf8Bytes, int length);

    [DllImport("__Internal", EntryPoint = "bpp_ios_push_clear_credentials")]
    private static extern int bpp_ios_push_clear_credentials();
}

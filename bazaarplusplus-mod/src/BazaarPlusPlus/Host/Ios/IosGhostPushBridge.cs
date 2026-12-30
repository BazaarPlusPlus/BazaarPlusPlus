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
    private readonly byte[] _token = new byte[TokenBufferBytes];
    private readonly byte[] _locator = new byte[LocatorBufferBytes];
    private readonly byte[] _credentials = new byte[CredentialsBufferBytes];
    private readonly IosPushCredentialCache _cache = new();
    private string? _tokenText;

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
            try
            {
                return bpp_ios_push_is_available() != 0;
            }
            catch (Exception ex)
            {
                HandleNativeError(ex);
                return false;
            }
        }
    }

    public GhostPushPermissionState GetPermissionState()
    {
        if (!IsAvailable)
            return GhostPushPermissionState.Unknown;
        int raw;
        try
        {
            raw = bpp_ios_push_get_permission_state();
        }
        catch (Exception ex)
        {
            HandleNativeError(ex);
            return GhostPushPermissionState.Unknown;
        }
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
        try
        {
            bpp_ios_push_request_permission();
        }
        catch (Exception ex)
        {
            HandleNativeError(ex);
        }
    }

    public string? TryGetApnsTokenHex()
    {
        if (!IsAvailable)
            return null;
        try
        {
            var written = bpp_ios_push_copy_device_token(_token, _token.Length);
            if (written <= 0 || written > _token.Length)
                return null;
            // The APNs token is ASCII hex. Reuse its string on unchanged polls.
            if (_tokenText?.Length == written)
            {
                var i = 0;
                while (i < written && _tokenText[i] == _token[i])
                    i++;
                if (i == written)
                    return _tokenText;
            }
            return _tokenText = Encoding.UTF8.GetString(_token, 0, written).Trim();
        }
        catch (Exception ex)
        {
            HandleNativeError(ex);
            return null;
        }
    }

    public string? TryDequeuePendingLocator()
    {
        if (!IsAvailable)
            return null;
        try
        {
            var written = bpp_ios_push_dequeue_locator(_locator, _locator.Length);
            return written > 0 && written <= _locator.Length
                ? Encoding.UTF8.GetString(_locator, 0, written).Trim()
                : null;
        }
        catch (Exception ex)
        {
            HandleNativeError(ex);
            return null;
        }
    }

    public GhostPushStoredCredentials? LoadStoredCredentials()
    {
        if (!IsAvailable)
            return null;
        if (_cache.Loaded)
            return _cache.Value;
        try
        {
            var written = bpp_ios_push_load_credentials(_credentials, _credentials.Length);
            return _cache.ApplyRead(_credentials, written);
        }
        catch (Exception ex)
        {
            HandleNativeError(ex);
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
        try
        {
            if (bpp_ios_push_save_credentials(bytes, bytes.Length) == 0)
                return false;
            _cache.Store(credentials);
            return true;
        }
        catch (Exception ex)
        {
            HandleNativeError(ex);
            return false;
        }
    }

    public bool ClearStoredCredentials()
    {
        if (!IsAvailable)
            return false;
        try
        {
            if (bpp_ios_push_clear_credentials() == 0)
                return false;
            _cache.Store(null);
            return true;
        }
        catch (Exception ex)
        {
            HandleNativeError(ex);
            return false;
        }
    }

    private void HandleNativeError(Exception ex)
    {
        if (ex is not (EntryPointNotFoundException or DllNotFoundException))
            return;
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

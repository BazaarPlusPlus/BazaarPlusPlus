#nullable enable
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.ModApi.Http;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Host.Desktop;

internal enum DesktopGhostSessionKind
{
    Unavailable = 0,
    SignedOut = 1,
    SignedIn = 2,
}

internal readonly record struct DesktopGhostSessionSnapshot(
    DesktopGhostSessionKind Kind,
    string? AccountId = null,
    string? GameToken = null,
    string AuthProvider = "sdk",
    string? Platform = null,
    string? Flavor = null,
    bool UploadEligible = false,
    string? GamePath = null,
    string? Locale = null
);

internal sealed record DesktopGhostTap(
    string TapId,
    string Locator,
    string? AccountId,
    long ExpiresAtMs,
    long TappedAtMs
);

internal enum DesktopGhostTapPeekStatus
{
    Unavailable = 0,
    None = 1,
    Present = 2,
}

internal readonly record struct DesktopGhostTapPeek(
    DesktopGhostTapPeekStatus Status,
    DesktopGhostTap? Tap = null
);

internal readonly record struct DesktopBridgeSyncOutcome(
    bool Accepted,
    bool OfflineDisablePersisted
);

internal interface IDesktopGhostPushBridge : IDisposable
{
    bool IsAvailable { get; }

    GhostPushUiState ReadUiState(string? currentAccountId);

    DesktopGhostTapPeek PeekTap();

    Task<bool> HasTapFileHintAsync(CancellationToken ct);

    Task<GhostTapCommitValidity> VerifyTapStillCurrentAsync(
        string expectedTapId,
        CancellationToken ct
    );

    Task<DesktopBridgeSyncOutcome> SyncSessionAsync(
        DesktopGhostSessionSnapshot session,
        CancellationToken ct
    );

    Task<bool> SetEnabledAsync(bool enable, bool replace, string? accountId, CancellationToken ct);

    Task<bool> TryAckTapAsync(string tapId, CancellationToken ct);
}

internal sealed class DesktopGhostPushBridge : IDesktopGhostPushBridge
{
    private const string InstallerStateDirectoryName = "BazaarPlusPlusInstaller";
    private const string GhostPushDirectoryName = "ghost-push";
    private const string BridgeFileName = "bridge.json";
    private const string TapFileName = "tap.json";
    private const string UiStateHintFileName = "ui-state.json";
    private const string LegacyDisableMarkerFileName = "disable.pending";
    private const string DisableMarkerPrefix = "disable-";
    private const string DisableMarkerSuffix = ".pending";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMilliseconds(1500);

    private readonly string _ghostPushDirectory;
    private readonly string _bridgeFilePath;
    private readonly string _tapFilePath;
    private readonly string _uiStateHintPath;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly object _stateLock = new();
    private readonly HashSet<string> _offlineOptedOutAccounts = new(StringComparer.Ordinal);

    private CachedEndpoint? _cachedEndpoint;
    private bool _isAvailable;
    private bool _hasProbedOfflineState;
    private GhostPushUiState _cachedUiState = GhostPushUiState.Unavailable;
    private string? _cachedAccountId;
    private DesktopGhostTap? _latestTap;
    private long _mutationVersion;
    private bool _disposed;

    public DesktopGhostPushBridge(string? ghostPushDirectory = null, HttpClient? httpClient = null)
    {
        _ghostPushDirectory = string.IsNullOrWhiteSpace(ghostPushDirectory)
            ? ResolveDefaultGhostPushDirectory()
            : ghostPushDirectory!;
        _bridgeFilePath = Path.Combine(_ghostPushDirectory, BridgeFileName);
        _tapFilePath = Path.Combine(_ghostPushDirectory, TapFileName);
        _uiStateHintPath = Path.Combine(_ghostPushDirectory, UiStateHintFileName);
        if (httpClient != null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = BppHttpClientFactory.Create(
                productVersion: BppPluginVersion.Current,
                platformKey: HostPlatformKey.Current,
                userAgentSuffix: "GhostPushBridge",
                timeout: RequestTimeout,
                handler: new HttpClientHandler { UseProxy = false }
            );
            _ownsHttpClient = true;
        }
    }

    public bool IsAvailable
    {
        get
        {
            lock (_stateLock)
                return !_disposed && _isAvailable;
        }
    }

    public GhostPushUiState ReadUiState(string? currentAccountId)
    {
        lock (_stateLock)
        {
            if (_disposed)
                return GhostPushUiState.Unavailable;
            var trimmedCurrent = currentAccountId?.Trim();
            if (!_isAvailable)
            {
                if (!_hasProbedOfflineState)
                    return GhostPushUiState.Unavailable;
                if (string.IsNullOrEmpty(trimmedCurrent))
                    return GhostPushUiState.SignInRequired;
                return _offlineOptedOutAccounts.Contains(trimmedCurrent!)
                    ? GhostPushUiState.TrayOfflineDisabled
                    : GhostPushUiState.TrayOfflineEnabled;
            }
            if (
                !string.IsNullOrEmpty(trimmedCurrent)
                && !string.IsNullOrEmpty(_cachedAccountId)
                && !string.Equals(trimmedCurrent, _cachedAccountId, StringComparison.Ordinal)
                && _cachedUiState
                    is GhostPushUiState.Enabled
                        or GhostPushUiState.Enabling
                        or GhostPushUiState.Disabling
                        or GhostPushUiState.ConflictOtherDevice
                        or GhostPushUiState.PermissionDenied
            )
            {
                return GhostPushUiState.Disabled;
            }
            return _cachedUiState;
        }
    }

    public DesktopGhostTapPeek PeekTap()
    {
        lock (_stateLock)
        {
            if (_disposed || !_isAvailable)
                return new DesktopGhostTapPeek(DesktopGhostTapPeekStatus.Unavailable);
            return _latestTap == null
                ? new DesktopGhostTapPeek(DesktopGhostTapPeekStatus.None)
                : new DesktopGhostTapPeek(DesktopGhostTapPeekStatus.Present, _latestTap);
        }
    }

    public Task<bool> HasTapFileHintAsync(CancellationToken ct) =>
        Task.Run(
            () =>
            {
                if (_disposed || ct.IsCancellationRequested)
                    return false;
                try
                {
                    return File.Exists(_tapFilePath);
                }
                catch
                {
                    return false;
                }
            },
            ct
        );

    public async Task<GhostTapCommitValidity> VerifyTapStillCurrentAsync(
        string expectedTapId,
        CancellationToken ct
    )
    {
        if (_disposed || string.IsNullOrWhiteSpace(expectedTapId))
            return GhostTapCommitValidity.Invalidated;

        var trimmedExpected = expectedTapId.Trim();
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var responseJson = await PostBridgeJsonWithRetryAsync(
                    "/v1/ghost-push/peek-tap",
                    "{}",
                    ct
                )
                .ConfigureAwait(false);

            if (responseJson != null && TryParsePeekTapResponse(responseJson, out var liveTap))
            {
                lock (_stateLock)
                {
                    _isAvailable = true;
                    _latestTap = liveTap;
                }
                return
                    liveTap != null
                    && string.Equals(liveTap.TapId, trimmedExpected, StringComparison.Ordinal)
                    ? GhostTapCommitValidity.Valid
                    : GhostTapCommitValidity.Invalidated;
            }

            MarkOffline();
            return await Task.Run(() => VerifyOfflineTapFileValidity(trimmedExpected), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task<DesktopBridgeSyncOutcome> SyncSessionAsync(
        DesktopGhostSessionSnapshot session,
        CancellationToken ct
    )
    {
        if (_disposed)
            return new DesktopBridgeSyncOutcome(false, false);

        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            long versionBefore;
            lock (_stateLock)
                versionBefore = _mutationVersion;

            var bodyJson = SerializeSessionJson(session);
            var responseJson = await PostBridgeJsonWithRetryAsync(
                    "/v1/ghost-push/session",
                    bodyJson,
                    ct
                )
                .ConfigureAwait(false);

            if (responseJson != null && TryParseSessionResponse(responseJson, out var parsed))
            {
                lock (_stateLock)
                {
                    _isAvailable = true;
                    _hasProbedOfflineState = true;
                    if (_mutationVersion == versionBefore)
                    {
                        _cachedUiState = MapUiStateCode(parsed.UiState);
                        _cachedAccountId =
                            session.Kind == DesktopGhostSessionKind.SignedIn
                                ? session.AccountId?.Trim()
                                : null;
                        _latestTap = parsed.Tap;
                    }
                }
                if (!parsed.Accepted && session.Kind == DesktopGhostSessionKind.SignedOut)
                {
                    var persisted = await Task.Run(
                            () => TryWriteOfflineDisableMarker(optOutAccountId: null),
                            ct
                        )
                        .ConfigureAwait(false);
                    return new DesktopBridgeSyncOutcome(false, persisted);
                }
                return new DesktopBridgeSyncOutcome(parsed.Accepted, false);
            }

            MarkOffline();
            await Task.Run(RefreshOfflineOptOutCacheFromDisk, ct).ConfigureAwait(false);
            if (session.Kind == DesktopGhostSessionKind.SignedOut)
            {
                var persisted = await Task.Run(
                        () => TryWriteOfflineDisableMarker(optOutAccountId: null),
                        ct
                    )
                    .ConfigureAwait(false);
                return new DesktopBridgeSyncOutcome(false, persisted);
            }
            return new DesktopBridgeSyncOutcome(false, false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task<bool> SetEnabledAsync(
        bool enable,
        bool replace,
        string? accountId,
        CancellationToken ct
    )
    {
        if (_disposed)
            return false;

        var trimmedAccount = accountId?.Trim();
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
            {
                _mutationVersion++;
                if (!enable)
                    _latestTap = null;
            }

            var reqObj = new JObject { ["enable"] = enable, ["replace"] = replace };
            if (!string.IsNullOrEmpty(trimmedAccount))
                reqObj["account_id"] = trimmedAccount;
            var body = reqObj.ToString(Formatting.None);
            var responseJson = await PostBridgeJsonWithRetryAsync("/v1/ghost-push/toggle", body, ct)
                .ConfigureAwait(false);

            if (
                responseJson != null
                && TryParseToggleResponse(responseJson, out var accepted, out var uiState)
            )
            {
                lock (_stateLock)
                {
                    _isAvailable = true;
                    _hasProbedOfflineState = true;
                    if (accepted)
                    {
                        _cachedUiState = MapUiStateCode(uiState);
                        if (!string.IsNullOrEmpty(trimmedAccount))
                        {
                            _cachedAccountId = trimmedAccount;
                            if (enable)
                                _offlineOptedOutAccounts.Remove(trimmedAccount!);
                            else
                                _offlineOptedOutAccounts.Add(trimmedAccount!);
                        }
                    }
                    if (!enable)
                        _latestTap = null;
                }
                if (accepted)
                    return true;
                if (enable)
                    return false;
            }
            else
            {
                MarkOffline();
            }

            if (!enable)
            {
                return await Task.Run(
                        () =>
                        {
                            var written = TryWriteOfflineDisableMarker(trimmedAccount);
                            RefreshOfflineOptOutCacheFromDisk();
                            return written;
                        },
                        ct
                    )
                    .ConfigureAwait(false);
            }
            return false;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task<bool> TryAckTapAsync(string tapId, CancellationToken ct)
    {
        if (_disposed || string.IsNullOrWhiteSpace(tapId))
            return false;

        var trimmed = tapId.Trim();
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var body = new JObject { ["tap_id"] = trimmed }.ToString(Formatting.None);
            var responseJson = await PostBridgeJsonWithRetryAsync(
                    "/v1/ghost-push/ack-tap",
                    body,
                    ct
                )
                .ConfigureAwait(false);
            if (responseJson == null || !TryParseAckResponse(responseJson, out var acked))
            {
                MarkOffline();
                return false;
            }
            if (acked)
            {
                lock (_stateLock)
                {
                    if (
                        _latestTap != null
                        && string.Equals(_latestTap.TapId, trimmed, StringComparison.Ordinal)
                    )
                    {
                        _latestTap = null;
                    }
                }
            }
            return acked;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            _isAvailable = false;
            _latestTap = null;
        }
        if (_ownsHttpClient)
            _httpClient.Dispose();
        _ioGate.Dispose();
    }

    internal static string ResolveDefaultGhostPushDirectory()
    {
        string baseDir;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var home = Environment.GetEnvironmentVariable("HOME");
            if (string.IsNullOrWhiteSpace(home))
                home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            baseDir = string.IsNullOrWhiteSpace(home)
                ? Path.GetTempPath()
                : Path.Combine(home, "Library", "Application Support");
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
                baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
                baseDir = Path.GetTempPath();
        }
        else
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
            {
                baseDir = xdg!;
            }
            else
            {
                var home = Environment.GetEnvironmentVariable("HOME");
                if (string.IsNullOrWhiteSpace(home))
                    home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                baseDir = string.IsNullOrWhiteSpace(home)
                    ? Path.GetTempPath()
                    : Path.Combine(home, ".config");
            }
        }
        return Path.Combine(baseDir, InstallerStateDirectoryName, GhostPushDirectoryName);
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

    internal static string SerializeSessionJson(DesktopGhostSessionSnapshot session)
    {
        var kind = session.Kind switch
        {
            DesktopGhostSessionKind.SignedIn => "signed_in",
            DesktopGhostSessionKind.SignedOut => "signed_out",
            _ => "unavailable",
        };
        var obj = new JObject { ["kind"] = kind, ["upload_eligible"] = session.UploadEligible };
        if (!string.IsNullOrWhiteSpace(session.GamePath))
            obj["game_path"] = session.GamePath!.Trim();
        if (!string.IsNullOrWhiteSpace(session.Locale))
            obj["locale"] = session.Locale!.Trim();
        if (session.Kind == DesktopGhostSessionKind.SignedIn)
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

    private void MarkOffline()
    {
        lock (_stateLock)
        {
            _isAvailable = false;
            _cachedUiState = GhostPushUiState.Unavailable;
        }
    }

    private void RefreshOfflineOptOutCacheFromDisk()
    {
        var optedOut = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(_uiStateHintPath))
            {
                var rawHint = ReadSmallUtf8File(_uiStateHintPath);
                if (rawHint != null)
                {
                    var hintObj = JObject.Parse(rawHint);
                    if (hintObj["opt_out_accounts"] is JArray arr)
                    {
                        foreach (var item in arr)
                        {
                            var acct =
                                item.Type == JTokenType.String
                                    ? item.Value<string>()?.Trim()
                                    : null;
                            if (!string.IsNullOrEmpty(acct))
                                optedOut.Add(acct!);
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
            // A malformed tray hint must not hide pending account opt-outs.
        }

        try
        {
            if (Directory.Exists(_ghostPushDirectory))
            {
                foreach (var path in Directory.EnumerateFiles(_ghostPushDirectory))
                {
                    var name = Path.GetFileName(path);
                    var isMarker =
                        string.Equals(name, LegacyDisableMarkerFileName, StringComparison.Ordinal)
                        || (
                            name.StartsWith(DisableMarkerPrefix, StringComparison.Ordinal)
                            && name.EndsWith(DisableMarkerSuffix, StringComparison.Ordinal)
                        );
                    if (!isMarker)
                        continue;
                    var rawMarker = ReadSmallUtf8File(path);
                    if (string.IsNullOrWhiteSpace(rawMarker))
                        continue;
                    try
                    {
                        var markerObj = JObject.Parse(rawMarker);
                        var acct = ReadNonEmptyString(markerObj, "opt_out_account_id");
                        if (!string.IsNullOrEmpty(acct))
                            optedOut.Add(acct!);
                    }
                    catch { }
                }
            }
        }
        catch { }

        lock (_stateLock)
        {
            _offlineOptedOutAccounts.Clear();
            foreach (var acct in optedOut)
                _offlineOptedOutAccounts.Add(acct);
            _hasProbedOfflineState = true;
        }
    }

    private GhostTapCommitValidity VerifyOfflineTapFileValidity(string expectedTapId)
    {
        try
        {
            if (!File.Exists(_tapFilePath))
                return GhostTapCommitValidity.Invalidated;

            var rawTap = ReadSmallUtf8File(_tapFilePath);
            if (string.IsNullOrWhiteSpace(rawTap))
                return GhostTapCommitValidity.Invalidated;

            var tapObj = JObject.Parse(rawTap);
            var diskTap = ParseTapObject(tapObj);
            if (
                diskTap == null
                || !string.Equals(diskTap.TapId, expectedTapId, StringComparison.Ordinal)
            )
            {
                lock (_stateLock)
                    _latestTap = diskTap;
                return GhostTapCommitValidity.Invalidated;
            }

            if (Directory.Exists(_ghostPushDirectory))
            {
                foreach (var path in Directory.EnumerateFiles(_ghostPushDirectory))
                {
                    var name = Path.GetFileName(path);
                    var isMarker =
                        string.Equals(name, LegacyDisableMarkerFileName, StringComparison.Ordinal)
                        || (
                            name.StartsWith(DisableMarkerPrefix, StringComparison.Ordinal)
                            && name.EndsWith(DisableMarkerSuffix, StringComparison.Ordinal)
                        );
                    if (!isMarker)
                        continue;

                    var rawMarker = ReadSmallUtf8File(path);
                    if (string.IsNullOrWhiteSpace(rawMarker))
                        return GhostTapCommitValidity.Invalidated;

                    string? optOutAccount;
                    try
                    {
                        var markerObj = JObject.Parse(rawMarker);
                        optOutAccount = ReadNonEmptyString(markerObj, "opt_out_account_id");
                    }
                    catch
                    {
                        // Legacy non-JSON marker or unreadable payload fails closed as global sign-out.
                        return GhostTapCommitValidity.Invalidated;
                    }

                    // Global sign-out marker (no `opt_out_account_id`) or opt-out matching the tap's
                    // own account invalidates the tap; a late opt-out for a DIFFERENT account does not.
                    if (
                        string.IsNullOrEmpty(optOutAccount)
                        || string.IsNullOrEmpty(diskTap.AccountId)
                        || string.Equals(optOutAccount, diskTap.AccountId, StringComparison.Ordinal)
                    )
                    {
                        return GhostTapCommitValidity.Invalidated;
                    }
                }
            }
            return GhostTapCommitValidity.TransientlyUnavailable;
        }
        catch
        {
            return GhostTapCommitValidity.TransientlyUnavailable;
        }
    }

    private static string? ReadSmallUtf8File(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > 65_536)
                return null;
            using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> PostBridgeJsonWithRetryAsync(
        string route,
        string bodyJson,
        CancellationToken ct
    )
    {
        var endpoint = await Task.Run(() => ReadBridgeEndpoint(forceReload: false), ct)
            .ConfigureAwait(false);
        if (endpoint == null)
            return null;

        var first = await TryPostOnceAsync(endpoint, route, bodyJson, ct).ConfigureAwait(false);
        if (first.ResponseJson != null)
            return first.ResponseJson;

        var reloaded = await Task.Run(() => ReadBridgeEndpoint(forceReload: true), ct)
            .ConfigureAwait(false);
        if (
            reloaded == null
            || (
                reloaded.Port == endpoint.Port
                && string.Equals(reloaded.Token, endpoint.Token, StringComparison.Ordinal)
                && !first.Unauthorized
            )
        )
        {
            return null;
        }
        var second = await TryPostOnceAsync(reloaded, route, bodyJson, ct).ConfigureAwait(false);
        return second.ResponseJson;
    }

    private async Task<(string? ResponseJson, bool Unauthorized)> TryPostOnceAsync(
        CachedEndpoint endpoint,
        string route,
        string bodyJson,
        CancellationToken ct
    )
    {
        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Post,
                $"http://127.0.0.1:{endpoint.Port}{route}"
            );
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + endpoint.Token);
            req.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
            using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                return (null, true);
            if (!resp.IsSuccessStatusCode)
                return (null, false);
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return (text, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (null, false);
        }
    }

    private CachedEndpoint? ReadBridgeEndpoint(bool forceReload)
    {
        try
        {
            var info = new FileInfo(_bridgeFilePath);
            if (!info.Exists || info.Length <= 0 || info.Length > 16_384)
            {
                _cachedEndpoint = null;
                return null;
            }
            var mtime = info.LastWriteTimeUtc;
            var length = info.Length;
            var current = _cachedEndpoint;
            if (
                !forceReload
                && current != null
                && current.LastWriteTimeUtc == mtime
                && current.Length == length
            )
            {
                return current;
            }

            var raw = ReadSmallUtf8File(_bridgeFilePath);
            if (string.IsNullOrEmpty(raw))
            {
                _cachedEndpoint = null;
                return null;
            }

            var obj = JObject.Parse(raw);
            var port = ReadSafeInt(obj["port"]);
            var token = ReadNonEmptyString(obj, "token");
            if (port is < 1024 or > 65535 || string.IsNullOrEmpty(token))
            {
                _cachedEndpoint = null;
                return null;
            }
            var fresh = new CachedEndpoint(port, token!, mtime, length);
            _cachedEndpoint = fresh;
            return fresh;
        }
        catch
        {
            _cachedEndpoint = null;
            return null;
        }
    }

    // Writes an immutable, uniquely named disable-{ts}-{guid}.pending file (0600 on Unix)
    // without ever deleting or overwriting unconsumed opt-out markers from earlier events.
    private bool TryWriteOfflineDisableMarker(string? optOutAccountId)
    {
        string? tmpPath = null;
        try
        {
            Directory.CreateDirectory(_ghostPushDirectory);
            if (!TryChmodUnix(_ghostPushDirectory, 0x1C0)) // 0700
                return false;

            var obj = new JObject();
            var trimmed = optOutAccountId?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
                obj["opt_out_account_id"] = trimmed;
            var bytes = Encoding.UTF8.GetBytes(obj.ToString(Formatting.None));
            var guid = Guid.NewGuid().ToString("N");
            tmpPath = Path.Combine(_ghostPushDirectory, $".disable.{guid}.tmp");
            using (
                var fs = new FileStream(
                    tmpPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                if (!TryChmodUnix(tmpPath, 0x180)) // 0600
                    return false;
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var finalPath = Path.Combine(
                _ghostPushDirectory,
                $"{DisableMarkerPrefix}{nowMs:D13}-{guid}{DisableMarkerSuffix}"
            );
            File.Move(tmpPath, finalPath);
            tmpPath = null;
            if (!TryChmodUnix(finalPath, 0x180)) // 0600
            {
                try
                {
                    File.Delete(finalPath);
                }
                catch { }
                return false;
            }

            if (!string.IsNullOrEmpty(trimmed))
            {
                lock (_stateLock)
                {
                    _offlineOptedOutAccounts.Add(trimmed!);
                    _hasProbedOfflineState = true;
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tmpPath != null)
            {
                try
                {
                    if (File.Exists(tmpPath))
                        File.Delete(tmpPath);
                }
                catch { }
            }
        }
    }

    private static bool TryChmodUnix(string path, ushort mode)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return true;
        try
        {
            return UnixChmod(path, mode) == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("libc", EntryPoint = "chmod", SetLastError = true)]
    private static extern int UnixChmod(string pathname, ushort mode);

    private static DesktopGhostTap? ParseTapObject(JObject? tapObj)
    {
        if (tapObj == null)
            return null;
        var tapId = ReadNonEmptyString(tapObj, "tap_id");
        var locator = ReadNonEmptyString(tapObj, "locator");
        if (
            string.IsNullOrEmpty(tapId)
            || string.IsNullOrEmpty(locator)
            || !GhostBattleSyncService.IsValidLocator(locator)
        )
        {
            return null;
        }
        return new DesktopGhostTap(
            tapId!,
            locator!,
            ReadNonEmptyString(tapObj, "account_id"),
            ReadSafeLong(tapObj["expires_at_ms"]),
            ReadSafeLong(tapObj["tapped_at_ms"])
        );
    }

    private static bool TryParseSessionResponse(
        string json,
        out (bool Accepted, int UiState, DesktopGhostTap? Tap) result
    )
    {
        result = default;
        try
        {
            var obj = JObject.Parse(json);
            var accepted =
                obj["accepted"]?.Type == JTokenType.Boolean && obj.Value<bool>("accepted");
            var uiState = ReadSafeInt(obj["ui_state"]);
            var tap = ParseTapObject(obj["tap"] as JObject);
            result = (accepted, uiState, tap);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParsePeekTapResponse(string json, out DesktopGhostTap? tap)
    {
        tap = null;
        try
        {
            var obj = JObject.Parse(json);
            tap = ParseTapObject(obj["tap"] as JObject);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseToggleResponse(string json, out bool accepted, out int uiState)
    {
        accepted = false;
        uiState = 0;
        try
        {
            var obj = JObject.Parse(json);
            accepted = obj["accepted"]?.Type == JTokenType.Boolean && obj.Value<bool>("accepted");
            uiState = ReadSafeInt(obj["ui_state"]);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseAckResponse(string json, out bool acked)
    {
        acked = false;
        try
        {
            var obj = JObject.Parse(json);
            acked = obj["acked"]?.Type == JTokenType.Boolean && obj.Value<bool>("acked");
            return true;
        }
        catch
        {
            return false;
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

    private static int ReadSafeInt(JToken? token) =>
        token is { Type: JTokenType.Integer } ? token.Value<int>() : 0;

    private static long ReadSafeLong(JToken? token) =>
        token is { Type: JTokenType.Integer } ? token.Value<long>() : 0L;

    private sealed record CachedEndpoint(
        int Port,
        string Token,
        DateTime LastWriteTimeUtc,
        long Length
    );
}

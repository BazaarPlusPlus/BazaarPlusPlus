#nullable enable
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using BazaarPlusPlus.ModApi.Bundle;
using BazaarPlusPlus.ModApi.Http;
using BazaarPlusPlus.ModApi.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.ModApi.Clients;

internal sealed class GhostBattleClient
{
    private static readonly TimeSpan SessionRequestTimeout = TimeSpan.FromSeconds(15);
    private const int MaxInboxLimit = 100;
    private readonly HttpClient _httpClient;
    private readonly ModApiRoutes _routes;

    private readonly AttestationClient? _attestation;

    public GhostBattleClient(
        HttpClient httpClient,
        ModApiRoutes routes,
        IClientAttestationSigner? signer = null,
        string platformKey = "",
        string productVersion = ""
    )
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _routes = routes ?? throw new ArgumentNullException(nameof(routes));
        if (signer != null)
            _attestation = new AttestationClient(
                httpClient,
                routes,
                signer,
                platformKey,
                productVersion
            );
    }

    public async Task<GhostSessionResult> CreateSessionAsync(
        string gameToken,
        string gameAccountId,
        string platform,
        string flavor,
        CancellationToken cancellationToken,
        string? authProvider = null,
        TimeSpan? sessionRequestTimeout = null
    )
    {
        if (string.IsNullOrWhiteSpace(gameToken))
            return GhostSessionResult.Failure("game_token_required");
        if (string.IsNullOrWhiteSpace(gameAccountId))
            return GhostSessionResult.Failure("game_account_id_required");

        var payload = new JObject
        {
            ["game_token"] = gameToken.Trim(),
            ["game_account_id"] = gameAccountId.Trim(),
        };
        if (!string.IsNullOrWhiteSpace(authProvider))
            payload["auth_provider"] = authProvider!.Trim();
        if (!string.IsNullOrWhiteSpace(platform))
            payload["platform"] = platform.Trim();
        if (!string.IsNullOrWhiteSpace(flavor))
            payload["flavor"] = flavor.Trim();

        var proof =
            _attestation == null
                ? null
                : await _attestation
                    .TryCreateProofAsync(gameAccountId.Trim(), cancellationToken)
                    .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (proof != null)
            payload["attestation"] = proof;
        var result = await SendSessionAsync(
                payload,
                sessionRequestTimeout ?? SessionRequestTimeout,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (proof != null)
            await _attestation!
                .CompleteAsync(gameAccountId.Trim(), proof, result)
                .ConfigureAwait(false);
        return result;
    }

    private async Task<GhostSessionResult> SendSessionAsync(
        JObject payload,
        TimeSpan requestTimeout,
        CancellationToken cancellationToken
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(requestTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _routes.CreateGhostSession)
            {
                Content = new StringContent(
                    payload.ToString(Formatting.None),
                    Encoding.UTF8,
                    "application/json"
                ),
            };
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            var parsed = await ModApiResponse
                .ReadAsync(response, ModApiBodyReadPolicy.Json, timeout.Token)
                .ConfigureAwait(false);
            if (!parsed.IsSuccess || parsed.StatusCode != 200)
            {
                return GhostSessionResult.Failure(
                    parsed.StatusCode == 403
                    && parsed.Error.Code is "attestation_required" or "attestation_invalid"
                        ? parsed.Error.Code
                        : ResolveErrorCode(parsed),
                    parsed.StatusCode,
                    parsed.RetryAfterSeconds
                );
            }

            try
            {
                var body = JObject.Parse(parsed.Body);
                var sessionToken = ReadString(body, "session_token");
                var accountId = ReadString(body, "account_id");
                if (
                    sessionToken != null
                    && accountId != null
                    && TryReadUnixMilliseconds(body["expires_at_ms"], out var expiresAt)
                )
                    return GhostSessionResult.Success(
                        sessionToken,
                        accountId,
                        expiresAt,
                        body["attested"]?.Type == JTokenType.Boolean && body.Value<bool>("attested")
                    );
            }
            catch { }

            return GhostSessionResult.Failure("invalid_response", parsed.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return GhostSessionResult.Failure("request_timeout");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return GhostSessionResult.Failure("transport_error", diagnosticException: ex);
        }
    }

    public async Task<GhostBattleQueryResult> QueryAgainstMeAsync(
        string playerAccountId,
        int limit,
        CancellationToken cancellationToken,
        string? sessionToken = null
    )
    {
        if (string.IsNullOrWhiteSpace(playerAccountId))
            return GhostBattleQueryResult.Failure("player_account_id_required");

        try
        {
            var endpoint = new UriBuilder(_routes.QueryGhostBattles)
            {
                Query =
                    $"player_account_id={Uri.EscapeDataString(playerAccountId.Trim())}&limit={Math.Clamp(limit, 1, 200)}",
            }.Uri.ToString();
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            if (!string.IsNullOrWhiteSpace(sessionToken))
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Bearer",
                    sessionToken!.Trim()
                );
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            var parsed = await ModApiResponse
                .ReadAsync(response, ModApiBodyReadPolicy.Json, cancellationToken)
                .ConfigureAwait(false);
            if (!parsed.IsSuccess)
            {
                return GhostBattleQueryResult.Failure(
                    new ModApiFailure(parsed.UserCode, response: parsed),
                    parsed.StatusCode,
                    parsed.RetryAfterSeconds
                );
            }

            var battlesToken = JObject.Parse(parsed.Body)["battles"] as JArray;
            var records = new List<GhostBattleImportRecord>();
            if (battlesToken != null)
            {
                foreach (var child in battlesToken)
                {
                    if (child is JObject battle && TryParseBattle(battle, out var record))
                        records.Add(record);
                }
            }

            return GhostBattleQueryResult.Success(records);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return GhostBattleQueryResult.Failure("request_timeout");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return GhostBattleQueryResult.Failure(
                new ModApiFailure("transport_error", diagnosticException: ex)
            );
        }
    }

    public async Task<GhostInboxQueryResult> QueryInboxAsync(
        string sessionToken,
        string? afterCursor,
        int limit,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
            return GhostInboxQueryResult.Failure("session_token_required");

        try
        {
            var clampedLimit = Math.Clamp(limit, 1, MaxInboxLimit);
            var query = string.IsNullOrWhiteSpace(afterCursor)
                ? $"limit={clampedLimit}"
                : $"after={Uri.EscapeDataString(afterCursor!.Trim())}&limit={clampedLimit}";
            var endpoint = new UriBuilder(_routes.QueryGhostInbox) { Query = query }.Uri.ToString();
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                sessionToken.Trim()
            );
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            var parsed = await ModApiResponse
                .ReadAsync(response, ModApiBodyReadPolicy.Json, cancellationToken)
                .ConfigureAwait(false);
            if (!parsed.IsSuccess || parsed.StatusCode != 200)
            {
                return GhostInboxQueryResult.Failure(
                    ResolveErrorCode(parsed),
                    parsed.StatusCode,
                    parsed.RetryAfterSeconds
                );
            }

            try
            {
                var root = JObject.Parse(parsed.Body);
                if (
                    root["items"] is not JArray itemsArray
                    || root["has_more"]?.Type != JTokenType.Boolean
                )
                    return GhostInboxQueryResult.Failure("invalid_response", parsed.StatusCode);

                var items = new List<GhostInboxItemRecord>(itemsArray.Count);
                foreach (var child in itemsArray)
                {
                    if (child is not JObject itemObj || !TryParseInboxItem(itemObj, out var item))
                        return GhostInboxQueryResult.Failure("invalid_response", parsed.StatusCode);
                    items.Add(item);
                }

                var nextCursorToken = root["next_cursor"];
                string? nextCursor;
                if (nextCursorToken == null || nextCursorToken.Type == JTokenType.Null)
                    nextCursor = null;
                else if (nextCursorToken.Type == JTokenType.String)
                    nextCursor = ReadString(root, "next_cursor");
                else
                    return GhostInboxQueryResult.Failure("invalid_response", parsed.StatusCode);

                return GhostInboxQueryResult.Success(
                    items,
                    nextCursor,
                    root["has_more"]!.Value<bool>()
                );
            }
            catch
            {
                return GhostInboxQueryResult.Failure("invalid_response", parsed.StatusCode);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return GhostInboxQueryResult.Failure("request_timeout");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return GhostInboxQueryResult.Failure("transport_error", diagnosticException: ex);
        }
    }

    public Task<GhostBattleResolveResult> ResolveByLocatorAsync(
        string sessionToken,
        string locator,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(locator))
            return Task.FromResult(GhostBattleResolveResult.Failure("locator_required"));
        return ResolveCoreAsync(
            sessionToken,
            new JObject { ["id"] = locator.Trim() },
            cancellationToken
        );
    }

    public Task<GhostBattleResolveResult> ResolveByCompositeAsync(
        string sessionToken,
        string uploaderAccountId,
        string battleId,
        string bundleId,
        CancellationToken cancellationToken
    )
    {
        if (
            string.IsNullOrWhiteSpace(uploaderAccountId)
            || string.IsNullOrWhiteSpace(battleId)
            || string.IsNullOrWhiteSpace(bundleId)
        )
            return Task.FromResult(GhostBattleResolveResult.Failure("composite_key_required"));
        return ResolveCoreAsync(
            sessionToken,
            new JObject
            {
                ["uploader_account_id"] = uploaderAccountId.Trim(),
                ["battle_id"] = battleId.Trim(),
                ["bundle_id"] = bundleId.Trim(),
            },
            cancellationToken
        );
    }

    private async Task<GhostBattleResolveResult> ResolveCoreAsync(
        string sessionToken,
        JObject payload,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
            return GhostBattleResolveResult.Failure("session_token_required");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _routes.ResolveGhostBattle)
            {
                Content = new StringContent(
                    payload.ToString(Formatting.None),
                    Encoding.UTF8,
                    "application/json"
                ),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                sessionToken.Trim()
            );
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            var parsed = await ModApiResponse
                .ReadAsync(response, ModApiBodyReadPolicy.Json, cancellationToken)
                .ConfigureAwait(false);
            if (!parsed.IsSuccess || parsed.StatusCode != 200)
            {
                // Server PR 1 returns nested not_found with a battle-specific message; older servers
                // and bare 404 stubs return "Route not found" or a non-nested body.
                var isBattleNotFound =
                    parsed.StatusCode == 404
                    && parsed.Error.Shape == ModApiEnvelopeShape.Nested
                    && string.Equals(parsed.Error.Code, "not_found", StringComparison.Ordinal)
                    && !string.Equals(
                        parsed.Error.Message,
                        "Route not found",
                        StringComparison.OrdinalIgnoreCase
                    );
                return GhostBattleResolveResult.Failure(
                    ResolveErrorCode(parsed),
                    parsed.StatusCode,
                    parsed.RetryAfterSeconds,
                    isBattleNotFound: isBattleNotFound
                );
            }

            try
            {
                var root = JObject.Parse(parsed.Body);
                if (root["battle"] is JObject battle && TryParseBattle(battle, out var record))
                    return GhostBattleResolveResult.Success(record);
            }
            catch { }

            return GhostBattleResolveResult.Failure("invalid_response", parsed.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return GhostBattleResolveResult.Failure("request_timeout");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return GhostBattleResolveResult.Failure("transport_error", diagnosticException: ex);
        }
    }

    public async Task<GhostBundleDownloadResult> DownloadBundleAsync(
        string downloadUrl,
        CancellationToken cancellationToken
    )
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri))
            return GhostBundleDownloadResult.Failure("download_url_invalid");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var parsed = await ModApiResponse
                    .ReadAsync(
                        response,
                        new ModApiBodyReadPolicy(16 * 1024, "bundle_too_large"),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                return GhostBundleDownloadResult.Failure(
                    new ModApiFailure(parsed.UserCode, response: parsed),
                    parsed.StatusCode
                );
            }

            var declaredLength = response.Content.Headers.ContentLength;
            if (declaredLength.HasValue && declaredLength.Value > BundleLimitsV6.MaxBundleBytes)
                return GhostBundleDownloadResult.Failure("bundle_too_large");

            var bytes = await ReadBoundedAsync(
                    response.Content,
                    BundleLimitsV6.MaxBundleBytes,
                    cancellationToken
                )
                .ConfigureAwait(false);
            return GhostBundleDownloadResult.Success(bytes);
        }
        catch (GhostDownloadLimitException)
        {
            return GhostBundleDownloadResult.Failure("bundle_too_large");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return GhostBundleDownloadResult.Failure("request_timeout");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return GhostBundleDownloadResult.Failure(
                new ModApiFailure("transport_error", diagnosticException: ex)
            );
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken
    )
    {
        using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var read = await stream
                .ReadAsync(buffer, 0, buffer.Length, cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                return output.ToArray();
            if (output.Length + read > maxBytes)
                throw new GhostDownloadLimitException();
            output.Write(buffer, 0, read);
        }
    }

    private static bool TryParseInboxItem(JObject item, out GhostInboxItemRecord record)
    {
        record = default;
        var id = ReadString(item, "id");
        if (
            !IsValidUrlSafeToken22(id)
            || !TryReadUnixMilliseconds(item["created_at_ms"], out var createdAt)
            || !TryReadUnixMilliseconds(item["expires_at_ms"], out var expiresAt)
        )
            return false;
        record = new GhostInboxItemRecord(id!, createdAt, expiresAt);
        return true;
    }

    private static bool IsValidUrlSafeToken22(string? value)
    {
        if (string.IsNullOrEmpty(value) || value!.Length != 22)
            return false;
        foreach (var ch in value)
        {
            var ok =
                ch
                is (>= 'A' and <= 'Z')
                    or (>= 'a' and <= 'z')
                    or (>= '0' and <= '9')
                    or '-'
                    or '_';
            if (!ok)
                return false;
        }
        return true;
    }

    private static bool TryParseBattle(JObject battle, out GhostBattleImportRecord record)
    {
        record = null!;
        var battleId = ReadString(battle, "battle_id");
        var bundleId = ReadString(battle, "bundle_id");
        var downloadUrl = ReadString(battle, "download_url");
        if (
            string.IsNullOrEmpty(battleId)
            || string.IsNullOrEmpty(bundleId)
            || string.IsNullOrEmpty(downloadUrl)
            || !TryReadUnixMilliseconds(battle["recorded_at_ms"], out var recordedAt)
            || !TryReadUnixMilliseconds(battle["download_expires_at_ms"], out var expiresAt)
            || battle["player"] is not JObject player
            || battle["opponent"] is not JObject opponent
        )
            return false;

        var uploaderAccountId = ReadString(player, "account_id");
        var opponentAccountId = ReadString(opponent, "account_id");
        if (string.IsNullOrEmpty(uploaderAccountId) || string.IsNullOrEmpty(opponentAccountId))
            return false;

        record = new GhostBattleImportRecord
        {
            BattleId = battleId,
            BundleId = bundleId,
            DownloadUrl = downloadUrl,
            DownloadExpiresAtUtc = expiresAt,
            RecordedAtUtc = recordedAt,
            Day = ReadNonNegativeInt(battle, "day"),
            Hour = ReadNonNegativeInt(battle, "hour"),
            PlayerName = ReadString(player, "display_name") ?? string.Empty,
            PlayerAccountId = uploaderAccountId,
            PlayerHero = ReadString(player, "hero_name"),
            PlayerRank = ReadString(player, "rank"),
            PlayerRating = ReadNonNegativeInt(player, "rating"),
            OpponentName = string.Empty,
            OpponentAccountId = opponentAccountId,
            OpponentHero = ReadString(opponent, "hero_name"),
            // The opponent fields describe the local player from the challenger's perspective.
            // Older server rows may omit them.
            OpponentLevel = ReadNonNegativeInt(opponent, "level"),
            OpponentPrestige = ReadNonNegativeInt(opponent, "prestige"),
            OpponentVictories = ReadNonNegativeInt(opponent, "victories"),
            CombatKind = "pvp",
            Result = NormalizeResult(ReadString(battle, "result")),
            WinnerCombatantId = ReadString(battle, "winner_combatant_id"),
            IsFinalBattle = battle["is_final_battle"]?.Value<bool?>() ?? false,
        };
        return record.Day.HasValue && record.Hour.HasValue;
    }

    private static string NormalizeResult(string? value) =>
        value != null
        && (
            string.Equals(value, "win", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "loss", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "unknown", StringComparison.OrdinalIgnoreCase)
        )
            ? value.ToLowerInvariant()
            : "unknown";

    private static string ResolveErrorCode(ModApiResponse response) =>
        response.Error.Shape == ModApiEnvelopeShape.Nested
        && !string.IsNullOrWhiteSpace(response.Error.Code)
            ? response.Error.Code!
            : response.UserCode;

    private static string? ReadString(JObject source, string name)
    {
        var value =
            source[name]?.Type == JTokenType.String ? source[name]?.Value<string>()?.Trim() : null;
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static int? ReadNonNegativeInt(JObject source, string name)
    {
        var token = source[name];
        if (token == null || token.Type == JTokenType.Null)
            return null;
        if (
            !long.TryParse(
                token.ToString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var value
            )
        )
            return null;
        return value is >= 0 and <= int.MaxValue ? (int)value : null;
    }

    private static bool TryReadUnixMilliseconds(JToken? token, out DateTimeOffset value)
    {
        value = default;
        if (
            token == null
            || !long.TryParse(
                token.ToString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var milliseconds
            )
            || milliseconds < 0
        )
            return false;
        try
        {
            value = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private sealed class GhostDownloadLimitException : Exception { }
}

public readonly struct GhostBattleQueryResult
{
    private GhostBattleQueryResult(
        bool succeeded,
        IReadOnlyList<GhostBattleImportRecord>? battles,
        ModApiFailure? failure,
        int? statusCode,
        int? retryAfterSeconds
    )
    {
        Succeeded = succeeded;
        Battles = battles ?? Array.Empty<GhostBattleImportRecord>();
        FailureInfo = failure;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
    }

    public bool Succeeded { get; }
    public IReadOnlyList<GhostBattleImportRecord> Battles { get; }
    public ModApiFailure? FailureInfo { get; }
    public string? Error => FailureInfo?.UserCode;
    public Exception? DiagnosticException => FailureInfo?.DiagnosticException;
    public int? StatusCode { get; }
    public int? RetryAfterSeconds { get; }

    public static GhostBattleQueryResult Success(IReadOnlyList<GhostBattleImportRecord> battles) =>
        new(true, battles, null, null, null);

    public static GhostBattleQueryResult Failure(
        ModApiFailure failure,
        int? statusCode = null,
        int? retryAfterSeconds = null
    ) => new(false, null, failure, statusCode, retryAfterSeconds);

    public static GhostBattleQueryResult Failure(
        string error,
        int? statusCode = null,
        int? retryAfterSeconds = null
    ) => Failure(new ModApiFailure(error), statusCode, retryAfterSeconds);
}

public readonly struct GhostBundleDownloadResult
{
    private GhostBundleDownloadResult(
        bool succeeded,
        byte[]? bytes,
        ModApiFailure? failure,
        int? statusCode
    )
    {
        Succeeded = succeeded;
        Bytes = bytes;
        FailureInfo = failure;
        StatusCode = statusCode;
    }

    public bool Succeeded { get; }
    public byte[]? Bytes { get; }
    public ModApiFailure? FailureInfo { get; }
    public string? Error => FailureInfo?.UserCode;
    public Exception? DiagnosticException => FailureInfo?.DiagnosticException;
    public int? StatusCode { get; }

    public static GhostBundleDownloadResult Success(byte[] bytes) => new(true, bytes, null, null);

    public static GhostBundleDownloadResult Failure(
        ModApiFailure failure,
        int? statusCode = null
    ) => new(false, null, failure, statusCode);

    public static GhostBundleDownloadResult Failure(string error, int? statusCode = null) =>
        Failure(new ModApiFailure(error), statusCode);
}

public readonly struct GhostSessionResult
{
    public bool Attested { get; }

    private GhostSessionResult(
        bool succeeded,
        string? sessionToken,
        string? accountId,
        DateTimeOffset expiresAtUtc,
        string? errorCode,
        int? statusCode,
        int? retryAfterSeconds,
        Exception? diagnosticException,
        bool attested = false
    )
    {
        Attested = attested;
        Succeeded = succeeded;
        SessionToken = sessionToken;
        AccountId = accountId;
        ExpiresAtUtc = expiresAtUtc;
        ErrorCode = errorCode;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        DiagnosticException = diagnosticException;
    }

    public bool Succeeded { get; }
    public string? SessionToken { get; }
    public string? AccountId { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
    public string? ErrorCode { get; }
    public int? StatusCode { get; }
    public int? RetryAfterSeconds { get; }
    public Exception? DiagnosticException { get; }

    public static GhostSessionResult Success(
        string sessionToken,
        string accountId,
        DateTimeOffset expiresAtUtc,
        bool attested = false
    ) => new(true, sessionToken, accountId, expiresAtUtc, null, 200, null, null, attested);

    public static GhostSessionResult Failure(
        string errorCode,
        int? statusCode = null,
        int? retryAfterSeconds = null,
        Exception? diagnosticException = null
    ) =>
        new(
            false,
            null,
            null,
            default,
            errorCode,
            statusCode,
            retryAfterSeconds,
            diagnosticException
        );
}

public readonly struct GhostInboxItemRecord
{
    public GhostInboxItemRecord(string id, DateTimeOffset createdAtUtc, DateTimeOffset expiresAtUtc)
    {
        Id = id;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public string Id { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
}

public readonly struct GhostInboxQueryResult
{
    private GhostInboxQueryResult(
        bool succeeded,
        IReadOnlyList<GhostInboxItemRecord>? items,
        string? nextCursor,
        bool hasMore,
        string? errorCode,
        int? statusCode,
        int? retryAfterSeconds,
        Exception? diagnosticException
    )
    {
        Succeeded = succeeded;
        Items = items ?? Array.Empty<GhostInboxItemRecord>();
        NextCursor = nextCursor;
        HasMore = hasMore;
        ErrorCode = errorCode;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        DiagnosticException = diagnosticException;
    }

    public bool Succeeded { get; }
    public IReadOnlyList<GhostInboxItemRecord> Items { get; }
    public string? NextCursor { get; }
    public bool HasMore { get; }
    public string? ErrorCode { get; }
    public int? StatusCode { get; }
    public int? RetryAfterSeconds { get; }
    public Exception? DiagnosticException { get; }

    public static GhostInboxQueryResult Success(
        IReadOnlyList<GhostInboxItemRecord> items,
        string? nextCursor,
        bool hasMore
    ) => new(true, items, nextCursor, hasMore, null, 200, null, null);

    public static GhostInboxQueryResult Failure(
        string errorCode,
        int? statusCode = null,
        int? retryAfterSeconds = null,
        Exception? diagnosticException = null
    ) =>
        new(
            false,
            null,
            null,
            false,
            errorCode,
            statusCode,
            retryAfterSeconds,
            diagnosticException
        );
}

public readonly struct GhostBattleResolveResult
{
    private GhostBattleResolveResult(
        bool succeeded,
        GhostBattleImportRecord? battle,
        string? errorCode,
        int? statusCode,
        int? retryAfterSeconds,
        Exception? diagnosticException,
        bool isBattleNotFound
    )
    {
        Succeeded = succeeded;
        Battle = battle;
        ErrorCode = errorCode;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        DiagnosticException = diagnosticException;
        IsBattleNotFound = isBattleNotFound;
    }

    public bool Succeeded { get; }
    public GhostBattleImportRecord? Battle { get; }
    public string? ErrorCode { get; }
    public int? StatusCode { get; }
    public int? RetryAfterSeconds { get; }
    public Exception? DiagnosticException { get; }
    public bool IsBattleNotFound { get; }

    public static GhostBattleResolveResult Success(GhostBattleImportRecord battle) =>
        new(true, battle, null, 200, null, null, false);

    public static GhostBattleResolveResult Failure(
        string errorCode,
        int? statusCode = null,
        int? retryAfterSeconds = null,
        Exception? diagnosticException = null,
        bool isBattleNotFound = false
    ) =>
        new(
            false,
            null,
            errorCode,
            statusCode,
            retryAfterSeconds,
            diagnosticException,
            isBattleNotFound
        );
}

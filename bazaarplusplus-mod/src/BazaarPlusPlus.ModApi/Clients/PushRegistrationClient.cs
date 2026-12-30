#nullable enable
using System.Globalization;
using System.Text;
using BazaarPlusPlus.ModApi.Http;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.ModApi.Clients;

internal sealed class PushRegistrationClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private readonly HttpClient _httpClient;
    private readonly ModApiRoutes _routes;

    public PushRegistrationClient(HttpClient httpClient, ModApiRoutes routes)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _routes = routes ?? throw new ArgumentNullException(nameof(routes));
    }

    public async Task<PushRegisterResult> RegisterAsync(
        PushRegisterRequest requestBody,
        CancellationToken cancellationToken
    )
    {
        if (requestBody == null)
            throw new ArgumentNullException(nameof(requestBody));
        if (string.IsNullOrWhiteSpace(requestBody.GameToken))
            return PushRegisterResult.Failure("game_token_required");
        if (string.IsNullOrWhiteSpace(requestBody.GameAccountId))
            return PushRegisterResult.Failure("game_account_id_required");
        if (string.IsNullOrWhiteSpace(requestBody.InstallationId))
            return PushRegisterResult.Failure("installation_id_required");
        if (string.IsNullOrWhiteSpace(requestBody.ApnsToken))
            return PushRegisterResult.Failure("apns_token_required");
        if (string.IsNullOrWhiteSpace(requestBody.RevokeHash))
            return PushRegisterResult.Failure("revoke_hash_required");

        var payload = new JObject
        {
            ["game_token"] = requestBody.GameToken.Trim(),
            ["game_account_id"] = requestBody.GameAccountId.Trim(),
            ["installation_id"] = requestBody.InstallationId.Trim(),
            ["apns_token"] = requestBody.ApnsToken.Trim(),
            ["revoke_hash"] = requestBody.RevokeHash.Trim(),
        };
        if (!string.IsNullOrWhiteSpace(requestBody.AuthProvider))
            payload["auth_provider"] = requestBody.AuthProvider!.Trim();
        if (!string.IsNullOrWhiteSpace(requestBody.Platform))
            payload["platform"] = requestBody.Platform!.Trim();
        if (!string.IsNullOrWhiteSpace(requestBody.Flavor))
            payload["flavor"] = requestBody.Flavor!.Trim();
        if (requestBody.Replace)
            payload["replace"] = true;

        var (parsed, transportError, exception) = await SendJsonAsync(
                HttpMethod.Post,
                _routes.PushRegister,
                payload,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (parsed == null)
            return PushRegisterResult.Failure(
                transportError ?? "transport_error",
                diagnosticException: exception
            );

        if (!parsed.IsSuccess || parsed.StatusCode != 200)
        {
            return PushRegisterResult.Failure(
                ResolveErrorCode(parsed),
                parsed.StatusCode,
                parsed.RetryAfterSeconds
            );
        }

        try
        {
            var body = JObject.Parse(parsed.Body);
            var generation = ReadString(body, "generation");
            if (
                IsValidGeneration(generation)
                && TryReadUnixMilliseconds(body["expires_at_ms"], out var expiresAt)
                && TryReadPositiveInt(body["registration_version"], out var version)
            )
                return PushRegisterResult.Success(generation!, expiresAt, version);
        }
        catch { }

        return PushRegisterResult.Failure("invalid_response", parsed.StatusCode);
    }

    public async Task<PushRevokeResult> RevokeByDeviceSecretAsync(
        string installationId,
        string generation,
        string revokeSecret,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(installationId))
            return PushRevokeResult.Failure("installation_id_required");
        if (string.IsNullOrWhiteSpace(generation))
            return PushRevokeResult.Failure("generation_required");
        if (string.IsNullOrWhiteSpace(revokeSecret))
            return PushRevokeResult.Failure("revoke_secret_required");

        var payload = new JObject
        {
            ["installation_id"] = installationId.Trim(),
            ["generation"] = generation.Trim(),
            ["revoke_secret"] = revokeSecret,
        };
        return await SendRevokeAsync(payload, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PushRevokeResult> RevokeByGameClaimAsync(
        string gameToken,
        string gameAccountId,
        string platform,
        string flavor,
        CancellationToken cancellationToken,
        string? authProvider = null
    )
    {
        if (string.IsNullOrWhiteSpace(gameToken))
            return PushRevokeResult.Failure("game_token_required");
        if (string.IsNullOrWhiteSpace(gameAccountId))
            return PushRevokeResult.Failure("game_account_id_required");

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
        return await SendRevokeAsync(payload, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PushRevokeResult> SendRevokeAsync(
        JObject payload,
        CancellationToken cancellationToken
    )
    {
        var (parsed, transportError, exception) = await SendJsonAsync(
                HttpMethod.Delete,
                _routes.PushRegister,
                payload,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (parsed == null)
            return PushRevokeResult.Failure(
                transportError ?? "transport_error",
                diagnosticException: exception
            );

        if (parsed.IsSuccess && parsed.StatusCode == 204)
            return PushRevokeResult.Success();

        return PushRevokeResult.Failure(
            ResolveErrorCode(parsed),
            parsed.StatusCode,
            parsed.RetryAfterSeconds
        );
    }

    private async Task<(
        ModApiResponse? Response,
        string? TransportError,
        Exception? Exception
    )> SendJsonAsync(
        HttpMethod method,
        string url,
        JObject payload,
        CancellationToken cancellationToken
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var request = new HttpRequestMessage(method, url)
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
            return (parsed, null, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "request_timeout", null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, "transport_error", ex);
        }
    }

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

    private static bool IsValidGeneration(string? value)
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

    private static bool TryReadPositiveInt(JToken? token, out int value)
    {
        value = 0;
        if (
            token == null
            || !long.TryParse(
                token.ToString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var raw
            )
            || raw is < 1 or > int.MaxValue
        )
            return false;
        value = (int)raw;
        return true;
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
}

public sealed class PushRegisterRequest
{
    public PushRegisterRequest(
        string gameToken,
        string gameAccountId,
        string installationId,
        string apnsToken,
        string revokeHash,
        string? platform = null,
        string? flavor = null,
        string? authProvider = null,
        bool replace = false
    )
    {
        GameToken = gameToken;
        GameAccountId = gameAccountId;
        InstallationId = installationId;
        ApnsToken = apnsToken;
        RevokeHash = revokeHash;
        Platform = platform;
        Flavor = flavor;
        AuthProvider = authProvider;
        Replace = replace;
    }

    public string GameToken { get; }
    public string GameAccountId { get; }
    public string InstallationId { get; }
    public string ApnsToken { get; }
    public string RevokeHash { get; }
    public string? Platform { get; }
    public string? Flavor { get; }
    public string? AuthProvider { get; }
    public bool Replace { get; }
}

public readonly struct PushRegisterResult
{
    private PushRegisterResult(
        bool succeeded,
        string? generation,
        DateTimeOffset expiresAtUtc,
        int registrationVersion,
        string? errorCode,
        int? statusCode,
        int? retryAfterSeconds,
        Exception? diagnosticException
    )
    {
        Succeeded = succeeded;
        Generation = generation;
        ExpiresAtUtc = expiresAtUtc;
        RegistrationVersion = registrationVersion;
        ErrorCode = errorCode;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        DiagnosticException = diagnosticException;
    }

    public bool Succeeded { get; }
    public string? Generation { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
    public int RegistrationVersion { get; }
    public string? ErrorCode { get; }
    public int? StatusCode { get; }
    public int? RetryAfterSeconds { get; }
    public Exception? DiagnosticException { get; }

    public static PushRegisterResult Success(
        string generation,
        DateTimeOffset expiresAtUtc,
        int registrationVersion
    ) => new(true, generation, expiresAtUtc, registrationVersion, null, 200, null, null);

    public static PushRegisterResult Failure(
        string errorCode,
        int? statusCode = null,
        int? retryAfterSeconds = null,
        Exception? diagnosticException = null
    ) =>
        new(false, null, default, 0, errorCode, statusCode, retryAfterSeconds, diagnosticException);
}

public readonly struct PushRevokeResult
{
    private PushRevokeResult(
        bool succeeded,
        string? errorCode,
        int? statusCode,
        int? retryAfterSeconds,
        Exception? diagnosticException
    )
    {
        Succeeded = succeeded;
        ErrorCode = errorCode;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        DiagnosticException = diagnosticException;
    }

    public bool Succeeded { get; }
    public string? ErrorCode { get; }
    public int? StatusCode { get; }
    public int? RetryAfterSeconds { get; }
    public Exception? DiagnosticException { get; }

    public static PushRevokeResult Success() => new(true, null, 204, null, null);

    public static PushRevokeResult Failure(
        string errorCode,
        int? statusCode = null,
        int? retryAfterSeconds = null,
        Exception? diagnosticException = null
    ) => new(false, errorCode, statusCode, retryAfterSeconds, diagnosticException);
}

#nullable enable
using BazaarPlusPlus.ModApi.Http;

namespace BazaarPlusPlus.ModApi.Clients;

public sealed class ModApiSession : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly BundleUploadClient _bundleUpload;
    private readonly GhostBattleClient _ghostBattles;
    private readonly ModApiHealthClient _health;
    private readonly BppAccountClient _accounts;
    private readonly PushRegistrationClient _pushRegistration;
    private int _disposed;

    private ModApiSession(
        HttpClient httpClient,
        ModApiRoutes routes,
        IClientAttestationSigner? signer,
        string platformKey,
        string productVersion
    )
    {
        _httpClient = httpClient;
        _bundleUpload = new BundleUploadClient(httpClient, routes);
        _ghostBattles = new GhostBattleClient(
            httpClient,
            routes,
            signer,
            platformKey,
            productVersion
        );
        _health = new ModApiHealthClient(httpClient, routes);
        _accounts = new BppAccountClient(httpClient, routes);
        _pushRegistration = new PushRegistrationClient(httpClient, routes);
    }

    public static ModApiSession? TryCreate(
        string? apiBaseUrl,
        string productVersion,
        string? platformKey,
        string userAgentSuffix,
        TimeSpan timeout,
        HttpMessageHandler? handler = null,
        IClientAttestationSigner? attestationSigner = null
    )
    {
        var routes = ModApiRoutes.TryCreate(apiBaseUrl);
        if (routes == null)
            return null;
        var httpClient = BppHttpClientFactory.Create(
            productVersion,
            platformKey,
            userAgentSuffix,
            timeout,
            handler
        );
        return new ModApiSession(
            httpClient,
            routes,
            attestationSigner,
            platformKey ?? "",
            productVersion
        );
    }

    public Task<BundleUploadResponse> UploadBundleAsync(
        Stream sealedFile,
        long contentLength,
        string contentDigest,
        string expectedBundleId,
        string expectedRunId,
        CancellationToken cancellationToken
    ) =>
        UploadBundleAsync(
            sealedFile,
            contentLength,
            contentDigest,
            expectedBundleId,
            expectedRunId,
            cancellationToken,
            null
        );

    public Task<BundleUploadResponse> UploadBundleAsync(
        Stream sealedFile,
        long contentLength,
        string contentDigest,
        string expectedBundleId,
        string expectedRunId,
        CancellationToken cancellationToken,
        string? authorizationBearer = null,
        string? environmentIntegrityHeader = null
    ) =>
        _bundleUpload.UploadAsync(
            sealedFile,
            contentLength,
            contentDigest,
            expectedBundleId,
            expectedRunId,
            cancellationToken,
            authorizationBearer,
            environmentIntegrityHeader
        );

    public Task<GhostSessionResult> CreateGhostSessionAsync(
        string gameToken,
        string gameAccountId,
        string platform,
        string flavor,
        CancellationToken cancellationToken,
        string? authProvider = null,
        TimeSpan? sessionRequestTimeout = null
    ) =>
        _ghostBattles.CreateSessionAsync(
            gameToken,
            gameAccountId,
            platform,
            flavor,
            cancellationToken,
            authProvider,
            sessionRequestTimeout
        );

    public Task<GhostBattleQueryResult> QueryGhostBattlesAgainstMeAsync(
        string playerAccountId,
        int limit,
        CancellationToken cancellationToken
    ) => _ghostBattles.QueryAgainstMeAsync(playerAccountId, limit, cancellationToken, null);

    public Task<GhostBattleQueryResult> QueryGhostBattlesAgainstMeAsync(
        string playerAccountId,
        int limit,
        CancellationToken cancellationToken,
        string? sessionToken
    ) => _ghostBattles.QueryAgainstMeAsync(playerAccountId, limit, cancellationToken, sessionToken);

    public Task<GhostInboxQueryResult> QueryGhostInboxAsync(
        string sessionToken,
        string? afterCursor,
        int limit,
        CancellationToken cancellationToken
    ) => _ghostBattles.QueryInboxAsync(sessionToken, afterCursor, limit, cancellationToken);

    public Task<GhostBattleResolveResult> ResolveGhostBattleAsync(
        string sessionToken,
        string locator,
        CancellationToken cancellationToken
    ) => _ghostBattles.ResolveByLocatorAsync(sessionToken, locator, cancellationToken);

    public Task<GhostBattleResolveResult> ResolveGhostBattleAsync(
        string sessionToken,
        string uploaderAccountId,
        string battleId,
        string bundleId,
        CancellationToken cancellationToken
    ) =>
        _ghostBattles.ResolveByCompositeAsync(
            sessionToken,
            uploaderAccountId,
            battleId,
            bundleId,
            cancellationToken
        );

    public Task<PushRegisterResult> RegisterPushAsync(
        PushRegisterRequest request,
        CancellationToken cancellationToken
    ) => _pushRegistration.RegisterAsync(request, cancellationToken);

    public Task<PushRevokeResult> RevokePushByDeviceSecretAsync(
        string installationId,
        string generation,
        string revokeSecret,
        CancellationToken cancellationToken
    ) =>
        _pushRegistration.RevokeByDeviceSecretAsync(
            installationId,
            generation,
            revokeSecret,
            cancellationToken
        );

    public Task<PushRevokeResult> RevokePushByGameClaimAsync(
        string gameToken,
        string gameAccountId,
        string platform,
        string flavor,
        CancellationToken cancellationToken,
        string? authProvider = null
    ) =>
        _pushRegistration.RevokeByGameClaimAsync(
            gameToken,
            gameAccountId,
            platform,
            flavor,
            cancellationToken,
            authProvider
        );

    public Task<GhostBundleDownloadResult> DownloadGhostBundleAsync(
        string downloadUrl,
        CancellationToken cancellationToken
    ) => _ghostBattles.DownloadBundleAsync(downloadUrl, cancellationToken);

    public Task<ModApiHealthProbeResult> ProbeHealthAsync(CancellationToken cancellationToken) =>
        _health.ProbeAsync(cancellationToken);

    public Task<BppAccountBindResult> BindBppAccountAsync(
        string bindCode,
        string gameToken,
        string gameAccountId,
        string platform,
        string flavor,
        CancellationToken cancellationToken,
        string? authProvider = null
    ) =>
        _accounts.BindAsync(
            bindCode,
            gameToken,
            gameAccountId,
            platform,
            flavor,
            cancellationToken,
            authProvider
        );

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _httpClient.Dispose();
    }
}

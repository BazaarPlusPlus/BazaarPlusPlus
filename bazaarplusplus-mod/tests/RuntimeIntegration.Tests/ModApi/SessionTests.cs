#nullable enable
using System.Net;
using BazaarPlusPlus.ModApi.Clients;
using Xunit;

public sealed class SessionTests
{
    [Theory]
    [InlineData("  bppg1.example-42  ", "Bearer bppg1.example-42")]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    public async Task UploadBearerIsScopedToTheRequest(string? token, string? expected)
    {
        var handler = new TrackingHandler();
        using var session = Create(handler, "BundleUpload");
        await session.UploadBundleAsync(
            new MemoryStream([17]),
            1,
            "digest",
            "b7",
            "r9",
            CancellationToken.None,
            token
        );
        Xunit.Assert.Equal("/bundles", handler.RequestUri?.AbsolutePath);
        Xunit.Assert.Equal(expected, handler.Authorization);
        await session.UploadBundleAsync(
            new MemoryStream([23]),
            1,
            "digest",
            "b8",
            "r2",
            CancellationToken.None
        );
        Xunit.Assert.Null(handler.Authorization);
    }

    [Theory]
    [InlineData("v1;dirty;foreign_harmony_owner", "v1;dirty;foreign_harmony_owner")]
    [InlineData("v1;clean", "v1;clean")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public async Task EnvironmentIntegrityHeaderIsScopedToUpload(string? header, string? expected)
    {
        var handler = new TrackingHandler();
        using var session = Create(handler, "BundleUpload");
        await session.UploadBundleAsync(
            new MemoryStream([42]),
            1,
            "digest",
            "b9",
            "r3",
            CancellationToken.None,
            environmentIntegrityHeader: header
        );
        Xunit.Assert.Equal(expected, handler.Integrity);
        await session.UploadBundleAsync(
            new MemoryStream([45]),
            1,
            "digest",
            "b4",
            "r1",
            CancellationToken.None
        );
        Xunit.Assert.Null(handler.Integrity);
    }

    [Fact]
    public async Task SessionOwnsAndDisposesItsClients()
    {
        var handler = new TrackingHandler();
        using (
            var session =
                ModApiSession.TryCreate(
                    "https://api.example/path?ignored=1",
                    "5.1 beta",
                    "android-aarch64",
                    "Online Client",
                    TimeSpan.FromSeconds(37),
                    handler
                ) ?? throw new InvalidOperationException("valid session")
        )
        {
            var health = await session.ProbeHealthAsync(CancellationToken.None);
            Assert(health.Succeeded, "typed health operation");
            Assert(
                handler.RequestUri?.ToString() == "https://api.example/health",
                "normalized route"
            );
            Assert(
                handler.UserAgent
                    == "BazaarPlusPlus/5.1-beta (android-aarch64) Online-Client/5.1-beta",
                "standard user agent"
            );
        }
        Assert(handler.Disposed, "session owns handler transport");

        var unknownPlatform = new TrackingHandler();
        using (var session = Create(unknownPlatform, "Online"))
            await session.ProbeHealthAsync(CancellationToken.None);
        Assert(
            unknownPlatform.UserAgent == "BazaarPlusPlus/1.0.0 Online/1.0.0",
            "a host without a platform key sends no platform comment"
        );

        var unusedHandler = new TrackingHandler();
        var invalid = ModApiSession.TryCreate(
            "not-a-url",
            "1.0.0",
            platformKey: null,
            "Test",
            TimeSpan.FromSeconds(1),
            unusedHandler
        );
        Assert(invalid == null, "invalid base URL has no session");
        Assert(!unusedHandler.Disposed, "invalid session does not take handler ownership");
        unusedHandler.Dispose();

        var uploadHandler = new TrackingHandler();
        var historyHandler = new TrackingHandler();
        var uploadSession = Create(uploadHandler, "BundleUpload");
        using var historySession = Create(historyHandler, "OnlineClient");
        uploadSession.Dispose();
        var independentHealth = await historySession.ProbeHealthAsync(CancellationToken.None);
        Assert(uploadHandler.Disposed, "upload session transport disposed");
        Assert(!historyHandler.Disposed, "history session transport remains live");
        Assert(independentHealth.Succeeded, "one session disposal cannot close another session");

        Console.WriteLine("SessionTests passed.");
    }

    private static ModApiSession Create(HttpMessageHandler handler, string suffix) =>
        ModApiSession.TryCreate(
            "https://api.example",
            "1.0.0",
            platformKey: null,
            suffix,
            TimeSpan.FromSeconds(30),
            handler
        ) ?? throw new InvalidOperationException("valid session");

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            Xunit.Assert.Fail(message);
    }

    private sealed class TrackingHandler : HttpMessageHandler
    {
        public string? Integrity { get; private set; }
        public string? Authorization { get; private set; }
        public Uri? RequestUri { get; private set; }
        public string? UserAgent { get; private set; }
        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            RequestUri = request.RequestUri;
            Integrity = request.Headers.TryGetValues("X-BPP-Integrity", out var values)
                ? values.Single()
                : null;
            Authorization = request.Headers.Authorization?.ToString();
            UserAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"status\":\"ok\",\"server_time_ms\":1780444800000}"
                    ),
                }
            );
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}

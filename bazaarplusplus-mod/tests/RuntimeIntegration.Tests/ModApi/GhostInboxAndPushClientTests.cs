#nullable enable
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BazaarPlusPlus.ModApi.Clients;
using Xunit;

public sealed class GhostInboxAndPushClientTests
{
    [Fact]
    public async Task GhostInboxRouteMatchesContract()
    {
        var requests = new List<(HttpMethod Method, Uri Uri, string? Auth)>();
        var responses = new Queue<HttpResponseMessage>();
        var handler = new StubHandler(
            (req, _) =>
            {
                requests.Add((req.Method, req.RequestUri!, req.Headers.Authorization?.ToString()));
                return Task.FromResult(responses.Dequeue());
            }
        );

        using var session = CreateSession(handler);

        responses.Enqueue(
            Json(
                HttpStatusCode.OK,
                """{"items":[{"id":"abcdefghijklmnopqrstuv","created_at_ms":1785628800000,"expires_at_ms":1786060800000}],"next_cursor":"djE6YWJjOjE","has_more":true}"""
            )
        );
        var page = await session.QueryGhostInboxAsync(
            "bppg1.payload.sig",
            afterCursor: "prev+cursor/1",
            limit: 999,
            CancellationToken.None
        );
        Assert.True(page.Succeeded);
        Assert.Single(page.Items);
        Assert.Equal("abcdefghijklmnopqrstuv", page.Items[0].Id);
        Assert.Equal(1_785_628_800_000L, page.Items[0].CreatedAtUtc.ToUnixTimeMilliseconds());
        Assert.Equal(1_786_060_800_000L, page.Items[0].ExpiresAtUtc.ToUnixTimeMilliseconds());
        Assert.Equal("djE6YWJjOjE", page.NextCursor);
        Assert.True(page.HasMore);

        Assert.Equal(HttpMethod.Get, requests[0].Method);
        Assert.Equal("/ghost-battles/inbox", requests[0].Uri.AbsolutePath);
        Assert.Contains("limit=100", requests[0].Uri.Query, StringComparison.Ordinal);
        Assert.Contains("after=prev%2Bcursor%2F1", requests[0].Uri.Query, StringComparison.Ordinal);
        Assert.Equal("Bearer bppg1.payload.sig", requests[0].Auth);

        responses.Enqueue(
            Json(
                HttpStatusCode.Conflict,
                """{"error":{"code":"account_mismatch","message":"cursor mismatch","retryable":false,"request_id":"r1"}}"""
            )
        );
        var mismatch = await session.QueryGhostInboxAsync(
            "bppg1.payload.sig",
            afterCursor: "foreign",
            limit: 50,
            CancellationToken.None
        );
        Assert.False(mismatch.Succeeded);
        Assert.Equal(409, mismatch.StatusCode);
        Assert.Equal("account_mismatch", mismatch.ErrorCode);

        var rateLimited = Json(
            (HttpStatusCode)429,
            """{"error":{"code":"rate_limited","message":"slow down","retryable":true,"request_id":"r2"}}"""
        );
        rateLimited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(45));
        responses.Enqueue(rateLimited);
        var throttled = await session.QueryGhostInboxAsync(
            "bppg1.payload.sig",
            afterCursor: null,
            limit: 0,
            CancellationToken.None
        );
        Assert.False(throttled.Succeeded);
        Assert.Equal(429, throttled.StatusCode);
        Assert.Equal("rate_limited", throttled.ErrorCode);
        Assert.Equal(45, throttled.RetryAfterSeconds);
        Assert.Contains("limit=1", requests[2].Uri.Query, StringComparison.Ordinal);

        var missingToken = await session.QueryGhostInboxAsync(
            "   ",
            afterCursor: null,
            limit: 10,
            CancellationToken.None
        );
        Assert.False(missingToken.Succeeded);
        Assert.Equal("session_token_required", missingToken.ErrorCode);
        Assert.Equal(3, requests.Count);
    }

    [Fact]
    public async Task GhostResolveSupportsLocatorAndCompositeModes()
    {
        var requests = new List<(HttpMethod Method, string Path, string? Auth, string Body)>();
        var responses = new Queue<HttpResponseMessage>();
        var handler = new StubHandler(
            async (req, _) =>
            {
                var body = await req.Content!.ReadAsStringAsync().ConfigureAwait(false);
                requests.Add(
                    (
                        req.Method,
                        req.RequestUri!.AbsolutePath,
                        req.Headers.Authorization?.ToString(),
                        body
                    )
                );
                return responses.Dequeue();
            }
        );

        using var session = CreateSession(handler);

        const string battleResponse = """
            {
              "battle": {
                "battle_id": "battle-42",
                "bundle_id": "01J00000000000000000000042",
                "recorded_at_ms": 1785628700000,
                "day": 10,
                "hour": 18,
                "result": "win",
                "winner_combatant_id": "Player",
                "is_final_battle": true,
                "player": {
                  "account_id": "uploader-1",
                  "display_name": "Challenger",
                  "hero_name": "Vanessa",
                  "rank": "Legend",
                  "rating": 1500
                },
                "opponent": {
                  "account_id": "local-1",
                  "hero_name": "Pygmalien",
                  "level": 12,
                  "prestige": 8,
                  "victories": 7
                },
                "download_url": "https://r2.example/bundles/2026-08-02/01J00000000000000000000042.bundle?X-Amz-Expires=900",
                "download_expires_at_ms": 1785629600000
              }
            }
            """;

        responses.Enqueue(Json(HttpStatusCode.OK, battleResponse));
        var byLocator = await session.ResolveGhostBattleAsync(
            "bppg1.tok.sig",
            "abcdefghijklmnopqrstuv",
            CancellationToken.None
        );
        Assert.True(byLocator.Succeeded);
        Assert.NotNull(byLocator.Battle);
        Assert.Equal("battle-42", byLocator.Battle!.BattleId);
        Assert.Equal("01J00000000000000000000042", byLocator.Battle.BundleId);
        Assert.Equal("uploader-1", byLocator.Battle.PlayerAccountId);
        Assert.Equal("local-1", byLocator.Battle.OpponentAccountId);

        using (var doc = JsonDocument.Parse(requests[0].Body))
            Assert.Equal("abcdefghijklmnopqrstuv", doc.RootElement.GetProperty("id").GetString());
        Assert.Equal("/ghost-battles/resolve", requests[0].Path);
        Assert.Equal("Bearer bppg1.tok.sig", requests[0].Auth);

        responses.Enqueue(Json(HttpStatusCode.OK, battleResponse));
        var byComposite = await session.ResolveGhostBattleAsync(
            "bppg1.tok.sig",
            "uploader-1",
            "battle-42",
            "01J00000000000000000000042",
            CancellationToken.None
        );
        Assert.True(byComposite.Succeeded);
        using (var doc = JsonDocument.Parse(requests[1].Body))
        {
            Assert.Equal(
                "uploader-1",
                doc.RootElement.GetProperty("uploader_account_id").GetString()
            );
            Assert.Equal("battle-42", doc.RootElement.GetProperty("battle_id").GetString());
            Assert.Equal(
                "01J00000000000000000000042",
                doc.RootElement.GetProperty("bundle_id").GetString()
            );
        }

        responses.Enqueue(
            Json(
                HttpStatusCode.NotFound,
                """{"error":{"code":"not_found","message":"gone","retryable":false,"request_id":"r3"}}"""
            )
        );
        var missing = await session.ResolveGhostBattleAsync(
            "bppg1.tok.sig",
            "abcdefghijklmnopqrstuv",
            CancellationToken.None
        );
        Assert.False(missing.Succeeded);
        Assert.Equal(404, missing.StatusCode);
        Assert.Equal("not_found", missing.ErrorCode);
    }

    [Fact]
    public async Task PushRegisterAndRevokeMatchContract()
    {
        var requests = new List<(HttpMethod Method, string Path, string Body)>();
        var responses = new Queue<HttpResponseMessage>();
        var handler = new StubHandler(
            async (req, _) =>
            {
                var body = await req.Content!.ReadAsStringAsync().ConfigureAwait(false);
                requests.Add((req.Method, req.RequestUri!.AbsolutePath, body));
                return responses.Dequeue();
            }
        );

        using var session = CreateSession(handler);

        responses.Enqueue(
            Json(
                HttpStatusCode.OK,
                """{"generation":"gen_0123456789abcdefgh","expires_at_ms":1788220800000,"registration_version":1}"""
            )
        );
        var registered = await session.RegisterPushAsync(
            new PushRegisterRequest(
                gameToken: "sdk-tok",
                gameAccountId: "9007199254740993",
                installationId: "install_0123456789abcd",
                apnsToken: new string('a', 64),
                revokeHash: new string('b', 64),
                authProvider: "sdk",
                replace: true
            ),
            CancellationToken.None
        );
        Assert.True(registered.Succeeded);
        Assert.Equal("gen_0123456789abcdefgh", registered.Generation);
        Assert.Equal(1_788_220_800_000L, registered.ExpiresAtUtc.ToUnixTimeMilliseconds());
        Assert.Equal(1, registered.RegistrationVersion);

        Assert.Equal(HttpMethod.Post, requests[0].Method);
        Assert.Equal("/push/register", requests[0].Path);
        using (var doc = JsonDocument.Parse(requests[0].Body))
        {
            Assert.Equal("sdk-tok", doc.RootElement.GetProperty("game_token").GetString());
            Assert.Equal(
                "9007199254740993",
                doc.RootElement.GetProperty("game_account_id").GetString()
            );
            Assert.Equal(
                "install_0123456789abcd",
                doc.RootElement.GetProperty("installation_id").GetString()
            );
            Assert.Equal(
                new string('a', 64),
                doc.RootElement.GetProperty("apns_token").GetString()
            );
            Assert.Equal(
                new string('b', 64),
                doc.RootElement.GetProperty("revoke_hash").GetString()
            );
            Assert.Equal("sdk", doc.RootElement.GetProperty("auth_provider").GetString());
            Assert.True(doc.RootElement.GetProperty("replace").GetBoolean());
            Assert.False(doc.RootElement.TryGetProperty("platform", out _));
            Assert.False(doc.RootElement.TryGetProperty("flavor", out _));
        }

        responses.Enqueue(
            Json(
                HttpStatusCode.Conflict,
                """{"error":{"code":"push_device_conflict","message":"conflict","retryable":false,"request_id":"r4"}}"""
            )
        );
        var conflict = await session.RegisterPushAsync(
            new PushRegisterRequest(
                gameToken: "tok",
                gameAccountId: "acct-1",
                installationId: "install_other_00000001",
                apnsToken: new string('c', 64),
                revokeHash: new string('d', 64),
                platform: "Steam",
                flavor: "Paid"
            ),
            CancellationToken.None
        );
        Assert.False(conflict.Succeeded);
        Assert.Equal(409, conflict.StatusCode);
        Assert.Equal("push_device_conflict", conflict.ErrorCode);

        responses.Enqueue(new HttpResponseMessage(HttpStatusCode.NoContent));
        var revokedBySecret = await session.RevokePushByDeviceSecretAsync(
            "install_0123456789abcd",
            "gen_0123456789abcdefgh",
            "secret_0123456789abcdef0123456789abcdef",
            CancellationToken.None
        );
        Assert.True(revokedBySecret.Succeeded);
        Assert.Equal(204, revokedBySecret.StatusCode);
        Assert.Equal(HttpMethod.Delete, requests[2].Method);
        Assert.Equal("/push/register", requests[2].Path);
        using (var doc = JsonDocument.Parse(requests[2].Body))
        {
            Assert.Equal(
                "install_0123456789abcd",
                doc.RootElement.GetProperty("installation_id").GetString()
            );
            Assert.Equal(
                "gen_0123456789abcdefgh",
                doc.RootElement.GetProperty("generation").GetString()
            );
            Assert.Equal(
                "secret_0123456789abcdef0123456789abcdef",
                doc.RootElement.GetProperty("revoke_secret").GetString()
            );
        }

        responses.Enqueue(new HttpResponseMessage(HttpStatusCode.NoContent));
        var revokedByClaim = await session.RevokePushByGameClaimAsync(
            "sdk-tok",
            "9007199254740993",
            string.Empty,
            string.Empty,
            CancellationToken.None,
            authProvider: "sdk"
        );
        Assert.True(revokedByClaim.Succeeded);
        Assert.Equal(HttpMethod.Delete, requests[3].Method);
        using (var doc = JsonDocument.Parse(requests[3].Body))
        {
            Assert.Equal("sdk-tok", doc.RootElement.GetProperty("game_token").GetString());
            Assert.Equal(
                "9007199254740993",
                doc.RootElement.GetProperty("game_account_id").GetString()
            );
            Assert.Equal("sdk", doc.RootElement.GetProperty("auth_provider").GetString());
        }

        // Reject malformed non-22-char generation from server response.
        responses.Enqueue(
            Json(
                HttpStatusCode.OK,
                """{"generation":"too-short","expires_at_ms":1788220800000,"registration_version":1}"""
            )
        );
        var badGen = await session.RegisterPushAsync(
            new PushRegisterRequest(
                gameToken: "sdk-tok",
                gameAccountId: "9007199254740993",
                installationId: "install_0123456789abcd",
                apnsToken: new string('a', 64),
                revokeHash: new string('b', 64),
                authProvider: "sdk"
            ),
            CancellationToken.None
        );
        Assert.False(badGen.Succeeded);
        Assert.Equal("invalid_response", badGen.ErrorCode);
    }

    [Fact]
    public async Task InboxRejectsMalformedLocatorAndResolveDistinguishesRouteNotFound()
    {
        var responses = new Queue<HttpResponseMessage>();
        var handler = new StubHandler((_, _) => Task.FromResult(responses.Dequeue()));
        using var session = CreateSession(handler);

        responses.Enqueue(
            Json(
                HttpStatusCode.OK,
                """{"items":[{"id":"bad-short","created_at_ms":1780000000000,"expires_at_ms":1780432000000}],"next_cursor":null,"has_more":false}"""
            )
        );
        var badInbox = await session.QueryGhostInboxAsync(
            "bppg1.t",
            null,
            50,
            CancellationToken.None
        );
        Assert.False(badInbox.Succeeded);
        Assert.Equal("invalid_response", badInbox.ErrorCode);

        responses.Enqueue(
            Json(
                HttpStatusCode.NotFound,
                """{"error":{"code":"not_found","message":"Route not found","retryable":false}}"""
            )
        );
        var legacy404 = await session.ResolveGhostBattleAsync(
            "bppg1.t",
            "uploader-1",
            "b-1",
            "01J00000000000000000000001",
            CancellationToken.None
        );
        Assert.False(legacy404.Succeeded);
        Assert.Equal(404, legacy404.StatusCode);
        Assert.False(legacy404.IsBattleNotFound);

        responses.Enqueue(
            Json(
                HttpStatusCode.NotFound,
                """{"error":{"code":"not_found","message":"Ghost battle not found or expired","retryable":false}}"""
            )
        );
        var battle404 = await session.ResolveGhostBattleAsync(
            "bppg1.t",
            "uploader-1",
            "b-1",
            "01J00000000000000000000001",
            CancellationToken.None
        );
        Assert.False(battle404.Succeeded);
        Assert.Equal(404, battle404.StatusCode);
        Assert.True(battle404.IsBattleNotFound);
    }

    private static ModApiSession CreateSession(HttpMessageHandler handler) =>
        ModApiSession.TryCreate(
            "https://mod-api-v6.bazaarplusplus.com",
            "6.0.0",
            "ios-arm64",
            "Test",
            TimeSpan.FromSeconds(15),
            handler
        ) ?? throw new InvalidOperationException("valid session");

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send
    ) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => send(request, cancellationToken);
    }
}

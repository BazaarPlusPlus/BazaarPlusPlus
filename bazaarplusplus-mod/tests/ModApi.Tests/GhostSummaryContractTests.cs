#nullable enable
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BazaarPlusPlus.ModApi.Clients;
using Xunit;

public sealed class GhostSummaryContractTests
{
    [Fact]
    public async Task ParsesTheServerGhostSummaryContract()
    {
        string golden;
        using (
            var stream =
                Assembly
                    .GetExecutingAssembly()
                    .GetManifestResourceStream("ModApi.Tests.ghost-summary.response.json")
                ?? throw new InvalidOperationException(
                    "The server-owned Ghost summary contract is missing."
                )
        )
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            golden = reader.ReadToEnd();

        // The server golden owns download_url; compare against it so a signed URL lands
        // as a server-only golden change.
        string goldenDownloadUrl;
        using (var contract = JsonDocument.Parse(golden))
            goldenDownloadUrl = contract
                .RootElement.GetProperty("battles")[0]
                .GetProperty("download_url")
                .GetString()!;

        using var session =
            ModApiSession.TryCreate(
                "https://api.example",
                "1.0.0",
                platformKey: null,
                "GhostSummaryContract",
                TimeSpan.FromSeconds(30),
                new GoldenHandler(golden)
            ) ?? throw new InvalidOperationException("valid session");
        var result = await session.QueryGhostBattlesAgainstMeAsync(
            "account-local",
            200,
            CancellationToken.None
        );

        Assert(result.Succeeded, $"Ghost discovery failed: {result.Error}");
        Assert(
            result.Battles.Count == 1,
            $"Ghost discovery kept {result.Battles.Count} rows from the server contract, expected 1."
        );
        var row = result.Battles[0];
        Expect("BattleId", row.BattleId, "battle-001");
        Expect("BundleId", row.BundleId, "01J00000000000000000000801");
        Expect(
            "RecordedAtUtc",
            row.RecordedAtUtc,
            DateTimeOffset.FromUnixTimeMilliseconds(1789209999000)
        );
        Expect("Day", row.Day, 10);
        Expect("Hour", row.Hour, 18);
        Expect("Result", row.Result, "loss");
        Expect("WinnerCombatantId", row.WinnerCombatantId, "Opponent");
        Expect("IsFinalBattle", row.IsFinalBattle, true);
        Expect("PlayerAccountId", row.PlayerAccountId, "account-uploader");
        Expect("PlayerName", row.PlayerName, "Uploader");
        Expect("PlayerHero", row.PlayerHero, "Vanessa");
        Expect("PlayerRank", row.PlayerRank, "Gold");
        Expect("PlayerRating", row.PlayerRating, 1234);
        Expect("OpponentAccountId", row.OpponentAccountId, "account-local");
        Expect("OpponentHero", row.OpponentHero, "Pygmalien");
        Expect("OpponentLevel", row.OpponentLevel, 10);
        Expect("OpponentPrestige", row.OpponentPrestige, 3);
        Expect("OpponentVictories", row.OpponentVictories, 8);
        Expect(
            "DownloadExpiresAtUtc",
            row.DownloadExpiresAtUtc,
            DateTimeOffset.FromUnixTimeMilliseconds(1789210900000)
        );
        Expect("DownloadUrl", row.DownloadUrl, goldenDownloadUrl);
        Console.WriteLine("GhostSummaryContractTests passed (server golden, 20 consumed fields).");
    }

    [Fact]
    public async Task CreateGhostSessionAndBearerDiscoveryMatchContract()
    {
        var requests = new List<(HttpMethod Method, string Path, string? Auth, string? Body)>();
        var responses = new Queue<HttpResponseMessage>();
        var handler = new CallbackHandler(
            async (req, _) =>
            {
                var body =
                    req.Content == null
                        ? null
                        : await req.Content.ReadAsStringAsync().ConfigureAwait(false);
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

        using var session =
            ModApiSession.TryCreate(
                "https://mod-api-v6.bazaarplusplus.com",
                "6.0.0",
                "windows-x64",
                "Test",
                TimeSpan.FromSeconds(15),
                handler
            ) ?? throw new InvalidOperationException("valid session");

        responses.Enqueue(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"session_token":"bppg1.payload.sig","account_id":"acct-1","expires_at_ms":1789253200000}""",
                    Encoding.UTF8,
                    "application/json"
                ),
            }
        );
        var legacySession = await session.CreateGhostSessionAsync(
            "game-token-1",
            "acct-1",
            "Steam",
            "Paid",
            CancellationToken.None
        );
        Assert(legacySession.Succeeded, "Legacy session exchange must succeed.");
        Expect("SessionToken", legacySession.SessionToken, "bppg1.payload.sig");
        Expect("AccountId", legacySession.AccountId, "acct-1");
        Expect(
            "ExpiresAtUtc",
            legacySession.ExpiresAtUtc,
            DateTimeOffset.FromUnixTimeMilliseconds(1789253200000)
        );

        responses.Enqueue(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"session_token":"bppg1.sdk.sig","account_id":"9007199254740993","expires_at_ms":1789253200000}""",
                    Encoding.UTF8,
                    "application/json"
                ),
            }
        );
        var sdkSession = await session.CreateGhostSessionAsync(
            "sdk-token-1",
            "9007199254740993",
            string.Empty,
            string.Empty,
            CancellationToken.None,
            authProvider: "sdk"
        );
        Assert(sdkSession.Succeeded, "SDK session exchange must succeed.");

        responses.Enqueue(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"battles":[]}""",
                    Encoding.UTF8,
                    "application/json"
                ),
            }
        );
        var query = await session.QueryGhostBattlesAgainstMeAsync(
            "acct-1",
            200,
            CancellationToken.None,
            legacySession.SessionToken
        );
        Assert(query.Succeeded, "Authenticated ghost query must succeed.");

        Expect("LegacyMethod", requests[0].Method, HttpMethod.Post);
        Expect("LegacyPath", requests[0].Path, "/ghost-battles/session");
        using (var doc = JsonDocument.Parse(requests[0].Body!))
        {
            var root = doc.RootElement;
            Expect("LegacyToken", root.GetProperty("game_token").GetString(), "game-token-1");
            Expect("LegacyAccount", root.GetProperty("game_account_id").GetString(), "acct-1");
            Expect("LegacyPlatform", root.GetProperty("platform").GetString(), "Steam");
            Expect("LegacyFlavor", root.GetProperty("flavor").GetString(), "Paid");
            Assert(!root.TryGetProperty("auth_provider", out _), "Legacy omits auth_provider.");
        }

        using (var doc = JsonDocument.Parse(requests[1].Body!))
        {
            var root = doc.RootElement;
            Expect("SdkProvider", root.GetProperty("auth_provider").GetString(), "sdk");
            Assert(!root.TryGetProperty("platform", out _), "SDK omits platform.");
            Assert(!root.TryGetProperty("flavor", out _), "SDK omits flavor.");
        }

        Expect("QueryPath", requests[2].Path, "/ghost-battles");
        Expect("QueryAuth", requests[2].Auth, "Bearer bppg1.payload.sig");
    }

    private static void Expect<T>(string field, T actual, T expected)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new InvalidOperationException(
                $"Ghost summary contract field {field} parsed as '{actual}', expected '{expected}'."
            );
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            Xunit.Assert.Fail(message);
    }

    private sealed class GoldenHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                }
            );
    }

    private sealed class CallbackHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send
    ) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => send(request, cancellationToken);
    }
}

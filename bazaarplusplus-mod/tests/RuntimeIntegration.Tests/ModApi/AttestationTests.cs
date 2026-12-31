using System.Net;
using System.Text;
using BazaarPlusPlus.ModApi;
using BazaarPlusPlus.ModApi.Clients;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RuntimeIntegration.Tests.ModApi;

public sealed class AttestationTests
{
    private const string Challenge =
        """{"challenge_id":"id-7","nonce":"ß-9","expires_at_ms":1798744000000,"server_time_ms":1798743940000}""";
    private const string Session =
        """{"session_token":"token","account_id":"acct","expires_at_ms":1798744300000}""";
    private const string Proof = """{"provider":"sample","nested":{"value":37}}""";

    private sealed class Handler : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Path, JObject Body)> Requests = [];
        public int ChallengeStatus = 200;
        public string ChallengeBody = Challenge;
        public string SessionBody = Session;
        public int SessionStatus = 200;
        public Action? OnChallenge;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken token
        )
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(
                (
                    request.Method,
                    path,
                    JObject.Parse(await request.Content!.ReadAsStringAsync(token))
                )
            );
            var challenge = path == "/attest/challenge";
            if (challenge)
                OnChallenge?.Invoke();
            return new HttpResponseMessage(
                (HttpStatusCode)(challenge ? ChallengeStatus : SessionStatus)
            )
            {
                Content = new StringContent(
                    challenge ? ChallengeBody : SessionBody,
                    Encoding.UTF8,
                    "application/json"
                ),
            };
        }
    }

    private sealed class Signer : IClientAttestationSigner, IAttestationRegistration
    {
        public bool IsAvailable { get; init; } = true;
        public Func<JObject?> Sign = () => JObject.Parse(Proof);
        public (
            ClientAttestationChallenge Challenge,
            string Account,
            string Platform,
            string Version
        )? Input;
        public (string Account, JObject Proof, bool Attested, string? Error)? Completion;

        public Task<JObject?> TryCreateProofAsync(
            ClientAttestationChallenge challenge,
            string accountId,
            string platform,
            string version,
            CancellationToken cancellationToken
        )
        {
            Input = (challenge, accountId, platform, version);
            return Task.FromResult(Sign());
        }

        public Task CompleteAsync(string accountId, JObject proof, bool attested, string? errorCode)
        {
            Completion = (accountId, proof, attested, errorCode);
            return Task.CompletedTask;
        }
    }

    private static async Task<GhostSessionResult> Mint(
        Handler handler,
        Signer? signer,
        CancellationToken token = default
    )
    {
        using var api = ModApiSession.TryCreate(
            "https://api.example",
            "7.3.1",
            "darwin-aarch64",
            "Test",
            TimeSpan.FromSeconds(12),
            handler,
            signer
        )!;
        return await api.CreateGhostSessionAsync("ticket", " acct ", "desktop", "online", token);
    }

    [Fact]
    public async Task Forwards_challenge_and_proof_and_reports_server_acceptance()
    {
        var handler = new Handler { SessionBody = Session[..^1] + ",\"attested\":true}" };
        var signer = new Signer();
        var result = await Mint(handler, signer);
        Assert.True(result.Succeeded);
        Assert.True(result.Attested);
        Assert.Equal(
            new[] { "/attest/challenge", "/ghost-battles/session" },
            handler.Requests.Select(r => r.Path)
        );
        Assert.All(handler.Requests, r => Assert.Equal(HttpMethod.Post, r.Method));
        Assert.True(
            JToken.DeepEquals(
                JObject.Parse("""{"platform":"darwin-aarch64","version":"7.3.1"}"""),
                handler.Requests[0].Body
            )
        );
        Assert.Equal(
            (
                new ClientAttestationChallenge("id-7", "ß-9", 1798744000000, 1798743940000),
                "acct",
                "darwin-aarch64",
                "7.3.1"
            ),
            signer.Input!.Value
        );
        Assert.True(
            JToken.DeepEquals(JObject.Parse(Proof), handler.Requests[1].Body["attestation"])
        );
        Assert.Equal("desktop", (string?)handler.Requests[1].Body["platform"]);
        Assert.True(signer.Completion!.Value.Attested);
        Assert.Equal("acct", signer.Completion.Value.Account);
        Assert.True(JToken.DeepEquals(JObject.Parse(Proof), signer.Completion.Value.Proof));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unavailable_omits_field_and_skips_challenge(bool absent)
    {
        var handler = new Handler();
        var result = await Mint(handler, absent ? null : new Signer { IsAvailable = false });
        Assert.True(result.Succeeded);
        Assert.False(result.Attested);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/ghost-battles/session", request.Path);
        Assert.Null(request.Body.Property("attestation"));
    }

    [Theory]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(200, "malformed")]
    [InlineData(200, "timeout")]
    [InlineData(200, "null")]
    [InlineData(200, "throws")]
    public async Task Optional_failures_continue_without_proof(int status, string reason = "")
    {
        var handler = new Handler { ChallengeStatus = status };
        var signer = new Signer();
        if (reason == "malformed")
            handler.ChallengeBody = "{}";
        if (reason == "timeout")
            handler.OnChallenge = () => throw new TaskCanceledException();
        if (reason == "null")
            signer.Sign = () => null;
        if (reason == "throws")
            signer.Sign = () => throw new InvalidOperationException();
        Assert.True((await Mint(handler, signer)).Succeeded);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("/ghost-battles/session", handler.Requests[1].Path);
        Assert.Null(handler.Requests[1].Body.Property("attestation"));
        Assert.Equal(reason is "null" or "throws", signer.Input.HasValue);
        Assert.Null(signer.Completion);
    }

    [Fact]
    public async Task Caller_cancellation_stops_minting()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new Handler { OnChallenge = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Mint(handler, new Signer(), cancellation.Token)
        );
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("attestation_required")]
    [InlineData("attestation_invalid")]
    [InlineData("attestation_invalid", true)]
    public async Task Denial_preserves_code_and_status(string code, bool legacy = false)
    {
        var handler = new Handler
        {
            SessionStatus = 403,
            SessionBody = legacy
                ? """{"error":"attestation_invalid"}"""
                : $$$"""{"error":{"code":"{{{code}}}"}}""",
        };
        var signer = new Signer();
        var result = await Mint(handler, signer);
        Assert.False(result.Succeeded);
        Assert.False(result.Attested);
        Assert.Equal(403, result.StatusCode);
        Assert.Equal(code, result.ErrorCode);
        Assert.Equal(code, signer.Completion!.Value.Error);
    }
}

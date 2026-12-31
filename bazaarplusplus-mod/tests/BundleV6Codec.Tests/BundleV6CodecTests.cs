#nullable enable
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BazaarPlusPlus.ModApi.Bundle;
using BazaarPlusPlus.TestSupport;
using MessagePack;
using MessagePack.Resolvers;
using Xunit;

public sealed class BundleV6CodecTests
{
    private static readonly string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");

    [Fact]
    public void MessagePackDtoGraphIsPublic()
    {
        var dtoTypes = MessagePackDtoTypes();
        True(dtoTypes.Length > 0, "MessagePack DTO graph is discoverable");
        foreach (var type in dtoTypes)
            True(type.IsPublic, $"MessagePack DTO must be public: {type.FullName}");
    }

    [Fact]
    public void RunPayloadFormattersAreSourceGenerated()
    {
        foreach (var type in MessagePackDtoTypes())
        {
            var formatter = ContractlessStandardResolverAllowPrivate.Instance.GetFormatterDynamic(
                type
            );
            True(
                formatter?.GetType().Assembly == typeof(RunPayloadV6).Assembly,
                $"source-generated formatter for {type.Name}: {formatter?.GetType().FullName}"
            );
        }
    }

    private static Type[] MessagePackDtoTypes() =>
        typeof(RunPayloadV6)
            .Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(RunPayloadV6).Namespace)
            .Where(type =>
                type.GetCustomAttributes(inherit: false)
                    .Any(attribute => attribute.GetType().Name == "MessagePackObjectAttribute")
            )
            .ToArray();

    [Fact]
    public void RunProjectionCarriesFinalPrestige()
    {
        var input = BaseInput();
        input.RunFacts = new RunFactsV6
        {
            Victories = 10,
            Losses = 2,
            Prestige = 20,
        };
        using var manifest = JsonDocument.Parse(BundleV6Codec.Build(input).ManifestBytes);
        var projection = manifest.RootElement.GetProperty("run").GetProperty("projection");
        Equal(20, projection.GetProperty("run").GetProperty("prestige").GetInt32(), "prestige");
    }

    [Fact]
    public void GoldenVector()
    {
        using var manifestJson = JsonDocument.Parse(
            TestInputs.Scratch(Path.Combine(fixtures, "run-only.manifest.json"))
        );
        var root = manifestJson.RootElement;
        var run = root.GetProperty("run");
        var golden = ReadBundle("run-only.bundle.b64");
        var payload = golden[^9..];
        var built = BundleV6Codec.Build(
            new BundleBuildInputV6
            {
                BundleId = root.GetProperty("bundle_id").GetString()!,
                CreatedAtMs = root.GetProperty("created_at_ms").GetInt64(),
                RunId = run.GetProperty("run_id").GetString()!,
                PlayerAccountId = run.GetProperty("player_account_id").GetString()!,
                RunPayload = payload,
            }
        );

        Equal(399, built.Bytes.Length, "golden Bundle length");
        Equal(374, built.ManifestBytes.Length, "golden manifest length");
        Equal(
            "1f8b08000504030201",
            Convert.ToHexString(payload).ToLowerInvariant(),
            "golden Run bytes"
        );
        Equal(
            "fa36bac5ffd14da205936900638c53e39db7e00d5d1bdfe6f7a1c1aa8cbb4ee6",
            built.Sha256Hex,
            "golden Bundle SHA-256"
        );
        Equal(
            "sha-256=:+ja6xf/RTaIFk2kAY4xT45234A1dG9/m96HBqoy7TuY=:",
            built.ContentDigest,
            "golden Content-Digest"
        );
        SequenceEqual(golden, built.Bytes, "golden Bundle bytes");
        True(
            !Encoding
                .UTF8.GetString(built.ManifestBytes)
                .Contains("screenshot", StringComparison.Ordinal),
            "Run-only manifest omits screenshot"
        );
    }

    [Fact]
    public void CorruptFixtures()
    {
        ThrowsReason(
            () => BundleV6Codec.Open(ReadBundle("corrupt-magic.bundle.b64")),
            "invalid_bundle",
            "invalid_prefix"
        );
        ThrowsReason(
            () => BundleV6Codec.Open(ReadBundle("segment-digest-mismatch.bundle.b64")),
            "segment_digest_mismatch",
            "segment_digest_mismatch"
        );
    }

    [Fact]
    public void RoundTrip()
    {
        var battles = Enumerable.Range(0, 30).Select(index => Battle(index, "玩家😀")).ToList();
        var payload = RunPayloadV6Codec.Encode(
            SamplePayload(battles.Select(value => value.BattleId))
        );
        var result = BundleV6Codec.Build(
            new BundleBuildInputV6
            {
                BundleId = "01J00000000000000000000902",
                CreatedAtMs = 1_785_628_800_000,
                RunId = "unicode-run",
                PlayerAccountId = "golden-account",
                Battles = battles,
                RunPayload = payload,
                Screenshot = new BundleScreenshotBuildInputV6
                {
                    Bytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 },
                    ContentType = BundleLimitsV6.JpegContentType,
                    Width = 1600,
                    Height = 900,
                    Quality = 82,
                    CapturedAtMs = 1_785_628_800_001,
                },
            }
        );
        var opened = BundleV6Codec.Open(result.Bytes);
        Equal(30, opened.Manifest.Run.Projection.Battles.Count, "30 Battle projection round-trip");
        Equal(
            "玩家😀",
            opened.Manifest.Run.Projection.Battles[0].Player.DisplayName,
            "Unicode display name"
        );
        Equal(
            "Opponent",
            opened.Manifest.Run.Projection.Battles[1].WinnerCombatantId,
            "winner combatant id round-trip"
        );
        SequenceEqual(payload, opened.RunPayload, "Run segment round-trip");
        SequenceEqual(
            new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 },
            opened.Screenshot!,
            "Screenshot round-trip"
        );
        Equal(82L, opened.Manifest.Screenshot!.Quality, "Screenshot quality round-trip");
    }

    [Fact]
    public void InvalidInputs()
    {
        var valid = Battle(0, "Player");
        ThrowsReason(
            () =>
                BuildWith(
                    Enumerable.Range(0, 31).Select(index => Battle(index, "Player")).ToList()
                ),
            "invalid_bundle",
            "too_many_battles"
        );
        ThrowsReason(
            () => BuildWith(new[] { valid, Battle(0, "Player") }),
            "invalid_bundle",
            "manifest_schema_invalid"
        );

        var wrongPlayer = Battle(1, "Player");
        wrongPlayer.Player.AccountId = "someone-else";
        ThrowsReason(
            () => BuildWith(new[] { wrongPlayer }),
            "invalid_bundle",
            "manifest_schema_invalid"
        );

        var invalidId = Battle(1, "Player");
        invalidId.BattleId = "bad/id";
        ThrowsReason(
            () => BuildWith(new[] { invalidId }),
            "invalid_bundle",
            "manifest_schema_invalid"
        );

        var nullName = Battle(1, "Player");
        nullName.Player.DisplayName = null!;
        ThrowsReason(
            () => BuildWith(new[] { nullName }),
            "invalid_bundle",
            "manifest_schema_invalid"
        );

        var nullWinner = Battle(1, "Player");
        nullWinner.WinnerCombatantId = null!;
        ThrowsReason(
            () => BuildWith(new[] { nullWinner }),
            "invalid_bundle",
            "manifest_schema_invalid"
        );

        var nullLoser = Battle(1, "Player");
        nullLoser.LoserCombatantId = null!;
        ThrowsReason(
            () => BuildWith(new[] { nullLoser }),
            "invalid_bundle",
            "manifest_schema_invalid"
        );

        var negativeDay = Battle(1, "Player");
        negativeDay.Day = -1;
        ThrowsReason(
            () => BuildWith(new[] { negativeDay }),
            "invalid_bundle",
            "manifest_schema_invalid"
        );

        ThrowsReason(
            () =>
                BuildWith(
                    Array.Empty<BundleBattleProjectionV6>(),
                    new byte[BundleLimitsV6.MaxRunBytes + 1]
                ),
            "invalid_bundle",
            "run_too_large"
        );
        var maximumRun = BuildWith(
            Array.Empty<BundleBattleProjectionV6>(),
            new byte[BundleLimitsV6.MaxRunBytes]
        );
        Equal(
            BundleLimitsV6.MaxRunBytes,
            maximumRun.Manifest.Run.Payload.Length,
            "maximum Run accepted"
        );

        ThrowsReason(
            () =>
                BundleV6Codec.Build(
                    BaseInput(
                        screenshot: new BundleScreenshotBuildInputV6
                        {
                            Bytes = new byte[BundleLimitsV6.MaxScreenshotBytes + 1],
                            Width = 1,
                            Height = 1,
                            Quality = 1,
                        }
                    )
                ),
            "invalid_bundle",
            "screenshot_too_large"
        );
        var maximumScreenshot = BundleV6Codec.Build(
            BaseInput(
                screenshot: new BundleScreenshotBuildInputV6
                {
                    Bytes = new byte[BundleLimitsV6.MaxScreenshotBytes],
                    Width = 1,
                    Height = 1,
                    Quality = 1,
                }
            )
        );
        Equal(
            BundleLimitsV6.MaxScreenshotBytes,
            maximumScreenshot.Manifest.Screenshot!.Length,
            "maximum Screenshot accepted"
        );
    }

    [Fact]
    public void ReaderBoundsAndUnknownFields()
    {
        Equal(8_388_607, BundleLimitsV6.MaxBundleBytes, "Bundle limit");
        Equal(2_097_152, BundleLimitsV6.MaxManifestBytes, "manifest limit");
        Equal(2_097_151, BundleLimitsV6.MaxRunBytes, "Run limit");
        Equal(1_048_576, BundleLimitsV6.MaxScreenshotBytes, "Screenshot limit");
        Equal(524_288, BundleLimitsV6.MaxProjectionBytes, "projection limit");

        var payload = new byte[] { 1 };
        var payloadDigest = BundleV6Codec.ComputeSha256Hex(payload);
        var minimal = MinimalManifest(payloadDigest);
        var withUnknown = minimal[..^1] + ",\"future\":{\"accepted\":true}}";
        var opened = BundleV6Codec.Open(RawBundle(withUnknown, payload));
        Equal("reader-run", opened.Manifest.Run.RunId, "unknown manifest fields ignored");

        var oversizedProjection = minimal.Replace(
            "\"run\":{},\"battles\":[]",
            "\"run\":{},\"battles\":[],\"future\":\""
                + new string('x', BundleLimitsV6.MaxProjectionBytes)
                + "\"",
            StringComparison.Ordinal
        );
        ThrowsReason(
            () => BundleV6Codec.Open(RawBundle(oversizedProjection, payload)),
            "invalid_bundle",
            "projection_too_large"
        );

        var trailing = RawBundle(minimal, new byte[] { 1, 2 });
        ThrowsReason(
            () => BundleV6Codec.Open(trailing),
            "invalid_bundle",
            "undeclared_trailing_bytes"
        );

        var tooLarge = new byte[BundleLimitsV6.MaxBundleBytes + 1];
        ThrowsReason(() => BundleV6Codec.Open(tooLarge), "bundle_too_large", "bundle_too_large");

        var exactManifest = PadUnknownRootToLength(minimal, BundleLimitsV6.MaxManifestBytes);
        Equal(
            BundleLimitsV6.MaxManifestBytes,
            Encoding.UTF8.GetByteCount(exactManifest),
            "exact maximum manifest construction"
        );
        BundleV6Codec.Open(RawBundle(exactManifest, payload));

        var tooLongManifest = RawBundle(exactManifest + " ", payload);
        ThrowsReason(
            () => BundleV6Codec.Open(tooLongManifest),
            "invalid_bundle",
            "manifest_too_large"
        );
    }

    [Fact]
    public void Ulids()
    {
        var generator = new UlidV6Generator(() => 0, bytes => Array.Clear(bytes));
        var first = generator.Next();
        var second = generator.Next();
        Equal("00000000000000000000000000", first, "deterministic zero ULID");
        True(UlidV6Generator.IsCanonical(first), "canonical ULID");
        True(string.CompareOrdinal(first, second) < 0, "same-clock ULIDs are monotonic");
        True(!UlidV6Generator.IsCanonical("01j00000000000000000000000"), "lowercase ULID rejected");
    }

    [Fact]
    public void RunPayloadRoundTrip()
    {
        var payload = GoldenPayload();
        var encoded = RunPayloadV6Codec.Encode(payload);
        var decoded = RunPayloadV6Codec.Decode(encoded);
        Equal(payload.RunId, decoded.RunId, "Run payload Run ID");
        Equal(payload.PlayerAccountId, decoded.PlayerAccountId, "Run payload player ID");
        Equal("战斗", decoded.Events[0].Kind, "Run payload Unicode");
        Equal("battle-000", decoded.ReplayableBattleIds[0], "Run payload replayable IDs");
        if (Environment.GetEnvironmentVariable("BPP_UPDATE_GOLDENS") == "1")
        {
            File.WriteAllText(
                Path.Combine(
                    TestInputs.RepoRoot,
                    "tests/BundleV6Codec.Tests/fixtures/run-payload-v6.fixture.b64"
                ),
                Convert.ToBase64String(encoded) + "\n"
            );
            Console.WriteLine("Rewrote run-payload-v6.fixture.b64; review it with git diff.");
            return;
        }
        var golden = Convert.FromBase64String(
            TestInputs.Scratch(Path.Combine(fixtures, "run-payload-v6.fixture.b64")).Trim()
        );
        // Gzip headers and deflate output vary by OS/runtime. The wire contract is
        // the decompressed MessagePack, including every field and its encoding.
        SequenceEqual(Ungzip(golden), Ungzip(encoded), "stable Run payload MessagePack fixture");
        var goldenDecoded = RunPayloadV6Codec.Decode(golden);
        SequenceEqual(
            Ungzip(golden),
            Ungzip(RunPayloadV6Codec.Encode(goldenDecoded)),
            "golden Run payload decode and re-encode"
        );

        var untyped = MessagePackSerializerOptions.Standard.WithResolver(
            PrimitiveObjectResolver.Instance
        );
        var graph = (object[])MessagePackSerializer.Deserialize<object>(Ungzip(golden), untyped);
        var futureBattle = (object[])((object[])graph[5])[0];
        var replaySlots = (object[])futureBattle[4];
        futureBattle[4] = replaySlots.Append("future").ToArray();
        var future = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        True(
            RunBundleV6Contract.IsReplayable(future.Battles[0]),
            "a replay with an unknown trailing key stays replayable"
        );
        Equal(12, future.Battles[0].Replay!.PlayerAttributes!["HealthRegen"], "known keys decode");

        futureBattle[4] = replaySlots.Take(4).ToArray();
        var earlier = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        True(
            RunBundleV6Contract.IsReplayable(earlier.Battles[0]),
            "a replay without the player attributes stays replayable"
        );
        True(earlier.Battles[0].Replay!.PlayerAttributes == null, "an absent key decodes as null");
        True(earlier.Battles[0].Replay!.PlayerStash == null, "an absent stash decodes as null");

        futureBattle[4] = replaySlots.Take(5).ToArray();
        var beforeStash = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        True(
            RunBundleV6Contract.IsReplayable(beforeStash.Battles[0])
                && beforeStash.Battles[0].Replay!.PlayerStash == null
                && beforeStash.Battles[0].Replay!.PlayerUnlockedHandSockets == null
                && beforeStash.Battles[0].Replay!.PlayerUnlockedStashSockets == null
                && beforeStash.Battles[0].Replay!.PlayerAttributes!["HealthRegen"] == 12,
            "a replay without the stash stays replayable and decodes the stash and sockets as null"
        );
        futureBattle[4] = replaySlots.Take(6).ToArray();
        var beforeSockets = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        True(
            RunBundleV6Contract.IsReplayable(beforeSockets.Battles[0])
                && beforeSockets.Battles[0].Replay!.PlayerStash![0].InstanceId == "itm_stash"
                && beforeSockets.Battles[0].Replay!.PlayerUnlockedHandSockets == null
                && beforeSockets.Battles[0].Replay!.PlayerUnlockedStashSockets == null,
            "a replay without unlocked sockets stays replayable and decodes them as null"
        );
        futureBattle[4] = replaySlots.Take(7).ToArray();
        var beforeStashSockets = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        True(
            RunBundleV6Contract.IsReplayable(beforeStashSockets.Battles[0])
                && beforeStashSockets.Battles[0].Replay!.PlayerUnlockedHandSockets == 0x1F8
                && beforeStashSockets.Battles[0].Replay!.PlayerUnlockedStashSockets == null,
            "a replay with only hand unlocked sockets stays replayable and decodes stash sockets as null"
        );
        Equal(
            "itm_stash",
            future.Battles[0].Replay!.PlayerStash![0].InstanceId,
            "the stash decodes past an unknown trailing key"
        );
        Equal(
            0x1F8,
            future.Battles[0].Replay!.PlayerUnlockedHandSockets,
            "unlocked hand sockets decode past an unknown trailing key"
        );
        Equal(
            0x3FF,
            future.Battles[0].Replay!.PlayerUnlockedStashSockets,
            "unlocked stash sockets decode past an unknown trailing key"
        );
        futureBattle[4] = replaySlots;

        var goldenCardSets = goldenDecoded.Battles[0].Snapshots!.CardSets;
        True(
            goldenCardSets[0].Items[0].HiddenTags!.SequenceEqual(["Burn", "Damage"]),
            "populated BattleCardV6.HiddenTags round-trips"
        );
        True(
            goldenCardSets[1].Items[0].HiddenTags != null
                && goldenCardSets[1].Items[0].HiddenTags!.Count == 0,
            "empty BattleCardV6.HiddenTags stays empty list distinct from null"
        );
        True(
            goldenCardSets[2].Items[0].HiddenTags == null,
            "null BattleCardV6.HiddenTags stays null"
        );
        True(
            goldenDecoded.Battles[0].Replay!.PlayerStash![0].HiddenTags!.SequenceEqual(["Quest"]),
            "PlayerStash BattleCardV6.HiddenTags round-trips"
        );

        var snapshots = (object[])futureBattle[3];
        var cardSets = (object[])snapshots[0];
        var firstSet = (object[])cardSets[0];
        var firstSetItems = (object[])firstSet[3];
        var originalCard = (object[])firstSetItems[0];
        firstSetItems[0] = originalCard.Take(11).ToArray();
        var beforeHiddenTags = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        True(
            RunBundleV6Contract.IsReplayable(beforeHiddenTags.Battles[0])
                && beforeHiddenTags.Battles[0].Snapshots!.CardSets[0].Items[0].HiddenTags == null,
            "a BattleCardV6 without key 11 stays replayable and decodes HiddenTags as null"
        );
        firstSetItems[0] = originalCard.Append("future").ToArray();
        var futureCard = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        True(
            RunBundleV6Contract.IsReplayable(futureCard.Battles[0])
                && futureCard
                    .Battles[0]
                    .Snapshots!.CardSets[0]
                    .Items[0]
                    .HiddenTags!.SequenceEqual(["Burn", "Damage"]),
            "a BattleCardV6 with an unknown trailing key stays replayable and keeps HiddenTags"
        );
        firstSetItems[0] = originalCard;

        var run = (object[])graph[3];
        graph[3] = run.Append("future").ToArray();
        var futureRun = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        Equal("Online", futureRun.Run.BuildChannel, "known Run keys decode past an unknown one");
        Equal("server-build-13176", futureRun.Run.ServerBuildId, "the server build id decodes");
        Equal("6.0.0", futureRun.Run.BundlerVersion, "the bundler version decodes");
        Equal("desktop", futureRun.Run.Platform, "the host platform decodes");
        Equal(1250, futureRun.Run.PlayerPeakRating, "starting account peak");
        Equal(1250, futureRun.Run.FinalPlayerPeakRating, "final account peak");
        graph[3] = run.Take(26).ToArray();
        var beforePeaks = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        True(
            beforePeaks.Run.PlayerPeakRating == null
                && beforePeaks.Run.FinalPlayerPeakRating == null,
            "absent account peaks decode as null"
        );
        graph[3] = run.Take(24).ToArray();
        var withoutProvenance = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        Equal(
            "server-build-13176",
            withoutProvenance.Run.ServerBuildId,
            "a 24-slot Run keeps its game version"
        );
        True(
            withoutProvenance.Run.BundlerVersion == null && withoutProvenance.Run.Platform == null,
            "absent provenance keys decode as null"
        );
        graph[3] = run.Take(22).ToArray();
        var earlierRun = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph, untyped))
        );
        Equal("Online", earlierRun.Run.BuildChannel, "a Run without the game version decodes");
        True(
            earlierRun.Run.ServerBuildId == null
                && earlierRun.Run.GameDataEtag == null
                && earlierRun.Run.BundlerVersion == null
                && earlierRun.Run.Platform == null,
            "absent game version and provenance keys decode as null"
        );
        graph[3] = run;

        var stream = RunPayloadV6Codec.Decode(golden).MessageStream!;
        Equal(2, stream.Count, "the golden carries a message and its command");
        Equal(stream[0].Seq, stream[1].RespondsToSeq, "the message names the command it answers");
        True(stream[1].Message!.Length > 255, "a message uses the 16-bit binary length");
        var futureRoot = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph.Append("future").ToArray(), untyped))
        );
        Equal(2, futureRoot.MessageStream!.Count, "known root keys decode past an unknown one");
        var earlierRoot = RunPayloadV6Codec.Decode(
            Gzip(MessagePackSerializer.Serialize<object>(graph.Take(8).ToArray(), untyped))
        );
        Equal("battle-000", earlierRoot.ReplayableBattleIds[0], "a root without key 8 decodes");
        True(earlierRoot.MessageStream == null, "an absent message stream decodes as null");
    }

    private static byte[] Ungzip(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }

    [Fact]
    public void EnvironmentIntegrityRoundTripsWithoutChangingLegacyManifests()
    {
        var input = BaseInput();
        var legacy = BundleV6Codec.Build(input);
        using var json = JsonDocument.Parse(legacy.ManifestBytes);
        Assert.False(json.RootElement.TryGetProperty("environment_integrity", out _));
        Assert.Null(BundleV6Codec.Open(legacy.Bytes).Manifest.EnvironmentIntegrity);
        Assert.Null(OpenIntegrity("null"));

        input.EnvironmentIntegrity = new() { Verdict = "clean", Stage = "startup" };
        var clean = BundleV6Codec
            .Open(BundleV6Codec.Build(input).Bytes)
            .Manifest.EnvironmentIntegrity!;
        Assert.Equal("clean", clean.Verdict);
        Assert.Equal("startup", clean.Stage);
        Assert.False(clean.HasMinisignVerification);
        Assert.Empty(clean.Findings);

        input.EnvironmentIntegrity = new()
        {
            Verdict = "dirty",
            Stage = "action",
            HasMinisignVerification = true,
            Findings =
            [
                new() { Code = "extra_plugin_file", Detail = "Ab_3-x.dll" },
                new() { Code = "probe_error", Detail = "" },
            ],
        };
        var built = BundleV6Codec.Build(input);
        using var dirtyJson = JsonDocument.Parse(built.ManifestBytes);
        Assert.False(
            dirtyJson
                .RootElement.GetProperty("environment_integrity")
                .GetProperty("findings")[1]
                .TryGetProperty("detail", out _)
        );
        var dirty = BundleV6Codec.Open(built.Bytes).Manifest.EnvironmentIntegrity!;
        Assert.Equal(1, dirty.SchemaVersion);
        Assert.Equal("dirty", dirty.Verdict);
        Assert.Equal("action", dirty.Stage);
        Assert.True(dirty.HasMinisignVerification);
        Assert.Equal("extra_plugin_file", dirty.Findings[0].Code);
        Assert.Equal("Ab_3-x.dll", dirty.Findings[0].Detail);
        Assert.Equal("probe_error", dirty.Findings[1].Code);
        Assert.Null(dirty.Findings[1].Detail);
    }

    private static BundleEnvironmentIntegrityV6? OpenIntegrity(string report)
    {
        byte[] payload = [37];
        var manifest =
            MinimalManifest(BundleV6Codec.ComputeSha256Hex(payload))[..^1]
            + ",\"environment_integrity\":"
            + report
            + "}";
        return BundleV6Codec.Open(RawBundle(manifest, payload)).Manifest.EnvironmentIntegrity;
    }

    [Theory]
    [InlineData("schema_version", "2")]
    [InlineData("verdict", "\"unknown\"")]
    [InlineData("stage", "\"seal\"")]
    [InlineData("has_minisign_verification", "1")]
    [InlineData("findings", "null")]
    [InlineData("findings", "[{\"code\":\"unknown\"}]")]
    [InlineData("findings", "[{\"code\":\"probe_error\",\"detail\":\"a/b\"}]")]
    [InlineData("findings", "[{\"code\":\"probe_error\",\"detail\":\"\"}]")]
    public void EnvironmentIntegrityRejectsInvalidWireValues(string field, string raw) =>
        RejectIntegrityField(field, raw);

    private static void RejectIntegrityField(string field, string raw)
    {
        var report = System.Text.Json.Nodes.JsonNode.Parse(
            """
            {"schema_version":1,"verdict":"dirty","stage":"action","has_minisign_verification":true,"findings":[]}
            """
        )!;
        report[field] = System.Text.Json.Nodes.JsonNode.Parse(raw);
        ThrowsReason(
            () => OpenIntegrity(report.ToJsonString()),
            "invalid_bundle",
            "manifest_schema_invalid"
        );
    }

    [Fact]
    public void EnvironmentIntegrityEnforcesLimits()
    {
        var input = BaseInput();
        var finding = new BundleEnvironmentIntegrityFindingV6
        {
            Code = "probe_error",
            Detail = new string('a', 64),
        };
        var report = new BundleEnvironmentIntegrityV6
        {
            Verdict = "dirty",
            Stage = "action",
            Findings = Enumerable.Repeat(finding, 16).ToArray(),
        };
        input.EnvironmentIntegrity = report;
        Assert.Equal(
            16,
            BundleV6Codec
                .Open(BundleV6Codec.Build(input).Bytes)
                .Manifest.EnvironmentIntegrity!.Findings.Count
        );
        void Reject() =>
            ThrowsReason(
                () => BundleV6Codec.Build(input),
                "invalid_bundle",
                "manifest_schema_invalid"
            );
        finding.Detail += "b";
        Reject();
        finding.Detail = "path/file";
        Reject();
        finding.Detail = null;
        report.Findings = Enumerable.Repeat(finding, 17).ToArray();
        Reject();
        RejectIntegrityField(
            "findings",
            "[" + string.Join(",", Enumerable.Repeat("{\"code\":\"probe_error\"}", 17)) + "]"
        );
        report.Findings = [finding];
        finding.Code = "invalid";
        Reject();
        finding.Code = "probe_error";
        report.Verdict = "invalid";
        Reject();
        report.Verdict = "clean";
        report.SchemaVersion = 2;
        Reject();
    }

    [Fact]
    public void BundleManifestProvenanceRoundTripAndValidation()
    {
        var payload = new byte[] { 1 };
        var digest = BundleV6Codec.ComputeSha256Hex(payload);

        var minimal = BundleV6Codec.Build(
            new BundleBuildInputV6
            {
                BundleId = "01J00000000000000000000951",
                CreatedAtMs = 1_785_628_800_000,
                RunId = "prov-run-1",
                PlayerAccountId = "prov-account",
                RunPayload = payload,
            }
        );
        var minimalText = Encoding.UTF8.GetString(minimal.ManifestBytes);
        True(
            !minimalText.Contains("\"bundler_version\"", StringComparison.Ordinal)
                && !minimalText.Contains("\"platform\"", StringComparison.Ordinal),
            "omitted provenance fields are not written to the manifest"
        );
        var openedMinimal = BundleV6Codec.Open(minimal.Bytes);
        True(
            openedMinimal.Manifest.BundlerVersion == null
                && openedMinimal.Manifest.Platform == null,
            "omitted provenance fields open as null"
        );

        var stamped = BundleV6Codec.Build(
            new BundleBuildInputV6
            {
                BundleId = "01J00000000000000000000952",
                CreatedAtMs = 1_785_628_800_000,
                BundlerVersion = " 6.5.0 ",
                Platform = " android ",
                RunId = "prov-run-2",
                PlayerAccountId = "prov-account",
                RunPayload = payload,
            }
        );
        var openedStamped = BundleV6Codec.Open(stamped.Bytes);
        Equal("6.5.0", openedStamped.Manifest.BundlerVersion, "bundler_version round-trips");
        Equal("android", openedStamped.Manifest.Platform, "platform round-trips");

        var nullManifest =
            MinimalManifest(digest)[..^1] + ",\"bundler_version\":null,\"platform\":null}";
        var openedNull = BundleV6Codec.Open(RawBundle(nullManifest, payload));
        True(
            openedNull.Manifest.BundlerVersion == null && openedNull.Manifest.Platform == null,
            "explicit null provenance fields open as null"
        );

        var wrongType = MinimalManifest(digest)[..^1] + ",\"bundler_version\":123}";
        ThrowsReason(
            () => BundleV6Codec.Open(RawBundle(wrongType, payload)),
            "invalid_bundle",
            "manifest_schema_invalid"
        );

        var tooLong = new string('x', 257);
        ThrowsReason(
            () =>
                BundleV6Codec.Build(
                    new BundleBuildInputV6
                    {
                        BundleId = "01J00000000000000000000953",
                        CreatedAtMs = 1_785_628_800_000,
                        Platform = tooLong,
                        RunId = "prov-run-3",
                        PlayerAccountId = "prov-account",
                        RunPayload = payload,
                    }
                ),
            "invalid_bundle",
            "manifest_schema_invalid"
        );
    }

    [Fact]
    public void RunPayloadFailureBoundaries()
    {
        True(
            !RunPayloadV6Codec.TryDecode(new byte[] { 0x1F }, out _, out var shortReason)
                && shortReason == "run_payload_empty",
            "short payload keeps its closed empty reason"
        );

        var versionFour = SamplePayload(Array.Empty<string>());
        versionFour.PayloadFormatVersion = 4;
        var options = MessagePackSerializerOptions
            .Standard.WithResolver(ContractlessStandardResolverAllowPrivate.Instance)
            .WithSecurity(MessagePackSecurity.UntrustedData);
        var versionFourBytes = Gzip(MessagePackSerializer.Serialize(versionFour, options));
        True(
            !RunPayloadV6Codec.TryDecode(versionFourBytes, out _, out var versionReason)
                && versionReason == "unsupported_run_payload_version",
            "wrong Run payload version keeps its closed reason"
        );

        var oversizedBytes = Gzip(new byte[RunPayloadV6Codec.MaxDecompressedBytes + 1]);
        True(
            !RunPayloadV6Codec.TryDecode(oversizedBytes, out _, out var sizeReason)
                && sizeReason == "run_payload_decompressed_too_large",
            "decompressed Run payload limit is enforced before MessagePack decoding"
        );
    }

    private static byte[] Gzip(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(bytes, 0, bytes.Length);
        return output.ToArray();
    }

    [Fact]
    public void RunBundleContract()
    {
        var battle = ReplayBattle("battle-contract");
        var payload = SamplePayload(new[] { battle.BattleId });
        payload.Battles.Add(battle);
        var built = BundleV6Codec.Build(
            new BundleBuildInputV6
            {
                BundleId = "01J00000000000000000000905",
                CreatedAtMs = 1_785_628_800_000,
                RunId = payload.RunId,
                PlayerAccountId = payload.PlayerAccountId,
                RunPayload = RunPayloadV6Codec.Encode(payload),
            }
        );

        var opened = RunBundleV6Contract.Open(built.Bytes);
        True(opened.Succeeded, "Run Bundle contract opens a self-consistent bundle");
        True(
            opened.Value!.TryGetReplayableBattle(battle.BattleId, out var replayable),
            "Run Bundle contract resolves a replayable battle"
        );
        Equal(battle.BattleId, replayable!.BattleId, "resolved replayable battle ID");

        var identityMismatch = BundleV6Codec.Build(
            new BundleBuildInputV6
            {
                BundleId = "01J00000000000000000000906",
                CreatedAtMs = 1_785_628_800_000,
                RunId = "different-run",
                PlayerAccountId = payload.PlayerAccountId,
                RunPayload = RunPayloadV6Codec.Encode(payload),
            }
        );
        Equal(
            RunBundleOpenFailureKind.RunIdentityMismatch,
            RunBundleV6Contract.Open(identityMismatch.Bytes).FailureKind,
            "manifest/payload identity mismatch classification"
        );

        var missingLabel = ReplayBattle("missing-label");
        missingLabel.Snapshots!.CardSets.RemoveAt(0);
        True(!RunBundleV6Contract.IsReplayable(missingLabel), "missing card-set label rejected");

        var duplicateLabel = ReplayBattle("duplicate-label");
        duplicateLabel.Snapshots!.CardSets[3].Label = "player_hand";
        True(
            !RunBundleV6Contract.IsReplayable(duplicateLabel),
            "duplicate card-set label rejected"
        );

        var extraLabel = ReplayBattle("extra-label");
        extraLabel.Snapshots!.CardSets.Add(new BattleCardSetV6 { Label = "future" });
        True(!RunBundleV6Contract.IsReplayable(extraLabel), "extra card set rejected");

        var emptyPhase = ReplayBattle("empty-phase");
        emptyPhase.Replay!.CombatMessageBytes = Array.Empty<byte>();
        True(!RunBundleV6Contract.IsReplayable(emptyPhase), "empty replay phase rejected");

        var nilCardSets = ReplayBattle("nil-card-sets");
        nilCardSets.Snapshots!.CardSets = null!;
        True(!RunBundleV6Contract.IsReplayable(nilCardSets), "nil card sets rejected");

        opened.Value.Payload.ReplayableBattleIds = null!;
        True(
            !opened.Value.TryGetReplayableBattle(battle.BattleId, out _),
            "nil replayable-battle IDs rejected"
        );
        opened.Value.Payload.ReplayableBattleIds = [battle.BattleId];
        opened.Value.Payload.Battles = null!;
        True(!opened.Value.TryGetReplayableBattle(battle.BattleId, out _), "nil battles rejected");
    }

    private static RunBattleV6 ReplayBattle(string battleId) =>
        new()
        {
            BattleId = battleId,
            Snapshots = new BattleCardSnapshotsV6
            {
                CardSets =
                [
                    new BattleCardSetV6 { Label = "player_hand", Status = "Captured" },
                    new BattleCardSetV6 { Label = "player_skills", Status = "Captured" },
                    new BattleCardSetV6 { Label = "opponent_hand", Status = "Captured" },
                    new BattleCardSetV6 { Label = "opponent_skills", Status = "Captured" },
                ],
            },
            Replay = new BattleReplayV6
            {
                SpawnMessageBytes = new byte[] { 1 },
                CombatMessageBytes = new byte[] { 2 },
                DespawnMessageBytes = new byte[] { 3 },
            },
        };

    private static BundleBuildResultV6 BuildWith(
        IReadOnlyList<BundleBattleProjectionV6> battles,
        byte[]? payload = null
    ) => BundleV6Codec.Build(BaseInput(battles, payload));

    private static BundleBuildInputV6 BaseInput(
        IReadOnlyList<BundleBattleProjectionV6>? battles = null,
        byte[]? payload = null,
        BundleScreenshotBuildInputV6? screenshot = null
    ) =>
        new()
        {
            BundleId = "01J00000000000000000000903",
            CreatedAtMs = 1_785_628_800_000,
            RunId = "test-run",
            PlayerAccountId = "golden-account",
            Battles = battles ?? Array.Empty<BundleBattleProjectionV6>(),
            RunPayload = payload ?? new byte[] { 1 },
            Screenshot = screenshot,
        };

    private static BundleBattleProjectionV6 Battle(int index, string displayName) =>
        new()
        {
            BattleId = $"battle-{index:000}",
            RecordedAtMs = 1_785_628_700_000 + index,
            Day = 10,
            Hour = index,
            EncounterId = null,
            CombatKind = "pvp",
            Result = index % 2 == 0 ? "win" : "loss",
            WinnerCombatantId = index % 2 == 0 ? "Player" : "Opponent",
            LoserCombatantId = index % 2 == 0 ? "Opponent" : "Player",
            IsFinalBattle = index == 29,
            Player = new BundleCombatantProjectionV6
            {
                AccountId = "golden-account",
                DisplayName = displayName,
                HeroId = null,
                HeroName = "Vanessa",
                Rank = "Gold",
                Rating = 1234,
                Level = 10,
                Prestige = 2,
                Victories = 9,
            },
            Opponent = new BundleCombatantProjectionV6
            {
                AccountId = $"opponent-{index:000}",
                DisplayName = "Opponent",
                HeroId = null,
                HeroName = "Pygmalien",
                Rank = "Gold",
                Rating = 1200,
                Level = 10,
                Prestige = 3,
                Victories = 8,
            },
        };

    private static RunPayloadV6 SamplePayload(IEnumerable<string> battleIds) =>
        new()
        {
            RunId = "payload-run",
            PlayerAccountId = "golden-account",
            Run = new RunFactsV6
            {
                Hero = "Vanessa",
                GameMode = "Ranked",
                StartedAtMs = 1_785_715_200_000,
                EndedAtMs = 1_785_717_000_000,
                Status = "completed",
                ModVersion = "6.0.0",
            },
            Events = new List<RunEventV6>
            {
                new()
                {
                    Seq = 1,
                    TimestampMs = 1_785_715_260_000,
                    Kind = "战斗",
                    PayloadJson = "{\"ok\":true}",
                },
            },
            ReplayableBattleIds = battleIds.ToList(),
            Degradation = new PayloadDegradationV6(),
        };

    private static RunPayloadV6 GoldenPayload()
    {
        var payload = SamplePayload(new[] { "battle-000" });
        payload.Run.Seed = 123456;
        payload.Run.Day = 10;
        payload.Run.Hour = 2;
        payload.Run.Victories = 1;
        payload.Run.Losses = 0;
        payload.Run.PlayerRank = "Gold";
        payload.Run.PlayerRating = 1200;
        payload.Run.FinalPlayerRank = "Legendary";
        payload.Run.FinalPlayerRating = 1234;
        payload.Run.FinalPlayerRatingDelta = 34;
        payload.Run.PlayerPeakRating = 1250;
        payload.Run.FinalPlayerPeakRating = 1250;
        payload.Run.MaxHealth = 2500;
        payload.Run.Prestige = 3;
        payload.Run.Level = 11;
        payload.Run.Income = 8;
        payload.Run.Gold = 17;
        payload.Run.BuildChannel = "Online";
        payload.Run.ServerBuildId = "server-build-13176";
        payload.Run.GameDataEtag = "0123456789abcdef0123456789abcdef";
        payload.Run.BundlerVersion = "6.0.0";
        payload.Run.Platform = "desktop";
        var battle = ReplayBattle("battle-000");
        battle.Replay!.PlayerAttributes = new Dictionary<string, int>
        {
            ["Health"] = 2500,
            ["HealthRegen"] = 12,
        };
        battle.Replay.PlayerStash =
        [
            new BattleCardV6
            {
                InstanceId = "itm_stash",
                TemplateId = "00000000-0000-0000-0000-000000000077",
                Type = 1,
                Size = 1,
                Section = 1,
                Name = "Golden stash card",
                Tier = "Bronze",
                Tags = new List<string> { "Quest" },
                Attributes = new Dictionary<string, int> { ["Quest_1"] = 2 },
                HiddenTags = new List<string> { "Quest" },
            },
        ];
        battle.Replay.PlayerUnlockedHandSockets = 0x1F8;
        battle.Replay.PlayerUnlockedStashSockets = 0x3FF;
        battle.Facts = new BattleFactsV6
        {
            RecordedAtMs = 1_785_716_940_000,
            Day = 10,
            Hour = 1,
            EncounterId = "encounter-final",
            CombatKind = "PvP",
            Result = "Win",
            WinnerCombatantId = "Player",
            LoserCombatantId = "Opponent",
            IsFinalBattle = true,
        };
        battle.Participants = new BattleParticipantsV6
        {
            Player = new BattleParticipantV6
            {
                AccountId = payload.PlayerAccountId,
                DisplayName = "玩家😀",
                HeroName = "Vanessa",
                Rank = "Gold",
                Rating = 1200,
                Level = 11,
                Prestige = 3,
                Victories = 0,
                Income = 8,
                Gold = 17,
                HandItemCount = 1,
                SkillCount = 2,
            },
            Opponent = new BattleParticipantV6
            {
                AccountId = "golden-opponent",
                DisplayName = "Opponent",
                HeroName = "Pygmalien",
                Rank = "Silver",
                Rating = 1100,
                Level = 12,
                Prestige = 4,
                Victories = 5,
                Income = 9,
                Gold = 18,
                HandItemCount = 2,
                SkillCount = 1,
            },
        };
        for (var index = 0; index < battle.Snapshots!.CardSets.Count; index++)
        {
            var cardSet = battle.Snapshots.CardSets[index];
            cardSet.Source = "capture";
            cardSet.Items.Add(
                new BattleCardV6
                {
                    InstanceId = $"instance-{index}",
                    TemplateId = $"00000000-0000-0000-0000-{index + 1:000000000000}",
                    Type = index % 2 == 0 ? 1 : 2,
                    Size = index % 2 == 0 ? 2 : 1,
                    Section = index,
                    Socket = index + 4,
                    Name = $"Golden card {index}",
                    Tier = index % 2 == 0 ? "Gold" : "Silver",
                    Enchant = index == 0 ? "Burning" : null,
                    Tags = new List<string> { "Weapon", $"golden-{index}" },
                    Attributes = new Dictionary<string, int>
                    {
                        ["damage"] = 100 + index,
                        ["cooldown"] = 2000 + index,
                    },
                    HiddenTags = index switch
                    {
                        0 => new List<string> { "Burn", "Damage" },
                        1 => new List<string>(),
                        2 => null,
                        _ => new List<string> { "Shield" },
                    },
                }
            );
        }
        payload.Battles.Add(battle);
        payload.Degradation.Categories = new List<string>
        {
            "events_omitted",
            "screenshot_omitted",
        };
        payload.Degradation.EventsOmitted = 2;
        payload.Degradation.ScreenshotOmitted = true;
        payload.MessageStream = new List<RunMessageFrameV6>
        {
            new()
            {
                Seq = 3,
                TimestampMs = 1_785_716_000_000,
                Command = "SendSelectItem",
                CommandArgsJson =
                    "{\"instanceId\":\"itm_golden\",\"desiredSockets\":[\"Socket_3\"],\"targetSection\":\"Hand\"}",
            },
            new()
            {
                Seq = 4,
                TimestampMs = 1_785_716_000_250,
                // Synthetic bytes, long enough for the bin16 marker real messages use.
                Message = Enumerable.Range(0, 300).Select(index => (byte)(index * 7)).ToArray(),
                RespondsToSeq = 3,
            },
        };
        return payload;
    }

    private static string MinimalManifest(string payloadDigest) =>
        "{\"bundle_id\":\"01J00000000000000000000904\",\"bundle_version\":6,\"created_at_ms\":1785628800000,\"run\":{\"run_id\":\"reader-run\",\"player_account_id\":\"reader-account\",\"run_format_version\":6,\"projection\":{\"run\":{},\"battles\":[]},\"payload\":{\"offset\":0,\"length\":1,\"sha256\":\""
        + payloadDigest
        + "\",\"content_type\":\"application/x-bpp-run-v6\"}}}";

    private static string PadUnknownRootToLength(string manifest, int byteLength)
    {
        const string prefix = ",\"padding\":\"";
        const string suffix = "\"}";
        var baseWithoutClose = manifest[..^1];
        var fixedBytes = Encoding.UTF8.GetByteCount(baseWithoutClose + prefix + suffix);
        return baseWithoutClose + prefix + new string('a', byteLength - fixedBytes) + suffix;
    }

    private static byte[] RawBundle(string manifest, byte[] payload)
    {
        var manifestBytes = Encoding.UTF8.GetBytes(manifest);
        var bytes = new byte[16 + manifestBytes.Length + payload.Length];
        Encoding.ASCII.GetBytes("BPPBNDL6").CopyTo(bytes, 0);
        WriteBigEndian(bytes, 8, 6);
        WriteBigEndian(bytes, 12, manifestBytes.Length);
        manifestBytes.CopyTo(bytes, 16);
        payload.CopyTo(bytes, 16 + manifestBytes.Length);
        return bytes;
    }

    private static void WriteBigEndian(byte[] bytes, int offset, int value)
    {
        bytes[offset] = (byte)((uint)value >> 24);
        bytes[offset + 1] = (byte)((uint)value >> 16);
        bytes[offset + 2] = (byte)((uint)value >> 8);
        bytes[offset + 3] = (byte)value;
    }

    private static byte[] ReadBundle(string name) =>
        Convert.FromBase64String(TestInputs.Scratch(Path.Combine(fixtures, name)).Trim());

    private static void ThrowsReason(Action action, string code, string reason)
    {
        try
        {
            action();
        }
        catch (BundleV6Exception ex)
        {
            Equal(code, ex.Code, $"{reason} code");
            Equal(reason, ex.Reason, $"{reason} reason");
            return;
        }
        Xunit.Assert.Fail($"Expected BundleV6Exception {code}/{reason}.");
    }

    private static void True(bool condition, string message)
    {
        if (!condition)
            Xunit.Assert.Fail(message);
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            Xunit.Assert.Fail($"{message}: expected {expected}, actual {actual}.");
    }

    private static void SequenceEqual(byte[] expected, byte[] actual, string message)
    {
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
            Xunit.Assert.Fail($"{message}: byte sequences differ.");
    }
}

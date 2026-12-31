#nullable enable
using System.Text.Json.Nodes;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Game.StreamOverlay;
using BazaarPlusPlus.Storage.Paths;
using BazaarPlusPlus.TestSupport;
using Xunit;

public sealed class LiveStreamOverlayWriterTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bpp-overlay-").FullName;
    private DateTimeOffset _now = DateTimeOffset.FromUnixTimeMilliseconds(1798123456789);
    private string StatePath => PathConstants.LiveOverlayState(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private JsonObject Read(LiveStreamOverlayWriter writer)
    {
        writer.PendingWrite.GetAwaiter().GetResult();
        return JsonNode.Parse(TestInputs.Scratch(StatePath))!.AsObject();
    }

    private static LiveStreamOverlayCard Card(
        string id,
        int? slot,
        string? enchant = null,
        IEnumerable<KeyValuePair<string, int>>? attributes = null
    ) =>
        new(
            id,
            "6a0c3f5e-0000-4000-8000-000000000001",
            "Pufferfish",
            2,
            slot,
            "Gold",
            enchant,
            attributes
        );

    [Fact]
    public async Task Inactive_publish_retries_at_poll_cadence_and_exit_is_immediate()
    {
        Directory.CreateDirectory(StatePath);
        var failures = 0;
        using var writer = new LiveStreamOverlayWriter(
            StatePath,
            () => _now,
            onError: _ => failures++
        );
        var active = false;
        var feed = new LiveStreamOverlayFeed(writer, () => new(), () => false, () => active);
        feed.Tick(0);
        Assert.False(await writer.PendingWrite);
        for (var i = 1; i < 60; i++)
        {
            feed.Tick(i / 240f);
            Assert.False(await writer.PendingWrite);
        }
        Assert.Equal(1, failures);
        feed.Tick(0.25f);
        Assert.False(await writer.PendingWrite);
        Assert.Equal(2, failures);
        Directory.Delete(StatePath);
        active = true;
        feed.Tick(0.5f);
        Assert.True(await writer.PendingWrite);
        Assert.True(Read(writer)["inRun"]!.GetValue<bool>());
        active = false;
        feed.Tick(0.51f);
        Assert.False(Read(writer)["inRun"]!.GetValue<bool>());
    }

    [Fact]
    public void Idle_feed_skips_capture_and_invalidations_coalesce()
    {
        using var writer = new LiveStreamOverlayWriter(StatePath, () => _now);
        var active = false;
        var calls = 0;
        var feed = new LiveStreamOverlayFeed(
            writer,
            () =>
            {
                calls++;
                return new();
            },
            () => false,
            () => active
        );
        for (var i = 0; i < 100; i++)
            feed.Tick(i);
        Assert.Equal(0, calls);
        active = true;
        feed.Tick(100);
        feed.Tick(100.25f);
        feed.Tick(100.5f);
        Assert.Equal(1, calls);
        feed.Invalidate();
        feed.Invalidate();
        feed.Tick(100.75f);
        Assert.Equal(2, calls);
        feed.Tick(101);
        Assert.Equal(3, calls);
        feed.Tick(101.25f);
        Assert.Equal(3, calls);
        feed.Tick(103);
        Assert.Equal(4, calls);
    }

    [Fact]
    public void Equal_rebuilt_cards_allocate_nothing_during_diff_and_mask_follows_queued_edits()
    {
        using var writer = new LiveStreamOverlayWriter(StatePath, () => _now, TimeSpan.Zero);
        LiveStreamOverlaySnapshot Make() =>
            new()
            {
                StashCards =
                [
                    Card("a", 0, null, new Dictionary<string, int> { { "DamageAmount", 3 } }),
                ],
            };
        writer.Observe(Make());
        var equal = Make();
        writer.Observe(equal);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            writer.Observe(equal);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        for (int i = 0; i < 10; i++)
            writer.Observe(equal with { Gold = i });
        writer.Observe(
            equal with
            {
                InPvpCombat = true,
                ActivePvpBattleId = "battle",
            },
            immediate: true
        );
        Assert.True(writer.PendingWrite.IsCompletedSuccessfully);
        Assert.Equal("battle", Read(writer)["activePvpBattleId"]!.GetValue<string>());
    }

    [Fact]
    public void PublishesExactContractWithLiveAttributesAndEmptyAmmo()
    {
        Assert.Equal(Path.Combine(_root, "live-overlay.json"), StatePath);
        using var writer = new LiveStreamOverlayWriter(StatePath, () => _now);
        var attributes = new Dictionary<string, int>
        {
            ["DamageAmount"] = 120,
            ["Cooldown"] = 50,
            ["Ammo"] = 0,
            ["AmmoMax"] = 4,
            ["BurnApplyAmount"] = 18,
            ["Multicast"] = 2,
            ["ShieldApplyAmount"] = 0,
            ["HealAmount"] = -1,
        };
        writer.Observe(
            new LiveStreamOverlaySnapshot
            {
                RunId = "run-1",
                Hero = "Vanessa",
                GameMode = "Ranked",
                Day = 6,
                Hour = 3,
                Victories = 4,
                Losses = 1,
                Prestige = 14,
                Level = 7,
                Gold = 12,
                Income = 8,
                PlayerRank = "Legendary",
                PlayerRating = 1064,
                UnlockedStashSocketsMask = 513,
                StashCards = [Card("inst-1", 0, "Fiery", attributes)],
            }
        );
        var expected = JsonNode.Parse(
            """
            {
              "schemaVersion":1,"updatedAtMs":1798123456789,"inRun":true,"runId":"run-1",
              "inPvpCombat":false,"activePvpBattleId":null,"activePvpDay":null,
              "hero":"Vanessa","gameMode":"Ranked","day":6,"hour":3,"victories":4,"losses":1,
              "prestige":14,"level":7,"gold":12,"income":8,"playerRank":"Legendary","playerRating":1064,
              "unlockedStashSocketsMask":513,"stashCards":[{
                "instanceId":"inst-1","templateId":"6a0c3f5e-0000-4000-8000-000000000001",
                "name":"Pufferfish","size":2,"slot":0,"tier":"Gold","enchant":"Fiery",
                "attributes":{"Ammo":0,"AmmoMax":4,"BurnApplyAmount":18,"DamageAmount":120,"Multicast":2}
              }]
            }
            """
        );
        var actual = Read(writer);
        Assert.True(JsonNode.DeepEquals(expected, actual), actual.ToJsonString());
        Assert.Equal(
            new[] { "Ammo", "AmmoMax", "BurnApplyAmount", "DamageAmount", "Multicast" },
            actual["stashCards"]![0]!["attributes"]!.AsObject().Select(pair => pair.Key)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CapturePublishesBeforePersistenceAndLiveReplayRevealsImmediately(bool enterFirst)
    {
        using var writer = new LiveStreamOverlayWriter(StatePath, () => _now);
        var bus = new InMemoryBppEventBus();
        var snapshot = new LiveStreamOverlaySnapshot { RunId = "run", Day = 10 };
        var feed = new LiveStreamOverlayFeed(writer, () => snapshot, () => false);
        using var subscription = bus.Subscribe<PvpBattleCaptured>(feed.OnPvpCaptured);
        feed.Tick(0);
        if (enterFirst)
            feed.SetPvpCombat(true);
        snapshot = snapshot with { StashCards = [Card("a", 2)] };
        feed.Tick(0.25f);
        Assert.Empty(Read(writer)["stashCards"]!.AsArray());

        // Receive publishes before enqueue, without another frame or any elapsed debounce.
        bus.Publish(new PvpBattleCaptured("run", "battle", 10));
        var playing = Read(writer);
        Assert.True(playing["inPvpCombat"]!.GetValue<bool>());
        Assert.Equal("battle", playing["activePvpBattleId"]!.GetValue<string>());
        Assert.Equal(10, playing["activePvpDay"]!.GetValue<int>());
        Assert.Single(playing["stashCards"]!.AsArray());
        feed.SetPvpCombat(true);
        _now = _now.AddMinutes(1);
        feed.Tick(60);
        Assert.True(JsonNode.DeepEquals(playing, Read(writer)));

        snapshot = snapshot with { Gold = 5 };
        feed.Tick(60.25f);
        Assert.Null(Read(writer)["gold"]);
        // CombatEnded or PVPCombatState -> live ReplayState, before Continue.
        feed.SetPvpCombat(false);
        var revealed = Read(writer);
        Assert.False(revealed["inPvpCombat"]!.GetValue<bool>());
        Assert.Null(revealed["activePvpBattleId"]);
        Assert.Null(revealed["activePvpDay"]);
        Assert.Equal(5, revealed["gold"]!.GetValue<int>());
        feed.SetPvpCombat(false);
        _now = _now.AddSeconds(1);
        feed.Tick(61);
        Assert.True(JsonNode.DeepEquals(revealed, Read(writer)));
    }

    [Fact]
    public void CaptureBeforeFirstPollPublishesTheManifestWithoutReadingGameState()
    {
        using var writer = new LiveStreamOverlayWriter(StatePath, () => _now);
        var feed = new LiveStreamOverlayFeed(
            writer,
            () => throw new InvalidOperationException(),
            () => false
        );
        feed.OnPvpCaptured(new PvpBattleCaptured("run", "battle", 10));
        var playing = Read(writer);
        Assert.True(playing["inRun"]!.GetValue<bool>());
        Assert.True(playing["inPvpCombat"]!.GetValue<bool>());
        Assert.Equal("run", playing["runId"]!.GetValue<string>());
        Assert.Equal(10, playing["day"]!.GetValue<int>());
    }

    [Fact]
    public void SavedReplaySuppressesPollingCombatEventsAndPendingWrites()
    {
        using var writer = new LiveStreamOverlayWriter(StatePath, () => _now);
        var saved = false;
        var snapshot = new LiveStreamOverlaySnapshot { Day = 10 };
        var feed = new LiveStreamOverlayFeed(writer, () => snapshot, () => saved);
        feed.Tick(0);
        var original = Read(writer);
        snapshot = snapshot with { Gold = 42 };
        feed.Tick(0.25f);
        saved = true;
        _now = _now.AddSeconds(1);
        snapshot = LiveStreamOverlaySnapshot.Inactive;
        feed.Tick(1);
        feed.SetPvpCombat(true);
        feed.OnPvpCaptured(new PvpBattleCaptured("saved", "replay", 3));
        feed.SetPvpCombat(false);
        Assert.True(JsonNode.DeepEquals(original, Read(writer)));
        saved = false;
        feed.Tick(1);
        Assert.False(Read(writer)["inRun"]!.GetValue<bool>());
    }

    [Fact]
    public void FiltersDisplayValuesWithoutInventingMissingAmmo()
    {
        string[] names =
        [
            "DamageAmount",
            "Lifesteal",
            "HealAmount",
            "ShieldApplyAmount",
            "BurnApplyAmount",
            "PoisonApplyAmount",
            "RegenApplyAmount",
            "Multicast",
            "AmmoMax",
            "Ammo",
            "CritChance",
            "CooldownMax",
            "SellPrice",
        ];
        var positive = names.ToDictionary(name => name, _ => 1);
        Assert.Equal(
            names.Order(StringComparer.Ordinal),
            LiveStreamOverlayAttributeFilter.Filter(positive).Keys
        );
        Assert.Empty(
            LiveStreamOverlayAttributeFilter.Filter(names.ToDictionary(name => name, _ => 0))
        );
        Assert.Empty(LiveStreamOverlayAttributeFilter.Filter(null));
        Assert.DoesNotContain(
            "Ammo",
            LiveStreamOverlayAttributeFilter
                .Filter(new Dictionary<string, int> { { "AmmoMax", 4 } })
                .Keys
        );
    }

    [Fact]
    public void EquivalentReorderedInputDoesNotRewriteOrRefreshTimestamp()
    {
        using var writer = new LiveStreamOverlayWriter(StatePath, () => _now);
        var attributes = new Dictionary<string, int> { ["HealAmount"] = 3, ["AmmoMax"] = 2 };
        var active = new LiveStreamOverlaySnapshot
        {
            StashCards =
            [
                Card("unknown", null),
                Card("z", 3, ""),
                Card("a", 3, "None"),
                Card("Z", 3),
                Card("first", 1, null, attributes),
            ],
        };
        writer.Observe(active);
        var first = Read(writer);
        Assert.Equal(1023, first["unlockedStashSocketsMask"]!.GetValue<int>());
        var cards = first["stashCards"]!.AsArray();
        Assert.Equal(
            new[] { "first", "Z", "a", "z", "unknown" },
            cards.Select(c => c!["instanceId"]!.GetValue<string>())
        );
        Assert.All(cards, c => Assert.Null(c!["enchant"]));
        Assert.Null(cards.Last()!["slot"]);
        File.SetLastWriteTimeUtc(StatePath, DateTime.UnixEpoch);
        var originalWrite = File.GetLastWriteTimeUtc(StatePath);
        _now = _now.AddSeconds(1);
        writer.Observe(
            active with
            {
                StashCards =
                [
                    Card("first", 1, null, attributes.Reverse()),
                    Card("a", 3),
                    Card("Z", 3),
                    Card("unknown", null),
                    Card("z", 3),
                ],
            }
        );
        _now = _now.AddSeconds(1);
        writer.FlushIfDue();
        Assert.Equal(originalWrite, File.GetLastWriteTimeUtc(StatePath));
        Assert.True(JsonNode.DeepEquals(first, Read(writer)));
    }

    [Fact]
    public void DebouncesUntilLastDistinctEditAndCancelsARevertedEdit()
    {
        using var writer = new LiveStreamOverlayWriter(StatePath, () => _now);
        var empty = new LiveStreamOverlaySnapshot();
        writer.Observe(empty);
        writer.Observe(empty with { StashCards = [Card("a", 0)] });
        _now = _now.AddMilliseconds(120);
        var latest = empty with { StashCards = [Card("a", 4)] };
        writer.Observe(latest);
        _now = _now.AddMilliseconds(199);
        writer.Observe(latest);
        writer.FlushIfDue();
        Assert.Empty(Read(writer)["stashCards"]!.AsArray());
        _now = _now.AddMilliseconds(1);
        writer.FlushIfDue();
        var published = Read(writer);
        Assert.Equal(4, published["stashCards"]![0]!["slot"]!.GetValue<int>());
        Assert.Equal(_now.ToUnixTimeMilliseconds(), published["updatedAtMs"]!.GetValue<long>());
        writer.Observe(empty);
        writer.Observe(latest);
        _now = _now.AddSeconds(1);
        writer.FlushIfDue();
        Assert.True(JsonNode.DeepEquals(published, Read(writer)));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void MaskAndAttributeChangesPublishEvenWhenTheSameItemStaysInPlace()
    {
        using var writer = new LiveStreamOverlayWriter(StatePath, () => _now);
        var attributes = new Dictionary<string, int> { ["DamageAmount"] = 3 };
        var active = new LiveStreamOverlaySnapshot
        {
            StashCards = [Card("a", 0, null, attributes)],
        };
        writer.Observe(active);
        var unlocked = active with { UnlockedStashSocketsMask = 1 };
        writer.Observe(unlocked);
        _now = _now.AddMilliseconds(200);
        writer.FlushIfDue();
        Assert.Equal(1, Read(writer)["unlockedStashSocketsMask"]!.GetValue<int>());
        attributes["DamageAmount"] = 5;
        writer.Observe(unlocked with { StashCards = [Card("a", 0, null, attributes)] });
        attributes.Clear();
        _now = _now.AddMilliseconds(200);
        writer.FlushIfDue();
        Assert.Equal(
            5,
            Read(writer)["stashCards"]![0]!["attributes"]!["DamageAmount"]!.GetValue<int>()
        );
    }

    [Fact]
    public void TransitionsAndTeardownImmediatelyClearPendingAndRunFields()
    {
        using var writer = new LiveStreamOverlayWriter(
            StatePath,
            () => _now,
            TimeSpan.FromMinutes(1)
        );
        var active = new LiveStreamOverlaySnapshot
        {
            RunId = "run",
            Gold = 3,
            StashCards = [Card("a", 1)],
        };
        writer.MarkInactive();
        var inactive = Read(writer);
        var expected = JsonNode.Parse(
            """
            {
              "schemaVersion":1,"updatedAtMs":1798123456789,"inRun":false,"runId":null,
              "inPvpCombat":false,"activePvpBattleId":null,"activePvpDay":null,
              "hero":null,"gameMode":null,"day":null,"hour":null,"victories":null,"losses":null,
              "prestige":null,"level":null,"gold":null,"income":null,"playerRank":null,"playerRating":null,
              "unlockedStashSocketsMask":0,"stashCards":[]
            }
            """
        );
        Assert.True(JsonNode.DeepEquals(expected, inactive), inactive.ToJsonString());
        writer.Observe(active);
        Assert.True(Read(writer)["inRun"]!.GetValue<bool>());
        writer.Observe(active with { Gold = 9 });
        writer.Observe(active with { InRun = false });
        Assert.True(JsonNode.DeepEquals(inactive, Read(writer)));
        writer.Observe(active);
        writer.Observe(active with { Gold = 8 });
        writer.MarkInactive();
        Assert.True(JsonNode.DeepEquals(inactive, Read(writer)));
        _now = _now.AddMinutes(2);
        writer.FlushIfDue();
        writer.MarkInactive();
        Assert.True(JsonNode.DeepEquals(inactive, Read(writer)));
        writer.Observe(active);
        writer.Dispose();
        Assert.False(Read(writer)["inRun"]!.GetValue<bool>());
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task FailedPromotionCleansStagingFileAndRetriesSameContent()
    {
        Directory.CreateDirectory(StatePath);
        var errors = new List<Exception>();
        using var writer = new LiveStreamOverlayWriter(
            StatePath,
            () => _now,
            TimeSpan.Zero,
            errors.Add
        );
        var active = new LiveStreamOverlaySnapshot { Gold = 3 };
        writer.Observe(active);
        Assert.False(await writer.PendingWrite);
        Assert.Single(errors);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
        Directory.Delete(StatePath);
        writer.Observe(active);
        Assert.Equal(3, Read(writer)["gold"]!.GetValue<int>());
        writer.Observe(active with { Gold = 4 });
        Assert.Equal(4, Read(writer)["gold"]!.GetValue<int>());
        Assert.Single(errors);
    }
}

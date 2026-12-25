#nullable enable
using System.Reflection;
using System.Runtime.Loader;
using BazaarGameShared.Domain.Core;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarPlusPlus.Game.StreamOverlay;
using BazaarPlusPlus.Patches.RunLogging;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class RunMessageStreamTapPveTests
{
    static RunMessageStreamTapPveTests()
    {
        var managed = typeof(RunMessageStreamTapPveTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Fact]
    public void Overlay_filters_native_enum_values_without_allocating_per_scan()
    {
        var raw = new Dictionary<ECardAttributeType, int>
        {
            [ECardAttributeType.Cooldown] = 42,
            [ECardAttributeType.Ammo] = 0,
            [ECardAttributeType.AmmoMax] = 2,
            [ECardAttributeType.DamageAmount] = 45,
        };
        var scratch = new List<KeyValuePair<string, int>>();
        LiveStreamOverlayObserver.CollectAttributes(raw, scratch);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            LiveStreamOverlayObserver.CollectAttributes(raw, scratch);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, bytes);
        Assert.Equal(["Ammo", "AmmoMax", "DamageAmount"], scratch.Select(p => p.Key).Order());
        raw.Remove(ECardAttributeType.AmmoMax);
        LiveStreamOverlayObserver.CollectAttributes(raw, scratch);
        Assert.Equal("DamageAmount", Assert.Single(scratch).Key);
    }

    [Fact]
    public void ExtractPveSummaryReadsRealCombatSimInGameFrameOrder()
    {
        var frames = new List<CombatSimFrame>(601);
        for (var i = 0; i < 601; i++)
            frames.Add(new CombatSimFrame());

        // Frame 20: CardUpdates (CardInstanceId precedence + attribute deleted in same frame's Events),
        // PlayerUpdates intra-frame trough (1756 -> -13 -> +24 -> 1767), persistent vs transient player
        // attributes, and quest events.
        frames[20] = new CombatSimFrame
        {
            CardUpdates = new Dictionary<InstanceId, CombatSimCardUpdate>
            {
                [InstanceId.TryParse("itm_key_ignored")] = new()
                {
                    CardInstanceId = InstanceId.TryParse("itm_canonical"),
                    Attributes = new Dictionary<ECardAttributeType, CombatSimCardAttributeUpdate>
                    {
                        [ECardAttributeType.SellPrice] = new()
                        {
                            AttributeType = ECardAttributeType.SellPrice,
                            PreviousValue = 4,
                            CurrentValue = 9,
                        },
                        [ECardAttributeType.Custom_0] = new()
                        {
                            AttributeType = ECardAttributeType.Custom_0,
                            PreviousValue = 0,
                            CurrentValue = 3,
                        },
                        [ECardAttributeType.Cooldown] = new()
                        {
                            AttributeType = ECardAttributeType.Cooldown,
                            PreviousValue = 1000,
                            CurrentValue = 950,
                        },
                    },
                },
                [InstanceId.TryParse("itm_fallback")] = new()
                {
                    CardInstanceId = default,
                    Attributes = new Dictionary<ECardAttributeType, CombatSimCardAttributeUpdate>
                    {
                        [ECardAttributeType.Tiny] = new()
                        {
                            AttributeType = ECardAttributeType.Tiny,
                            PreviousValue = 0,
                            CurrentValue = 1,
                        },
                    },
                },
            },
            PlayerUpdates = new CombatSimPlayerUpdate
            {
                HealthAdjustments =
                [
                    new CombatSimPlayerHealthAdjustment
                    {
                        DamageType = EDamageType.Damage,
                        AttributeChanged = EPlayerHealthChangeType.Health,
                        Amount = -13,
                    },
                    new CombatSimPlayerHealthAdjustment
                    {
                        DamageType = EDamageType.Heal,
                        AttributeChanged = EPlayerHealthChangeType.Health,
                        Amount = 24,
                    },
                ],
                Attributes = new Dictionary<EPlayerAttributeType, CombatSimPlayerAttributeUpdate>
                {
                    [EPlayerAttributeType.Health] = new()
                    {
                        AttributeType = EPlayerAttributeType.Health,
                        PreviousValue = 1756,
                        CurrentValue = 1767,
                    },
                    [EPlayerAttributeType.Gold] = new()
                    {
                        AttributeType = EPlayerAttributeType.Gold,
                        PreviousValue = 10,
                        CurrentValue = 14,
                    },
                    [EPlayerAttributeType.Shield] = new()
                    {
                        AttributeType = EPlayerAttributeType.Shield,
                        PreviousValue = 0,
                        CurrentValue = 50,
                    },
                },
            },
            OpponentUpdates = new CombatSimPlayerUpdate
            {
                Attributes = new Dictionary<EPlayerAttributeType, CombatSimPlayerAttributeUpdate>
                {
                    [EPlayerAttributeType.Health] = new()
                    {
                        AttributeType = EPlayerAttributeType.Health,
                        PreviousValue = 1000,
                        CurrentValue = 500,
                    },
                },
            },
            Events =
            [
                new CombatSimEventMonsterGoldReceived { HealthAmount = 0.5f },
                new CombatSimEventMonsterXpReceived { HealthAmount = 0.0f },
                new CombatSimEventCardQuestUpdated("itm_canonical", 0, 1, 0, 2),
                new CombatSimEventCardQuestCompleted("itm_canonical", 0, 1),
                new CombatSimEventCardAttributeDeleted
                {
                    InstanceId = InstanceId.TryParse("itm_canonical"),
                    AttributeType = ECardAttributeType.Custom_0,
                },
            ],
        };

        // Frame 599 (< 30 s) must not count toward post-30s damage; frame 600 (>= 30 s) must count.
        frames[599] = new CombatSimFrame
        {
            PlayerUpdates = new CombatSimPlayerUpdate
            {
                HealthAdjustments =
                [
                    new CombatSimPlayerHealthAdjustment
                    {
                        DamageType = EDamageType.Damage,
                        AttributeChanged = EPlayerHealthChangeType.Health,
                        Amount = -200,
                    },
                ],
            },
        };
        frames[600] = new CombatSimFrame
        {
            PlayerUpdates = new CombatSimPlayerUpdate
            {
                HealthAdjustments =
                [
                    new CombatSimPlayerHealthAdjustment
                    {
                        DamageType = EDamageType.Sandstorm,
                        AttributeChanged = EPlayerHealthChangeType.Shield,
                        Amount = -15,
                    },
                    new CombatSimPlayerHealthAdjustment
                    {
                        DamageType = EDamageType.Shield,
                        AttributeChanged = EPlayerHealthChangeType.Shield,
                        Amount = -40,
                    },
                ],
            },
            OpponentUpdates = new CombatSimPlayerUpdate
            {
                HealthAdjustments =
                [
                    new CombatSimPlayerHealthAdjustment
                    {
                        DamageType = EDamageType.Sandstorm,
                        AttributeChanged = EPlayerHealthChangeType.Health,
                        Amount = -500,
                    },
                ],
                Attributes = new Dictionary<EPlayerAttributeType, CombatSimPlayerAttributeUpdate>
                {
                    [EPlayerAttributeType.Health] = new()
                    {
                        AttributeType = EPlayerAttributeType.Health,
                        PreviousValue = 500,
                        CurrentValue = 0,
                    },
                },
            },
        };

        var combat = new CombatSim
        {
            Winner = ECombatantId.Player,
            Loser = ECombatantId.Opponent,
            OpponentHealthThresholdsForGold = [0.5f],
            OpponentHealthThresholdsForXp = [0.0f],
            CardStats = new Dictionary<string, Dictionary<ECardStats, int>>
            {
                ["itm_canonical"] = new() { [ECardStats.DamageDone] = 1000 },
            },
            Frames = frames,
        };

        var summary = RunMessageStreamTap.ExtractPveSummary(
            "monster-lich",
            day: 5,
            hour: 4,
            combat
        );

        Assert.Equal("monster-lich", summary.EncounterId);
        Assert.Equal(5, summary.Day);
        Assert.Equal(4, summary.Hour);
        Assert.Equal("Player", summary.Winner);
        Assert.Equal("Opponent", summary.Loser);
        Assert.Equal(601, summary.FrameCount);
        Assert.Equal(1, summary.GoldThresholdsHit);
        Assert.Equal(1, summary.XpThresholdsHit);
        Assert.Equal([0.5f], summary.OpponentHealthThresholdsForGold);
        Assert.Equal([0.0f], summary.OpponentHealthThresholdsForXp);
        Assert.Equal(1000, summary.CardStats!["itm_canonical"]["DamageDone"]);

        Assert.Equal(1756, summary.PlayerHealthStart);
        Assert.Equal(1767, summary.PlayerHealthEnd);
        Assert.Equal(1743, summary.PlayerHealthMin);
        Assert.Equal(1000, summary.OpponentHealthStart);
        Assert.Equal(0, summary.OpponentHealthEnd);
        Assert.Equal(0, summary.OpponentHealthMin);

        Assert.Equal(15, summary.PlayerDamageTakenAfter30s);
        Assert.Equal(500, summary.OpponentDamageTakenAfter30s);

        Assert.NotNull(summary.PlayerAttributeChanges);
        Assert.Single(summary.PlayerAttributeChanges!);
        Assert.Equal(14, summary.PlayerAttributeChanges["Gold"]);

        Assert.NotNull(summary.CardQuestChanges);
        Assert.Single(summary.CardQuestChanges!);
        Assert.Equal("itm_canonical", summary.CardQuestChanges[0].InstanceId);
        Assert.Equal(2, summary.CardQuestChanges[0].Progress);
        Assert.True(summary.CardQuestChanges[0].Completed);

        Assert.NotNull(summary.CardAttributeChanges);
        Assert.Equal(2, summary.CardAttributeChanges!.Count);
        Assert.False(summary.CardAttributeChanges.ContainsKey("itm_key_ignored"));
        Assert.Single(summary.CardAttributeChanges["itm_canonical"]);
        Assert.Equal(9, summary.CardAttributeChanges["itm_canonical"]["SellPrice"]);
        Assert.False(summary.CardAttributeChanges["itm_canonical"].ContainsKey("Custom_0"));
        Assert.Equal(1, summary.CardAttributeChanges["itm_fallback"]["Tiny"]);
    }
}

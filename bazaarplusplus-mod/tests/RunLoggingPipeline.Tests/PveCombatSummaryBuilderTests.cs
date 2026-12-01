#nullable enable
using BazaarPlusPlus.Game.RunLogging;
using Xunit;

namespace RunLoggingPipeline.Tests;

public sealed class PveCombatSummaryBuilderTests
{
    [Fact]
    public void MinimalCombatOmitsAllOptionalFields()
    {
        var builder = new PveCombatSummaryBuilder(
            encounterId: "monster-boar",
            day: 1,
            hour: 3,
            winner: "Player",
            loser: "Opponent",
            frameCount: 120
        );

        var summary = builder.Build();

        Assert.Equal("monster-boar", summary.EncounterId);
        Assert.Equal(1, summary.Day);
        Assert.Equal(3, summary.Hour);
        Assert.Equal("Player", summary.Winner);
        Assert.Equal("Opponent", summary.Loser);
        Assert.Equal(120, summary.FrameCount);
        Assert.Equal(0, summary.GoldThresholdsHit);
        Assert.Equal(0, summary.XpThresholdsHit);
        Assert.Null(summary.OpponentHealthThresholdsForGold);
        Assert.Null(summary.OpponentHealthThresholdsForXp);
        Assert.Null(summary.CardStats);
        Assert.Null(summary.PlayerHealthStart);
        Assert.Null(summary.PlayerHealthEnd);
        Assert.Null(summary.PlayerHealthMin);
        Assert.Null(summary.OpponentHealthStart);
        Assert.Null(summary.OpponentHealthEnd);
        Assert.Null(summary.OpponentHealthMin);
        Assert.Null(summary.PlayerDamageTakenAfter30s);
        Assert.Null(summary.OpponentDamageTakenAfter30s);
        Assert.Null(summary.PlayerAttributeChanges);
        Assert.Null(summary.CardQuestChanges);
        Assert.Null(summary.CardAttributeChanges);
    }

    [Fact]
    public void TracksHealthExtremesAcrossDamageAndHealing()
    {
        var builder = new PveCombatSummaryBuilder(
            "monster-pyro",
            day: 3,
            hour: 4,
            winner: "Player",
            loser: "Opponent",
            frameCount: 250
        );

        // Player: 500 -> 350 -> 120 -> 340 -> 280
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Health", 500, 350);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Health", 350, 120);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Health", 120, 340);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Health", 340, 280);

        // Opponent: 400 -> 150 -> 0
        builder.RecordPlayerAttributeUpdate(isPlayer: false, "Health", 400, 150);
        builder.RecordPlayerAttributeUpdate(isPlayer: false, "Health", 150, 0);

        var summary = builder.Build();

        Assert.Equal(500, summary.PlayerHealthStart);
        Assert.Equal(280, summary.PlayerHealthEnd);
        Assert.Equal(120, summary.PlayerHealthMin);
        Assert.Equal(400, summary.OpponentHealthStart);
        Assert.Equal(0, summary.OpponentHealthEnd);
        Assert.Equal(0, summary.OpponentHealthMin);
        Assert.Null(summary.PlayerAttributeChanges);
    }

    [Fact]
    public void HealthExtremesIncludeInitialValueWhenOnlyHealed()
    {
        var builder = new PveCombatSummaryBuilder("m", 1, 1, "Player", "Opponent", 50);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Health", 200, 260);

        var summary = builder.Build();

        Assert.Equal(200, summary.PlayerHealthStart);
        Assert.Equal(260, summary.PlayerHealthEnd);
        Assert.Equal(200, summary.PlayerHealthMin);
        Assert.Null(summary.OpponentHealthStart);
        Assert.Null(summary.OpponentHealthEnd);
        Assert.Null(summary.OpponentHealthMin);
    }

    [Fact]
    public void Post30sDamageFiltersFrameBoundaryDamageTypesPoolsAndSaturates()
    {
        var builder = new PveCombatSummaryBuilder("monster-sand", 6, 4, "Player", "Opponent", 650);

        // Frame 599 (29.95 s): excluded.
        builder.RecordHealthAdjustment(599, isPlayer: true, "Damage", "Health", -100);
        builder.RecordHealthAdjustment(599, isPlayer: false, "Damage", "Health", -200);

        // Frame 600 (30.00 s): included damage types across Health and Shield.
        builder.RecordHealthAdjustment(600, isPlayer: true, "Sandstorm", "Shield", -20);
        builder.RecordHealthAdjustment(600, isPlayer: true, "Sandstorm", "Health", -30);
        builder.RecordHealthAdjustment(601, isPlayer: true, "Burn", "Health", -15);
        builder.RecordHealthAdjustment(602, isPlayer: true, "Poison", "Health", -10);
        builder.RecordHealthAdjustment(603, isPlayer: true, "Damage", "Shield", -25);

        // Excluded adjustments on frames >= 600.
        builder.RecordHealthAdjustment(604, isPlayer: true, "Shield", "Shield", -50);
        builder.RecordHealthAdjustment(604, isPlayer: true, "Heal", "Health", 40);
        builder.RecordHealthAdjustment(604, isPlayer: true, "Regen", "Health", 12);
        builder.RecordHealthAdjustment(604, isPlayer: true, "Shield", "Shield", 60);
        builder.RecordHealthAdjustment(604, isPlayer: true, "Joy", "Joy", -30);
        builder.RecordHealthAdjustment(604, isPlayer: true, "Damage", "Health", 10);

        var summary = builder.Build();

        Assert.Equal(100, summary.PlayerDamageTakenAfter30s);
        Assert.Equal(0, summary.OpponentDamageTakenAfter30s);
    }

    [Fact]
    public void Post30sDamageOmittedAtExactly600FramesAndSaturatesOnOverflow()
    {
        var shortFight = new PveCombatSummaryBuilder("m", 1, 1, "Player", "Opponent", 600).Build();
        Assert.Null(shortFight.PlayerDamageTakenAfter30s);
        Assert.Null(shortFight.OpponentDamageTakenAfter30s);

        var zeroPost30s = new PveCombatSummaryBuilder("m", 1, 1, "Player", "Opponent", 601).Build();
        Assert.Equal(0, zeroPost30s.PlayerDamageTakenAfter30s);
        Assert.Equal(0, zeroPost30s.OpponentDamageTakenAfter30s);

        var huge = new PveCombatSummaryBuilder("m", 10, 4, "Opponent", "Player", 700);
        huge.RecordHealthAdjustment(600, isPlayer: true, "Damage", "Health", int.MinValue);
        huge.RecordHealthAdjustment(601, isPlayer: true, "Sandstorm", "Health", -500);
        Assert.Equal(int.MaxValue, huge.Build().PlayerDamageTakenAfter30s);
    }

    [Fact]
    public void FiltersPersistentPlayerAttributesAndFoldsToFinalValues()
    {
        var builder = new PveCombatSummaryBuilder("monster-rich", 4, 4, "Player", "Opponent", 200);

        // Persistent player attributes folded to final value.
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Gold", 10, 12);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Gold", 12, 16);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Experience", 2, 4);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Income", 5, 6);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "HealthMax", 500, 550);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "HealthRegen", 0, 4);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Prestige", 20, 18);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Level", 3, 4);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "RerollCostModifier", 0, -2);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Custom_0", 0, 1);
        builder.RecordPlayerAttributeUpdate(isPlayer: true, "Custom_19", 1, 3);

        // Combat-transient player attributes: excluded.
        foreach (
            var transient in new[]
            {
                "Shield",
                "Burn",
                "Poison",
                "Joy",
                "Rage",
                "RageMax",
                "Enraged",
                "EnragedDuration",
                "EnragedDurationMax",
                "Tempo",
                "TempoGainCooldownMax",
                "CritChance",
                "DamageCrit",
                "FlatDamageReduction",
            }
        )
        {
            builder.RecordPlayerAttributeUpdate(isPlayer: true, transient, 0, 10);
        }

        // Opponent persistent attributes are not player attribute changes.
        builder.RecordPlayerAttributeUpdate(isPlayer: false, "Gold", 0, 99);
        builder.RecordPlayerAttributeUpdate(isPlayer: false, "Custom_0", 0, 7);

        var changes = builder.Build().PlayerAttributeChanges;
        Assert.NotNull(changes);
        Assert.Equal(10, changes!.Count);
        Assert.Equal(16, changes["Gold"]);
        Assert.Equal(4, changes["Experience"]);
        Assert.Equal(6, changes["Income"]);
        Assert.Equal(550, changes["HealthMax"]);
        Assert.Equal(4, changes["HealthRegen"]);
        Assert.Equal(18, changes["Prestige"]);
        Assert.Equal(4, changes["Level"]);
        Assert.Equal(-2, changes["RerollCostModifier"]);
        Assert.Equal(1, changes["Custom_0"]);
        Assert.Equal(3, changes["Custom_19"]);
    }

    [Fact]
    public void FoldsCardQuestUpdatesAndCompletionsDeterministically()
    {
        var builder = new PveCombatSummaryBuilder("monster-q", 2, 4, "Player", "Opponent", 180);

        // Updated multiple times, not completed.
        builder.RecordCardQuestUpdated("itm_b", 0, 1, 1);
        builder.RecordCardQuestUpdated("itm_b", 0, 1, 3);

        // Updated then completed.
        builder.RecordCardQuestUpdated("itm_a", 0, 0, 2);
        builder.RecordCardQuestUpdated("itm_a", 0, 0, 5);
        builder.RecordCardQuestCompleted("itm_a", 0, 0);

        // Completed without prior progress event.
        builder.RecordCardQuestCompleted("itm_a", 1, 0);

        // Completed then updated again (repeatable quest) stays completed.
        builder.RecordCardQuestCompleted("itm_c", 0, 0);
        builder.RecordCardQuestUpdated("itm_c", 0, 0, 1);

        // Empty instance IDs ignored.
        builder.RecordCardQuestUpdated("", 0, 0, 9);
        builder.RecordCardQuestCompleted(null, 0, 0);

        var quests = builder.Build().CardQuestChanges;
        Assert.NotNull(quests);
        Assert.Equal(4, quests!.Count);

        Assert.Equal("itm_a", quests[0].InstanceId);
        Assert.Equal(0, quests[0].QuestGroupIndex);
        Assert.Equal(0, quests[0].QuestEntryIndex);
        Assert.Equal(5, quests[0].Progress);
        Assert.True(quests[0].Completed);

        Assert.Equal("itm_a", quests[1].InstanceId);
        Assert.Equal(1, quests[1].QuestGroupIndex);
        Assert.Equal(0, quests[1].QuestEntryIndex);
        Assert.Null(quests[1].Progress);
        Assert.True(quests[1].Completed);

        Assert.Equal("itm_b", quests[2].InstanceId);
        Assert.Equal(0, quests[2].QuestGroupIndex);
        Assert.Equal(1, quests[2].QuestEntryIndex);
        Assert.Equal(3, quests[2].Progress);
        Assert.False(quests[2].Completed);

        Assert.Equal("itm_c", quests[3].InstanceId);
        Assert.Equal(0, quests[3].QuestGroupIndex);
        Assert.Equal(0, quests[3].QuestEntryIndex);
        Assert.Equal(1, quests[3].Progress);
        Assert.True(quests[3].Completed);
    }

    [Fact]
    public void FiltersPersistentCardAttributesAndFoldsToFinalValues()
    {
        var builder = new PveCombatSummaryBuilder("monster-cards", 5, 4, "Player", "Opponent", 300);

        builder.RecordCardAttributeUpdate("itm_1", "SellPrice", 4);
        builder.RecordCardAttributeUpdate("itm_1", "SellPrice", 8);
        builder.RecordCardAttributeUpdate("itm_1", "BuyPrice", 16);
        builder.RecordCardAttributeUpdate("itm_1", "Counter", 3);
        builder.RecordCardAttributeUpdate("itm_1", "QuestCompletedCount", 1);
        builder.RecordCardAttributeUpdate("itm_1", "Tiny", 1);
        builder.RecordCardAttributeUpdate("itm_1", "Custom_0", 7);
        builder.RecordCardAttributeUpdate("itm_1", "Quest_12", 5);

        // Combat-transient attributes excluded on both itm_1 and itm_2.
        foreach (
            var transient in new[]
            {
                "Cooldown",
                "CooldownMax",
                "Ammo",
                "Freeze",
                "Haste",
                "Slow",
                "DamageAmount",
                "ShieldApplyAmount",
                "BurnApplyAmount",
                "PoisonApplyAmount",
                "CritChance",
                "Flying",
                "Heated",
                "Chilled",
            }
        )
        {
            builder.RecordCardAttributeUpdate("itm_1", transient, 99);
            builder.RecordCardAttributeUpdate("itm_2", transient, 42);
        }

        builder.RecordCardAttributeUpdate("", "SellPrice", 10);
        builder.RecordCardAttributeUpdate(null, "SellPrice", 10);

        var changes = builder.Build().CardAttributeChanges;
        Assert.NotNull(changes);
        Assert.Single(changes!);
        Assert.True(changes.ContainsKey("itm_1"));
        Assert.False(changes.ContainsKey("itm_2"));
        Assert.Equal(7, changes["itm_1"].Count);
        Assert.Equal(8, changes["itm_1"]["SellPrice"]);
        Assert.Equal(16, changes["itm_1"]["BuyPrice"]);
        Assert.Equal(3, changes["itm_1"]["Counter"]);
        Assert.Equal(1, changes["itm_1"]["QuestCompletedCount"]);
        Assert.Equal(1, changes["itm_1"]["Tiny"]);
        Assert.Equal(7, changes["itm_1"]["Custom_0"]);
        Assert.Equal(5, changes["itm_1"]["Quest_12"]);
    }

    [Fact]
    public void ThresholdsHitsCardStatsAndNegativeFrameCountClampWork()
    {
        var builder = new PveCombatSummaryBuilder("m", 2, 4, "Player", "Opponent", -10);
        builder.AddGoldThreshold(0.5f);
        builder.AddGoldThreshold(0.0f);
        builder.AddXpThreshold(0.0f);
        builder.RecordMonsterGoldReceived();
        builder.RecordMonsterGoldReceived();
        builder.RecordMonsterXpReceived();
        builder.SetCardStat("itm_2", "HealDone", 50);
        builder.SetCardStat("itm_1", "DamageDealt", 200);
        builder.SetCardStat("", "DamageDealt", 999);

        var summary = builder.Build();

        Assert.Equal(0, summary.FrameCount);
        Assert.Equal([0.5f, 0.0f], summary.OpponentHealthThresholdsForGold);
        Assert.Equal([0.0f], summary.OpponentHealthThresholdsForXp);
        Assert.Equal(2, summary.GoldThresholdsHit);
        Assert.Equal(1, summary.XpThresholdsHit);
        Assert.NotNull(summary.CardStats);
        Assert.Equal(200, summary.CardStats!["itm_1"]["DamageDealt"]);
        Assert.Equal(50, summary.CardStats["itm_2"]["HealDone"]);
    }
}

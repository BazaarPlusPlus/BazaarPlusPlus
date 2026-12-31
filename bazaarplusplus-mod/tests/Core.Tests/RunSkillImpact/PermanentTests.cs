using BazaarPlusPlus.Core.Cards;
using Xunit;

namespace RunSkillImpact.Tests;

public sealed class PermanentTests : Fixture
{
    [Fact]
    public void Combat_delta_uses_first_previous_and_last_current_in_each_frame()
    {
        Sync(Skill("s", Gain(value: new Value.AttributeChange())));
        Tracker.ObserveCombatSim(
            new(
                [
                    new([new("HealthMax", 100, 103), new("HealthMax", 105, 109)], [Execute("s")]),
                    new([], [Execute("s")]),
                    new([new("HealthMax", 109, 111)], [Execute("s")]),
                ],
                true,
                true
            )
        );
        Assert.Equal([9, 2], Tracker.TryGetRecord("s")!.Entries.Select(e => e.Amount));
    }

    [Fact]
    public void Empty_frames_allocate_nothing_and_effect_only_frames_still_credit_fixed_gains()
    {
        Sync(Skill("s", Gain()));
        var empty = new RunSkillCombatSimInput(
            Enumerable.Repeat(new RunSkillCombatSimFrame([], []), 1000).ToArray(),
            true,
            true
        );
        Tracker.ObserveCombatSim(empty);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Tracker.ObserveCombatSim(empty);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Tracker.ObserveCombatSim(new([new([], [Execute("s")])], true, true));
        Assert.Equal(3, Tracker.TryGetRecord("s")!.Total(Kind.PermanentAttribute));
    }

    [Theory]
    [InlineData("Arms Dealer", "HealthMax")]
    [InlineData("Property Mogul", "HealthMax")]
    [InlineData("Protein Powder", "HealthMax")]
    [InlineData("Backroom Dealings", "Gold")]
    [InlineData("Side Quests", "Experience")]
    public void Permanent_writers_prefer_runtime_attributes_then_fall_back_to_tier(
        string source,
        string attr
    )
    {
        Sync(
            Skill(source, Gain(attr), tier: CardTier.Legendary) with
            {
                Attributes = Attr("Custom_0", 7),
            }
        );
        Frame(Execute(source));
        Tracker.ObserveGameSim(
            new(
                [Execute(source)],
                Cards:
                [
                    new(
                        source,
                        Attributes: [new("Custom_0", RunSkillAttributeDeltaKind.Delete, 0)]
                    ),
                ]
            )
        );
        Assert.Equal(13, Record(source).Total(Kind.PermanentAttribute, attr));
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 4)]
    public void Healthy_Tip_uses_the_net_gain_once_even_when_two_effects_fire(bool twice, int gain)
    {
        Sync(
            Skill(
                "s",
                Gain(value: new Value.AttributeChange(new(RunSkillValueModifierMode.Multiply, 3)))
            )
        );
        Tracker.ObserveGameSim(
            new(
                twice ? [Execute("s"), Execute("s")] : [Execute("s")],
                PlayerAttributes: Attr("HealthMax", 100 + gain)
            )
        );
        Assert.Equal(gain, Assert.Single(Record().Entries).Amount);
    }

    [Fact]
    public void Concurrent_fixed_and_delta_conserve_the_health_increase()
    {
        Sync(Skill("s", Gain(value: new Value.AttributeChange())), Skill("fixed", Gain()));
        Tracker.ObserveGameSim(
            new([Execute("s"), Execute("fixed")], PlayerAttributes: Attr("HealthMax", 107))
        );
        Assert.Equal(4, Record().Total(Kind.PermanentAttribute));
        Assert.Equal(3, Record("fixed").Total(Kind.PermanentAttribute));
    }

    [Theory]
    [InlineData("level")]
    [InlineData("aura")]
    [InlineData("item")]
    [InlineData("two skills")]
    public void Polluted_or_shared_deltas_are_internal_diagnostics(string competing)
    {
        var delta = Gain(value: new Value.AttributeChange());
        Sync(Skill("s", delta), Skill("second", delta), Item("item"));
        List<RunSkillGameSimEvent> events = [Execute("s")];
        var attrs = Attr("HealthMax", 112);
        switch (competing)
        {
            case "level":
                attrs["Level"] = 2;
                break;
            case "aura":
                events.Add(Cover("brawler"));
                break;
            case "item":
                events.Add(Execute("item", attr: "HealthMax"));
                break;
            default:
                events.Add(Execute("second"));
                break;
        }
        Tracker.ObserveGameSim(new(events, PlayerAttributes: attrs));
        Assert.Null(Tracker.TryGetRecord("s"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fixed_writer_is_capped_but_multiple_writers_do_not_split_a_shortfall(bool multiple)
    {
        Sync(Skill("s", Gain()), Skill("t", Gain()));
        Tracker.ObserveGameSim(
            new(
                multiple ? [Execute("s"), Execute("t")] : [Execute("s")],
                PlayerAttributes: Attr("HealthMax", 102)
            )
        );
        if (multiple)
        {
            Assert.Null(Tracker.TryGetRecord("s"));
        }
        else
            Assert.Equal(2, Record().Total(Kind.PermanentAttribute));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pickpocket_credits_only_permanent_local_player_gold(bool pve)
    {
        Sync(
            Skill("s", Gain("Gold", new Value.Fixed(2))),
            Skill("enemy", Gain("Gold")) with
            {
                Owner = Owner.Opponent,
            },
            Skill("temporary", Ability(new AbilityAction.Other())),
            Skill("brawler", aura: new Aura.Other())
        );
        Tracker.ObserveCombatSim(
            new(
                [
                    new(
                        [new("Gold", 8, 10)],
                        [Execute("s"), Execute("enemy"), Execute("temporary")],
                        [Cover("brawler")]
                    ),
                ],
                pve,
                true
            )
        );
        Assert.Equal(2, Record().Total(Kind.PermanentAttribute));
        Assert.Single(Tracker.State.Ledger);
    }

    [Theory]
    [InlineData("Advanced Synthetics")]
    [InlineData("Renovation")]
    [InlineData("Machine Learning")]
    public void Upgrade_requires_a_matching_upgrade_and_not_just_an_execution(string skill)
    {
        Sync(Skill(skill, Ability(new AbilityAction.CardUpgrade(null))), Item("card"));
        Frame(Execute(skill, "card"));
        Frame(Execute(skill, "other"), new RunSkillCardUpgradedEvent("card", CardTier.Silver));
        Assert.Null(Tracker.TryGetRecord(skill));
        Frame(Execute(skill, "card"), new RunSkillCardUpgradedEvent("card", CardTier.Gold));
        Assert.Equal(1, Record(skill).UpgradedCount);
    }

    [Fact]
    public void Fusion_preserves_both_ledgers_and_uses_the_new_tier()
    {
        var source = Skill("s", Gain());
        Sync(source, source with { InstanceId = "copy" });
        Frame(Execute("s"), Execute("copy"));
        Frame(new RunSkillCardFusedEvent("copy", "s", CardTier.Silver));
        Frame(Execute("s"));
        Assert.Equal(10, Record().Total(Kind.PermanentAttribute));
        Assert.Null(Tracker.TryGetRecord("copy"));
    }

    [Fact]
    public void Fixed_gold_reward_is_not_reduced_by_the_purchase_that_triggered_it()
    {
        Sync(Skill("s", Gain("Gold")), Item("shop", Section.SelectionSet));
        Tracker.ObserveGameSim(
            new([Buy("shop", 2), Execute("s")], PlayerAttributes: Attr("Gold", 1))
        );
        Assert.Equal(3, Record().Total(Kind.PermanentAttribute, "Gold"));
    }
}

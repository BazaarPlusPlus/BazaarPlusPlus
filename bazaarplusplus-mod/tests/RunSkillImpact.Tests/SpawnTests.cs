namespace RunSkillImpact.Tests;

public sealed class SpawnTests : Fixture
{
    private static RunSkillAbilitySpec Spawn(
        Condition filter,
        Trigger? trigger = null,
        int limit = 1,
        string id = "0"
    ) =>
        Ability(
            new AbilityAction.SpawnCards(
                new([new(filter)], "Random", new Value.Fixed(limit)),
                true
            ),
            trigger ?? new Trigger.DayStarted(),
            id
        );

    private static RunSkillCardSpawnedEvent Created(RunSkillCardSnapshot item, string? id = null) =>
        new(id ?? item.InstanceId, item.TemplateId, item.Type, Owner.Player, Section.Stash);

    private static readonly RunSkillRunDayChangedEvent Day = new(2);
    private static readonly Condition Potion = new Condition.Tag([CardTag.Potion]);
    private static readonly Condition Loot = new Condition.Tag([CardTag.Loot]);

    [Fact]
    public void Catalytic_Converter_handles_first_purchase_other_skill_and_fusion_once_each()
    {
        var catalyst = Item("catalyst");
        var filter = new Condition.TemplateId([catalyst.TemplateId]);
        var ability = Spawn(
            filter,
            new Trigger.CardPurchased(new Condition.CardType([CardType.Skill]))
        );
        var select = Spawn(filter, new Trigger.CardSelected(), id: "1") with
        {
            CardCountPrerequisite = new(
                RunSkillSectionScope.SelfHandAndStash,
                filter,
                RunSkillComparisonOp.Equal,
                0
            ),
        };
        var skill = Skill("s", ability, second: select) with
        {
            Owner = Owner.None,
            Section = Section.SelectionSet,
        };
        Sync(skill, Skill("other") with { Owner = Owner.None, Section = Section.SelectionSet });
        Frame(
            Buy("s"),
            new RunSkillPlayerSkillEquippedEvent("s", Owner.Player),
            Created(catalyst),
            Created(catalyst, "extra")
        );
        Assert.Equal(1, Record().SpawnedCount);
        Frame(Buy("other"), Created(catalyst, "next"));
        Frame(new RunSkillCardFusedEvent("copy", "s", CardTier.Silver), Created(catalyst, "last"));
        Assert.Equal(3, Record().SpawnedCount);
        Assert.All(Record().Entries, e => Assert.Equal(catalyst.TemplateId, e.TemplateId));
    }

    [Fact]
    public void Chocoholic_distinguishes_non_small_and_small_purchases()
    {
        var trigger = new Trigger.CardPurchased(new Condition.Size([CardSize.Small], true));
        var chocolate = Item("chocolate");
        Sync(
            Skill("s", Spawn(new Condition.TemplateId([chocolate.TemplateId]), trigger)),
            Item("small", Section.SelectionSet),
            Item("medium", Section.SelectionSet, CardSize.Medium)
        );
        Frame(Buy("small"), Created(chocolate));
        Assert.Null(Tracker.TryGetRecord("s"));
        Frame(Buy("medium"), Created(chocolate, "extra"));
        Assert.Equal(1, Record().SpawnedCount);
    }

    [Fact]
    public void Housewarming_Gifts_keeps_two_buckets_from_a_single_activation()
    {
        var ability = Spawn(Loot);
        ability = ability with { Actions = [.. ability.Actions, .. Spawn(Potion).Actions] };
        Sync(Skill("s", ability));
        Frame(
            Day,
            Created(Item("drop", tags: [CardTag.Loot])),
            Created(Item("bottle", tags: [CardTag.Potion]))
        );
        Assert.Equal(
            [RunSkillSpawnCategory.Loot, RunSkillSpawnCategory.Potion],
            Record().Entries.Select(e => e.Category!.Value)
        );
    }

    [Theory]
    [InlineData("Truffleholic", RunSkillSpawnCategory.FixedTemplate)]
    [InlineData("Supply Cache", RunSkillSpawnCategory.Loot)]
    [InlineData("Dumpster Diving", RunSkillSpawnCategory.SmallItem)]
    [InlineData("Frontier Living", RunSkillSpawnCategory.RageItem)]
    [InlineData("So Refreshing", RunSkillSpawnCategory.Potion)]
    public void Only_valid_player_inventory_spawns_count(
        string skill,
        RunSkillSpawnCategory category
    )
    {
        var item = Item("drop", tags: [CardTag.Loot, CardTag.Potion], hidden: ["RageReference"]);
        Condition filter = category switch
        {
            RunSkillSpawnCategory.Loot => Loot,
            RunSkillSpawnCategory.Potion => Potion,
            RunSkillSpawnCategory.SmallItem => new Condition.Size([CardSize.Small]),
            RunSkillSpawnCategory.RageItem => new Condition.HiddenTag(["Rage", "RageReference"]),
            _ => new Condition.TemplateId([item.TemplateId]),
        };
        Sync(
            Skill(
                skill,
                Spawn(
                    filter,
                    new Trigger.Or([new Trigger.HourStarted(), new Trigger.CardSold(null)])
                )
            )
        );
        Frame(new RunSkillRunHourChangedEvent(2));
        Frame(Day, Created(item, "wrong"));
        Frame(
            new RunSkillRunHourChangedEvent(3),
            Created(item, "opp") with
            {
                Owner = Owner.Opponent,
            },
            Created(item, "shop") with
            {
                Section = Section.SelectionSet,
            }
        );
        Assert.Null(Tracker.TryGetRecord(skill));
        Frame(new RunSkillCardSoldEvent("wrong", 1), Created(item));
        Assert.Equal(category, Assert.Single(Record(skill).Entries).Category);
    }

    [Theory]
    [InlineData(CardTier.Gold, true, true, true)]
    [InlineData(CardTier.Diamond, true, true, true)]
    [InlineData(CardTier.Legendary, true, true, true)]
    [InlineData(CardTier.Bronze, true, true, false)]
    [InlineData(CardTier.Gold, true, false, false)]
    [InlineData(CardTier.Gold, false, true, false)]
    public void Monster_Tracker_requires_a_gold_or_better_pve_win(
        CardTier tier,
        bool pve,
        bool won,
        bool expected
    )
    {
        var ability = Spawn(Loot, new Trigger.FightEnded("PVE", "Win")) with
        {
            TriggerSourceTierPrerequisite = new(
                [CardTier.Gold, CardTier.Diamond, CardTier.Legendary],
                false
            ),
        };
        Sync(Skill("s", ability));
        Tracker.ObserveCombatSim(new([], pve, won, EncounterTier: tier));
        Tracker.ObserveGameSim(
            new([Created(Item("drop", tags: [CardTag.Loot]))], FightEnded: true)
        );
        Assert.Equal(expected, Tracker.TryGetRecord("s") != null);
    }

    [Fact]
    public void Scavenger_only_triggers_on_level_increase()
    {
        Sync(
            Skill("s", Spawn(Loot, new Trigger.PlayerAttributeChanged("Level", "Increase", true)))
        );
        var loot = Item("loot", tags: [CardTag.Loot]);
        Tracker.ObserveGameSim(new([Created(loot)], PlayerAttributes: Attr("Level", 1)));
        Assert.Null(Tracker.TryGetRecord("s"));
        Tracker.ObserveGameSim(new([Created(loot, "second")], PlayerAttributes: Attr("Level", 2)));
        Assert.Equal(1, Record().SpawnedCount);
    }

    [Fact]
    public void Underground_Resistance_checks_day_and_packages_before_the_frame()
    {
        var first = Item("one", hidden: ["Package"]);
        var second = Item("two", hidden: ["Package"]);
        var ability = Spawn(new Condition.TemplateId([first.TemplateId, second.TemplateId])) with
        {
            DayPrerequisite = new(RunSkillComparisonOp.GreaterThan, 1),
            CardCountPrerequisite = new(
                RunSkillSectionScope.SelfHandAndStash,
                new Condition.HiddenTag(["Package"]),
                RunSkillComparisonOp.Equal,
                0
            ),
        };
        Sync(Skill("s", ability));
        Frame(new RunSkillRunDayChangedEvent(1), Created(first));
        Assert.Null(Tracker.TryGetRecord("s"));
        Frame(new RunSkillCardDisposedEvent("one"));
        Frame(Day, Created(second));
        Frame(new RunSkillRunDayChangedEvent(3), Created(first));
        Assert.Equal(RunSkillSpawnCategory.Package, Assert.Single(Record().Entries).Category);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Mak_Catalyst_and_inventory_competitor_require_full_capacity(int count)
    {
        var item = Item("catalyst");
        var filter = new Condition.TemplateId([item.TemplateId]);
        Sync(
            Skill("s", Spawn(filter, limit: 2)),
            Item("source", Section.Stash, competitor: Spawn(filter))
        );
        Frame([Day, .. Enumerable.Range(0, count).Select(i => Created(item, i.ToString()))]);
        Assert.Equal(count == 3 ? 2 : 0, Tracker.TryGetRecord("s")?.SpawnedCount ?? 0);
        Assert.Null(Tracker.TryGetRecord("source"));
        if (count is 1 or 2)
            Assert.Equal(
                RunSkillImpactIssue.SpawnCollisionAmbiguous,
                Assert.Single(Tracker.GetDiagnostics()).Issue
            );
    }

    [Fact]
    public void Unit_propagation_consumes_the_broad_competitor_first()
    {
        Sync(Skill("s", Spawn(Potion)), Item("competitor", competitor: Spawn(new Condition.Any())));
        Frame(Day, Created(Item("potion", tags: [CardTag.Potion])), Created(Item("other")));
        Assert.Equal(1, Record().SpawnedCount);
        Assert.Empty(Tracker.GetDiagnostics());
    }

    [Fact]
    public void Purchased_step_can_compete_for_the_same_reward()
    {
        var step = Item(
            "step",
            Section.SelectionSet,
            competitor: Spawn(Potion, new Trigger.CardSelected())
        ) with
        {
            Type = CardType.EncounterStep,
        };
        Sync(Skill("s", Spawn(Potion, new Trigger.CardPurchased())), step);
        Frame(Buy("step"), Created(Item("potion", tags: [CardTag.Potion])));
        Assert.Null(Tracker.TryGetRecord("s"));
        Assert.Single(Tracker.GetDiagnostics());
    }
}

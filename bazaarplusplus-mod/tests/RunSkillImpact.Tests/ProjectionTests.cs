namespace RunSkillImpact.Tests;

public sealed class ProjectionTests : Fixture
{
    [Fact]
    public void Recursive_filters_respect_all_none_and_negation()
    {
        var ctx = new RunSkillCardMatchContext(
            Guid.NewGuid(),
            CardType.Item,
            CardSize.Large,
            CardTier.Silver,
            [CardTag.Food, CardTag.Tool],
            ["Package"],
            [CardHero.Mak]
        );
        var filter = new Condition.And([
            new Condition.Or([
                new Condition.Unsupported(),
                new Condition.TemplateId([ctx.TemplateId]),
            ]),
            new Condition.CardType([CardType.Item]),
            new Condition.Tag([CardTag.Food, CardTag.Tool], RunSkillListOperator.All),
            new Condition.Tag([CardTag.Loot], RunSkillListOperator.None),
            new Condition.Size([CardSize.Small], true),
            new Condition.Tier([CardTier.Bronze], true),
            new Condition.HiddenTag(["Package"]),
            new Condition.Hero([CardHero.Mak], RunSkillListOperator.Any),
        ]);
        Assert.True(filter.Evaluate(ctx));
        Assert.False(filter.Evaluate(ctx with { Tags = [CardTag.Tool] }));
        Assert.False(filter.Evaluate(ctx with { Heroes = [] }));
        Assert.False(filter.Evaluate(ctx with { Size = CardSize.Small }));
    }

    [Theory]
    [InlineData(5, 2)]
    [InlineData(7, 4)]
    public void Modifier_rounds_half_to_even(int initial, int expected)
    {
        var spec = new Value.AttributeChange(new(RunSkillValueModifierMode.Divide, 2, true));
        Assert.Equal((double)expected, spec.Evaluate(_ => null, (_, _) => null, initial));
        Assert.Null(new RunSkillValueModifier(RunSkillValueModifierMode.Divide, 0).Apply(1));
    }

    [Theory]
    [InlineData(CardSize.Small, 24)]
    [InlineData(CardSize.Medium, 48)]
    [InlineData(CardSize.Large, 64)]
    public void Explicit_then_host_then_builtin_price(CardSize size, int fallback)
    {
        var card = Catalog[Item("shop").TemplateId];
        Assert.Equal(fallback, card.ResolveBaseBuyPrice(CardTier.Legendary, size, (_, _) => null));
        Assert.Equal(9, card.ResolveBaseBuyPrice(CardTier.Legendary, size, (_, _) => 9));
        var specific = card with
        {
            ExplicitBuyPrices = new Dictionary<CardTier, int>
            {
                { CardTier.Silver, 7 },
                { CardTier.Diamond, 14 },
            },
        };
        Assert.Equal(14, specific.ResolveBaseBuyPrice(CardTier.Legendary, size, (_, _) => 9));
        Assert.Equal(7, specific.ResolveBaseBuyPrice(CardTier.Gold, size, (_, _) => 9));
    }

    [Fact]
    public void Group_limits_and_day_gates_are_independent()
    {
        var loot = new RunSkillSpawnGroupSpec(
            new Condition.Tag([CardTag.Loot]),
            new Value.Fixed(1)
        );
        var potion = new RunSkillSpawnGroupSpec(
            new Condition.Tag([CardTag.Potion]),
            new Value.Fixed(2),
            new(RunSkillComparisonOp.GreaterThan, 1)
        );
        var skill = Skill(
            "s",
            Ability(
                new AbilityAction.SpawnCards(new([loot, potion], "All"), true),
                new Trigger.DayStarted()
            )
        );
        Sync(skill);
        var one = Item("one", tags: [CardTag.Loot]);
        var two = Item("two", tags: [CardTag.Potion]);
        RunSkillCardSpawnedEvent Spawn(string id, RunSkillCardSnapshot item) =>
            new(id, item.TemplateId, item.Type, Owner.Player, Section.Hand);
        Frame(new RunSkillRunDayChangedEvent(1), Spawn("p0", two));
        Assert.Null(Tracker.TryGetRecord("s"));
        Frame(
            new RunSkillRunDayChangedEvent(2),
            Spawn("l1", one),
            Spawn("l2", one),
            Spawn("p1", two),
            Spawn("p2", two),
            Spawn("p3", two)
        );
        Assert.Equal(3, Record().SpawnedCount);
        Assert.Equal(1, Record().Entries.Count(e => e.Category == RunSkillSpawnCategory.Loot));
    }

    [Fact]
    public void Non_health_writers_do_not_pollute_Healthy_Tip()
    {
        Sync(Skill("s", Gain(value: new Value.AttributeChange())), Item("income"));
        Tracker.ObserveGameSim(
            new(
                [Execute("s"), Execute("income", attr: "Gold")],
                PlayerAttributes: Attr("HealthMax", 102)
            )
        );
        Assert.Equal(2, Record().Total(Kind.PermanentAttribute));
    }

    [Fact]
    public void Missing_baseline_cannot_be_interpreted_as_a_delta()
    {
        Sync(Skill("s", Gain("Experience", new Value.AttributeChange())));
        Tracker.ObserveGameSim(new([Execute("s")], PlayerAttributes: Attr("Experience", 30)));
        Assert.Null(Tracker.TryGetRecord("s"));
        Assert.Null(Assert.Single(Tracker.GetDiagnostics()).Residual);
    }
}

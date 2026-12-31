using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Localization;
using Xunit;

namespace RunSkillImpact.Tests;

public sealed class EconomyTests : Fixture
{
    [Theory]
    [InlineData(CardTier.Silver, 20, 2)]
    [InlineData(CardTier.Gold, 20, 4)]
    [InlineData(CardTier.Diamond, 20, 6)]
    [InlineData(CardTier.Diamond, 4, 4)]
    public void Open_for_Business_counts_effective_properties_once_per_owned_item(
        CardTier tier,
        int paid,
        int expected
    )
    {
        var count = new Value.SectionCardCount(
            RunSkillSectionScope.SelfHandAndStash,
            new Condition.Tag([CardTag.Property]),
            new(RunSkillValueModifierMode.Multiply, (int)tier)
        );
        var skill = Skill("s", aura: new Aura.IncomeAura(count, true), tier: tier);
        Sync(skill, Item("shop", Section.SelectionSet, tags: [CardTag.Property]));
        Frame(new RunSkillPlayerIncomeGainedEvent(paid));
        Assert.Null(
            RunSkillImpactFormatter.Format(
                Tracker.TryGetRecord("s"),
                "en",
                BppChineseLocaleMode.Mainland
            )
        );
        Sync(
            skill,
            Item("house", tags: [CardTag.Property]) with
            {
                Tags = [CardTag.Tool],
            },
            Item("stash", Section.Stash) with
            {
                Tags = [CardTag.Property],
            },
            Item("enemy", tags: [CardTag.Property]) with
            {
                Owner = Owner.Opponent,
            }
        );
        Frame(new RunSkillPlayerIncomeGainedEvent(paid));
        Assert.Equal(expected, Record().Total(RunSkillImpactKind.Income));
    }

    [Fact]
    public void Multiple_income_writers_cannot_overdraw_the_payment()
    {
        var aura = new Aura.IncomeAura(new Value.Fixed(3), true);
        Sync(Skill("s", aura: aura), Skill("t", aura: aura));
        Frame(new RunSkillPlayerIncomeGainedEvent(5));
        Assert.Empty(Tracker.State.Ledger);
    }

    [Theory]
    [InlineData("Trader", false, 10, 3)]
    [InlineData("Trader", false, 1, 1)]
    [InlineData("Monster Tracker", true, 5, 3)]
    [InlineData("Monster Tracker", false, 5, 0)]
    [InlineData("Master Salesman", true, 10, 0)]
    public void Sell_auras_need_a_covered_sale(string id, bool loot, int paid, int expected)
    {
        var aura = new Aura.SellPriceAura(
            Op.Add,
            new Value.SelfCardAttribute("Custom_0"),
            id == "Monster Tracker" ? new Condition.Tag([CardTag.Loot]) : null
        );
        Sync(
            Skill(
                id,
                aura: aura,
                works: id == "Master Salesman" ? Works.CombatOnly : Works.Anywhere
            ),
            Item("sold", tags: loot ? [CardTag.Loot] : []),
            Item("unsold")
        );
        Assert.Null(Tracker.TryGetRecord(id));
        Frame(new RunSkillCardSoldEvent("sold", paid));
        Assert.Equal(expected, Tracker.TryGetRecord(id)?.Total(RunSkillImpactKind.Sell) ?? 0);
    }

    [Fact]
    public void Same_frame_removal_proves_coverage_even_when_the_apply_was_not_observed()
    {
        var skill = Skill("s", aura: new Aura.SellPriceAura(Op.Add, new Value.Fixed(2)));
        Tracker.ObserveGameStateSync(new([skill, Item("sold")], Attr("Gold", 0), ActiveAuras: []));
        Frame(Cover("s", "sold", true), new RunSkillCardSoldEvent("sold", 5));
        Assert.Equal(2, Record().Total(RunSkillImpactKind.Sell));
        Assert.Empty(Tracker.State.ActiveAuraTargets);
    }

    [Fact]
    public void Arbitrage_uses_previous_displayed_cost_and_progressive_capped_rules()
    {
        var skill = Skill("s", aura: new Aura.RerollCostAura(new Value.Fixed(-3), true));
        Tracker.ObserveGameStateSync(
            new(
                [skill],
                Attr("Gold", 0),
                RerollRules: new(4, 2, 1, 4),
                RerollsRemaining: 4,
                DisplayedRerollCost: 0
            )
        );
        Frame(new RunSkillRerollCostChangedEvent(0));
        Assert.Null(Tracker.TryGetRecord("s"));
        Tracker.ObserveGameSim(new([new RunSkillRerollCostChangedEvent(0)], RerollsRemaining: 3));
        Assert.Equal(1, Record().Total(RunSkillImpactKind.Reroll));
        Tracker.ObserveGameSim(
            new(
                [new RunSkillRerollCostChangedEvent(1)],
                IsRerollCommandResponse: true,
                RerollsRemaining: 2
            )
        );
        Assert.Equal(4, Record().Total(RunSkillImpactKind.Reroll));
        Tracker.ObserveGameSim(new([new RunSkillRerollCostChangedEvent(1)], RerollsRemaining: 1));
        Assert.Equal(7, Record().Total(RunSkillImpactKind.Reroll));
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public void Shop_redeal_only_counts_in_the_same_encounter(bool same, int expected)
    {
        var skill = Skill("s", aura: new Aura.RerollCostAura(new Value.Fixed(2), true));
        var item = Item("old", Section.SelectionSet);
        Tracker.ObserveGameStateSync(
            new(
                [skill, item],
                Attr("Gold", 10),
                CurrentEncounterTemplateId: Guid.NewGuid(),
                DisplayedRerollCost: 1
            )
        );
        List<RunSkillGameSimEvent> events =
        [
            new RunSkillCardDisposedEvent("old"),
            new RunSkillCardDealtEvent("new", item.TemplateId, CardType.Item),
        ];
        if (!same)
            events.Add(new RunSkillStateTransitionedEvent("Shop", Guid.NewGuid()));
        Frame([.. events]);
        Assert.Equal(expected, Tracker.TryGetRecord("s")?.Total(RunSkillImpactKind.Reroll) ?? 0);
    }

    [Theory]
    [InlineData(false, 0, 8)]
    [InlineData(false, 1, 0)]
    [InlineData(true, 0, 0)]
    public void Thieves_Guild_requires_a_free_purchase_in_a_paid_selection(
        bool free,
        int paid,
        int expected
    )
    {
        var skill = Skill("s", aura: new Aura.BuyPriceAura(Op.Multiply, new Value.Fixed(0)));
        Tracker.ObserveGameStateSync(
            new(
                [skill, Item("shop", Section.SelectionSet) with { Tier = CardTier.Gold }],
                Attr("Gold", 8),
                SelectionIsFree: free
            )
        );
        Assert.Null(Tracker.TryGetRecord("s"));
        Frame(Buy("shop", paid), Cover("s", "shop", true));
        Assert.Equal(expected, Tracker.TryGetRecord("s")?.Total(RunSkillImpactKind.Purchase) ?? 0);
    }

    [Fact]
    public void Execution_in_purchase_frame_can_prove_the_zero_multiplier()
    {
        Sync(Skill("s", aura: new Aura.BuyPriceAura(Op.Multiply, new Value.Fixed(0))));
        Frame(new RunSkillCardDealtEvent("shop", Item("shop").TemplateId, CardType.Item));
        Frame(Execute("s", "shop"), Buy("shop"));
        Assert.Equal(2, Record().Total(RunSkillImpactKind.Purchase));
    }

    [Theory]
    [InlineData(4, 3, 1)]
    [InlineData(6, 4, 2)]
    [InlineData(6, 5, 1)]
    public void Partner_multiplier_reconciles_server_rounding(int price, int paid, int saved)
    {
        var item = Item("shop", Section.SelectionSet);
        Catalog[item.TemplateId] = Catalog[item.TemplateId] with
        {
            ExplicitBuyPrices = new Dictionary<CardTier, int> { { CardTier.Bronze, price } },
        };
        Sync(
            Skill("s", aura: new Aura.BuyPriceAura(Op.Multiply, new Value.Fixed(.75))),
            item with
            {
                Tier = CardTier.Diamond,
            }
        );
        Frame(Buy("shop", paid));
        Assert.Equal(saved, Record().Total(RunSkillImpactKind.Purchase));
    }

    [Theory]
    [InlineData(4, 4, 3, 9)]
    [InlineData(20, 16, 0, 0)]
    public void Merchant_Club_then_partner_then_free_never_exceeds_base_price(
        int subtract,
        int merchant,
        int partner,
        int free
    )
    {
        Sync(
            Skill(
                "merchant",
                Ability(
                    new AbilityAction.CardBuyPriceModify(Op.Subtract, new Value.Fixed(subtract))
                )
            ),
            Skill("partner", aura: new Aura.BuyPriceAura(Op.Multiply, new Value.Fixed(.75))),
            Skill("free", aura: new Aura.BuyPriceAura(Op.Multiply, new Value.Fixed(0)))
        );
        Tracker.ObserveGameSim(
            new(
                [
                    new RunSkillCardDealtEvent("shop", Item("shop").TemplateId, CardType.Item),
                    Cover("free", "shop"),
                    Cover("partner", "shop"),
                    Execute("merchant", "shop"),
                ],
                Cards: [new("shop", CardTier.Diamond)]
            )
        );
        Assert.Empty(Tracker.State.Ledger);
        Frame(Buy("shop"));
        Assert.Equal(merchant, Record("merchant").Total(RunSkillImpactKind.Purchase));
        Assert.Equal(
            partner,
            Tracker.TryGetRecord("partner")?.Total(RunSkillImpactKind.Purchase) ?? 0
        );
        Assert.Equal(free, Tracker.TryGetRecord("free")?.Total(RunSkillImpactKind.Purchase) ?? 0);
        Assert.Equal(16, Tracker.State.Ledger.Values.SelectMany(l => l).Sum(e => e.Amount));
    }

    [Fact]
    public void Merchant_Club_cannot_save_more_than_the_observed_difference()
    {
        Sync(
            Skill(
                "s",
                Ability(new AbilityAction.CardBuyPriceModify(Op.Subtract, new Value.Fixed(3)))
            ),
            Item("shop", Section.SelectionSet)
        );
        Frame(Execute("s", "shop"));
        Frame(Buy("shop", 1));
        Assert.Equal(1, Record().Total(RunSkillImpactKind.Purchase));
    }
}

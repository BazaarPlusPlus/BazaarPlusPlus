using BazaarPlusPlus.Core.Cards;
using Xunit;

namespace RunSkillImpact.Tests;

public sealed class ProtocolEdgeCaseTests : Fixture
{
    [Fact]
    public void Scavenger_matches_real_gamedata_Gain_change_type_on_level_up()
    {
        var small = Item("small-item", size: CardSize.Small);
        var ability = Ability(
            new AbilityAction.SpawnCards(
                new([new(new Condition.Size([CardSize.Small]))], "Sequential", new Value.Fixed(1)),
                true
            ),
            new Trigger.PlayerAttributeChanged("Level", "Gain", true)
        );
        Sync(Skill("scav", ability));
        Tracker.ObserveGameSim(
            new(
                [
                    new RunSkillCardSpawnedEvent(
                        small.InstanceId,
                        small.TemplateId,
                        CardType.Item,
                        Owner.Player,
                        Section.Hand
                    ),
                ],
                PlayerAttributes: Attr("Level", 2)
            )
        );
        Assert.Equal(1, Record("scav").Total(RunSkillImpactKind.Spawn));
        Assert.Equal(RunSkillSpawnCategory.SmallItem, Record("scav").Entries[0].Category);
    }

    [Fact]
    public void Catalytic_Converter_wrapped_in_Or_deduplicates_self_acquisition_and_respects_SelfSkills_prereq()
    {
        var catalyst = Item("catalyst");
        var filter = new Condition.TemplateId([catalyst.TemplateId]);
        var skillTemplateId = Guid.NewGuid();
        var ab0 = Ability(
            new AbilityAction.SpawnCards(
                new([new(filter)], "Sequential", new Value.Fixed(1)),
                true
            ),
            new Trigger.Or([new Trigger.CardPurchased(new Condition.CardType([CardType.Skill]))]),
            id: "0"
        );
        var ab1 = Ability(
            new AbilityAction.SpawnCards(
                new([new(filter)], "Sequential", new Value.Fixed(1)),
                true
            ),
            new Trigger.CardSelected(),
            id: "1"
        ) with
        {
            CardCountPrerequisite = new(
                RunSkillSectionScope.SelfSkills,
                new Condition.TemplateId([skillTemplateId]),
                RunSkillComparisonOp.Equal,
                0
            ),
        };
        Skills[skillTemplateId] = new(
            skillTemplateId,
            CardTier.Bronze,
            new Dictionary<CardTier, RunSkillTierData>
            {
                [CardTier.Bronze] = new(["0", "1"], [], new Dictionary<string, int>()),
            },
            new Dictionary<string, RunSkillAbilitySpec> { ["0"] = ab0, ["1"] = ab1 },
            new Dictionary<string, RunSkillAuraSpec>()
        );
        var catalytic = new RunSkillCardSnapshot(
            "cat-skl",
            skillTemplateId,
            CardType.Skill,
            Owner.None,
            Section.SelectionSet,
            CardTier.Bronze,
            CardSize.Medium
        );
        Sync(catalytic);

        // Two catalysts appear in the acquisition frame; Catalytic Converter has capacity 1, not 2.
        Frame(
            Buy("cat-skl"),
            new RunSkillPlayerSkillEquippedEvent("cat-skl", Owner.Player),
            new RunSkillCardSpawnedEvent(
                "c1",
                catalyst.TemplateId,
                CardType.Item,
                Owner.Player,
                Section.Hand
            ),
            new RunSkillCardSpawnedEvent(
                "c2",
                catalyst.TemplateId,
                CardType.Item,
                Owner.Player,
                Section.Hand
            )
        );
        Assert.Equal(1, Record("cat-skl").Total(RunSkillImpactKind.Spawn));
    }

    [Fact]
    public void Arbitrage_reads_displayed_reroll_cost_when_entering_merchant_via_GameSim()
    {
        var skill = Skill("arb", aura: new Aura.RerollCostAura(new Value.Fixed(2), true));
        Sync(skill);
        var merchantId = Guid.NewGuid();
        var item = Item("shop-1", Section.SelectionSet);
        Tracker.ObserveGameSim(
            new(
                [
                    new RunSkillStateTransitionedEvent("Encounter", merchantId),
                    new RunSkillCardDealtEvent(item.InstanceId, item.TemplateId, CardType.Item),
                ],
                RerollRules: new(3, 2, 4, 8),
                RerollsRemaining: 3,
                DisplayedRerollCost: 2
            )
        );
        Tracker.ObserveGameSim(
            new(
                [
                    new RunSkillCardDisposedEvent(item.InstanceId),
                    new RunSkillCardDealtEvent("shop-2", item.TemplateId, CardType.Item),
                ],
                IsRerollCommandResponse: true,
                RerollsRemaining: 2,
                DisplayedRerollCost: 4
            )
        );
        Assert.Equal(2, Record("arb").Total(RunSkillImpactKind.Reroll));
    }

    [Fact]
    public void Thieves_Guild_locks_free_purchase_when_disable_effect_targets_self()
    {
        var freeAura = new Aura.BuyPriceAura(Op.Multiply, new Value.Fixed(0));
        var skill = Skill("thieves", aura: freeAura);
        var item = Item("goods", Section.SelectionSet, CardSize.Large) with
        {
            Tier = CardTier.Silver,
        };
        Tracker.ObserveGameStateSync(new([skill, item], Attr("Gold", 20), ActiveAuras: []));

        // Real server emits disable ability targeting the skill itself in the purchase frame.
        Frame(
            new RunSkillCardPurchasedEvent("goods", 0, Owner.Player, Section.Hand),
            new RunSkillEffectExecutedEvent(
                "1",
                "CardModifyAttribute",
                "thieves",
                "goods",
                false,
                "thieves"
            )
        );
        Assert.Equal(12, Record("thieves").Total(RunSkillImpactKind.Purchase));
    }

    [Fact]
    public void Healthy_Tip_is_not_polluted_by_item_gold_effect_when_attribute_is_known()
    {
        var healthyTip = Skill(
            "ht",
            Ability(
                new AbilityAction.PermanentPlayerAttributeModify(
                    "HealthMax",
                    Op.Add,
                    new Value.AttributeChange(),
                    true
                ),
                new Trigger.PlayerAttributeChanged("Gold", "Gain", true)
            )
        );
        Sync(healthyTip, Item("spare-change"));
        Tracker.ObserveGameSim(
            new(
                [
                    new RunSkillEffectExecutedEvent(
                        "0",
                        "PlayerModifyAttribute",
                        "spare-change",
                        null,
                        true,
                        null,
                        AttributeType: "Gold"
                    ),
                    new RunSkillEffectExecutedEvent(
                        "0",
                        "PlayerModifyAttribute",
                        "ht",
                        null,
                        true,
                        null,
                        AttributeType: "HealthMax"
                    ),
                ],
                PlayerAttributes: new Dictionary<string, int> { ["Gold"] = 14, ["HealthMax"] = 108 }
            )
        );
        Assert.Equal(8, Record("ht").Total(RunSkillImpactKind.PermanentAttribute, "HealthMax"));
    }

    [Fact]
    public void Thieves_Guild_reconnect_only_covers_zero_priced_shop_items()
    {
        var freeAura = new Aura.BuyPriceAura(Op.Multiply, new Value.Fixed(0));
        var skill = Skill("thieves", aura: freeAura);
        var paidShopItem = Item("paid-item", Section.SelectionSet) with
        {
            Attributes = new Dictionary<string, int> { ["BuyPrice"] = 4 },
        };
        var freeShopItem = Item("free-item", Section.SelectionSet) with
        {
            Attributes = new Dictionary<string, int> { ["BuyPrice"] = 0 },
        };
        Sync(skill, paidShopItem, freeShopItem);
        Assert.DoesNotContain(
            new RunSkillAuraTarget("thieves", "a", "paid-item"),
            Tracker.State.ActiveAuraTargets
        );
        Assert.Contains(
            new RunSkillAuraTarget("thieves", "a", "free-item"),
            Tracker.State.ActiveAuraTargets
        );
    }
}

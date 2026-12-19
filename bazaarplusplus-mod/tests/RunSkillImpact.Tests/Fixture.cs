global using BazaarPlusPlus.Core.Cards;
global using BazaarPlusPlus.Game.RunSkillImpact;
global using Xunit;
global using AbilityAction = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAbilityActionSpec;
global using Aura = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAuraActionSpec;
global using Condition = BazaarPlusPlus.Game.RunSkillImpact.RunSkillCardCondition;
global using Kind = BazaarPlusPlus.Game.RunSkillImpact.RunSkillImpactKind;
global using Op = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAttributeOp;
global using Owner = BazaarPlusPlus.Game.RunSkillImpact.RunSkillCardOwner;
global using Section = BazaarPlusPlus.Game.RunSkillImpact.RunSkillCardSection;
global using Trigger = BazaarPlusPlus.Game.RunSkillImpact.RunSkillTriggerSpec;
global using Value = BazaarPlusPlus.Game.RunSkillImpact.RunSkillValueSpec;
global using Works = BazaarPlusPlus.Game.RunSkillImpact.RunSkillEffectWorksIn;

namespace RunSkillImpact.Tests;

public abstract class Fixture : IRunSkillTemplateProvider
{
    protected readonly Dictionary<Guid, RunSkillTemplate> Skills = [];
    protected readonly Dictionary<Guid, RunCardCatalogInfo> Catalog = [];
    protected readonly RunSkillImpactTracker Tracker;

    protected Fixture() => Tracker = new(this);

    public RunSkillTemplate? GetSkillTemplate(Guid templateId) =>
        Skills.GetValueOrDefault(templateId);

    public RunCardCatalogInfo? GetCardInfo(Guid templateId) =>
        Catalog.GetValueOrDefault(templateId);

    public int? GetStandardItemBuyPrice(CardSize size, CardTier tier) => null;

    protected RunSkillCardSnapshot Skill(
        string id,
        RunSkillAbilitySpec? ability = null,
        RunSkillAuraActionSpec? aura = null,
        int amount = 3,
        CardTier tier = CardTier.Bronze,
        Works works = Works.Anywhere,
        RunSkillAbilitySpec? second = null
    )
    {
        var guid = Guid.NewGuid();
        var abilities = new[] { ability, second }
            .OfType<RunSkillAbilitySpec>()
            .ToDictionary(a => a.Id);
        var auras = new Dictionary<string, RunSkillAuraSpec>();
        if (aura != null)
            auras.Add("a", new("a", works, aura));
        Skills[guid] = new(
            guid,
            CardTier.Bronze,
            Enum.GetValues<CardTier>()
                .Where(t => t != CardTier.Legendary)
                .ToDictionary(
                    t => t,
                    t => new RunSkillTierData(
                        abilities.Keys.ToArray(),
                        auras.Keys.ToArray(),
                        new Dictionary<string, int> { { "Custom_0", amount + (int)t } }
                    )
                ),
            abilities,
            auras
        );
        return new(id, guid, CardType.Skill, Owner.Player, Section.Other, tier, CardSize.Small);
    }

    protected RunSkillCardSnapshot Item(
        string id,
        Section section = Section.Hand,
        CardSize size = CardSize.Small,
        CardTag[]? tags = null,
        string[]? hidden = null,
        RunSkillAbilitySpec? competitor = null
    )
    {
        var guid = Guid.NewGuid();
        Catalog[guid] = new(
            guid,
            CardType.Item,
            size,
            CardTier.Bronze,
            tags ?? [],
            hidden ?? [],
            [],
            SpawnAbilities: competitor == null ? null : [competitor],
            EnglishTitle: id
        );
        return new(
            id,
            guid,
            CardType.Item,
            section == Section.SelectionSet ? Owner.None : Owner.Player,
            section,
            CardTier.Bronze,
            size
        );
    }

    protected static RunSkillAbilitySpec Ability(
        AbilityAction action,
        Trigger? trigger = null,
        string id = "0"
    ) => new(id, Works.Anywhere, trigger ?? new Trigger.Other(), [action]);

    protected static RunSkillAbilitySpec Gain(string attr = "HealthMax", Value? value = null) =>
        Ability(
            new AbilityAction.PermanentPlayerAttributeModify(
                attr,
                Op.Add,
                value ?? new Value.SelfCardAttribute("Custom_0"),
                true
            )
        );

    protected static RunSkillEffectExecutedEvent Execute(
        string source,
        string? target = null,
        string id = "0",
        string? attr = null
    ) =>
        new(
            id,
            target == null ? "TActionPlayerModifyAttribute" : "TActionCardModifyAttribute",
            source,
            null,
            target == null,
            target,
            attr
        );

    protected static RunSkillEffectAuraExecutedEvent Cover(
        string source,
        string? target = null,
        bool remove = false
    ) => new("a", source, remove ? [] : [new(target)], remove ? [new(target)] : []);

    protected static RunSkillCardPurchasedEvent Buy(string id, int paid = 0) =>
        new(id, paid, Owner.Player, Section.Hand);

    protected static Dictionary<string, int> Attr(string name, int value) =>
        new() { { name, value } };

    protected void Sync(params RunSkillCardSnapshot[] cards) =>
        Tracker.ObserveGameStateSync(
            new(
                cards,
                new Dictionary<string, int>
                {
                    { "Level", 1 },
                    { "HealthMax", 100 },
                    { "Gold", 0 },
                }
            )
        );

    protected void Frame(params RunSkillGameSimEvent[] events) =>
        Tracker.ObserveGameSim(new(events));

    protected RunSkillImpactRecord Record(string id = "s") =>
        Assert.IsType<RunSkillImpactRecord>(Tracker.TryGetRecord(id));
}

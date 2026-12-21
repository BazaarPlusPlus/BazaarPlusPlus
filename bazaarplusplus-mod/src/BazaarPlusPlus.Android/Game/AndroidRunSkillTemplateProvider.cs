using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Game.RunSkillImpact;
using Il2CppBazaarGameShared.Domain.Cards;
using Il2CppBazaarGameShared.Domain.Cards.Encounter.Event;
using Il2CppBazaarGameShared.Domain.Cards.Item;
using Il2CppBazaarGameShared.Domain.Cards.Skill;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.Domain.Effect;
using Il2CppBazaarGameShared.Domain.Effect.Actions;
using Il2CppBazaarGameShared.Domain.Effect.AuraActions;
using Il2CppBazaarGameShared.Domain.Effect.Trigger;
using Il2CppBazaarGameShared.Domain.Prerequisites;
using Il2CppBazaarGameShared.Domain.Prerequisites.Conditionals;
using Il2CppBazaarGameShared.Domain.Runs;
using Il2CppBazaarGameShared.Domain.Spawning.SpawnFilters;
using Il2CppBazaarGameShared.Domain.Spawning.SpawnFilters.Constraints;
using Il2CppBazaarGameShared.Domain.Spawning.SpawnGroups;
using Il2CppBazaarGameShared.Domain.Spawning.SpawningContexts;
using Il2CppBazaarGameShared.Domain.Targeting;
using Il2CppBazaarGameShared.Domain.Values;
using Il2CppBazaarGameShared.Domain.Values.ReferenceValues;
using ActionSpec = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAbilityActionSpec;
using Aura = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAuraActionSpec;
using Condition = BazaarPlusPlus.Game.RunSkillImpact.RunSkillCardCondition;
using Data = Il2CppTheBazaar.Data;
using Native = Il2CppSystem.Collections.Generic;
using Section = Il2CppBazaarGameShared.Domain.Targeting.ETargetCardSectionTargetSection;
using Trigger = BazaarPlusPlus.Game.RunSkillImpact.RunSkillTriggerSpec;
using ValueSpec = BazaarPlusPlus.Game.RunSkillImpact.RunSkillValueSpec;

namespace BazaarPlusPlus.Android.Game;

internal sealed class AndroidRunSkillTemplateProvider : IRunSkillTemplateProvider
{
    // One projection per template, including non-skill writers competing for the same delta.
    private sealed record Projection(
        RunCardCatalogInfo Card,
        RunSkillTemplate? Skill,
        Dictionary<string, string> PlayerEffects,
        Dictionary<string, string> CardEffects,
        Dictionary<string, string> Auras
    );

    private IntPtr _staticData;
    private readonly Dictionary<Guid, Projection> _cards = new();
    private readonly Dictionary<(CardSize, CardTier), int> _prices = new();
    private Guid? _mode;

    public RunSkillTemplate? GetSkillTemplate(Guid templateId) => Lookup(templateId)?.Skill;

    public RunCardCatalogInfo? GetCardInfo(Guid templateId) => Lookup(templateId)?.Card;

    public string? ResolveEffectAttributeType(
        Guid sourceTemplateId,
        string effectId,
        EActionCommandType actionType
    ) =>
        actionType switch
        {
            EActionCommandType.PlayerModifyAttribute => Lookup(sourceTemplateId)
                ?.PlayerEffects.GetValueOrDefault(effectId),
            EActionCommandType.CardModifyAttribute => Lookup(sourceTemplateId)
                ?.CardEffects.GetValueOrDefault(effectId),
            _ => null,
        };

    public string? ResolveAuraAttributeType(Guid sourceTemplateId, string effectId) =>
        Lookup(sourceTemplateId)?.Auras.GetValueOrDefault(effectId);

    private bool Ready()
    {
        var pointer = Data.IsManagerCreated()
            ? Data.GetStatic()?.Pointer ?? IntPtr.Zero
            : IntPtr.Zero;
        if (pointer != _staticData)
        {
            _staticData = pointer;
            _cards.Clear();
            _prices.Clear();
            _mode = null;
        }
        return pointer != IntPtr.Zero;
    }

    public int? GetStandardItemBuyPrice(CardSize size, CardTier tier)
    {
        if (!Ready() || Data.Run is not { } run)
            return null;
        var mode = run.GameModeId;
        if (!Guid.TryParse(mode.ToString(), out var id))
            return null;
        if (id != _mode)
        {
            _prices.Clear();
            var prices = Data.GetStatic()?.GetGameModeById(mode)?.StandardPrices?.ItemBuyPrices;
            if (prices == null)
                return null;
            foreach (var row in prices)
                if (AndroidCardFacets.Size.TryToFacet(row.Key, out var s) && row.Value != null)
                    foreach (var price in row.Value)
                        if (AndroidCardFacets.Tier.TryToFacet(price.Key, out var t))
                            _prices[(s, t)] = price.Value;
            _mode = id;
        }
        return _prices.TryGetValue((size, tier), out var value) ? value : null;
    }

    private Projection? Lookup(Guid id)
    {
        if (!Ready())
            return null;
        if (_cards.TryGetValue(id, out var cached))
            return cached;
        var card = AndroidCardTemplateText.Template(id);
        if (card == null)
            return null;
        return _cards[id] = Project(id, card);
    }

    private static Projection Project(Guid id, TCardBase card)
    {
        var skill = card.TryCast<TCardSkill>();
        var item = card.TryCast<TCardItem>();
        var abilities = new Dictionary<string, RunSkillAbilitySpec>();
        var auras = new Dictionary<string, RunSkillAuraSpec>();
        var playerEffects = new Dictionary<string, string>();
        var cardEffects = new Dictionary<string, string>();
        var auraAttributes = new Dictionary<string, string>();
        HashSet<string>? activeItemAbilityIds = null;
        if (item?.Tiers != null)
        {
            activeItemAbilityIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in item.Tiers)
                if (entry.Value?.AbilityIds != null)
                    foreach (var abilityId in entry.Value.AbilityIds)
                        if (abilityId != null)
                            activeItemAbilityIds.Add(abilityId);
        }
        if (card.Abilities != null)
            foreach (var pair in card.Abilities)
            {
                var ability = pair.Value;
                if (ability == null)
                    continue;
                var actions = new List<ActionSpec>();
                var playerAttributes = new HashSet<string>(StringComparer.Ordinal);
                var cardAttributes = new HashSet<string>(StringComparer.Ordinal);
                AddActions(
                    ability.Action,
                    actions,
                    playerAttributes,
                    cardAttributes,
                    skill != null
                );
                if (playerAttributes.Count == 1)
                    playerEffects[pair.Key] = playerAttributes.First();
                if (cardAttributes.Count == 1)
                    cardEffects[pair.Key] = cardAttributes.First();
                var includeAbility =
                    skill != null
                    || (
                        actions.Any(a => a is ActionSpec.SpawnCards)
                        && (activeItemAbilityIds == null || activeItemAbilityIds.Contains(pair.Key))
                    );
                if (includeAbility)
                    abilities[pair.Key] = Ability(ability, actions);
            }
        if (card.Auras != null)
            foreach (var pair in card.Auras)
            {
                var aura = pair.Value;
                if (aura == null)
                    continue;
                var player = aura.Action?.TryCast<TAuraActionPlayerModifyAttribute>();
                var target = aura.Action?.TryCast<TAuraActionCardModifyAttribute>();
                var attribute =
                    player?.AttributeType.ToString() ?? target?.AttributeType.ToString();
                if (attribute != null)
                    auraAttributes[pair.Key] = attribute;
                if (skill != null)
                    auras[pair.Key] = new(
                        aura.Id,
                        WorksIn(aura.WorksIn),
                        AuraAction(player, target)
                    );
            }

        var startingTier = Tier(card.StartingTier);
        RunSkillTemplate? template = null;
        if (skill != null)
        {
            var tiers = new Dictionary<CardTier, RunSkillTierData>();
            if (skill.Tiers != null)
                foreach (var entry in skill.Tiers)
                {
                    var tier = entry.Value;
                    tiers[Tier(entry.Key)] = new(
                        Set(tier.AbilityIds, x => x),
                        Set(tier.AuraIds, x => x),
                        Attributes(tier.Attributes)
                    );
                }
            template = new(id, startingTier, tiers, abilities, auras);
        }
        var prices = new Dictionary<CardTier, int>();
        if (item?.Tiers != null)
            foreach (var entry in item.Tiers)
                if (
                    entry.Value.Attributes?.TryGetValue(ECardAttributeType.BuyPrice, out var price)
                    == true
                )
                    prices[Tier(entry.Key)] = price;
        var rules = card.TryCast<TCardEncounterEvent>()?.SelectionContext?.Rules?.RerollRules;
        var info = new RunCardCatalogInfo(
            id,
            AndroidCardFacets.CapturedType(card.Type),
            AndroidCardFacets.CapturedSize(card.Size) ?? CardSize.Small,
            startingTier,
            Facets(card.Tags, AndroidCardFacets.Tag),
            Set(card.HiddenTags, x => x.ToString()),
            Facets(card.Heroes, AndroidCardFacets.Hero),
            prices.Count == 0 ? null : prices,
            skill == null && abilities.Count > 0 ? abilities.Values.ToArray() : null,
            Rerolls(rules),
            card.Localization?.Title?.Text ?? card.InternalName
        );
        return new(info, template, playerEffects, cardEffects, auraAttributes);
    }

    internal static RunRerollRules? Rerolls(RerollRules? rules) =>
        rules == null
            ? null
            : new(
                AndroidGameIds.Unboxed(() => rules.TotalAllowedRerolls),
                AndroidGameIds.Unboxed(() => rules.CostIncrease),
                AndroidGameIds.Unboxed(() => rules.StartingCost),
                AndroidGameIds.Unboxed(() => rules.CostMax)
            );

    private static RunSkillAbilitySpec Ability(TCardAbility ability, List<ActionSpec> actions)
    {
        RunTriggerSourceTierPrerequisite? tier = null;
        RunSkillCardCountPrerequisite? count = null;
        if (ability.Prerequisites != null)
            foreach (var prerequisite in ability.Prerequisites)
            {
                var cards = prerequisite.TryCast<TPrerequisiteCardCount>();
                var subject = cards?.Subject;
                if (cards == null || subject == null)
                    continue;
                if (
                    subject.TryCast<TTargetCardTriggerSource>() != null
                    && subject.Conditions?.TryCast<TCardConditionalTier>() is { } filter
                )
                    tier = new(Facets(filter.Tiers, AndroidCardFacets.Tier), filter.IsNot);
                else if (
                    subject.TryCast<TTargetCardSection>() is { } section
                    && TryComparison(cards.Comparison) is { } comparison
                )
                    count = new(
                        Scope(section.TargetSection),
                        CardCondition(section.Conditions),
                        comparison,
                        cards.Amount
                    );
            }
        return new(
            ability.Id,
            WorksIn(ability.WorksIn),
            ReadTrigger(ability.Trigger),
            actions,
            Day(ability.Prerequisites),
            tier,
            count
        );
    }

    private static RunDayPrerequisite? Day(Native.List<ITPrerequisite>? prerequisites)
    {
        if (prerequisites != null)
            foreach (var p in prerequisites)
                if (
                    p.TryCast<TPrerequisiteRun>()?.Conditions?.TryCast<TRunConditionalCurrentDay>()
                        is { } day
                    && TryComparison(day.ComparisonOperator) is { } comparison
                )
                    return new(comparison, (int)day.CurrentDay);
        return null;
    }

    private static Trigger ReadTrigger(TTriggerBase? trigger)
    {
        if (trigger?.TryCast<TTriggerOr>() is { } either)
            return new Trigger.Or(Map(either.Triggers, ReadTrigger));
        if (trigger?.TryCast<TTriggerOnCardPurchased>() is { } buy)
            return new Trigger.CardPurchased(
                CardCondition(buy.Subject?.Conditions),
                buy.Subject?.TryCast<TTargetCardSelf>() != null,
                ExcludesSelf(buy.Subject)
            );
        if (trigger?.TryCast<TTriggerOnCardSold>() is { } sale)
            return new Trigger.CardSold(
                CardCondition(sale.Subject?.Conditions),
                ExcludesSelf(sale.Subject)
            );
        if (trigger?.TryCast<TTriggerOnCardSelected>() != null)
            return new Trigger.CardSelected();
        if (trigger?.TryCast<TTriggerOnCardUpgraded>() is { } upgrade)
            return new Trigger.CardUpgraded(
                upgrade.Subject?.TryCast<TTargetCardSelf>() != null,
                upgrade.ExcludeFusion
            );
        if (trigger?.TryCast<TTriggerOnDayStarted>() != null)
            return new Trigger.DayStarted();
        if (trigger?.TryCast<TTriggerOnHourStarted>() != null)
            return new Trigger.HourStarted();
        if (trigger?.TryCast<TTriggerOnEncounterSelected>() is { } selected)
            return new Trigger.EncounterSelected(CardCondition(selected.Conditions));
        if (trigger?.TryCast<TTriggerOnEncounterCardsDealt>() is { } dealt)
            return new Trigger.EncounterCardsDealt(CardCondition(dealt.Conditions));
        if (trigger?.TryCast<TTriggerOnFightEnded>() is { } end)
        {
            var outcome = AndroidGameIds.Unboxed(() => end.CombatOutcome);
            return new Trigger.FightEnded(
                AndroidGameIds.Unboxed(() => end.CombatType)?.ToString(),
                outcome == EVictoryCondition.Lose ? "Loss" : outcome?.ToString()
            );
        }
        if (trigger?.TryCast<TTriggerOnFightStarted>() is { } start)
            return new Trigger.FightStarted(
                AndroidGameIds.Unboxed(() => start.CombatType)?.ToString()
            );
        if (trigger?.TryCast<TTriggerOnPlayerAttributeChanged>() is { } changed)
            return new Trigger.PlayerAttributeChanged(
                changed.AttributeType.ToString(),
                changed.ChangeType.ToString(),
                TargetsPlayer(changed.Subject)
            );
        if (trigger?.TryCast<TTriggerOnCardQuestCompleted>() is { } quest)
            return new Trigger.CardQuestCompleted(
                quest.Subject?.TryCast<TTargetCardSection>()?.TargetSection
                    is Section.SelfHandAndStash
                        or Section.AbsolutePlayerHandAndStash
            );
        return new Trigger.Other();
    }

    private static bool ExcludesSelf(TTargetCardBase? target) =>
        target?.TryCast<TTargetCardSection>()?.ExcludeSelf == true
        || target?.TryCast<TTargetCardTriggerSource>()?.ExcludeSelf == true;

    private static bool TargetsPlayer(TTargetPlayerBase? target) =>
        target?.TryCast<TTargetPlayerRelative>()?.TargetMode == ETargetPlayerRelativeTargetMode.Self
        || target?.TryCast<TTargetPlayerAbsolute>()?.TargetMode
            == ETargetPlayerAbsoluteTargetMode.Player
        || target?.TryCast<TTargetPlayer>()?.TargetMode
            is ETargetPlayerTargetMode.Self
                or ETargetPlayerTargetMode.AbsolutePlayer
                or ETargetPlayerTargetMode.Both;

    private static void AddActions(
        ITAction? action,
        List<ActionSpec> actions,
        HashSet<string> playerAttributes,
        HashSet<string> cardAttributes,
        bool skill
    )
    {
        if (action?.TryCast<TActionAnd>() is { } and)
        {
            if (and.Actions != null)
                foreach (var child in and.Actions)
                    AddActions(child, actions, playerAttributes, cardAttributes, skill);
            return;
        }
        if (action?.TryCast<TActionPlayerModifyAttribute>() is { } player)
        {
            playerAttributes.Add(player.AttributeType.ToString());
            if (skill && player.Duration == null)
                actions.Add(
                    new ActionSpec.PermanentPlayerAttributeModify(
                        player.AttributeType.ToString(),
                        Operation(player.Operation),
                        Value(player.Value),
                        TargetsPlayer(player.Target)
                    )
                );
            return;
        }
        if (action?.TryCast<TActionCardModifyAttribute>() is { } card)
        {
            cardAttributes.Add(card.AttributeType.ToString());
            if (skill && card.AttributeType == ECardAttributeType.BuyPrice && card.Duration == null)
                actions.Add(
                    new ActionSpec.CardBuyPriceModify(Operation(card.Operation), Value(card.Value))
                );
            return;
        }
        if (
            action?.TryCast<TActionGameSpawnCards>() is { } spawn
            && spawn.SpawnContext?.TryCast<TSpawnContextQuery>() is { } query
        )
            actions.Add(
                new ActionSpec.SpawnCards(
                    new(
                        Map(query.Groups, Group),
                        query.SelectionMethod.ToString(),
                        OptionalValue(query.Limit)
                    ),
                    TargetsPlayer(spawn.TargetPlayer)
                )
            );
        else if (skill && action?.TryCast<TActionCardUpgrade>() is { } upgrade)
            actions.Add(new ActionSpec.CardUpgrade(OptionalValue(upgrade.TargetCount)));
    }

    private static Aura AuraAction(
        TAuraActionPlayerModifyAttribute? player,
        TAuraActionCardModifyAttribute? card
    )
    {
        if (player != null)
            return player.AttributeType switch
            {
                EPlayerAttributeType.Income => new Aura.IncomeAura(
                    Value(player.Value),
                    TargetsPlayer(player.Target)
                ),
                EPlayerAttributeType.RerollCostModifier => new Aura.RerollCostAura(
                    Value(player.Value),
                    TargetsPlayer(player.Target)
                ),
                _ => new Aura.Other(),
            };
        if (card != null)
            return card.AttributeType switch
            {
                ECardAttributeType.SellPrice => new Aura.SellPriceAura(
                    Operation(card.Operation),
                    Value(card.Value),
                    CardCondition(card.Target?.Conditions)
                ),
                ECardAttributeType.BuyPrice => new Aura.BuyPriceAura(
                    Operation(card.Operation),
                    Value(card.Value),
                    CardCondition(card.Target?.Conditions)
                ),
                _ => new Aura.Other(),
            };
        return new Aura.Other();
    }

    private static ValueSpec? OptionalValue(ITValue? value) => value == null ? null : Value(value);

    private static ValueSpec Value(ITValue? value)
    {
        if (value?.TryCast<TFixedValue>() is { } number)
            return new ValueSpec.Fixed(number.Value);
        // The server delta already includes any multiplier, even a dynamic card attribute.
        // Core uses this marker to allocate the residual without evaluating the modifier again.
        if (value?.TryCast<TReferenceValueAttributeChange>() != null)
            return new ValueSpec.AttributeChange();
        RunSkillValueModifier? modifier = null;
        if (value?.TryCast<TReferenceValueBase>()?.Modifier is { } m)
        {
            if (
                m.Value?.TryCast<TFixedValue>() is not { } operand
                || !Enum.TryParse<RunSkillValueModifierMode>(m.ModifyMode.ToString(), out var mode)
            )
                return new ValueSpec.Unsupported();
            modifier = new(mode, operand.Value, m.ShouldRound);
        }
        if (
            value?.TryCast<TReferenceValueCardCount>()?.Target?.TryCast<TTargetCardSection>() is
            { } section
        )
            return new ValueSpec.SectionCardCount(
                Scope(section.TargetSection),
                CardCondition(section.Conditions),
                modifier
            );
        if (
            value?.TryCast<TReferenceValueWithTargetCard>()?.Target?.TryCast<TTargetCardSelf>()
            != null
        )
        {
            var attr =
                value.TryCast<TReferenceValueCardAttribute>()?.AttributeType
                ?? value.TryCast<TReferenceValueCardAttributeUnscaled>()?.AttributeType;
            if (attr is { } attribute)
                return new ValueSpec.SelfCardAttribute(attribute.ToString(), modifier);
        }
        return new ValueSpec.Unsupported();
    }

    private static RunSkillSpawnGroupSpec Group(TSpawnGroup group)
    {
        var filters = Map(group.Filters, Filter);
        Condition condition = filters.Count switch
        {
            0 => new Condition.Any(),
            1 => filters[0],
            _ => new Condition.And(filters),
        };
        return new(condition, OptionalValue(group.Limit), Day(group.Prerequisites));
    }

    private static Condition Filter(ITSpawnFilter filter)
    {
        if (filter.TryCast<TSpawnFilterIdList>() is { } list)
            return new Condition.TemplateId(ParseGuids(list.Ids));
        if (filter.TryCast<TSpawnFilterQuery>() is { } query)
            return Constraint(query.Constraints);
        if (filter.TryCast<TSpawnFilterTarget>()?.Target?.Conditions is { } conditions)
            return CardCondition(conditions) ?? new Condition.Unsupported();
        return new Condition.Unsupported();
    }

    private static Condition Constraint(IConstraint? c)
    {
        if (c == null)
            return new Condition.Any();
        if (c.TryCast<ConstraintAnd>() is { } all)
            return new Condition.And(Map(all.Constraints, Constraint));
        if (c.TryCast<ConstraintOr>() is { } any)
            return new Condition.Or(Map(any.Constraints, Constraint));
        if (c.TryCast<ConstraintCardType>() is { } type)
            return new Condition.CardType(Facets(type.Types, AndroidCardFacets.Type), type.IsNot);
        if (c.TryCast<ConstraintTag>() is { } tags)
            return new Condition.Tag(
                Facets(tags.Tags, AndroidCardFacets.Tag),
                tags.IsNot ? RunSkillListOperator.None : RunSkillListOperator.Any
            );
        if (c.TryCast<ConstraintHiddenTag>() is { } hidden)
            return new Condition.HiddenTag(
                Set(hidden.HiddenTags, x => x.ToString()),
                IsNot: hidden.IsNot
            );
        if (c.TryCast<ConstraintHero>() is { } hero)
            return new Condition.Hero(
                Facets(hero.Heroes, AndroidCardFacets.Hero),
                RunSkillListOperator.Any,
                hero.IsNot
            );
        if (c.TryCast<ConstraintId>() is { } id)
            return new Condition.TemplateId(ParseGuids(id.Ids), id.IsNot);
        if (c.TryCast<ConstraintSize>() is { } size)
            return new Condition.Size(Facets(size.Sizes, AndroidCardFacets.Size), size.IsNot);
        if (c.TryCast<ConstraintTier>() is { } tier)
            return new Condition.Tier(Facets(tier.Tiers, AndroidCardFacets.Tier), tier.IsNot);
        return new Condition.Unsupported();
    }

    private static Condition? CardCondition(ITCardConditional? c)
    {
        if (c == null)
            return null;
        if (c.TryCast<TCardConditionalAnd>() is { } all)
            return new Condition.And(MapNonNull(all.Conditions, CardCondition));
        if (c.TryCast<TCardConditionalOr>() is { } any)
            return new Condition.Or(MapNonNull(any.Conditions, CardCondition));
        if (c.TryCast<TCardConditionalType>() is { } type)
            return new Condition.CardType(
                [AndroidCardFacets.CapturedType(type.CardType)],
                type.IsNot
            );
        if (c.TryCast<TCardConditionalTag>() is { } tags)
            return new Condition.Tag(
                Facets(tags.Tags, AndroidCardFacets.Tag),
                Operator(tags.Operator)
            );
        if (c.TryCast<TCardConditionalHiddenTag>() is { } hidden)
            return new Condition.HiddenTag(
                Set(hidden.Tags, x => x.ToString()),
                Operator(hidden.Operator)
            );
        if (c.TryCast<TCardConditionalHero>() is { } hero)
            return new Condition.Hero(
                Facets(hero.Heroes, AndroidCardFacets.Hero),
                Operator(hero.Operator)
            );
        if (c.TryCast<TCardConditionalId>() is { } id)
            return Guid.TryParse(id.Id.ToString(), out var parsedId)
                ? new Condition.TemplateId([parsedId], id.IsNot)
                : new Condition.Unsupported();
        if (c.TryCast<TCardConditionalSize>() is { } size)
            return new Condition.Size(Facets(size.Sizes, AndroidCardFacets.Size), size.IsNot);
        if (c.TryCast<TCardConditionalTier>() is { } tier)
            return new Condition.Tier(Facets(tier.Tiers, AndroidCardFacets.Tier), tier.IsNot);
        return new Condition.Unsupported();
    }

    internal static RunSkillSectionScope Scope(Section section) =>
        section switch
        {
            Section.SelfSkills or Section.AbsolutePlayerSkills => RunSkillSectionScope.SelfSkills,
            Section.SelfBoard => RunSkillSectionScope.SelfBoard,
            Section.SelfHandAndStash or Section.AbsolutePlayerHandAndStash =>
                RunSkillSectionScope.SelfHandAndStash,
            Section.SelfHand or Section.AbsolutePlayerHand => RunSkillSectionScope.SelfHand,
            Section.SelfStash or Section.AbsolutePlayerStash => RunSkillSectionScope.SelfStash,
            Section.SelectionSet => RunSkillSectionScope.SelectionSet,
            _ => RunSkillSectionScope.Other,
        };

    private static RunSkillEffectWorksIn WorksIn(EEffectWorksIn value) =>
        Enum.TryParse<RunSkillEffectWorksIn>(value.ToString(), out var parsed)
            ? parsed
            : RunSkillEffectWorksIn.Anywhere;

    private static RunSkillComparisonOp? TryComparison(EComparisonOperator value) =>
        Enum.TryParse<RunSkillComparisonOp>(value.ToString(), out var parsed) ? parsed : null;

    private static RunSkillListOperator Operator(EListComparisonOperator value) =>
        Enum.TryParse<RunSkillListOperator>(value.ToString(), out var parsed)
            ? parsed
            : RunSkillListOperator.Any;

    private static RunSkillAttributeOp Operation(EAttributeModifierOperation value) =>
        Enum.TryParse<RunSkillAttributeOp>(value.ToString(), out var parsed)
            ? parsed
            : RunSkillAttributeOp.Other;

    private static List<Guid> ParseGuids(Native.List<Il2CppSystem.Guid>? source)
    {
        var values = new List<Guid>();
        if (source != null)
            foreach (var value in source)
                if (Guid.TryParse(value.ToString(), out var parsed))
                    values.Add(parsed);
        return values;
    }

    private static List<Guid> ParseGuids(Native.HashSet<Il2CppSystem.Guid>? source)
    {
        var values = new List<Guid>();
        if (source != null)
            foreach (var value in source)
                if (Guid.TryParse(value.ToString(), out var parsed))
                    values.Add(parsed);
        return values;
    }

    internal static CardTier Tier(ETier tier) =>
        AndroidCardFacets.Tier.TryToFacet(tier, out var facet) ? facet : CardTier.Bronze;

    internal static Dictionary<string, int> Attributes<T>(Native.Dictionary<T, int>? source)
        where T : struct, Enum
    {
        var values = new Dictionary<string, int>();
        if (source != null)
            foreach (var pair in source)
                values[pair.Key.ToString()] = pair.Value;
        return values;
    }

    internal static List<U> Facets<T, U>(Native.HashSet<T>? source, CardFacetNameMap<T, U> map)
        where T : struct, Enum
        where U : struct, Enum
    {
        var values = new List<U>();
        if (source != null)
            foreach (var value in source)
                if (map.TryToFacet(value, out var facet))
                    values.Add(facet);
        return values;
    }

    internal static List<U> Set<T, U>(Native.HashSet<T>? source, Func<T, U> project)
    {
        var values = new List<U>();
        if (source != null)
            foreach (var value in source)
                values.Add(project(value));
        return values;
    }

    private static List<U> Map<T, U>(Native.List<T>? source, Func<T, U> project)
    {
        var values = new List<U>();
        if (source != null)
            foreach (var value in source)
                values.Add(project(value));
        return values;
    }

    private static List<U> MapNonNull<T, U>(Native.List<T>? source, Func<T, U?> project)
        where U : class
    {
        var values = new List<U>();
        if (source != null)
            foreach (var value in source)
                if (project(value) is { } result)
                    values.Add(result);
        return values;
    }
}

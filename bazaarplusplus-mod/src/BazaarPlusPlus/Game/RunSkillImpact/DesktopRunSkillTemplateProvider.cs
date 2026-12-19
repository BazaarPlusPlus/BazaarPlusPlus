#nullable enable
using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Cards.Encounter.Event;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Cards.Skill;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect;
using BazaarGameShared.Domain.Effect.Actions;
using BazaarGameShared.Domain.Effect.AuraActions;
using BazaarGameShared.Domain.Runs;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.GameInterop.StaticCards;
using BazaarPlusPlus.Localization;
using TheBazaar;
using TheBazaar.DataManagement.Json;
using TheBazaar.Tooltips;
using Facets = BazaarPlusPlus.GameInterop.Cards.DesktopCardFacets;

namespace BazaarPlusPlus.Game.RunSkillImpact;

internal sealed partial class DesktopRunSkillTemplateProvider(
    Func<object?> readyManager,
    Func<object, Guid, TCardBase?> lookup
) : IRunSkillTemplateProvider
{
    public DesktopRunSkillTemplateProvider()
        : this(BppStaticDataAccess.TryGetReadyManagerObject, BppStaticDataAccess.GetCardTemplate)
    { }

    private sealed class Entry(TCardBase template)
    {
        public TCardBase Template { get; } = template;
        public RunSkillTemplate? Skill;
        public RunCardCatalogInfo? Catalog;
        public readonly Dictionary<(string, EActionCommandType), string?> EffectAttributes = new();
    }

    private readonly Dictionary<Guid, Entry> _entries = new();
    private object? _manager;
    private Guid? _modeId;
    private Dictionary<ECardSize, Dictionary<ETier, int>>? _prices;

    private object? Manager()
    {
        var current = readyManager();
        if (!ReferenceEquals(current, _manager))
        {
            _manager = current;
            _entries.Clear();
            _modeId = null;
            _prices = null;
        }
        return current;
    }

    private Entry? Get(Guid id)
    {
        if (Manager() is not { } manager)
            return null;
        if (_entries.TryGetValue(id, out var entry))
            return entry;
        if (lookup(manager, id) is not { } template)
            return null;
        return _entries[id] = new(template);
    }

    public RunSkillTemplate? GetSkillTemplate(Guid templateId)
    {
        if (Get(templateId) is not { Template: TCardSkill skill } entry)
            return null;
        return entry.Skill ??= new(
            templateId,
            Facets.CapturedTier(skill.StartingTier),
            skill.Tiers.ToDictionary(
                pair => Facets.CapturedTier(pair.Key),
                pair => new RunSkillTierData(
                    pair.Value.AbilityIds.ToArray(),
                    pair.Value.AuraIds.ToArray(),
                    pair.Value.Attributes.ToDictionary(a => a.Key.ToString(), a => a.Value)
                )
            ),
            skill.Abilities.ToDictionary(a => a.Key, a => Ability(a.Value)),
            skill.Auras.ToDictionary(a => a.Key, a => Aura(a.Value))
        );
    }

    public RunCardCatalogInfo? GetCardInfo(Guid templateId)
    {
        if (Get(templateId) is not { } entry)
            return null;
        return entry.Catalog ??= Catalog(entry.Template);
    }

    private static RunCardCatalogInfo Catalog(TCardBase card)
    {
        Dictionary<CardTier, int>? prices = null;
        var abilities = card.Abilities.Values.AsEnumerable();
        if (card is TCardItem item)
        {
            prices = new();
            foreach (var tier in item.Tiers)
                if (tier.Value.Attributes.TryGetValue(ECardAttributeType.BuyPrice, out var price))
                    prices[Facets.CapturedTier(tier.Key)] = price;

            // Core has a single competitor list per template. Include each active effect once.
            abilities = item
                .Tiers.Values.SelectMany(t => t.AbilityIds)
                .Distinct()
                .Where(item.Abilities.ContainsKey)
                .Select(id => item.Abilities[id]);
        }
        var spawns = abilities
            .Where(a => Flatten(a.Action).Any(action => action is TActionGameSpawnCards))
            .Select(Ability)
            .ToArray();
        return new(
            card.Id,
            Facets.CapturedType(card.Type),
            Facets.CapturedSize(card.Size) ?? CardSize.Small,
            Facets.CapturedTier(card.StartingTier),
            Facets.Tag.ToFacetSet(card.Tags),
            card.HiddenTags.Select(t => t.ToString()).ToArray(),
            Facets.Hero.ToFacetSet(card.Heroes),
            prices,
            spawns,
            Rules((card as TCardEncounterEvent)?.SelectionContext?.Rules?.RerollRules),
            EnglishTitle(card)
        );
    }

    internal static RunRerollRules? Rules(RerollRules? rules) =>
        rules == null
            ? null
            : new(rules.TotalAllowedRerolls, rules.CostIncrease, rules.StartingCost, rules.CostMax);

    public int? GetStandardItemBuyPrice(CardSize size, CardTier tier)
    {
        if (Manager() is not JsonGameDataManager manager || Data.Run?.GameModeId is not Guid mode)
            return null;
        if (_modeId != mode)
        {
            _prices = manager.GetGameModeById(mode)?.StandardPrices?.ItemBuyPrices;
            _modeId = mode;
        }
        return
            _prices?.TryGetValue(Facets.GameSize(size), out var table) == true
            && table.TryGetValue(Facets.GameTier(tier), out var price)
            ? price
            : null;
    }

    public string? ResolveEffectAttributeType(
        Guid sourceTemplateId,
        string effectId,
        EActionCommandType actionType
    )
    {
        if (
            actionType
            is not (
                EActionCommandType.PlayerModifyAttribute
                or EActionCommandType.CardModifyAttribute
            )
        )
            return null;
        if (Get(sourceTemplateId) is not { } entry)
            return null;
        var key = (effectId, actionType);
        if (entry.EffectAttributes.TryGetValue(key, out var attribute))
            return attribute;
        if (!entry.Template.Abilities.TryGetValue(effectId, out var ability))
            return null;
        foreach (var action in Flatten(ability.Action))
        {
            var name = (actionType, action) switch
            {
                (EActionCommandType.PlayerModifyAttribute, TActionPlayerModifyAttribute player) =>
                    player.AttributeType.ToString(),
                (EActionCommandType.CardModifyAttribute, TActionCardModifyAttribute card) =>
                    card.AttributeType.ToString(),
                _ => null,
            };
            if (name == null)
                continue;
            if (attribute != null && name != attribute)
                return entry.EffectAttributes[key] = null;
            attribute = name;
        }
        return entry.EffectAttributes[key] = attribute;
    }

    public string? ResolveAuraAttributeType(Guid sourceTemplateId, string effectId) =>
        Get(sourceTemplateId)?.Template.Auras.GetValueOrDefault(effectId)?.Action switch
        {
            TAuraActionPlayerModifyAttribute player => player.AttributeType.ToString(),
            TAuraActionCardModifyAttribute card => card.AttributeType.ToString(),
            _ => null,
        };

    private static string EnglishTitle(TCardBase card) =>
        string.IsNullOrWhiteSpace(card.Localization?.Title?.Text)
            ? card.InternalName
            : card.Localization!.Title.Text;

    public string? TryGetLocalizedCardTitle(Guid templateId)
    {
        if (Get(templateId)?.Template is not { } card)
            return null;
        string? title;
        try
        {
            title = TooltipExtensions.GetLocalizedText(card.Localization?.Title);
        }
        catch (Exception)
        {
            title = null;
        }
        if (string.IsNullOrWhiteSpace(title))
            title = EnglishTitle(card);
        return LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode)
            ? L.ResolveChinese(title!)
            : title;
    }
}

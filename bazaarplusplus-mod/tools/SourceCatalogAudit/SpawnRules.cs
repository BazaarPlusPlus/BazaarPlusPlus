using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.SourceCatalogAudit;

// Reads a shop's SpawnContext from GameData and lists the cards it can offer to one hero.
// The spawn code runs on the game server, so the semantics follow the site's shop evaluator
// (packages/ui/src/game/encounter-logic.ts) and card-catalog's hero_scope (encounters.rs).
internal sealed class SpawnRules
{
    private static readonly string[] TierOrder =
    [
        "Bronze",
        "Silver",
        "Gold",
        "Diamond",
        "Legendary",
    ];

    // Behaviours that change price, tier or duplicates, never which cards can appear.
    private static readonly HashSet<string> PoolNeutralBehaviours =
    [
        "TSpawnBehaviorDownShiftTier",
        "TSpawnBehaviorIgnoreTierTable",
        "TSpawnBehaviorAllowDuplicates",
        "TSpawnBehaviorAllowPlayerDuplicates",
        "TSpawnBehaviorInheritEnchantment",
        "TSpawnBehaviorInheritTier",
    ];

    private readonly IReadOnlyList<CardFacts> _candidates;

    public SpawnRules(GameData data)
    {
        var listed = data.Universe.Select(card => card.Id).ToHashSet();
        _candidates = data
            .Cards.Values.Where(card => listed.Contains(card.Id))
            .Select(card => new CardFacts(card))
            .ToArray();
    }

    // Each $type this evaluator met but cannot read; any one makes the audit fail.
    public SortedSet<string> UnknownTypes { get; } = new(StringComparer.Ordinal);

    // Null when no group without an ally-skill prerequisite carries a card query (Pip's steps).
    public HashSet<Guid>? Pool(GameCard shop, string hero)
    {
        var spawn = shop.Data.SelectToken("SelectionContext.SpawnContext") as JObject;
        if ((string?)spawn?["$type"] != "TSpawnContextQuery")
        {
            UnknownTypes.Add(
                $"{(string?)spawn?["$type"] ?? "missing SpawnContext"} ({shop.InternalName})"
            );
            return null;
        }

        var sharedBehaviours = Objects(spawn["Behaviors"]).ToArray();
        HashSet<Guid>? pool = null;
        foreach (var group in Objects(spawn["Groups"]))
        {
            if (!IsBaseGroup(group))
                continue;
            var filters = Objects(group["Filters"]).ToArray();
            if (!filters.Any(filter => (string?)filter["$type"] == "TSpawnFilterQuery"))
                continue;
            var scope = new GroupScope(sharedBehaviours.Concat(Objects(group["Behaviors"])), this);
            pool ??= [];
            foreach (var card in _candidates)
                if (Offers(filters, scope, card, hero))
                    pool.Add(card.Id);
        }
        return pool;
    }

    // A group behind an ally skill (TPrerequisiteCardCount) is extra stock, not the shop's rule;
    // a day gate (TPrerequisiteRun) still belongs to the rule.
    private bool IsBaseGroup(JObject group)
    {
        foreach (var prerequisite in Objects(group["Prerequisites"]))
        {
            var type = (string?)prerequisite["$type"];
            var condition = (string?)(prerequisite["Conditions"] as JObject)?["$type"];
            if (type == "TPrerequisiteCardCount")
                return false;
            if (type != "TPrerequisiteRun" || condition != "TRunConditionalCurrentDay")
                UnknownTypes.Add($"{type}/{condition}");
        }
        return true;
    }

    private bool Offers(JObject[] filters, GroupScope scope, CardFacts card, string hero)
    {
        var queried = false;
        var explicitHero = false;
        foreach (var filter in filters)
        {
            switch ((string?)filter["$type"])
            {
                case "TSpawnFilterQuery":
                    var constraints = filter["Constraints"] as JObject;
                    if (constraints == null || !Matches(constraints, card))
                        return false;
                    queried = true;
                    explicitHero |= NamesHero(constraints);
                    break;
                case "TSpawnFilterIdList":
                    if (!GameCard.Strings(filter["Ids"]).Contains(card.Id.ToString()))
                        return false;
                    break;
                case "TSpawnFilterUpgrade":
                    break;
                default:
                    UnknownTypes.Add((string?)filter["$type"] ?? "untyped filter");
                    return false;
            }
        }
        // A rule query never picks a GuidOnly card; the site's evaluator applies the same gate.
        if (queried && card.Eligibility != "Always")
            return false;
        if (scope.MaxTier is { } maxTier && TierRank(card.StartingTier) > maxTier)
            return false;
        return explicitHero || scope.Allows(card, hero);
    }

    private bool Matches(JObject constraint, CardFacts card)
    {
        var type = (string?)constraint["$type"];
        bool result;
        switch (type)
        {
            case "ConstraintAnd":
                return Objects(constraint["Constraints"]).All(inner => Matches(inner, card));
            case "ConstraintOr":
                return Objects(constraint["Constraints"]).Any(inner => Matches(inner, card));
            case "ConstraintCardType":
                result = Values(constraint, "Types").Contains(card.Type);
                break;
            case "ConstraintHero":
                result = Values(constraint, "Heroes")
                    .Select(GameData.NormalizeHero)
                    .Any(card.Heroes.Contains);
                break;
            case "ConstraintIsOnlyHero":
                result =
                    card.Heroes.Count == 1
                    && Values(constraint, "Heroes")
                        .Select(GameData.NormalizeHero)
                        .Contains(card.Heroes.First());
                break;
            case "ConstraintTag":
                result = Values(constraint, "Tags").Any(card.Tags.Contains);
                break;
            case "ConstraintHiddenTag":
                result = Values(constraint, "HiddenTags").Any(card.HiddenTags.Contains);
                break;
            case "ConstraintSize":
                result = Values(constraint, "Sizes").Contains(card.Size);
                break;
            case "ConstraintTier":
                result = Values(constraint, "Tiers").Contains(card.StartingTier);
                break;
            case "ConstraintEnchantmentEligible":
                result = Values(constraint, "Enchantments").Any(card.Enchantments.Contains);
                break;
            default:
                UnknownTypes.Add(type ?? "untyped constraint");
                return false;
        }
        return (bool?)constraint["IsNot"] == true ? !result : result;
    }

    // A query that names a hero sets the hero scope itself, so the shop's default scope stays out.
    private static bool NamesHero(JObject constraint) =>
        constraint
            .DescendantsAndSelf()
            .OfType<JObject>()
            .Any(token =>
                (string?)token["$type"] is "ConstraintHero" or "ConstraintIsOnlyHero"
                && (bool?)token["IsNot"] != true
            );

    private static int TierRank(string tier) => Array.IndexOf(TierOrder, tier);

    private static IEnumerable<string> Values(JObject constraint, string name) =>
        GameCard.Strings(constraint[name]);

    private static IEnumerable<JObject> Objects(JToken? token) =>
        token is JArray array ? array.OfType<JObject>() : [];

    private sealed class GroupScope
    {
        private readonly bool _ignoreHero;
        private readonly bool _includeCommon;
        private readonly bool _excludePlayerHero;

        public GroupScope(IEnumerable<JObject> behaviours, SpawnRules rules)
        {
            foreach (var behaviour in behaviours)
            {
                var type = (string?)behaviour["$type"];
                switch (type)
                {
                    case "TSpawnBehaviorIgnoreHero":
                        _ignoreHero |= (bool?)behaviour["IgnoreHero"] != false;
                        break;
                    case "TSpawnBehaviorIncludeCommonAndHero":
                        _includeCommon = true;
                        break;
                    case "TSpawnBehaviorExcludePlayerHero":
                        _excludePlayerHero = true;
                        break;
                    case "TSpawnBehaviorTier":
                        if ((bool?)behaviour["IsNot"] == true)
                            break;
                        foreach (var tier in GameCard.Strings(behaviour["Tiers"]))
                            MaxTier = Math.Max(MaxTier ?? -1, TierRank(tier));
                        break;
                    default:
                        if (type == null || !PoolNeutralBehaviours.Contains(type))
                            rules.UnknownTypes.Add(type ?? "untyped behaviour");
                        break;
                }
            }
        }

        // A forced tier spawns cards that start at or below it.
        public int? MaxTier { get; private set; }

        public bool Allows(CardFacts card, string hero)
        {
            if (_excludePlayerHero)
                // Stickybeans sells other Heroes' items only, never Common ones.
                return !card.Heroes.Contains(hero) && !card.Heroes.Contains("Common");
            if (_ignoreHero)
                return true;
            if (_includeCommon)
                return card.Heroes.Contains(hero) || card.Heroes.Contains("Common");
            return card.Heroes.Contains(hero);
        }
    }

    private sealed class CardFacts
    {
        public CardFacts(GameCard card)
        {
            Id = card.Id;
            Type = card.Type == "TCardSkill" ? "Skill" : "Item";
            Eligibility = card.Eligibility;
            StartingTier = card.StartingTier;
            Size = (string?)card.Data["Size"] ?? string.Empty;
            Heroes = card.Heroes.ToHashSet();
            Tags = GameCard.Strings(card.Data["Tags"]).ToHashSet();
            HiddenTags = GameCard.Strings(card.Data["HiddenTags"]).ToHashSet();
            Enchantments = card.Data["Enchantments"] is JObject map
                ? map.Properties().Select(p => p.Name).ToHashSet()
                : [];
        }

        public Guid Id { get; }
        public string Type { get; }
        public string Eligibility { get; }
        public string StartingTier { get; }
        public string Size { get; }
        public HashSet<string> Heroes { get; }
        public HashSet<string> Tags { get; }
        public HashSet<string> HiddenTags { get; }
        public HashSet<string> Enchantments { get; }
    }
}

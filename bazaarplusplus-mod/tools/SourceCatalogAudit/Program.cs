// Compares the Collection Panel's source catalog with GameData and exits 1 on any finding.
// Usage: [GameData.db | GameData.db.zip] [--catalog collection-sources.json]
// With no GameData path it downloads the live GameData.db.zip.
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Game.CollectionPanel.Sources;
using BazaarPlusPlus.SourceCatalogAudit;

const string DefaultCatalog =
    "src/BazaarPlusPlus.Core/Data/CollectionSources/collection-sources.json";
const int SampleSize = 6;

string? gameDataPath = null;
var catalogPath = DefaultCatalog;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--catalog" && i + 1 < args.Length)
        catalogPath = args[++i];
    else if (args[i].StartsWith("--", StringComparison.Ordinal))
        return Usage($"unknown option {args[i]}");
    else
        gameDataPath = args[i];
}

var data = await GameData.LoadAsync(gameDataPath);
var entries = CollectionSourceCatalog.Build(File.ReadAllText(catalogPath), _ => true);
var rules = new SpawnRules(data);
var namesById = data.Universe.ToDictionary(card => card.Id, card => card.DisplayName);
var concreteHeroes = Enum.GetValues<CardHero>().Where(hero => hero != CardHero.Common).ToArray();
var findings = new List<string>();
var notCompared = new List<string>();

// 1. Catalog ids the game no longer has.
foreach (var entry in entries)
foreach (var id in entry.SourceTemplateIds.Where(id => !data.Cards.ContainsKey(id)))
    findings.Add($"{entry.Name}: id {id} is not in GameData");

// 2. Reachable shops no catalog id points at. A shop with a catalog source's title is a variant of it.
var catalogIds = entries.SelectMany(entry => entry.SourceTemplateIds).ToHashSet();
foreach (var shop in data.Cards.Values.OrderBy(card => card.Title, StringComparer.Ordinal))
{
    if (
        catalogIds.Contains(shop.Id)
        || !data.IsReachable(shop)
        || data.ClassifyShop(shop) is not { } kind
    )
        continue;
    var owner = entries.FirstOrDefault(entry =>
        entry.Kind.ToString() == kind.ToString()
        && string.Equals(entry.Name, shop.Title, StringComparison.OrdinalIgnoreCase)
    );
    findings.Add(
        owner != null
            ? $"{owner.Name}: add id {shop.Id} ({shop.InternalName})"
            : $"missing {kind.ToString().ToLowerInvariant()} {shop.Title} [{HeroList(shop.Heroes)}] {shop.Id} ({shop.Eligibility})"
    );
}

// 3 and 4. Hero lists, then the card set each hero can buy.
foreach (var entry in entries)
{
    var live = entry
        .SourceTemplateIds.Select(id => data.Cards.GetValueOrDefault(id))
        .OfType<GameCard>()
        .Where(card => !card.IsNever && !card.IsDebug && !card.IsTutorial)
        .ToArray();
    if (live.Length == 0)
        continue;

    var gameHeroes = concreteHeroes
        .Where(hero => live.Any(card => card.AppliesTo(hero.ToString())))
        .ToArray();
    var catalogHeroes =
        entry.AvailableHeroes.Count == 0 ? concreteHeroes : entry.AvailableHeroes.ToArray();
    if (!gameHeroes.ToHashSet().SetEquals(catalogHeroes))
        findings.Add(
            $"{entry.Name}: heroes catalog [{HeroList(catalogHeroes)}], GameData [{HeroList(gameHeroes)}]"
        );

    var drift = new SortedDictionary<string, List<CardHero>>(StringComparer.Ordinal);
    foreach (var hero in catalogHeroes.Intersect(gameHeroes))
    {
        var pools = live.Where(card => card.AppliesTo(hero.ToString()))
            .Select(card => rules.Pool(card, hero.ToString()))
            .ToArray();
        if (pools.All(pool => pool == null))
        {
            notCompared.Add(entry.Name);
            break;
        }
        var gamePool = pools.OfType<HashSet<Guid>>().SelectMany(pool => pool).ToHashSet();
        var panelPool = CollectionSourceOfferPoolResolver
            .Resolve(entry, hero, data.Universe)
            .OfferedCardIds.ToHashSet();
        var panelOnly = panelPool.Except(gamePool).ToHashSet();
        var gameOnly = gamePool.Except(panelPool).ToHashSet();
        if (panelOnly.Count == 0 && gameOnly.Count == 0)
            continue;
        var key = $"panel-only {Sample(panelOnly)}; game-only {Sample(gameOnly)}";
        if (!drift.TryGetValue(key, out var heroes))
            drift[key] = heroes = [];
        heroes.Add(hero);
    }
    foreach (var (difference, heroes) in drift)
        findings.Add($"{entry.Name} as {HeroList(heroes)}: {difference}");
}

foreach (var type in rules.UnknownTypes)
    findings.Add($"unknown GameData rule type {type}");

Console.WriteLine(
    $"Catalog {catalogPath}: {entries.Count} sources; GameData: {data.Cards.Count} cards"
);
if (findings.Count == 0)
    Console.WriteLine("No findings.");
foreach (var finding in findings)
    Console.WriteLine($"- {finding}");
if (notCompared.Count > 0)
    Console.WriteLine(
        $"Not compared (no card query in the shop rule): {string.Join(", ", notCompared.Distinct())}"
    );
return findings.Count == 0 ? 0 : 1;

string Sample(IEnumerable<Guid> ids)
{
    var names = ids.Select(id => namesById.GetValueOrDefault(id, id.ToString()))
        .Order(StringComparer.Ordinal)
        .ToArray();
    if (names.Length == 0)
        return "0";
    var shown = string.Join(", ", names.Take(SampleSize));
    return names.Length > SampleSize
        ? $"{names.Length} ({shown}, ...)"
        : $"{names.Length} ({shown})";
}

static string HeroList<T>(IEnumerable<T> heroes) =>
    string.Join(", ", heroes.Select(hero => hero!.ToString()).Order(StringComparer.Ordinal));

static int Usage(string error)
{
    Console.Error.WriteLine(
        $"{error}\nusage: [GameData.db | GameData.db.zip] [--catalog <collection-sources.json>]"
    );
    return 2;
}

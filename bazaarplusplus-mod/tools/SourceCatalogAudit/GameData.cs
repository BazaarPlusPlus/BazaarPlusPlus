using System.IO.Compression;
using System.Text.RegularExpressions;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Game.CollectionPanel.Data;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.SourceCatalogAudit;

internal enum ShopKind
{
    Merchant,
    Trainer,
}

internal sealed class GameCard
{
    public GameCard(Guid id, JObject data)
    {
        Id = id;
        Data = data;
        Type = (string?)data["$type"] ?? string.Empty;
        InternalName = (string?)data["InternalName"] ?? string.Empty;
        Title = (string?)data.SelectToken("Localization.Title.Text") ?? InternalName;
        Eligibility = (string?)data["SpawningEligibility"] ?? "Always";
        Heroes = Strings(data["Heroes"]).Select(GameData.NormalizeHero).ToArray();
        StartingTier = (string?)data["StartingTier"] ?? string.Empty;
    }

    public Guid Id { get; }
    public JObject Data { get; }
    public string Type { get; }
    public string InternalName { get; }
    public string Title { get; }
    public string Eligibility { get; }
    public IReadOnlyList<string> Heroes { get; }
    public string StartingTier { get; }

    public bool IsDebug => InternalName.Contains("[DEBUG]", StringComparison.OrdinalIgnoreCase);
    public bool IsTutorial => InternalName.Contains("Tutorial", StringComparison.OrdinalIgnoreCase);
    public bool IsNever => Eligibility == "Never";

    // A hero list with Common in it is a card for every hero.
    public bool AppliesTo(string hero) => Heroes.Contains("Common") || Heroes.Contains(hero);

    public static IEnumerable<string> Strings(JToken? token) =>
        token is JArray array ? array.Values<string>().OfType<string>() : [];
}

internal sealed class GameData
{
    private const string DownloadUrl =
        "https://data.playthebazaar.com/bazaar/static/GameData.db.zip";
    private static readonly Regex GuidPattern = new(
        "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}",
        RegexOptions.Compiled
    );

    private GameData(Dictionary<Guid, GameCard> cards, HashSet<Guid> referenced)
    {
        Cards = cards;
        Referenced = referenced;
        Universe = BuildUniverse(cards.Values);
    }

    public IReadOnlyDictionary<Guid, GameCard> Cards { get; }

    // Ids that another card or a level-up reward names; a GuidOnly encounter is reachable only so.
    public IReadOnlySet<Guid> Referenced { get; }

    // The cards the Collection Panel lists, projected as the desktop host projects them.
    public IReadOnlyList<CollectionCardVm> Universe { get; }

    public static string NormalizeHero(string hero) => hero == "Hero8" ? "TheDragons" : hero;

    public static async Task<GameData> LoadAsync(string? path)
    {
        var dbPath = await ResolveDatabaseAsync(path);
        var cards = new Dictionary<Guid, GameCard>();
        var referenced = new HashSet<Guid>();
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadOnly,
            }.ToString()
        );
        connection.Open();
        foreach (var (id, text) in ReadRows(connection, "SELECT Id, Data FROM cards"))
        {
            var card = new GameCard(Guid.Parse(id), JObject.Parse(text));
            cards[card.Id] = card;
            foreach (Match match in GuidPattern.Matches(text))
                if (match.Value != id)
                    referenced.Add(Guid.Parse(match.Value));
        }
        foreach (var (_, text) in ReadRows(connection, "SELECT Id, Data FROM level_ups"))
        foreach (Match match in GuidPattern.Matches(text))
            referenced.Add(Guid.Parse(match.Value));
        return new GameData(cards, referenced);
    }

    public bool IsReachable(GameCard card) =>
        !card.IsNever
        && !card.IsDebug
        && (card.Eligibility == "Always" || card.IsTutorial || Referenced.Contains(card.Id));

    // Mirrors card-catalog's classify_encounter (encounters.rs) so the site Codex and this audit
    // agree on what a merchant and a trainer are.
    public ShopKind? ClassifyShop(GameCard card)
    {
        if (card.Type != "TCardEncounterEvent")
            return null;
        var context = card.Data["SelectionContext"] as JObject;
        var spawn = context?["SpawnContext"];
        if (spawn == null)
            return null;
        var cardTypes = ((JContainer)spawn)
            .DescendantsAndSelf()
            .OfType<JObject>()
            .Where(token =>
                (string?)token["$type"] == "ConstraintCardType" && (bool?)token["IsNot"] != true
            )
            .SelectMany(token => GameCard.Strings(token["Types"]))
            .ToHashSet();
        var hasSteps = spawn
            .SelectTokens("$..Ids[*]")
            .Select(id => Guid.TryParse((string?)id, out var guid) ? guid : Guid.Empty)
            .Any(id => Cards.TryGetValue(id, out var step) && step.Type == "TCardEncounterStep");
        var rules = context?["Rules"];
        var hasReroll = rules?["RerollRules"] is JObject;
        var isFree = (bool?)rules?["SelectionIsFree"] ?? false;
        var hasMerchantTag = GameCard.Strings(card.Data["Tags"]).Contains("Merchant");
        if (cardTypes.Contains("Skill") && !hasSteps)
            return ShopKind.Trainer;
        if (hasMerchantTag || (cardTypes.Contains("Item") && hasReroll && !isFree))
            return ShopKind.Merchant;
        return null;
    }

    private static List<CollectionCardVm> BuildUniverse(IEnumerable<GameCard> cards)
    {
        var universe = new List<CollectionCardVm>();
        foreach (var card in cards)
        {
            var type = card.Type switch
            {
                "TCardItem" => CardType.Item,
                "TCardSkill" => CardType.Skill,
                _ => (CardType?)null,
            };
            if (type == null)
                continue;
            var hiddenTags = GameCard.Strings(card.Data["HiddenTags"]).ToArray();
            var reason = CollectionCardEligibility.Classify(
                isItemOrSkill: true,
                neverSpawnEligible: card.IsNever,
                (string?)card.Data["ArtKey"],
                card.InternalName
            );
            // The panel drops Package cards before any source filter (CollectionFilterEngine).
            if (
                reason != CollectionCardEligibilityReason.Accepted
                || hiddenTags.Contains("Package")
            )
                continue;

            var enchantments = new Dictionary<CardEnchantment, CollectionCardEnchantmentFacets>();
            if (card.Data["Enchantments"] is JObject enchantmentMap)
            {
                foreach (var pair in enchantmentMap)
                {
                    if (!Enum.TryParse<CardEnchantment>(pair.Key, out var enchantment))
                        continue;
                    enchantments[enchantment] = new CollectionCardEnchantmentFacets(
                        enchantment,
                        Facets<CardTag>(GameCard.Strings(pair.Value?["Tags"])),
                        Facets<CardHiddenTag>(GameCard.Strings(pair.Value?["HiddenTags"]))
                    );
                }
            }

            universe.Add(
                new CollectionCardVm
                {
                    Id = card.Id,
                    Type = type.Value,
                    Size = Enum.TryParse<CardSize>((string?)card.Data["Size"], out var size)
                        ? size
                        : CardSize.Small,
                    StartingTier = Enum.TryParse<CardTier>(card.StartingTier, out var tier)
                        ? tier
                        : CardTier.Bronze,
                    Heroes = Facets<CardHero>(card.Heroes),
                    Tags = Facets<CardTag>(GameCard.Strings(card.Data["Tags"])),
                    HiddenTags = Facets<CardHiddenTag>(hiddenTags),
                    DisplayName = card.Title,
                    InternalName = card.InternalName,
                    IsEnchantable = enchantments.Count > 0,
                    Enchantments = enchantments,
                    IsGuidOnly = card.Eligibility == "GuidOnly",
                }
            );
        }
        return universe;
    }

    // Like the hosts' CardFacetNameMap: a game name Core does not know is dropped.
    private static IReadOnlyCollection<T> Facets<T>(IEnumerable<string> names)
        where T : struct, Enum =>
        names
            .Select(name => Enum.TryParse<T>(name, out var facet) ? facet : (T?)null)
            .OfType<T>()
            .ToHashSet();

    private static IEnumerable<(string Id, string Text)> ReadRows(
        SqliteConnection connection,
        string sql
    )
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var data = reader.GetValue(1);
            var text = data is byte[] bytes
                ? System.Text.Encoding.UTF8.GetString(bytes)
                : (string)data;
            yield return (reader.GetValue(0).ToString()!, text);
        }
    }

    private static async Task<string> ResolveDatabaseAsync(string? path)
    {
        if (path != null && !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return path;

        var scratch = Directory.CreateTempSubdirectory("bpp-source-audit-");
        var zipPath = path;
        if (zipPath == null)
        {
            zipPath = Path.Combine(scratch.FullName, "GameData.db.zip");
            Console.Error.WriteLine($"Downloading {DownloadUrl}");
            using var http = new HttpClient();
            await using var source = await http.GetStreamAsync(DownloadUrl);
            await using var target = File.Create(zipPath);
            await source.CopyToAsync(target);
        }
        using var archive = ZipFile.OpenRead(zipPath);
        var entry =
            archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("GameData.db"))
            ?? throw new InvalidOperationException($"No GameData.db in {zipPath}.");
        var dbPath = Path.Combine(scratch.FullName, "GameData.db");
        entry.ExtractToFile(dbPath, overwrite: true);
        return dbPath;
    }
}

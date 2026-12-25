using System.Text;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.EncounterPreview;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.Domain.Spawning;
using Il2CppTheBazaar;
using Il2CppTheBazaar.DataManagement;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Android.Game;

internal sealed class AndroidEncounterPreview
{
    internal static string CacheBuild(string gameVersion) =>
        $"{gameVersion}|{BppPluginVersion.Current}";

    private IntPtr _source;
    private Task<AndroidEncounterPlans>? _load;
    private AndroidEncounterPlans? _plans;
    private readonly Dictionary<(Guid Merchant, string Language), string> _packageSummaries = new();
    private static readonly EncounterChoicePlanParser Parser = new(Normalize);
    private static readonly EncounterPreviewCardReader Reader = new(Normalize, Hero);

    public AndroidEncounterPreview(BppSettings settings) =>
        Module = new EncounterPreviewModule(settings, new AndroidEncounterPreviewReads(this));

    public EncounterPreviewModule Module { get; }

    public AndroidEncounterPlans? Plans => _plans;

    public void Tick()
    {
        // Package merchant text is independent of the Detailed Preview switch.
        if (!Data.IsManagerCreated())
            return;
        var manager = Data.GetStatic();
        if (manager == null)
            return;
        // Each IL2CPP path field read marshals a new managed string. Read it only when the manager
        // changes.
        if (_source != manager.Pointer)
        {
            var path = manager._dbPath;
            if (string.IsNullOrWhiteSpace(path))
                return;
            _source = manager.Pointer;
            _plans = null;
            _packageSummaries.Clear();
            // Resolve Unity and game paths here. Only managed values cross to the worker.
            try
            {
                var manifest = Path.Combine(
                    DataManifestActions.Default.GetCachePath(),
                    "manifest.json"
                );
                var cache = Path.Combine(
                    UnityEngine.Application.temporaryCachePath,
                    "bpp-encounters.json"
                );
                var build = CacheBuild(UnityEngine.Application.version);
                var url = Il2CppTheBazaar.Config.DataURL ?? string.Empty;
                _load = Task.Run(() => ReadCached(path, manifest, cache, build, url));
            }
            catch (Exception)
            {
                _load = Task.Run(() => Read(path));
            }
        }
        if (_load?.IsCompleted == true)
        {
            if (_load.IsCompletedSuccessfully)
            {
                _plans = _load.Result;
                BppLog.InfoEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.encounter_preview.ready"),
                    ("events", _plans.Snapshot.EventCount),
                    ("packages", _plans.PackageMerchants.Count),
                    ("level_ups", _plans.Snapshot.LevelUpCount)
                );
            }
            else
                BppLog.WarnEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.encounter_preview.failed"),
                    _load.Exception!,
                    ("reason_code", "database_read")
                );
            _load = null;
        }
    }

    public string? RenderPackageMerchant(Card? card, string text)
    {
        if (
            _plans == null
            || card == null
            || !Guid.TryParse(card.TemplateId.ToString(), out var id)
            || !_plans.PackageMerchants.TryGetValue(id, out var merchant)
        )
            return null;

        var key = (merchant, L.CurrentLanguageCode);
        if (!_packageSummaries.TryGetValue(key, out var summary))
        {
            var (title, description) = AndroidCardTemplateText.Read(merchant);
            summary = PackageMerchantSummaryText.Format(title, description);
            // A text that did not render yet may render later, so only a real one stays.
            if (string.IsNullOrWhiteSpace(summary))
                return null;
            _packageSummaries[key] = summary;
        }

        var passive = new StringBuilder(text);
        PackageMerchantSummaryText.AppendToPassiveBlock(passive, summary);
        return passive.ToString();
    }

    private sealed record Merchants(
        EncounterPreviewCacheIdentity Identity,
        Dictionary<Guid, Guid> Packages
    );

    internal static AndroidEncounterPlans ReadCached(
        string path,
        string manifest,
        string cache,
        string build,
        string url
    )
    {
        var store = new EncounterPreviewCacheStore(cache);
        var sidecar = cache + ".merchants";
        EncounterPreviewCacheIdentity? identity = null;
        try
        {
            identity = EncounterPreviewIdentityResolver.Resolve(
                manifest,
                path,
                url,
                build,
                "android"
            );
            if (
                store.TryLoad(identity, out var snapshot, out _)
                && JsonConvert.DeserializeObject<Merchants>(File.ReadAllText(sidecar))
                    is { Packages: not null } merchants
                && identity.Equals(merchants.Identity)
            )
                return new(snapshot!, merchants.Packages);
        }
        catch (Exception)
        {
            // An absent or damaged cache must never block the read-only database path.
        }

        var plans = Read(path);
        if (identity != null)
        {
            try
            {
                store.Save(identity, plans.Snapshot);
                var merchants = new Merchants(identity, new(plans.PackageMerchants));
                AtomicFileWriter.Write(
                    sidecar,
                    Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(merchants))
                );
            }
            catch (Exception)
            {
                // Storage pressure can evict the cache or prevent either write.
            }
        }
        return plans;
    }

    internal static AndroidEncounterPlans Read(string path)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()
        );
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Data FROM cards";
        using var reader = command.ExecuteReader();
        var events = new List<EncounterPreviewEventPlan>();
        var templates = new List<EncounterPreviewTemplatePlan>();
        var packageMerchants = new Dictionary<Guid, Guid>();
        while (reader.Read())
        {
            var card = JObject.Parse(Encoding.UTF8.GetString((byte[])reader.GetValue(0)));
            if (Reader.ReadTemplate(card) is not { } template)
                continue;
            templates.Add(template);
            if (Parser.TryParsePackageMerchant(card) is { } packageMerchant)
                packageMerchants[template.TemplateId] = packageMerchant;
            if (
                template.Kind == EncounterPreviewTemplateKind.Event
                && Reader.ReadEvent(card) is { } plan
            )
                events.Add(plan);
        }
        reader.Close();
        command.CommandText = "SELECT Id, Data FROM level_ups";
        using var levelReader = command.ExecuteReader();
        var levelUps = new List<LevelUpPreviewPlan>();
        while (levelReader.Read())
            if (
                Parser.TryParseLevelUp(
                    levelReader.GetInt32(0),
                    JObject.Parse(Encoding.UTF8.GetString((byte[])levelReader.GetValue(1))),
                    Hero
                ) is
                { } levelUp
            )
                levelUps.Add(levelUp);
        return new(new EncounterPreviewSnapshot(events, templates, levelUps), packageMerchants);
    }

    private static CardHero? Hero(string name) =>
        Enum.TryParse<EHero>(name, out var native)
        && AndroidCardFacets.Hero.TryToFacet(native, out var hero)
            ? hero
            : null;

    private static string? Normalize(string kind, string? raw) =>
        kind switch
        {
            "SelectionMethod" => Name<ESpawnSelectionMethod>(raw),
            "Comparison" => Name<EComparisonOperator>(raw),
            "ListComparison" => Name<EListComparisonOperator>(raw),
            "HiddenTag" => Name<EHiddenTag>(raw),
            "Tag" => Name<ECardTag>(raw),
            "Tier" => Name<ETier>(raw),
            "Size" => Name<ECardSize>(raw),
            "CardType" => Name<ECardType>(raw),
            _ => null,
        };

    private static string? Name<T>(string? raw)
        where T : struct, Enum =>
        Enum.TryParse<T>(raw, true, out var value) ? value.ToString() : null;
}

internal sealed record AndroidEncounterPlans(
    EncounterPreviewSnapshot Snapshot,
    IReadOnlyDictionary<Guid, Guid> PackageMerchants
);

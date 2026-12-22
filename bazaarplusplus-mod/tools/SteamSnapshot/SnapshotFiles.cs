namespace BazaarPlusPlus.SteamSnapshot;

public sealed record SnapshotFile(string DepotName, string Target);

// Use globalgamemanagers to locate the Data directory across Steam depot layouts.
public static class SnapshotFiles
{
    public const string VersionFile = "globalgamemanagers";
    public const string RequiredAssembly = "Assembly-CSharp.dll";

    public static IReadOnlyList<SnapshotFile> Select(IEnumerable<string> depotFiles)
    {
        var (names, dataRoot) = Listing(depotFiles);
        var managedPrefix = $"{Join(dataRoot, "Managed")}/";
        var selected = new List<SnapshotFile>();
        foreach (var (depot, path) in names)
        {
            if (path == Join(dataRoot, VersionFile))
                selected.Add(new SnapshotFile(depot, $"Data/{VersionFile}"));
            else if (path.StartsWith(managedPrefix, StringComparison.Ordinal))
                selected.Add(
                    new SnapshotFile(depot, $"Data/Managed/{path[managedPrefix.Length..]}")
                );
        }
        if (selected.All(file => file.Target != $"Data/Managed/{RequiredAssembly}"))
            throw new InvalidDataException(
                $"The depot has no {RequiredAssembly} in the Managed directory beside {VersionFile}"
            );
        return selected;
    }

    public static IReadOnlyList<SnapshotFile> SelectCardArt(IEnumerable<string> depotFiles)
    {
        var (names, dataRoot) = Listing(depotFiles);
        var streaming = Join(dataRoot, "StreamingAssets");
        var selected = new List<SnapshotFile>();
        foreach (var (depot, path) in names)
        {
            if (!IsCardArtFile(path, dataRoot, streaming))
                continue;
            var relative = dataRoot.Length == 0 ? path : path[(dataRoot.Length + 1)..];
            selected.Add(new SnapshotFile(depot, $"Data/{relative}"));
        }
        if (selected.All(file => file.Target != $"Data/StreamingAssets/{CatalogFile}"))
            throw new InvalidDataException($"The depot has no StreamingAssets/{CatalogFile}");
        if (selected.All(file => !IsIllustrationBundle(Path.GetFileName(file.Target))))
            throw new InvalidDataException("The depot has no card or skill bundle");
        if (selected.All(file => !IsEncounterBundle(Path.GetFileName(file.Target))))
            throw new InvalidDataException("The depot has no encounter bundle");
        if (selected.All(file => !IsHeroBundle(Path.GetFileName(file.Target))))
            throw new InvalidDataException("The depot has no hero icon bundle");
        if (selected.All(file => Path.GetFileName(file.Target) != CardChromeBundle))
            throw new InvalidDataException($"The depot has no {CardChromeBundle}");
        return selected;
    }

    public const string CatalogFile = "aa/catalog.bin";
    public const string CardChromeBundle = "cardframes_assets_all.bundle";

    private static bool IsCardArtFile(string path, string dataRoot, string streaming)
    {
        if (path == Join(dataRoot, VersionFile))
            return true;
        if (path == Join(streaming, CatalogFile))
            return true;
        var aa = $"{Join(streaming, "aa")}/";
        if (!path.StartsWith(aa, StringComparison.Ordinal))
            return false;
        var rest = path[aa.Length..].Split('/');
        if (rest.Length != 2)
            return false;
        var name = rest[1];
        return IsIllustrationBundle(name)
            || IsEncounterBundle(name)
            || IsHeroBundle(name)
            || name == CardChromeBundle
            || name
                is "card_vfx_assets_all.bundle"
                    or "materials_fx_assets_all.bundle"
                    or "shaders_cards_assets_all.bundle"
                    or "textures_fx_assets_all.bundle"
                    // Partner skills use achievement icons, and Octopus has an external texture.
                    or "achievements_assets_all.bundle"
                    or "defaultlocalgroup_assets_assets_shaders_wip_vanessa_octopus_flat_octopus.png.bundle"
                    // The Dooley and Vanessa merchants share their art with hero skins.
                    or "skin_doo_01_assets_all.bundle"
                    or "skin_dooley_assets_all.bundle"
                    or "skin_van_01_assets_all.bundle"
                    or "skin_vanessa_assets_all.bundle";
    }

    private static bool IsIllustrationBundle(string name)
    {
        return name == "skills_assets_all.bundle"
            || (
                name.StartsWith("card_", StringComparison.Ordinal)
                && name.EndsWith("_assets_all.bundle", StringComparison.Ordinal)
                && name != "card_vfx_assets_all.bundle"
            );
    }

    private static bool IsEncounterBundle(string name)
    {
        return name
                is "combat_assets_all.bundle"
                    or "merchant_assets_all.bundle"
                    or "quest_assets_all.bundle"
                    or "encounter_assets_all.bundle"
                    or "rewards_assets_all.bundle"
            || (
                name.StartsWith("encounter_day", StringComparison.Ordinal)
                && name.EndsWith("_assets_all.bundle", StringComparison.Ordinal)
            );
    }

    private static bool IsHeroBundle(string name)
    {
        return name
                is "heroobjects_assets_all.bundle"
                    or "defaultlocalgroup_assets_hero_dra.bundle"
                    or "ui_sprite_atlas_assets_all.bundle"
                    or "defaultlocalgroup_assets_karnok_icon.bundle"
                    or "defaultlocalgroup_assets_thedragons_icon.bundle"
                    or "fonts_assets_all.bundle"
                    or "clock_assets_all.bundle"
                    or "ui_gameplay_assets_all.bundle"
                    or "ranks_assets_all.bundle"
                    or "defaultlocalgroup_assets_trophy_diamond_tui.bundle"
            || (
                name.StartsWith(
                    "defaultlocalgroup_assets_assets_thebazaar_art_mainmenu_heroselect_hero_button_",
                    StringComparison.Ordinal
                ) && name.EndsWith(".png.bundle", StringComparison.Ordinal)
            );
    }

    private static (List<(string Depot, string Path)> Names, string DataRoot) Listing(
        IEnumerable<string> depotFiles
    )
    {
        var names = depotFiles.Select(name => (Depot: name, Path: Normalize(name))).ToList();
        var dataRoots = names
            .Where(name => LastSegment(name.Path) == VersionFile)
            .Select(name => Parent(name.Path))
            .ToList();
        if (dataRoots.Count != 1)
            throw new InvalidDataException(
                $"Expected exactly one {VersionFile} in the depot, found {dataRoots.Count}"
            );
        return (names, dataRoots[0]);
    }

    private static string Normalize(string name)
    {
        var path = name.Replace('\\', '/');
        var segments = path.Split('/');
        if (
            path.Length == 0
            || path.Contains('\0')
            || segments.Any(segment =>
                segment.Length == 0 || segment == "." || segment == ".." || segment.Contains(':')
            )
        )
            throw new InvalidDataException("The depot manifest has an unsafe file path");
        return path;
    }

    private static string LastSegment(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string Parent(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    private static string Join(string directory, string name) =>
        directory.Length == 0 ? name : $"{directory}/{name}";
}

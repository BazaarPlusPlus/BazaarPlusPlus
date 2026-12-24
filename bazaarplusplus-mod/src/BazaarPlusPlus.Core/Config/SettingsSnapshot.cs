namespace BazaarPlusPlus.Core.Config;

// Capture the previous defaults before either host rewrites the file while binding settings.
public sealed class SettingsSnapshot
{
    public const string OverrideSection = "BppSettings";
    public const string OverrideKey = "ExplicitChoices";
    private readonly SortedSet<string> _choices = new(StringComparer.Ordinal);
    public string ExplicitChoices => string.Join(",", _choices);

    internal readonly record struct Item(
        string Section,
        string Key,
        string Value,
        string? PreviousDefault
    );

    internal List<Item> Entries { get; }

    private SettingsSnapshot(List<Item> persisted)
    {
        Entries = persisted;
        static bool IsChoiceList(Item entry) =>
            entry.Section == OverrideSection && entry.Key == OverrideKey;

        var choices = persisted.FindLast(IsChoiceList).Value ?? string.Empty;
        persisted.RemoveAll(IsChoiceList);
        var explicitKeys = choices
            .Split(',')
            .Select(token => token.Trim())
            .Where(token => token.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var entry in persisted)
        {
            if (entry.Section == SettingMigrations.Section)
                continue;
            var id = entry.Section + "." + entry.Key;
            // Legacy files only tell us what the default was. Treat bare keys as user edits.
            if (explicitKeys.Contains(id) || entry.Value != entry.PreviousDefault)
                _choices.Add(id);
        }
    }

    public bool IsExplicit(string section, string key) =>
        section == SettingMigrations.Section || _choices.Contains(section + "." + key);

    public bool MarkExplicit(string section, string key) =>
        section != SettingMigrations.Section && _choices.Add(section + "." + key);

    public bool ClearOverride(string section, string key) => _choices.Remove(section + "." + key);

    public static SettingsSnapshot Read(string path)
    {
        var persisted = new List<Item>();
        if (File.Exists(path))
        {
            var section = string.Empty;
            const string prefix = "# Default value:";
            string? previousDefault = null;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                    previousDefault = line[prefix.Length..].Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';')
                    continue;
                if (line[0] == '[' && line[^1] == ']')
                {
                    previousDefault = null;
                    section = line[1..^1].Trim();
                    continue;
                }

                var split = line.IndexOf('=', StringComparison.Ordinal);
                if (split <= 0)
                    continue;
                var key = line[..split].Trim();
                persisted.RemoveAll(entry => entry.Section == section && entry.Key == key);
                persisted.Add(new Item(section, key, line[(split + 1)..].Trim(), previousDefault));
                previousDefault = null;
            }
        }

        return new SettingsSnapshot(persisted);
    }
}

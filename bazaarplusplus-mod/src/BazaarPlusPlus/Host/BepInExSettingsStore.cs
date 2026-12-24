#nullable enable
using BazaarPlusPlus.Core.Config;
using BepInEx.Configuration;

namespace BazaarPlusPlus.Host;

internal sealed class BepInExSettingsStore : IBppSettingsStore, ISettingOverrides
{
    private readonly ConfigFile _file;
    private readonly SettingsSnapshot _origins;
    private readonly ConfigEntry<string> _choices;

    public BepInExSettingsStore(ConfigFile file)
    {
        _file = file ?? throw new ArgumentNullException(nameof(file));
        // Snapshot before the first Bind. Even with saveOnInit off, SaveOnConfigSet lets
        // Bind strip default comments from unbound keys. Leave saving to ConfigFile.
        _origins = SettingsSnapshot.Read(file.ConfigFilePath);
        _choices = file.Bind(
            SettingsSnapshot.OverrideSection,
            SettingsSnapshot.OverrideKey,
            string.Empty,
            "Settings explicitly chosen by the user, including choices equal to the default."
        );
        _choices.Value = _origins.ExplicitChoices;
    }

    public void ClearOverride(string section, string key)
    {
        if (_origins.ClearOverride(section, key))
            _choices.Value = _origins.ExplicitChoices;
    }

    public ISetting<T> Bind<T>(
        string section,
        string key,
        T defaultValue,
        string description,
        SettingRange<T>? acceptableRange = null
    )
        where T : IComparable
    {
        var acceptableValues =
            acceptableRange == null
                ? null
                : new AcceptableValueRange<T>(acceptableRange.Min, acceptableRange.Max);
        var entry = _file.Bind(
            section,
            key,
            defaultValue,
            new ConfigDescription(description, acceptableValues)
        );
        if (!_origins.IsExplicit(section, key))
            entry.Value = defaultValue;
        return new Setting<T>(
            entry,
            () =>
            {
                if (_origins.MarkExplicit(section, key))
                    _choices.Value = _origins.ExplicitChoices;
            }
        );
    }

    private sealed class Setting<T> : ISetting<T>
    {
        private readonly ConfigEntry<T> _entry;
        private readonly Action _markExplicit;

        public Setting(ConfigEntry<T> entry, Action markExplicit)
        {
            _entry = entry;
            _markExplicit = markExplicit;
        }

        public T Value
        {
            get => _entry.Value;
            set
            {
                _markExplicit();
                _entry.Value = value;
            }
        }
    }
}

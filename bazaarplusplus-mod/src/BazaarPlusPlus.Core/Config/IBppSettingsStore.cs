#nullable enable
namespace BazaarPlusPlus.Core.Config;

// Bind each section and key once. Ranges are inclusive and the store clamps persisted writes.
public interface IBppSettingsStore
{
    ISetting<T> Bind<T>(
        string section,
        string key,
        T defaultValue,
        string description,
        SettingRange<T>? acceptableRange = null
    )
        where T : IComparable;
}

// Persistent stores can discard an old choice before Bind resolves the current default.
public interface ISettingOverrides
{
    void ClearOverride(string section, string key);
}

public static class SettingMigrations
{
    public const string Section = "BppMigrations";

    public static ISetting<T> BindWithMigration<T>(
        this IBppSettingsStore store,
        string section,
        string key,
        T defaultValue,
        string description,
        SettingsPlatform platform,
        int version,
        SettingRange<T>? acceptableRange = null
    )
        where T : IComparable
    {
        if (version <= 0)
            return store.Bind(section, key, defaultValue, description, acceptableRange);

        var applied = store.Bind(
            Section,
            $"{platform}.{section}.{key}",
            0,
            "Last applied default reset for this platform and setting."
        );
        var reset = applied.Value < version;
        if (reset && store is ISettingOverrides overrides)
            overrides.ClearOverride(section, key);

        var setting = store.Bind(section, key, defaultValue, description, acceptableRange);
        if (reset)
        {
            if (store is not ISettingOverrides)
                setting.Value = defaultValue;
            // Only acknowledge a migration after the target setting has been updated.
            applied.Value = version;
        }
        return setting;
    }
}

public sealed class SettingRange<T>
    where T : IComparable
{
    public SettingRange(T min, T max)
    {
        if (min.CompareTo(max) > 0)
            throw new ArgumentException("The minimum must not exceed the maximum.", nameof(min));

        Min = min;
        Max = max;
    }

    public T Min { get; }

    public T Max { get; }
}

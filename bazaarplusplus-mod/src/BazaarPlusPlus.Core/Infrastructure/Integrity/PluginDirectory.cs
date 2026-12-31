namespace BazaarPlusPlus.Infrastructure.Integrity;

public static class PluginDirectory
{
    private static readonly string[] Metadata =
    [
        ".DS_Store",
        "Thumbs.db",
        "desktop.ini",
        ".gitkeep",
    ];

    public static IEnumerable<string> Unexpected(string directory, params string[] allowed)
    {
        if (!Directory.Exists(directory))
            yield break;
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (
                entry is DirectoryInfo
                || (
                    !allowed.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)
                    && !Metadata.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)
                )
            )
                yield return entry.Name;
        }
    }
}

using System.Text.Json;
using Xunit;

namespace BazaarPlusPlus.TestSupport;

internal static class IntegrityInventory
{
    internal static void Matches(string directory, string[] allowed)
    {
        using var input = typeof(IntegrityInventory).Assembly.GetManifestResourceStream(
            "Integrity.payload.json"
        )!;
        using var document = JsonDocument.Parse(input);
        var active = document
            .RootElement.GetProperty("files")
            .EnumerateArray()
            .Where(file =>
                file.GetProperty("producer").GetString() is not ("retired" or "bootstrap")
            )
            .Select(file => file.GetProperty("path").GetString()!)
            .Where(path => path.StartsWith(directory + "/", StringComparison.Ordinal))
            .Select(path => path.Substring(directory.Length + 1))
            .ToList();
        // Signing creates the detached signature alongside the inventory's manifest.
        if (active.Contains("BazaarPlusPlus.managed-manifest.txt"))
            active.Add("BazaarPlusPlus.managed-manifest.txt.minisig");
        Assert.Equal(active.Order(), allowed.Order());
    }
}

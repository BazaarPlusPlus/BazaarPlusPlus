#nullable enable
using System.Text.RegularExpressions;
using BazaarPlusPlus.TestSupport;
using Xunit;

namespace Architecture.Tests;

public class DocsHygieneTests
{
    // These files use dense one-line entries. Bytes capture their per-turn cost better than line count.
    private static readonly (string Path, int MaxBytes)[] AlwaysLoadedBudgets =
    {
        ("AGENTS.md", 1 * 1024),
        ("GLOSSARY.md", 13 * 1024),
        ("docs/MEMORY.md", 4 * 1024),
        ("docs/ARCHITECTURE.md", 14 * 1024),
        ("docs/README.md", 6 * 1024),
    };

    [Fact]
    public void Always_loaded_docs_stay_within_their_byte_budgets()
    {
        var repoRoot = TestInputs.RepoRoot;
        var overBudget = new List<string>();

        foreach (var (relative, maxBytes) in AlwaysLoadedBudgets)
        {
            var path = Path.Combine(repoRoot, relative);
            Assert.True(File.Exists(path), $"Budgeted document '{relative}' is missing.");

            var actual = new FileInfo(path).Length;
            if (actual > maxBytes)
            {
                overBudget.Add(
                    $"{relative}: {actual} B exceeds its {maxBytes} B budget by {actual - maxBytes} B."
                );
            }
        }

        Assert.True(
            overBudget.Count == 0,
            "Always-loaded documentation is over budget. Merge entries into existing ones rather "
                + "than appending, or move detail behind a pointer. Keep gotchas whole: move one that "
                + "bites a single feature into that feature's docs/architecture/ Gotchas section.\n  "
                + string.Join("\n  ", overBudget)
        );
    }

    [Fact]
    public void Documentation_file_references_resolve()
    {
        var repoRoot = TestInputs.RepoRoot;
        var broken = new List<string>();

        var sourceNames = new[] { "src", "tests" }
            .SelectMany(dir =>
                Directory.EnumerateFiles(
                    Path.Combine(repoRoot, dir),
                    "*.cs",
                    SearchOption.AllDirectories
                )
            )
            .Where(path =>
                !TestInputs.RepoRelative(path).Split('/').Any(part => part is "bin" or "obj")
            )
            .Select(Path.GetFileName)
            .ToHashSet(StringComparer.Ordinal);
        var reference = new Regex(
            @"`(?<path>[A-Za-z0-9_.-]+\.cs|[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)+\.(?:cs|csproj|json|sh|props|targets|md))`",
            RegexOptions.Compiled
        );

        foreach (var doc in MarkdownFiles(repoRoot))
        {
            var relativeDoc = Path.GetRelativePath(repoRoot, doc).Replace('\\', '/');
            var lineNumber = 0;
            foreach (var line in SplitLines(TestInputs.Markdown(relativeDoc)))
            {
                lineNumber++;
                foreach (Match match in reference.Matches(line))
                {
                    var target = match.Groups["path"].Value;
                    if (!target.Contains('/'))
                    {
                        // Decision records may name source files that have since been retired.
                        if (
                            relativeDoc.StartsWith("docs/adr/", StringComparison.Ordinal)
                            || sourceNames.Contains(target)
                        )
                            continue;
                    }
                    else if (
                        IsLocalDecompileReference(repoRoot, target)
                        || ResolveReference(repoRoot, target) != null
                    )
                        continue;
                    broken.Add($"{relativeDoc}:{lineNumber} -> `{target}` does not exist.");
                }
            }
        }

        Assert.True(
            broken.Count == 0,
            "Documentation points at files that no longer exist.\n  " + string.Join("\n  ", broken)
        );
    }

    private static bool IsLocalDecompileReference(string repoRoot, string target)
    {
        var normalized = target.Replace('\\', '/').TrimStart('.', '/');
        if (
            !normalized.StartsWith("decompiled/", StringComparison.OrdinalIgnoreCase)
            && !normalized.StartsWith("decompiled-v", StringComparison.OrdinalIgnoreCase)
        )
            return false;

        return !Directory.Exists(Path.Combine(repoRoot, "decompiled"))
            && !Directory.Exists(Path.Combine(repoRoot, "decompiled-vptr"));
    }

    private static string? ResolveReference(string repoRoot, string target)
    {
        foreach (
            var prefix in new[]
            {
                "",
                "src/BazaarPlusPlus/",
                "src/BazaarPlusPlus.Mobile/",
                "src/BazaarPlusPlus.Android/",
                "src/BazaarPlusPlus.Core/",
            }
        )
        {
            var candidate = Path.Combine(
                repoRoot,
                prefix.Replace('/', Path.DirectorySeparatorChar),
                target
            );
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static IEnumerable<string> MarkdownFiles(string repoRoot)
    {
        foreach (var relative in new[] { "AGENTS.md", "GLOSSARY.md", "README.md" })
        {
            var path = Path.Combine(repoRoot, relative);
            if (File.Exists(path))
                yield return path;
        }

        var docs = Path.Combine(repoRoot, "docs");
        if (!Directory.Exists(docs))
            yield break;

        foreach (var path in Directory.EnumerateFiles(docs, "*.md", SearchOption.AllDirectories))
            yield return path;
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
            yield return line;
    }
}

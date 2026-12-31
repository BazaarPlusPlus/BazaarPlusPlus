using System.Text.Json;
using System.Xml.Linq;
using BazaarPlusPlus.TestSupport;
using Xunit;

namespace Architecture.Tests;

public sealed class MacNativeReplayPackagingArchitectureTests
{
    [Fact]
    public void Payload_inventory_owns_the_native_recorder_paths()
    {
        using var inventory = JsonDocument.Parse(
            File.OpenRead(Path.Combine(TestInputs.RepoRoot, "..", "release", "payload.json"))
        );
        var files = inventory.RootElement.GetProperty("files").EnumerateArray().ToArray();
        Assert.Contains(
            files,
            entry =>
                entry.GetProperty("producer").GetString() == "native"
                && entry
                    .GetProperty("path")
                    .GetString()!
                    .EndsWith("GfxPluginBppReplayVideoToolbox.bundle", StringComparison.Ordinal)
        );
        Assert.Contains(
            files,
            entry =>
                entry.GetProperty("producer").GetString() == "native"
                && entry
                    .GetProperty("path")
                    .GetString()!
                    .EndsWith("GfxPluginBppReplayMediaFoundation.dll", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Managed_packaging_uses_the_shared_payload_projection()
    {
        var project = XDocument.Load(
            Path.Combine(TestInputs.RepoRoot, "src", "BazaarPlusPlus", "BazaarPlusPlus.csproj")
        );
        Assert.Contains(
            project.Descendants("Import"),
            element =>
                element
                    .Attribute("Project")
                    ?.Value.EndsWith("release/generated/Payload.targets", StringComparison.Ordinal)
                == true
        );
        var releaseCopy = Assert.Single(
            project.Descendants("Target"),
            element => element.Attribute("Name")?.Value == "CopyToInstallerSource"
        );
        Assert.Equal(
            "ValidatePayloadAssemblyVersions",
            releaseCopy.Attribute("DependsOnTargets")?.Value
        );
        var copy = Assert.Single(releaseCopy.Descendants("Copy"));
        Assert.Equal("@(BppPayloadFile)", copy.Attribute("SourceFiles")?.Value);
    }
}

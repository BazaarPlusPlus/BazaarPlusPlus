using System.Reflection;
using Architecture.Tests;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidInteractionOwnershipTests
{
    private const string Runtime = "BazaarPlusPlus.Android.Host.AndroidHostRuntime";
    private const string PatchHost = "BazaarPlusPlus.Android.Patches.AndroidPatchHost";

    private static readonly Lazy<CompiledAssembly> Host = new(() =>
        CompiledAssembly.Load(
            typeof(AndroidInteractionOwnershipTests)
                .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "BppAndroidHostAssembly")
                .Value!
        )
    );

    [Theory]
    [InlineData("Publish")]
    [InlineData("Retire")]
    public void Only_the_runtime_changes_the_published_interaction(string operation)
    {
        var owners = Host
            .Value.Types.SelectMany(type => type.Methods)
            .Where(method =>
                method.Instructions.Any(instruction => instruction.Targets(PatchHost, operation))
            )
            .Select(method => method.DeclaringType)
            .ToArray();

        Assert.NotEmpty(owners);
        Assert.All(owners, owner => Assert.StartsWith(Runtime, owner));
    }
}

using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using BazaarPlusPlus.Patches.Settings;
using HarmonyLib;
using UnityEngine;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class FullscreenResolutionPatchTests
{
    static FullscreenResolutionPatchTests()
    {
        var managed = typeof(FullscreenResolutionPatchTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Theory]
    [InlineData(3440, 1440, 3440, 1440)]
    [InlineData(2560, 1080, 2560, 1080)]
    [InlineData(5120, 1440, 3360, 1440)]
    [InlineData(1440, 1080, 1440, 900)]
    [InlineData(1920, 1200, 1920, 1200)]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(100, 5000, 100, 62)]
    public void FitsWithinGameAspect(int w, int h, int width, int height)
    {
        var size = FullscreenResolutionPatch.FitGameAspect(w, h);
        Assert.Equal((width, height), size);
        Assert.InRange(size.Width, 1, w);
        Assert.InRange(size.Height, 1, h);
        // The game aliases 43:18 and 64:27 to 21:9 before comparing ratios.
        var ratio = TheBazaar.AspectRatioCalculator.GetCurrentRatio(
            new Vector2Int(size.Width, size.Height)
        );
        Assert.InRange((double)ratio.x / ratio.y, 1.6, 21d / 9);
        Assert.Equal(size, FullscreenResolutionPatch.FitGameAspect(size.Width, size.Height));
    }

    [Fact]
    public void OnlyMatchingFullscreenSelectionOverridesNativeIndex()
    {
        Vector2Int[] sizes = [new(1920, 1080), new(5120, 1440)];
        int result = -1;
        Assert.True(
            FullscreenResolutionIndexPatch.ResolveIndex(
                FullScreenMode.Windowed,
                () => throw new InvalidOperationException(),
                ref result
            )
        );
        foreach (int index in new[] { -1, 0, 2 })
            Assert.True(
                FullscreenResolutionIndexPatch.ResolveIndex(
                    FullScreenMode.FullScreenWindow,
                    () => (index, sizes, 3360, 1440),
                    ref result
                )
            );
        Assert.Equal(-1, result);
        Assert.False(
            FullscreenResolutionIndexPatch.ResolveIndex(
                FullScreenMode.FullScreenWindow,
                () => (1, sizes, 3360, 1440),
                ref result
            )
        );
        Assert.Equal(1, result);
    }

    [Fact]
    public void Applying_display_preferences_replaces_the_single_native_resolution_call()
    {
        var target = typeof(FullscreenResolutionPatch).GetCustomAttribute<HarmonyPatch>()!.info;
        var original = ReadInstructions(
            AccessTools.DeclaredMethod(target.declaringType, target.methodName)
        );
        var native = AccessTools.Method(
            typeof(Screen),
            nameof(Screen.SetResolution),
            [typeof(int), typeof(int), typeof(FullScreenMode)]
        );
        var call = Assert.Single(original, code => code.Calls(native));
        var index = original.IndexOf(call);
        var patched = FullscreenResolutionPatch.Transpiler(original).ToList();

        Assert.Equal(original.Count, patched.Count);
        Assert.True(
            patched[index]
                .Calls(AccessTools.Method(typeof(FullscreenResolutionPatch), "SetResolution"))
        );
        Assert.DoesNotContain(patched, code => code.Calls(native));
    }

    [Fact]
    public void Dialog_awake_reads_the_resolution_index_from_the_prefixed_method()
    {
        var target = typeof(FullscreenResolutionIndexPatch)
            .GetCustomAttribute<HarmonyPatch>()!
            .info;
        var lookup = AccessTools.DeclaredMethod(
            target.declaringType,
            target.methodName,
            Type.EmptyTypes
        );
        Assert.Equal(typeof(int), lookup.ReturnType);

        var controller = Assembly.Load("TheBazaarRuntime").GetType("OptionsDialogController", true);
        var awake = ReadInstructions(AccessTools.DeclaredMethod(controller, "Awake"));
        Assert.Single(awake, code => code.Calls(lookup));
    }

    private static List<CodeInstruction> ReadInstructions(MethodInfo method)
    {
        var generator = new DynamicMethod(
            "ReadDisplaySettings",
            typeof(void),
            Type.EmptyTypes
        ).GetILGenerator();
        return PatchProcessor.GetOriginalInstructions(method, generator);
    }
}

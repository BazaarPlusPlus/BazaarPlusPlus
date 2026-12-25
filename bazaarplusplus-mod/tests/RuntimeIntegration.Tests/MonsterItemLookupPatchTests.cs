#nullable enable

using System.Reflection;
using System.Runtime.Loader;
using BazaarPlusPlus.GameInterop.MonsterBoardPreview;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Patches;
using BazaarPlusPlus.Patches.Tooltips;
using HarmonyLib;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class MonsterItemLookupPatchTests
{
    static MonsterItemLookupPatchTests()
    {
        var managed = typeof(MonsterItemLookupPatchTests)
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
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Prepare_enables_patch_only_on_desktop(bool isMobile, bool expected)
    {
        var cache = typeof(TouchPlatform).GetField(
            "_isMobile",
            BindingFlags.NonPublic | BindingFlags.Static
        )!;
        var previous = cache.GetValue(null);
        try
        {
            cache.SetValue(null, isMobile);
            var prepare = typeof(MonsterItemLookupPatch).GetMethod(
                "Prepare",
                BindingFlags.NonPublic | BindingFlags.Static
            );
            Assert.NotNull(prepare);
            Assert.True(prepare!.IsDefined(typeof(HarmonyPrepare), inherit: false));
            Assert.Equal(expected, prepare.Invoke(null, null));
        }
        finally
        {
            cache.SetValue(null, previous);
        }
    }

    [Fact]
    public void Every_harmony_hook_resolves_against_loaded_game_assemblies()
    {
        var patchType = typeof(MonsterItemLookupPatch);
        var methods = patchType
            .GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttribute<HarmonyPatch>(inherit: false) != null)
            .ToArray();

        Assert.Equal(5, methods.Length);

        var hooks = new Dictionary<string, (MethodBase Target, Type HookKind)>(
            StringComparer.Ordinal
        );
        foreach (var method in methods)
        {
            var patchAttr = method.GetCustomAttribute<HarmonyPatch>(inherit: false)!;
            var targetType = patchAttr.info.declaringType;
            var targetName = patchAttr.info.methodName;
            Assert.NotNull(targetType);
            Assert.False(string.IsNullOrEmpty(targetName));

            var target = AccessTools.Method(targetType, targetName);
            Assert.NotNull(target);

            var hookKind =
                method.GetCustomAttribute<HarmonyPostfix>() != null ? typeof(HarmonyPostfix)
                : method.GetCustomAttribute<HarmonyFinalizer>() != null ? typeof(HarmonyFinalizer)
                : method.GetCustomAttribute<HarmonyPrefix>() != null ? typeof(HarmonyPrefix)
                : throw new InvalidOperationException($"Missing hook attribute on {method.Name}");

            hooks[$"{targetType!.Name}.{targetName}"] = (target!, hookKind);
        }

        Assert.Equal(typeof(HarmonyPostfix), hooks["CardTooltipTypeHandler.RenderCardUI"].HookKind);
        Assert.Equal(typeof(HarmonyFinalizer), hooks["CardTooltipController.ResetValues"].HookKind);
        Assert.Equal(
            typeof(HarmonyPrefix),
            hooks["CardTooltipController.ClearCurrentCard"].HookKind
        );
        Assert.Equal(typeof(HarmonyPrefix), hooks["CardTooltipController.OnDisable"].HookKind);
        Assert.Equal(
            typeof(HarmonyPrefix),
            hooks["CardTooltipController.LockTooltipToggle"].HookKind
        );
    }

    [Fact]
    public void AllowNativeToggle_and_Resolve_fail_open_when_unmounted_or_null()
    {
        var resolve = typeof(NativeMonsterItemHover).GetMethod(
            "Resolve",
            BindingFlags.NonPublic | BindingFlags.Static
        );
        var shouldSuppress = typeof(NativeMonsterItemHover).GetMethod(
            "ShouldSuppressNativeToggle",
            BindingFlags.NonPublic | BindingFlags.Static
        );
        Assert.NotNull(resolve);
        Assert.NotNull(shouldSuppress);
        Assert.Null(resolve!.Invoke(null, [null]));
        Assert.False((bool)shouldSuppress!.Invoke(null, [null])!);

        var allowNativeToggle = typeof(MonsterItemLookupPatch).GetMethod(
            "AllowNativeToggle",
            BindingFlags.NonPublic | BindingFlags.Static
        );
        Assert.NotNull(allowNativeToggle);

        BppPatchHost.Reset();
        var allowed = (bool)allowNativeToggle!.Invoke(null, [null])!;
        Assert.True(allowed);
    }
}

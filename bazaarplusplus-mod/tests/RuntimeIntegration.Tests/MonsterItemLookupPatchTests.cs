#nullable enable

using System.Reflection;
using System.Runtime.Loader;
using BazaarGameClient.Domain.Models.Cards;
using BazaarPlusPlus.GameInterop.MonsterBoardPreview;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Patches.Tooltips;
using HarmonyLib;
using TheBazaar;
using TheBazaar.Tooltips;
using TheBazaar.UI;
using TheBazaar.UI.Tooltips;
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

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, false)]
    public void NativeToggleOnlyYieldsToAvailableOutOfCombatLookup(
        bool combat,
        bool canOpen,
        bool suppress,
        bool allowed
    )
    {
        Assert.Equal(
            allowed,
            MonsterItemLookupPatch.AllowToggle(combat, () => canOpen, () => suppress)
        );
    }

    [Fact]
    public void LookupRequiresLockedMonsterAndExactPooledPreview()
    {
        static void Set(object target, string name, object? value) =>
            AccessTools.Field(target.GetType(), name).SetValue(target, value);
        var primary = UnityFixture.Create<CardTooltipController>();
        var secondary = UnityFixture.Create<CardTooltipController>();
        var board = UnityFixture.Create<MonsterBoardTooltip>();
        var monster = UnityFixture.Create<CardTooltipData>();
        var item = new ItemCard { TemplateId = Guid.NewGuid() };
        var data = UnityFixture.Create<CardTooltipData>();
        var other = UnityFixture.Create<CardTooltipData>();
        Set(data, "_cardInstance", item);
        Set(other, "_cardInstance", new ItemCard { TemplateId = item.TemplateId });
        var exact = UnityFixture.Create<CardPreviewItem>();
        var decoy = UnityFixture.Create<CardPreviewItem>();
        Set(exact, "_tooltipData", data);
        Set(decoy, "_tooltipData", other);
        Set(board, "_activeCards", new List<CardPreviewItem> { decoy, exact });
        Set(primary, "_monsterBoardTooltip", board);
        Set(primary, "<CurrentTooltipData>k__BackingField", monster);
        Set(secondary, "_primaryTooltipController", primary);
        Set(secondary, "<CurrentTooltipData>k__BackingField", data);
        var run = AccessTools.Property(typeof(Data), "Run");
        var previous = run.GetValue(null);
        try
        {
            run.SetValue(
                null,
                new BazaarGameClient.Domain.Models.Run
                {
                    Player = new BazaarGameClient.Domain.Models.Player(),
                }
            );
            Set(primary, "isLocked", true);
            Assert.Null(NativeMonsterItemHover.Resolve(secondary));
            Set(
                monster,
                "_monster",
                UnityFixture.Create<BazaarGameShared.Domain.Players.TMonster>()
            );
            Assert.Same(exact, NativeMonsterItemHover.Resolve(secondary));
            Set(primary, "isLocked", false);
            Assert.Null(NativeMonsterItemHover.Resolve(secondary));
            Set(primary, "isLocked", true);
            item.TemplateId = Guid.Empty;
            Assert.Null(NativeMonsterItemHover.Resolve(secondary));
        }
        finally
        {
            run.SetValue(null, previous);
        }
    }
}

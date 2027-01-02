using System.Reflection;
using BazaarPlusPlus.Patches.Input;
using HarmonyLib;
using TheBazaar.Inputs.Navigation;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class UiToolkitTextFocusPatchTests : IosPatchTestBase
{
    [Fact]
    public void Patch_targets_parameterless_menu_selection_drag_check()
    {
        var patch = typeof(UiToolkitTextFocusPatch).GetCustomAttribute<HarmonyPatch>()!.info;
        Assert.Equal(typeof(MenuNavigator), patch.declaringType);
        Assert.Equal("SelectionHandlesDrag", patch.methodName);
        var target = AccessTools.DeclaredMethod(patch.declaringType, patch.methodName);
        Assert.NotNull(target);
        Assert.False(target.IsStatic);
        Assert.Empty(target.GetParameters());
        Assert.Equal(typeof(bool), target.ReturnType);
    }
}

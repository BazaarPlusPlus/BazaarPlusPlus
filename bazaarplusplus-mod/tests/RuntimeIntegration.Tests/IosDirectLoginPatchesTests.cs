#nullable enable
using System.Reflection;
using System.Runtime.CompilerServices;
using BazaarPlusPlus.Patches.Ios;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class IosDirectLoginPatchesTests : IosPatchTestBase
{
    [Fact]
    public void Direct_login_prefixes_return_expected_direct_macos_and_sideload_values()
    {
        // 1. SteamModule.InitializePlatform / Initialize -> CompletedTask, skip original
        var initPlatformArgs = new object?[] { null };
        var initPlatformProceed = (bool)
            InvokeStatic(typeof(IosSkipSteamInitializePlatformPatch), "Prefix", initPlatformArgs)!;
        Assert.False(initPlatformProceed);
        Assert.Same(Task.CompletedTask, initPlatformArgs[0]);

        var initArgs = new object?[] { null };
        var initProceed = (bool)
            InvokeStatic(typeof(IosSkipSteamInitializePatch), "Prefix", initArgs)!;
        Assert.False(initProceed);
        Assert.Same(Task.CompletedTask, initArgs[0]);

        // 2. Config.GetSdkStorefront -> Storefront.Direct
        var sdkDomain = Assembly.Load("Bazaar.Sdk.Domain");
        var storefrontType = sdkDomain.GetType("Bazaar.Storefront", throwOnError: true)!;
        var directStorefront = Enum.Parse(storefrontType, "Direct");
        var storefrontArgs = new object?[] { Activator.CreateInstance(storefrontType) };
        Assert.False(
            (bool)InvokeStatic(typeof(IosDirectStorefrontPatch), "Prefix", storefrontArgs)!
        );
        Assert.Equal(directStorefront, storefrontArgs[0]);

        // 3. ClientPlatforms.Current -> ClientPlatform.Macos (default) and configurable
        var clientPlatformType = sdkDomain.GetType("Bazaar.ClientPlatform", throwOnError: true)!;
        var macosPlatform = Enum.Parse(clientPlatformType, "Macos");
        var platformArgs = new object?[] { Activator.CreateInstance(clientPlatformType) };
        Assert.False(
            (bool)InvokeStatic(typeof(IosClientPlatformOverridePatch), "Prefix", platformArgs)!
        );
        Assert.Equal(macosPlatform, platformArgs[0]);
        var setting = HarmonyLib.AccessTools.Property(
            typeof(IosDirectLoginConfig),
            "SdkClientPlatform"
        );
        var alternate = Enum.GetValues(clientPlatformType)
            .Cast<object>()
            .First(value => !value.Equals(macosPlatform));
        try
        {
            setting.SetValue(null, alternate);
            Assert.False(
                (bool)InvokeStatic(typeof(IosClientPlatformOverridePatch), "Prefix", platformArgs)!
            );
            Assert.Equal(alternate, platformArgs[0]);
        }
        finally
        {
            setting.SetValue(null, macosPlatform);
        }

        // 4. AppLoader.IsSteamBuild -> false
        var isSteamArgs = new object?[] { true };
        Assert.False((bool)InvokeStatic(typeof(IosNotSteamBuildPatch), "Prefix", isSteamArgs)!);
        Assert.Equal(false, isSteamArgs[0]);

        // 5. AccountSessionCoordinator.IsSideload -> true
        var sideloadArgs = new object?[] { false };
        Assert.False(
            (bool)InvokeStatic(typeof(IosSideloadAccountSessionPatch), "Prefix", sideloadArgs)!
        );
        Assert.Equal(true, sideloadArgs[0]);
    }

    [Fact]
    public void Account_options_fallback_handles_missing_view_without_throwing()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var optionsStateType = runtime.GetType(
            "Managers.Login.AccountOptionsState",
            throwOnError: true
        )!;
        var state = RuntimeHelpers.GetUninitializedObject(optionsStateType);

        var onEnterProceed = (bool)
            InvokeStatic(typeof(IosAccountOptionsFallbackPatch), "OnEnterPrefix", [state])!;
        var onExitProceed = (bool)
            InvokeStatic(typeof(IosAccountOptionsFallbackPatch), "OnExitPrefix", [state])!;

        Assert.False(onEnterProceed);
        Assert.False(onExitProceed);
        var email = Managers.ELoginState.LogIn;
        Assert.Equal(
            email,
            IosAccountOptionsFallbackPatch.Next(Managers.ELoginState.Landing, email)
        );
        Assert.Equal(
            Managers.ELoginState.Landing,
            IosAccountOptionsFallbackPatch.Next(email, email)
        );
        Action? back = () => { };
        Assert.False(IosAccountOptionsFallbackPatch.Exit(false, value => back = value));
        Assert.Null(back);
        var view = HarmonyLib.AccessTools.Field(optionsStateType, "_view");
        view.SetValue(state, UnityFixture.Create(view.FieldType));
        Assert.True(
            (bool)InvokeStatic(typeof(IosAccountOptionsFallbackPatch), "OnEnterPrefix", [state])!
        );
        Assert.True(
            (bool)InvokeStatic(typeof(IosAccountOptionsFallbackPatch), "OnExitPrefix", [state])!
        );
    }
}

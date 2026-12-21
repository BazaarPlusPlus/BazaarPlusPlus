using System.Reflection;
using BazaarPlusPlus.Android.Host;
using Mono.Cecil;
using Xunit;

namespace AndroidHost.Tests;

// Read the actual compiled attributes. Loading interop types in the test process can invoke
// IL2CPP static initializers, and checking only nameof misses overload and parameter drift.
public sealed class AndroidPatchTargetTests
{
    private static string PathFor(string key) =>
        typeof(AndroidPatchTargetTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == key)
            .Value!;

    [Fact]
    public void Every_Harmony_patch_has_one_target_and_matching_parameter_bindings()
    {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(PathFor("BppInteropPath"));
        resolver.AddSearchDirectory(PathFor("BppLoaderManagedPath"));
        using var host = ModuleDefinition.ReadModule(
            PathFor("BppAndroidHostAssembly"),
            new ReaderParameters { AssemblyResolver = resolver }
        );
        var patches = host.GetTypes()
            .SelectMany(type =>
                type.CustomAttributes.Where(attribute =>
                        attribute.AttributeType.FullName == "HarmonyLib.HarmonyPatch"
                    )
                    .Select(attribute => (type, attribute))
            )
            .ToArray();
        Assert.NotEmpty(patches);
        Assert.All(
            patches,
            patch =>
            {
                var args = patch.attribute.ConstructorArguments;
                var owner = ((TypeReference)args[0].Value).Resolve();
                var name = (string)args[1].Value;
                var candidates = owner.Methods.Where(method => method.Name == name);
                if (args.Count > 2)
                {
                    var parameters = ((CustomAttributeArgument[])args[2].Value)
                        .Select(arg => ((TypeReference)arg.Value).FullName)
                        .ToArray();
                    if (args.Count > 3)
                    {
                        var variations = (CustomAttributeArgument[])args[3].Value;
                        for (var i = 0; i < variations.Length; i++)
                            parameters[i] += (int)variations[i].Value switch
                            {
                                0 => "",
                                1 or 2 => "&",
                                3 => "*",
                                _ => throw new InvalidOperationException(
                                    "Unknown Harmony ArgumentType"
                                ),
                            };
                    }
                    candidates = candidates.Where(method =>
                        method
                            .Parameters.Select(p => p.ParameterType.FullName)
                            .SequenceEqual(parameters)
                    );
                }
                var target = Assert.Single(candidates);
                foreach (
                    var hook in patch.type.Methods.Where(method =>
                        method.Name is "Prefix" or "Postfix" or "Finalizer"
                    )
                )
                foreach (var parameter in hook.Parameters)
                {
                    if (parameter.Name is "__state" or "__runOriginal")
                        continue;
                    var expected = parameter.Name switch
                    {
                        "__instance" => owner,
                        "__result" => target.ReturnType,
                        var key
                            when key.StartsWith("__") && int.TryParse(key[2..], out var index) =>
                            target.Parameters[index].ParameterType,
                        var key => Assert
                            .Single(target.Parameters, p => p.Name == key)
                            .ParameterType,
                    };
                    Assert.Equal(
                        expected.FullName.TrimEnd('&'),
                        parameter.ParameterType.FullName.TrimEnd('&')
                    );
                }
            }
        );
    }

    [Fact]
    public void Host_uses_the_selected_engines_account_command_and_tooltip_APIs()
    {
        var sdk = File.Exists(Path.Combine(PathFor("BppInteropPath"), "Il2CppBazaar.Sdk.dll"));
        using var host = ModuleDefinition.ReadModule(PathFor("BppAndroidHostAssembly"));
        var calls = host.GetMemberReferences()
            .OfType<MethodReference>()
            .Select(method => (method.DeclaringType.Name, method.Name))
            .ToHashSet();
        Assert.Contains(
            sdk
                ? ("AccountSessionCoordinator", "get_AccountId")
                : ("PlayerProfile", "get_AccountId"),
            calls
        );
        Assert.Contains(
            sdk
                ? ("AccountSessionCoordinator", "get_AccessToken")
                : ("AccessTokenProvider", "get_AccessToken"),
            calls
        );
        Assert.Contains(
            sdk ? ("BppGameAuthSnapshot", "ForSdk") : ("DataProvider", "GetPlatform"),
            calls
        );
        Assert.Contains(
            sdk ? ("AccountSessionCoordinator", "get_RankStanding") : ("ClientCache", "get_Rank"),
            calls
        );
        Assert.Equal(sdk, calls.Contains(("AccountSessionCoordinator", "get_RatingRanking")));
        Assert.Equal(sdk, calls.Contains(("InitializeRunCommand", "get_TournamentSessionId")));
        Assert.Equal(sdk, calls.Contains(("TournamentSpectatorService", "get_IsSpectating")));
        Assert.Contains(
            ("CardTooltipController", sdk ? "get_passiveEffectObjects" : "get_passiveEffectText"),
            calls
        );
        Assert.Contains(("BankToyController", sdk ? "RefreshFromRun" : "UpdateUI"), calls);
        Assert.Contains(("LoginState", sdk ? "get_Busy" : "get__submitting"), calls);
    }

    [Fact]
    public void Dev_login_recognizes_the_signed_out_states_present_in_the_snapshot()
    {
        using var game = ModuleDefinition.ReadModule(
            Path.Combine(PathFor("BppInteropPath"), "Il2CppTheBazaarRuntime.dll")
        );
        var mobileLanding = game.GetType("Il2CppManagers.Login.MobileLandingState") != null;
        Assert.Equal(mobileLanding, DevLoginOutcome.IsLoginLanding("MobileLanding"));
        Assert.Equal(!mobileLanding, DevLoginOutcome.IsLoginLanding("Landing"));
        Assert.Equal(!mobileLanding, DevLoginOutcome.IsLoginLanding("LoginOptions"));
        Assert.False(DevLoginOutcome.IsLoginLanding("TryAutoLogin"));
        Assert.False(DevLoginOutcome.IsLoginLanding("CreateAccountOptions"));
    }

    [Fact]
    public void Manual_Harmony_and_native_detour_signatures_match_the_snapshot()
    {
        using var game = ModuleDefinition.ReadModule(
            Path.Combine(PathFor("BppInteropPath"), "Il2CppTheBazaarRuntime.dll")
        );
        const string controller = "Il2CppTheBazaar.UI.Tooltips.CardTooltipController";
        const string strategy = "Il2CppTheBazaar.UI.Tooltips.MobileTooltipPositioningStrategy";
        Check("Il2CppManagers.Login.LoginManager", "ShowNotice", "System.String", "System.Boolean");
        Check("Il2CppTheBazaar.CombatSimHandler", "SetSpeed", "System.Single", "System.Boolean");
        Check(
            "Il2CppNetworking.HttpGameClient",
            "SendCommand",
            "System.String",
            "T",
            "System.Boolean",
            "System.Boolean",
            "System.Boolean"
        );
        Check(controller, "IsPointerOverTooltip");
        Check(
            controller,
            "PositionTooltip",
            "UnityEngine.Transform",
            "UnityEngine.Vector3",
            "System.Boolean"
        );
        Check(
            strategy,
            "PositionTooltip",
            controller,
            "UnityEngine.Transform",
            "UnityEngine.Vector3",
            "System.Boolean"
        );
        Check(strategy, "PositionSecondaryTooltip", controller, controller);
        Check(strategy, "LatePositionAdjust", controller);

        void Check(string owner, string name, params string[] types)
        {
            var target = Assert.Single(
                game.GetType(owner).Methods,
                method => method.Name == name && method.Parameters.Count == types.Length
            );
            Assert.False(target.IsStatic);
            Assert.Equal(types, target.Parameters.Select(p => p.ParameterType.FullName));
        }
    }
}

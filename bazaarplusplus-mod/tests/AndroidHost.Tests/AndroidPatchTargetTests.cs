using System.Reflection;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Android.Patches;
using Il2CppBazaarGameShared.Domain.Core.Types;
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

    [Theory]
    [InlineData("AndroidRankDisplay", "UpdateRank")]
    [InlineData("AndroidNameOverride", "SetHeroName")]
    public void Banner_refresh_checks_opponents_in_one_pass_before_writing(
        string type,
        string write
    )
    {
        using var host = ModuleDefinition.ReadModule(PathFor("BppAndroidHostAssembly"));
        var refresh = host.GetType("BazaarPlusPlus.Android.Game." + type)
            .Methods.Single(m => m.Name == "TryRefreshVisibleHeroBanners");
        var calls = refresh
            .Body.Instructions.Select(i => i.Operand)
            .OfType<MethodReference>()
            .Where(m =>
                m.DeclaringType.Name == "BannerRefreshPass"
                || m.Name == "IsOpponent"
                || m.Name == write
            )
            .Select(m => m.Name);
        Assert.Equal([".ctor", "IsOpponent", write], calls);
    }

    [Fact]
    public void Pvp_reapplies_combat_mode_after_push_before_binding_the_opponent()
    {
        using var host = ModuleDefinition.ReadModule(PathFor("BppAndroidHostAssembly"));
        var body = host.GetTypes()
            .Single(t => t.Name == "AndroidReplayBootstrap")
            .NestedTypes.Single(t =>
                t.Name.StartsWith("<InjectSavedReplayAsync>", StringComparison.Ordinal)
            )
            .Methods.Single(m => m.Name == "MoveNext")
            .Body.Instructions.ToList();
        int Call(string name) =>
            body.FindIndex(i => i.Operand is MethodReference m && m.Name == name);

        var push = Call("TryPushState");
        var frame = Call("SetPortraitFrame");
        Assert.True(push >= 0 && push < frame && frame < Call("EnsureOpponentPortraitVisible"));
        Assert.Equal(Mono.Cecil.Cil.Code.Ldc_I4_1, body[frame - 2].OpCode.Code);
        Assert.Equal(Mono.Cecil.Cil.Code.Ldc_I4_1, body[frame - 1].OpCode.Code);
    }

    [Fact]
    public void LateBoardWritesAndRegistrationBothUseTheManagedPvpGuard()
    {
        using var host = ModuleDefinition.ReadModule(PathFor("BppAndroidHostAssembly"));
        var board = host.GetTypes().Single(t => t.Name == "AndroidReplayBoardFramePatch");
        var guard = board.Methods.Single(m => m.Name == "get_InPvpReplay");
        var calls = guard.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>();
        Assert.Contains(calls, m => m.Name == "get_ManagedReplayActive");
        Assert.Contains(calls, m => m.Name == "get_CurrentState");
        Assert.Contains(
            calls,
            m =>
                m is GenericInstanceMethod { Name: "TryCast" } cast
                && cast.GenericArguments.Single().Name == "ReplayState"
        );
        Assert.Contains(calls, m => m.Name == "get_SimPvpOpponent");

        var prefix = board.Methods.Single(m => m.Name == "Prefix");
        Assert.Equal("System.Boolean&", Assert.Single(prefix.Parameters).ParameterType.FullName);
        var enable = host.GetTypes()
            .Single(t => t.Name == "AndroidReplayBoardEnablePatch")
            .Methods.Single(m => m.Name == "Postfix");
        foreach (var method in new[] { prefix, enable })
        {
            var body = method.Body.Instructions.ToList();
            int check = body.FindIndex(i =>
                i.Operand is MethodReference { Name: "get_InPvpReplay" }
            );
            int write =
                method == prefix
                    ? body.FindIndex(i => i.OpCode.Code == Mono.Cecil.Cil.Code.Stind_I1)
                    : body.FindIndex(i => i.Operand is MethodReference { Name: "SetToCombat" });
            Assert.True(check >= 0 && check < write);
            Assert.Equal(Mono.Cecil.Cil.Code.Ldc_I4_1, body[write - 1].OpCode.Code);
        }
    }

    [Fact]
    public void ReplayHooksGuardNativeObjectsAndSnapshotUpgradesDuringDispatch()
    {
        using var host = ModuleDefinition.ReadModule(PathFor("BppAndroidHostAssembly"));
        string[] Calls(string type, string method) =>
            host.GetTypes()
                .Single(t => t.Name == type)
                .Methods.Single(m => m.Name == method)
                .Body.Instructions.Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(m => m.Name)
                .ToArray();

        foreach (
            var patch in new[]
            {
                "AndroidReplayLoadingScreenFadePatch",
                "AndroidReplayCombatMusicPatch",
            }
        )
            Assert.Contains("get_ManagedReplayActive", Calls(patch, "Prefix"));
        Assert.Contains("OnReplayCombatStart", Calls("AndroidReplayCombatMusicPatch", "Prefix"));
        Assert.Equal(
            ["get_PlayerLoadout", "StartCombatMusic"],
            Calls("AndroidReplayMusic", "StartCombat")
                .Where(m => m is "get_PlayerLoadout" or "StartCombatMusic")
        );
        Assert.Contains("ShouldDeferUpgrade", Calls("AndroidReplayActions", "ObserveUpgrade"));
        Assert.Contains("CanFuse", Calls("AndroidReplayActions", "ShouldDeferUpgrade"));
        var finish = host.GetTypes()
            .Single(t => t.Name == "AndroidReplayActions")
            .NestedTypes.Single(t => t.Name.StartsWith("<FinishPresentationAsync>"));
        string[] upgradeCalls =
        [
            "get_VFXController",
            "PlayCardUpgradeVFX",
            "UpdateCard",
            "UpdateCard",
        ];
        Assert.Equal(upgradeCalls, Calls(finish.Name, "MoveNext").Where(upgradeCalls.Contains));
        Assert.Contains("FitOpponentFrame", Calls("AndroidReplayPlaybackUi", "ShowHeroPortrait"));
        Assert.Contains("AboveBar", Calls("AndroidReplayPlaybackUi", "FitOpponentFrame"));
        Assert.Contains("Kill", Calls("AndroidFullRunDividerPatch", "Postfix"));
        Assert.Contains("CompleteExit", Calls("AndroidFullRunPickerPatch", "Prefix"));
        Assert.Contains("CanAnimate", Calls("AndroidFullRunRevealPatch", "Prefix"));
        Assert.Contains(
            "EnsureCurrentEncounterPortraitAsync",
            Calls("AndroidFullRunEncounterPatch", "Prefix")
        );
        foreach (var type in new[] { "AndroidFullRunRewardPatch", "AndroidFullRunCleanupPatch" })
            Assert.Contains("Enter", Calls(type, "Postfix"));
        string[] guards =
        [
            "get_WasCollected",
            "set_IsPurchasedFromClick",
            "get_WasCollected",
            "get_Rig",
            "ResetRig",
        ];
        Assert.Equal(guards, Calls("AndroidReplayActions", "Restore").Where(guards.Contains));
        var cleanup = Calls("AndroidReplayOpponent", "Cleanup");
        Assert.Equal(
            ["set_ActiveOpponentPortrait", "get_WasCollected", "ClearSocketController"],
            cleanup
                .Where(m =>
                    m
                        is "set_ActiveOpponentPortrait"
                            or "get_WasCollected"
                            or "ClearSocketController"
                )
                .Take(3)
        );
        var visible = Calls("AndroidReplayPlaybackUi", "EnsureOpponentPortraitVisible");
        Assert.Equal(
            ["get_WasCollected", "ShowHeroPortrait"],
            visible.Where(m => m is "get_WasCollected" or "ShowHeroPortrait")
        );
    }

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
        var fullRun = patches
            .Where(p => p.type.Namespace == "BazaarPlusPlus.Android.FullRunReplay")
            .ToArray();
        Assert.Equal(
            [
                "IsObservedBoardSyncActive",
                "IsObservedBoardViewActive",
                "IsStorageOpeningBlocked",
                "OnCardFusedHandler",
                "UnlockPlayerSockets",
            ],
            fullRun.Select(p => (string)p.attribute.ConstructorArguments[1].Value).Order()
        );
        foreach (var patch in fullRun)
        {
            var args = patch.attribute.ConstructorArguments;
            var owner = ((TypeReference)args[0].Value).Resolve();
            var method = Assert.Single(owner.Methods, m => m.Name == (string)args[1].Value);
            if (method.Name == "UnlockPlayerSockets")
            {
                Assert.Equal("Il2CppTheBazaar.CarpetController", owner.FullName);
                Assert.Equal("Il2CppSystem.Threading.Tasks.Task", method.ReturnType.FullName);
                continue;
            }
            Assert.Equal("Il2Cpp.BoardManager", owner.FullName);
            if (method.Name == "OnCardFusedHandler")
            {
                Assert.Equal(
                    "GameSimEventCardFused",
                    Assert.Single(method.Parameters).ParameterType.Name
                );
                Assert.False(method.IsStatic);
                continue;
            }
            Assert.Equal(method.Name != "IsStorageOpeningBlocked", method.IsStatic);
            Assert.Empty(method.Parameters);
            Assert.Equal("System.Boolean", method.ReturnType.FullName);
        }
        Assert.All(
            patches,
            patch =>
            {
                var args = patch.attribute.ConstructorArguments;
                var owner = ((TypeReference)args[0].Value).Resolve();
                var name = (string)args[1].Value;
                var candidates = owner.Methods.Where(method => method.Name == name);
                if (args.Count == 3 && args[2].Type.FullName == "HarmonyLib.MethodType")
                {
                    var getter = args[2]
                        .Type.Resolve()
                        .Fields.Single(field => field.Name == "Getter");
                    Assert.Equal(getter.Constant, args[2].Value);
                    candidates = owner.Methods.Where(method =>
                        method.IsGetter && method.Name == "get_" + name
                    );
                }
                else if (args.Count > 2)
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
                if (patch.type.Name == nameof(AndroidReplaySelectedHeroPatch))
                {
                    Assert.Equal("Il2CppTheBazaar.Data", owner.FullName);
                    Assert.Equal("get_SelectedHero", target.Name);
                    Assert.True(target.IsStatic);
                    Assert.Empty(target.Parameters);
                    Assert.Equal(typeof(EHero).FullName, target.ReturnType.FullName);
                }
                if (!target.IsStatic)
                    CheckReceiver(owner, name);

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

    // Harmony wraps x0 before any managed hook runs, even without __instance. Require a
    // call-site audit for stateless handlers. Only these two card hooks pass it (#1431).
    private static void CheckReceiver(TypeDefinition owner, string name)
    {
        if (owner.FullName == "Il2CppTheBazaar.UI.Tooltips.CardTooltipTypeHandler")
        {
            Assert.Contains(name, new[] { "RenderCardContents", "RenderCardUI" });
            return;
        }

        // These native methods also ignore the receiver despite their owners having fields.
        Assert.NotEqual(("CombatSimHandler", "SetSpeed"), (owner.Name, name));
        Assert.NotEqual(
            ("MobileTooltipPositioningStrategy", "LatePositionAdjust"),
            (owner.Name, name)
        );

        // Interop exposes native instance fields as properties backed by static field pointers.
        Assert.Contains(
            owner.Properties,
            property =>
                property.GetMethod?.IsStatic == false
                && owner.Fields.Any(field => field.Name == "NativeFieldInfoPtr_" + property.Name)
        );
    }

    [Theory]
    [InlineData(ECardType.Item, false, true)]
    [InlineData(ECardType.Skill, false, true)]
    [InlineData(ECardType.EventEncounter, false, true)]
    [InlineData(ECardType.EncounterStep, false, true)]
    [InlineData(ECardType.SocketEffect, false, false)]
    [InlineData(ECardType.SocketEffect, true, false)]
    [InlineData(ECardType.Item, true, false)]
    [InlineData(null, false, false)]
    public void Only_cards_that_render_passives_can_modify_pooled_slots(
        ECardType? type,
        bool legendOnly,
        bool expected
    ) => Assert.Equal(expected, CardTooltipRenderPatch.HasPassiveSlots(legendOnly, type));

    [Fact]
    public void Passive_previews_run_on_the_contents_postfix_before_its_finalizer()
    {
        using var host = ModuleDefinition.ReadModule(PathFor("BppAndroidHostAssembly"));
        var patch = host.GetType("BazaarPlusPlus.Android.Patches.CardTooltipRenderPatch");
        var binding = Assert.Single(
            patch.CustomAttributes,
            a => a.AttributeType.Name == "HarmonyPatch"
        );
        Assert.Equal("RenderCardContents", binding.ConstructorArguments[1].Value);

        var prefix = Hook("HarmonyPrefix");
        var postfix = Hook("HarmonyPostfix");
        var finalizer = Hook("HarmonyFinalizer");
        Assert.Equal(
            new[]
            {
                "AndroidRunSkillImpactTooltip",
                "TouchEnchantPreview`1",
                "AndroidUpgradePreviewValues",
            },
            Owners(prefix, "Prepare")
        );
        string[] steps =
        [
            "HasPassiveSlots",
            "get_passiveEffectObjects",
            "AppendPreviews",
            "TakePending",
            "ApplyToPassive",
            "Fit",
        ];
        Assert.Equal(steps, Calls(postfix).Select(m => m.Name).Where(steps.Contains));
        Assert.DoesNotContain(Calls(postfix), m => m.Name is "Clear" or "Return");
        Assert.Equal(
            new[] { "AndroidRunSkillImpactTooltip", "TouchEnchantPreview`1" },
            Owners(finalizer, "Clear")
        );
        Assert.Equal("AndroidUpgradePreviewValues", Assert.Single(Owners(finalizer, "Return")));
        Assert.Equal(
            new[] { "PackageMerchantSummaryPatch", "EncounterPreviewPatch" },
            Owners(Assert.Single(patch.Methods, m => m.Name == "AppendPreviews"), "Append")
        );

        MethodDefinition Hook(string attribute) =>
            Assert.Single(
                patch.Methods,
                m => m.CustomAttributes.Any(a => a.AttributeType.Name == attribute)
            );

        static IEnumerable<MethodReference> Calls(MethodDefinition method) =>
            method.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>();

        static IEnumerable<string> Owners(MethodDefinition method, string name) =>
            Calls(method).Where(m => m.Name == name).Select(m => m.DeclaringType.Name);
    }

    [Fact]
    public void Host_uses_the_SDK_account_command_and_tooltip_APIs()
    {
        using var host = ModuleDefinition.ReadModule(PathFor("BppAndroidHostAssembly"));
        var calls = host.GetMemberReferences()
            .OfType<MethodReference>()
            .Select(method => (method.DeclaringType.Name, method.Name))
            .ToHashSet();
        Assert.Contains(("AccountSessionCoordinator", "get_AccountId"), calls);
        Assert.Contains(("AccountSessionCoordinator", "get_AccessToken"), calls);
        Assert.Contains(("BppGameAuthSnapshot", "ForSdk"), calls);
        Assert.Contains(("AccountSessionCoordinator", "get_RankStanding"), calls);
        Assert.Contains(("AccountSessionCoordinator", "get_RatingRanking"), calls);
        Assert.Contains(("AccountSessionCoordinator", "get__sdk"), calls);
        Assert.Contains(("BazaarSdk", "GetHeroRanking"), calls);
        Assert.Contains(("BazaarSdk", "ListRankings"), calls);
        Assert.Contains(("InitializeRunCommand", "get_TournamentSessionId"), calls);
        Assert.Contains(("TournamentSpectatorService", "get_IsSpectating"), calls);
        Assert.Contains(("CardTooltipController", "get_passiveEffectObjects"), calls);
        Assert.Contains(("BankToyController", "RefreshFromRun"), calls);
        Assert.Contains(("LoginState", "get_Busy"), calls);
    }

    [Fact]
    public void Dev_login_recognizes_the_signed_out_states_present_in_the_snapshot()
    {
        using var game = ModuleDefinition.ReadModule(
            Path.Combine(PathFor("BppInteropPath"), "Il2CppTheBazaarRuntime.dll")
        );
        Assert.NotNull(game.GetType("Il2CppManagers.Login.LandingState"));
        Assert.NotNull(game.GetType("Il2CppManagers.Login.AccountOptionsState"));
        Assert.True(DevLoginOutcome.IsLoginLanding("Landing"));
        Assert.True(DevLoginOutcome.IsLoginLanding("LoginOptions"));
        Assert.False(DevLoginOutcome.IsLoginLanding("MobileLanding"));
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

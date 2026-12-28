#nullable enable

using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatReplay.Bootstrap;
using BazaarPlusPlus.Game.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Game.LegendaryPosition;
using BazaarPlusPlus.Game.Lobby;
using BazaarPlusPlus.Game.NameOverride;
using BazaarPlusPlus.Patches.Combat;
using HarmonyLib;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed partial class CombatReplayStagingCompatibilityTests
{
    static CombatReplayStagingCompatibilityTests()
    {
        var managed = typeof(CombatReplayStagingCompatibilityTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Fact]
    public async Task Lobby_replay_loads_board_ui_even_when_native_init_would_swallow_a_null_reference()
    {
        object? sharedVariables = null;
        var initialized = false;
        var boardUiLoaded = false;

        Task BootstrapManagersAsync(EHero? hero)
        {
            Assert.Equal(EHero.Pygmalien, hero);
            try
            {
                _ = sharedVariables!.GetType();
                boardUiLoaded = true;
            }
            catch (NullReferenceException)
            {
                // GameServiceManager.Init logs the error but still signals readiness.
            }
            finally
            {
                initialized = true;
            }
            return Task.CompletedTask;
        }

        await ReplayBootstrap.InitializeManagersAndHandlersAsync(
            () => sharedVariables = new object(),
            BootstrapManagersAsync,
            EHero.Pygmalien
        );

        Assert.True(initialized);
        Assert.True(boardUiLoaded);
    }

    [Fact]
    public void Replay_installs_app_state_before_bootstrapping_and_before_native_board_init()
    {
        AssertAsyncOrder(
            typeof(ReplayBootstrap),
            "EnsureBootstrapReadyAsync",
            "ReplayBootstrap.IsBootstrapReady",
            "ReplayPlayerHeroOverride.RefreshWarmBoardAsync",
            "Data.ResetRunData",
            "AppStateHandlerInstaller.EnsureAppStateHandlersInitialized",
            "BootstrapManagerInitializer.BootstrapManagersAsync",
            "ReplayBootstrap.InitializeManagersAndHandlersAsync",
            "ReplayBootstrap.IsBootstrapReady"
        );
        AssertAsyncOrder(
            typeof(BootstrapManagerInitializer),
            "BootstrapManagersAsync",
            "Run.get_Player",
            "Player.set_Hero",
            "BoardBuilder.SetUpBoard",
            "AppStateHandlerInstaller.EnsureAppStateHandlersInitialized",
            "GameServiceManager.Init"
        );

        var runtime = Assembly.Load("TheBazaarRuntime");
        AssertAsyncOrder(
            runtime.GetType("GameServiceManager", true)!,
            "Init",
            "AppState.get_SharedVariablesSo",
            "SharedVariablesSO.GetActiveUIConfig"
        );
    }

    [Fact]
    public void Pvp_reapplies_combat_mode_after_push_before_binding_the_opponent()
    {
        var inject = AccessTools.DeclaredMethod(typeof(ReplayBootstrap), "InjectSavedReplayAsync");
        var machine = inject.GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType;
        var body = Instructions(AccessTools.DeclaredMethod(machine, "MoveNext"));
        int Call(string name) => body.FindIndex(i => i.operand is MethodInfo m && m.Name == name);

        var push = Call("TryPushState");
        var frame = Call("SetPortraitFrame");
        Assert.True(push >= 0 && push < frame && frame < Call("EnsureOpponentPortraitVisible"));
        Assert.Equal(OpCodes.Ldc_I4_1, body[frame - 2].opcode);
        Assert.Equal(OpCodes.Ldc_I4_1, body[frame - 1].opcode);
    }

    [Fact]
    public void Shared_variables_are_resolved_from_app_state_then_game_instance_then_resources()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var instance = runtime.GetType("TheBazaar.GameInstance", true)!;
        var field = AccessTools.Field(instance, "_sharedVariablesSo");
        Assert.Equal(runtime.GetType("TheBazaar.SharedVariablesSO", true), field.FieldType);

        var installer = typeof(AppStateHandlerInstaller)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Single(m =>
                m.Name == "EnsureAppStateHandlersInitialized" && m.GetParameters().Length == 1
            );
        Assert.Equal(
            ["AppState", "GameInstance", "Resources"],
            Members(installer)
                .Where(m => m.Name is "_sharedVariablesSo" or "FindObjectsOfTypeAll")
                .Select(m => m.DeclaringType!.Name)
        );
    }

    [Fact]
    public void Paused_account_hero_cannot_short_circuit_replay_selection()
    {
        var scope = typeof(ReplayPlayerHeroOverride);
        var apply = scope.GetMethod("Apply")!;
        Assert.DoesNotContain(Members(apply), member => member.Name == "get_SelectedHero");

        AssertOrder(apply, "Restore", "get_Hero", "_originalRunHero", "OverrideSelection");
        var prepare = typeof(DesktopSavedReplayStart).GetMethod("Prepare")!;
        AssertOrder(prepare, "Apply", "ResetRunData");
        Assert.DoesNotContain(Members(prepare), m => m.Name == "set_Hero");
        AssertOrder(scope.GetMethod("ResetRunData")!, "ResetRunData", "ApplyRunHero");
        AssertOrder(
            scope.GetMethod("RefreshWarmBoardAsync")!,
            "ApplyRunHero",
            "RefreshPlayerPortraitAsync"
        );
        AssertOrder(AccessTools.DeclaredMethod(scope, "ApplyRunHero"), "set_Hero");
        AssertOrder(scope.GetMethod("Restore")!, "set_Hero", "RefreshPlayerPortraitAsync");
        AssertAsyncOrder(
            typeof(DesktopSavedReplayStart),
            "BootstrapAsync",
            "ReplayBootstrap.EnsureBootstrapReadyAsync",
            "ReplayPlayerHeroOverride.MarkWarmBoard"
        );

        static void AssertOrder(MethodInfo method, params string[] expected)
        {
            Assert.Equal(expected, Members(method).Select(m => m.Name).Where(expected.Contains));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Common")]
    [InlineData("UnknownHero")]
    [InlineData("999")]
    public void Invalid_replay_hero_is_ignored(string? id) =>
        Assert.False(ReplayIdentity.TryParseHero(id, EHero.Common, out _));

    [Fact]
    public void Legacy_replay_uses_run_config_only_without_a_menu_field()
    {
        Selections.RunConfig = new(EHero.Vanessa);
        var restore = ReplayPlayerHeroOverride.OverrideSelection(
            typeof(object),
            typeof(Selections),
            EHero.Pygmalien
        );
        Assert.Equal(EHero.Pygmalien, Selections.RunConfig.Hero);
        restore?.Invoke();
        Assert.Equal(EHero.Vanessa, Selections.RunConfig.Hero);
    }

    [Theory]
    [InlineData("Pygmalien", EHero.Vanessa, EHero.Pygmalien)]
    [InlineData("Pygmalien", EHero.Pygmalien, EHero.Vanessa)]
    [InlineData("TheDragons", EHero.Pygmalien, EHero.Vanessa)]
    public void Modern_replay_only_overrides_menu(string id, EHero menu, EHero config)
    {
        Assert.True(ReplayIdentity.TryParseHero(id, EHero.Common, out var hero));
        Selections.MenuSelection = new(menu);
        Selections.RunConfig = new(config);
        var restore = ReplayPlayerHeroOverride.OverrideSelection(
            typeof(Selections),
            typeof(Selections),
            hero
        );
        Assert.Equal(hero, Selections.MenuSelection.Hero);
        Assert.Equal(config, Selections.RunConfig.Hero);
        restore?.Invoke();
        Assert.Equal(menu, Selections.MenuSelection.Hero);
        Assert.Equal(config, Selections.RunConfig.Hero);
        Assert.False(Selections.MenuSelection.Notified);
        Assert.False(Selections.RunConfig.Notified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Replay_preserves_a_later_hero_choice(bool modern)
    {
        var selection = new Selection(EHero.Vanessa);
        Selections.MenuSelection = Selections.RunConfig = selection;
        var restore = ReplayPlayerHeroOverride.OverrideSelection(
            modern ? typeof(Selections) : typeof(object),
            typeof(Selections),
            EHero.Pygmalien
        );
        Assert.Equal(EHero.Pygmalien, selection.Hero);
        selection.SetHero(EHero.Karnok, false);
        restore?.Invoke();
        Assert.Equal(EHero.Karnok, selection.Hero);
    }

    private static class Selections
    {
        internal static Selection MenuSelection = null!;
        public static Selection RunConfig = null!;
    }

    private sealed class Selection(EHero hero)
    {
        public EHero Hero { get; private set; } = hero;
        public bool Notified { get; private set; }

        public void SetHero(EHero value, bool notify)
        {
            Hero = value;
            Notified |= notify;
        }

        public void SetSelectedHero(EHero value) => SetHero(value, true);
    }

    private static void AssertAsyncOrder(Type type, string name, params string[] expected)
    {
        var method = AccessTools.DeclaredMethod(type, name);
        var stateMachine = method
            .GetCustomAttribute<AsyncStateMachineAttribute>()!
            .StateMachineType;
        var calls = Members(AccessTools.DeclaredMethod(stateMachine, "MoveNext"))
            .OfType<MethodInfo>()
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}");
        if (name == "BootstrapManagersAsync")
            Assert.DoesNotContain("Data.ResetRunData", calls);
        Assert.Equal(expected, calls.Where(expected.Contains));
    }

    [Fact]
    public void Replay_applies_spawn_or_legacy_collectibles()
    {
        var controller = typeof(OpponentPortraitController);
        var ensure = controller.GetMethod("EnsureOpponentIdentity")!;
        var instructions = Instructions(ensure);
        Assert.Contains(instructions, i => Equals(i.operand, "ApplySimPvpOpponent"));
        Assert.Equal(
            [
                "set_SimPvpOpponent",
                "UpdateOpponentCollectibles",
                "UnregisterOpponentCollectibles",
                "set_SimPvpOpponent",
            ],
            Members(ensure)
                .Select(m => m.Name)
                .Where(n =>
                    n
                        is "set_SimPvpOpponent"
                            or "UpdateOpponentCollectibles"
                            or "UnregisterOpponentCollectibles"
                )
        );
    }

    [Fact]
    public void Only_an_owned_opponent_is_cleared_and_ownership_is_consumed_before_cleanup()
    {
        var controller = typeof(OpponentPortraitController);
        var ownership = AccessTools.Field(controller, "_ownsOpponentIdentity");
        var setup = Instructions(controller.GetMethod("EnsureOpponentIdentity")!);
        var claim = setup.IndexOf(setup.Single(i => i.StoresField(ownership)));
        var spawn = setup.FindIndex(i =>
            i.operand is MemberInfo { Name: "get_PvpOpponent" or "PvpOpponent" }
        );
        var participants = setup.FindIndex(i =>
            i.operand is MethodInfo { Name: "get_Participants" }
        );
        // A spawn opponent bypasses missing participants and still claims ownership.
        Assert.True(spawn >= 0 && spawn < participants && participants < claim);
        Assert.Contains(
            setup.Skip(spawn + 1).Take(participants - spawn - 1),
            i =>
                (i.opcode == OpCodes.Brtrue || i.opcode == OpCodes.Brtrue_S)
                && i.operand is Label target
                && setup
                    .Skip(participants + 1)
                    .Take(claim - participants)
                    .Any(next => next.labels.Contains(target))
        );
        Assert.True(claim < setup.FindIndex(i => Equals(i.operand, "ApplySimPvpOpponent")));
        Assert.Equal(OpCodes.Ldc_I4_1, setup[claim - 1].opcode);

        var cleanup = Instructions(controller.GetMethod("Cleanup")!);
        var read = cleanup.IndexOf(cleanup.Single(i => i.LoadsField(ownership)));
        var reset = cleanup.IndexOf(cleanup.Single(i => i.StoresField(ownership)));
        var clear = cleanup.IndexOf(
            cleanup.Single(i => i.operand is MethodInfo { Name: "set_SimPvpOpponent" })
        );
        var unregister = cleanup.IndexOf(
            cleanup.Single(i => i.operand is MethodInfo { Name: "UnregisterOpponentCollectibles" })
        );
        var portrait = cleanup.FindIndex(i =>
            i.LoadsField(AccessTools.Field(controller, "_portrait"))
        );
        Assert.True(portrait > unregister);
        Assert.True(read >= 0 && read < reset && reset < clear && clear < unregister);
        Assert.Equal(OpCodes.Ldc_I4_0, cleanup[reset - 1].opcode);
        Assert.Contains(
            cleanup.Skip(read + 1).Take(reset - read - 1),
            i =>
                (i.opcode == OpCodes.Brfalse || i.opcode == OpCodes.Brfalse_S)
                && i.operand is Label target
                && cleanup
                    .Skip(unregister + 1)
                    .Take(portrait - unregister)
                    .Any(next => next.labels.Contains(target))
        );
    }

    [Fact]
    public void Only_the_active_replay_can_restore_the_selected_hero()
    {
        var owner = new ReplayPlayerHeroOverride();
        var other = new ReplayPlayerHeroOverride();
        var result = EHero.Vanessa;
        try
        {
            owner.Apply("Common");
            Assert.True(CombatReplaySelectedHeroPatch.Prefix(ref result));
            owner.Apply("Karnok");
            Assert.Throws<InvalidOperationException>(() => other.Apply("Pygmalien"));
            other.Restore();
            Assert.False(CombatReplaySelectedHeroPatch.Prefix(ref result));
            Assert.Equal(EHero.Karnok, result);
        }
        finally
        {
            owner.Restore();
        }
        Assert.True(CombatReplaySelectedHeroPatch.Prefix(ref result));
    }

    [Theory]
    [InlineData("ReadEndOfRunRankData")]
    [InlineData("ResolveMainMenuHero")]
    public void Rank_checks_run_hero_before_falling_back_to_selection(string name)
    {
        var method = typeof(DesktopRankDisplayService).GetMethod(
            name,
            BindingFlags.NonPublic | BindingFlags.Static
        )!;
        var body = Instructions(method);
        var hero = body.FindIndex(i => i.operand is MemberInfo { Name: "get_Hero" });
        var selection = body.FindIndex(i => i.operand is MemberInfo { Name: "get_SelectedHero" });
        Assert.True(hero >= 0 && selection > hero);
        Assert.Contains(
            body.Skip(hero + 1).Take(selection - hero - 1),
            i => i.opcode.FlowControl == FlowControl.Cond_Branch
        );
    }

    [Fact]
    public void Name_refresh_checks_opponent_and_displayed_name_before_writing()
    {
        var refresh = typeof(NameOverrideUiRefresh).GetMethod(
            "TryRefreshVisibleHeroBanners",
            BindingFlags.NonPublic | BindingFlags.Static
        )!;
        Assert.Equal(
            ["IsOpponentBanner", "ShouldRefreshBanner", "SetHeroName"],
            Members(refresh)
                .Select(m => m.Name)
                .Where(n => n is "IsOpponentBanner" or "ShouldRefreshBanner" or "SetHeroName")
        );
    }

    [Fact]
    public void Classic_tiles_use_unlock_for_alpha_and_ownership_for_random_pool()
    {
        var type = typeof(ClassicHeroSelectionController);
        var update = type.GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Equal(
            ["OwnsHero", "HasUnlockedHero", "SetAlpha", "IsHeroInRandomPool"],
            Members(update)
                .Select(m => m.Name)
                .Where(n =>
                    n is "OwnsHero" or "HasUnlockedHero" or "SetAlpha" or "IsHeroInRandomPool"
                )
        );
        Assert.Contains(
            Members(
                type.GetMethod("IsRandomCandidate", BindingFlags.Static | BindingFlags.NonPublic)!
            ),
            m => m.Name == "OwnsHero"
        );
    }

    private static IEnumerable<MemberInfo> Members(MethodInfo method) =>
        Instructions(method).Select(i => i.operand).OfType<MemberInfo>();

    private static List<CodeInstruction> Instructions(MethodInfo method)
    {
        var generator = new DynamicMethod(
            "ReadReplayBootstrap",
            typeof(void),
            Type.EmptyTypes
        ).GetILGenerator();
        return PatchProcessor.GetOriginalInstructions(method, generator);
    }

    [Fact]
    public void SpawnCombatCards_target_resolution_supports_online_and_staging_shapes()
    {
        var onlineTarget = CombatReplayBoardSpawnReadinessPatch.ResolveTargetMethod(
            typeof(OnlineReplayStateShape)
        );
        Assert.NotNull(onlineTarget);
        Assert.Equal("SpawnCombatCards", onlineTarget!.Name);
        Assert.Empty(onlineTarget.GetParameters());

        var stagingTarget = CombatReplayBoardSpawnReadinessPatch.ResolveTargetMethod(
            typeof(StagingReplayStateShape)
        );
        Assert.NotNull(stagingTarget);
        Assert.Equal("SpawnCombatCards", stagingTarget!.Name);
        var stagingParam = Assert.Single(stagingTarget.GetParameters());
        Assert.Equal(typeof(bool), stagingParam.ParameterType);
    }

    [Fact]
    public void SpawnCombatCards_patch_binds_cleanly_to_loaded_ReplayState()
    {
        var target = CombatReplayBoardSpawnReadinessPatch.TargetMethod();
        Assert.NotNull(target);
        Assert.Equal("SpawnCombatCards", target!.Name);

        var methodInfo = Assert.IsAssignableFrom<MethodInfo>(target);
        Assert.Equal(typeof(Task), methodInfo.ReturnType);

        var parameters = target.GetParameters();
        Assert.True(
            parameters.Length == 0
                || (parameters.Length == 1 && parameters[0].ParameterType == typeof(bool))
        );

        var patchType = typeof(CombatReplayBoardSpawnReadinessPatch);
        Assert.NotNull(patchType.GetCustomAttribute<HarmonyPatch>());
        var targetMethodAttr = patchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyTargetMethod>() != null);
        Assert.Equal(
            nameof(CombatReplayBoardSpawnReadinessPatch.TargetMethod),
            targetMethodAttr.Name
        );

        var postfix = patchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyPostfix>() != null);
        var resultParam = Assert.Single(postfix.GetParameters());
        Assert.Equal("__result", resultParam.Name);
        Assert.Equal(typeof(Task).MakeByRefType(), resultParam.ParameterType);
    }

    [Fact]
    public void BankToy_refresh_invokes_UpdateUI_on_online_and_RefreshFromRun_on_staging()
    {
        var onlineBank = new OnlineBankToyShape();
        Assert.True(PlayerAttributeRepairer.RefreshBankToyUi(onlineBank, new FakeRun()));
        Assert.Equal(1, onlineBank.UpdateUiCalls);

        var stagingBank = new StagingBankToyShape();
        var run = new FakeRun();
        Assert.True(PlayerAttributeRepairer.RefreshBankToyUi(stagingBank, run));
        Assert.Equal(1, stagingBank.RefreshCalls);
        Assert.Same(run, stagingBank.LastRun);

        Assert.True(PlayerAttributeRepairer.RefreshBankToyUi(stagingBank, null));
        Assert.Equal(2, stagingBank.RefreshCalls);
        Assert.Null(stagingBank.LastRun);

        Assert.False(PlayerAttributeRepairer.RefreshBankToyUi(new UnsupportedBankToyShape(), run));
        Assert.False(PlayerAttributeRepairer.RefreshBankToyUi(null, run));
    }

    [Fact]
    public void BankToy_refresh_resolves_real_loaded_BankToyController_method()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var client = Assembly.Load("BazaarGameClient");
        var bankType = runtime.GetType("TheBazaar.BankToyController", throwOnError: true)!;
        var runType = client.GetType("BazaarGameClient.Domain.Models.Run", throwOnError: true)!;

        var resolved = PlayerAttributeRepairer.ResolveBankToyRefreshMethod(bankType, runType);
        Assert.NotNull(resolved);

        var hasRefreshFromRun =
            bankType.GetMethod(
                "RefreshFromRun",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            ) != null;
        if (hasRefreshFromRun)
        {
            Assert.Equal("RefreshFromRun", resolved!.Name);
            var param = Assert.Single(resolved.GetParameters());
            Assert.Equal(runType, param.ParameterType);
        }
        else
        {
            Assert.Equal("UpdateUI", resolved!.Name);
            Assert.Empty(resolved.GetParameters());
        }
    }

    [Fact]
    public void UpdateMaxHealth_invokes_three_param_online_and_four_param_staging_signatures()
    {
        var onlineBar = new OnlineHealthBarShape();
        Assert.True(PlayerAttributeRepairer.InvokeUpdateMaxHealth(onlineBar, 750u));
        Assert.Equal((750u, 750u, false), onlineBar.LastCall);

        var stagingBar = new StagingHealthBarShape();
        Assert.True(PlayerAttributeRepairer.InvokeUpdateMaxHealth(stagingBar, 1200u));
        Assert.Equal((1200u, 1200u, false, false), stagingBar.LastCall);

        var dualBar = new DualHealthBarShape();
        Assert.True(PlayerAttributeRepairer.InvokeUpdateMaxHealth(dualBar, 900u));
        Assert.Equal((900u, 900u, false, false), dualBar.FourParamCall);
        Assert.Null(dualBar.ThreeParamCall);

        Assert.False(
            PlayerAttributeRepairer.InvokeUpdateMaxHealth(new UnsupportedHealthBarShape(), 500u)
        );
        Assert.False(PlayerAttributeRepairer.InvokeUpdateMaxHealth(null, 500u));
    }

    [Fact]
    public void UpdateMaxHealth_resolves_real_loaded_HealthBarController_method()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var healthBarType = runtime.GetType("TheBazaar.HealthBarController", throwOnError: true)!;

        var resolved = PlayerAttributeRepairer.ResolveUpdateMaxHealthMethod(healthBarType);
        Assert.NotNull(resolved);
        Assert.Equal("UpdateMaxHealth", resolved!.Name);

        var parameters = resolved.GetParameters();
        Assert.True(parameters.Length is 3 or 4);
        Assert.Equal(typeof(uint), parameters[0].ParameterType);
        Assert.Equal(typeof(uint), parameters[1].ParameterType);
        Assert.Equal(typeof(bool), parameters[2].ParameterType);
        if (parameters.Length == 4)
            Assert.Equal(typeof(bool), parameters[3].ParameterType);
    }

    private sealed class OnlineReplayStateShape
    {
        private Task SpawnCombatCards() => Task.CompletedTask;

        private Task SpawnCombatCards(int combatantId, bool activateAtSpawn) => Task.CompletedTask;
    }

    private sealed class StagingReplayStateShape
    {
        private Task SpawnCombatCards(bool immediately = false) => Task.CompletedTask;

        private Task SpawnCombatCards(int combatantId, bool immediately) => Task.CompletedTask;
    }

    private sealed class FakeRun;

    private sealed class OnlineBankToyShape
    {
        internal int UpdateUiCalls { get; private set; }

        private void UpdateUI() => UpdateUiCalls++;
    }

    private sealed class StagingBankToyShape
    {
        internal int RefreshCalls { get; private set; }
        internal FakeRun? LastRun { get; private set; }

        private void RefreshFromRun(FakeRun? run)
        {
            RefreshCalls++;
            LastRun = run;
        }
    }

    private sealed class UnsupportedBankToyShape;

    private sealed class OnlineHealthBarShape
    {
        internal (uint Previous, uint New, bool ShowNumber)? LastCall { get; private set; }

        internal void UpdateMaxHealth(uint previousMax, uint newMax, bool showNumber = true) =>
            LastCall = (previousMax, newMax, showNumber);
    }

    private sealed class StagingHealthBarShape
    {
        internal (uint Previous, uint New, bool ShowNumber, bool IsFullHealthGain)? LastCall
        {
            get;
            private set;
        }

        internal void UpdateMaxHealth(
            uint previousMax,
            uint newMax,
            bool showNumber = true,
            bool isFullHealthGain = false
        ) => LastCall = (previousMax, newMax, showNumber, isFullHealthGain);
    }

    private sealed class DualHealthBarShape
    {
        internal (uint Previous, uint New, bool ShowNumber)? ThreeParamCall { get; private set; }
        internal (uint Previous, uint New, bool ShowNumber, bool IsFullHealthGain)? FourParamCall
        {
            get;
            private set;
        }

        internal void UpdateMaxHealth(uint previousMax, uint newMax, bool showNumber = true) =>
            ThreeParamCall = (previousMax, newMax, showNumber);

        internal void UpdateMaxHealth(
            uint previousMax,
            uint newMax,
            bool showNumber = true,
            bool isFullHealthGain = false
        ) => FourParamCall = (previousMax, newMax, showNumber, isFullHealthGain);
    }

    private sealed class UnsupportedHealthBarShape;
}

using System.Runtime.CompilerServices;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Core;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Patches.Combat;
using HarmonyLib;
using TheBazaar;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed partial class CombatReplayStagingCompatibilityTests
{
    [Fact]
    public void LateBoardLoadsKeepCombatFramesOnlyDuringManagedPvp()
    {
        var state = AccessTools.Property(typeof(AppState), "CurrentState");
        var previous = AppState.CurrentState;
        var opponent = AccessTools.Property(typeof(Data), "SimPvpOpponent");
        var identity = Data.SimPvpOpponent;
        var replay = (ReplayState)RuntimeHelpers.GetUninitializedObject(typeof(ReplayState));
        Assert.False(replay.IsCombatState());

        static bool Apply(bool combat)
        {
            CombatReplayBoardFramePatch.Prefix(ref combat);
            return combat;
        }

        try
        {
            state.SetValue(null, replay);
            opponent.SetValue(null, RuntimeHelpers.GetUninitializedObject(opponent.PropertyType));
            Assert.False(Apply(false));
            using (FullRunReplayGuard.Begin("late-board"))
            {
                Assert.True(Apply(true));
                Assert.True(Apply(replay.IsCombatState()));
                Assert.True(Apply(false));
                Data.SimPvpOpponent = null;
                Assert.False(Apply(false));
                opponent.SetValue(
                    null,
                    RuntimeHelpers.GetUninitializedObject(opponent.PropertyType)
                );
                state.SetValue(null, RuntimeHelpers.GetUninitializedObject(typeof(ChoiceState)));
                Assert.False(Apply(false));
            }
        }
        finally
        {
            state.SetValue(null, previous);
            Data.SimPvpOpponent = identity;
        }
    }

    [Fact]
    public void BothBoardLoadersWriteAfterRegistrationAndMaterialLoading()
    {
        foreach (var type in new[] { "CollectableObjectLoader", "BoardTransitionController" })
            AssertAsyncOrder(
                typeof(ReplayState).Assembly.GetType("TheBazaar." + type, true)!,
                "LoadBoardAsync",
                "HeroBoardController.Init",
                "DataExtensions.IsCombatState",
                "HeroBoardController.SetToCombat",
                "HeroBoardController.RefreshPropManager"
            );
        var enable = AccessTools.DeclaredMethod(typeof(CombatReplayBoardEnablePatch), "Postfix");
        Assert.Equal(["get_InPvpReplay", "SetToCombat"], Members(enable).Select(m => m.Name));
    }

    [Fact]
    public void ReplayGuardsSkipEmptyRevealBeforeAnimatorMutationAndLeaveLivePlayAlone()
    {
        Task result = Task.Delay(1);
        Assert.True(FullRunRevealPatch.Prefix([], false, ref result));
        Assert.True(FullRunPickerPatch.Prefix(null!));
        using var guard = FullRunReplayGuard.Begin("empty-reveal");
        Assert.True(FullRunRevealPatch.Prefix([], true, ref result));
        Assert.False(FullRunRevealPatch.Prefix([], false, ref result));
        Assert.True(result.IsCompletedSuccessfully);
        var finish = Members(AccessTools.DeclaredMethod(typeof(FullRunDividerPatch), "Postfix"));
        Assert.Contains(finish, m => m.Name == "Kill" && m.DeclaringType?.Name == "DOTween");
    }

    [Fact]
    public void PedestalUsesTheNativeDropBeforeConsumingTheUpgradeAndRestoringMovement()
    {
        AssertAsyncOrder(
            typeof(DesktopReplayActions),
            "PlayPedestalAsync",
            "CardController.ShowCard",
            "PedestalState.HandleCardUpgradedEvent",
            "PedestalState.HandleCardEnchantmentEvent",
            "BootstrapManagerInitializer.WaitUntilAsync",
            "CardController.EnableMovement"
        );
        var fit = Members(AccessTools.DeclaredMethod(typeof(HealthBarBinder), "FitOpponentFrame"));
        Assert.Contains(fit, m => m.Name == "AboveBar");
        Assert.Contains(fit, m => m.Name == "ScreenToWorldPoint");
    }

    [Fact]
    public void RewindAppliesFusionTierAndEnchantmentAndDisposesTheSelection()
    {
        var fusion = new GameSimEventCardFused(
            "selected",
            "result",
            ETier.Gold,
            EEnchantmentType.Fiery
        );
        var id = new InstanceId(fusion.FusedInstanceId);
        var item = new ItemCard { InstanceId = id };
        Data.Entities.Add(id, item);
        try
        {
            var host = typeof(DesktopFullRunReplayHost);
            AccessTools.DeclaredMethod(host, "FoldEvent").Invoke(null, [fusion]);
            Assert.Equal(fusion.NewTier, item.Tier);
            Assert.Equal(fusion.EnchantmentType, item.Enchantment);
            var next = fusion with { NewTier = ETier.Diamond, EnchantmentType = null };
            AccessTools.DeclaredMethod(host, "FoldEvent").Invoke(null, [next]);
            Assert.Equal(ETier.Diamond, item.Tier);
            Assert.Equal(EEnchantmentType.Fiery, item.Enchantment);
            var calls = Members(AccessTools.DeclaredMethod(host, "Fold")).Select(m => m.Name);
            Assert.Equal(
                ["get_SelectedInstanceId", "ProcessCardDisposedEvents"],
                calls.Where(name => name is "get_SelectedInstanceId" or "ProcessCardDisposedEvents")
            );
        }
        finally
        {
            Data.Entities.Remove(id);
        }
    }

    [Fact]
    public void OnlyManagedReplaysSkipTheLoadingFadeAndNativeMusicEvenWithNoBank()
    {
        var wait = AccessTools.DeclaredMethod(
            typeof(TheBazaar.SequenceFramework.VisualSequences.TransitionInComponent),
            "WaitForLoadingScreenFade"
        );
        Assert.Equal(typeof(Task), wait.ReturnType);
        Assert.Empty(wait.GetParameters());
        var pending = new TaskCompletionSource<bool>().Task;
        Task fade = pending;
        Assert.True(ReplayLoadingScreenFadePatch.Prefix(ref fade));
        Assert.Same(pending, fade);
        Assert.True(ReplayCombatMusicPatch.Prefix());
        using (FullRunReplayGuard.Begin("cold"))
        {
            Assert.False(ReplayLoadingScreenFadePatch.Prefix(ref fade));
            Assert.True(fade.IsCompletedSuccessfully);
            Assert.False(ReplayCombatMusicPatch.Prefix());
        }
        Assert.True(ReplayCombatMusicPatch.Prefix());
        Assert.True(ReplayLoadingScreenFadePatch.Prefix(ref fade));
    }

    [Fact]
    public void MissingOpponentLoadoutNeverReachesNativePvpMusic()
    {
        Assert.Null(Data.SimPvpOpponent);
        new ReplayMusic().StartCombat(true);
        var calls = Members(AccessTools.DeclaredMethod(typeof(ReplayMusic), "StartCombat"))
            .Select(m => m.Name);
        Assert.Equal(
            ["get_SimPvpOpponent", "StartCombatMusic"],
            calls.Where(m => m is "get_SimPvpOpponent" or "StartCombatMusic")
        );
    }

    [Fact]
    public void UpgradeRemembersDuplicateAtNewTierBeforeShopDisposal()
    {
        var run = AccessTools.Property(typeof(Data), "Run");
        var previous = run.GetValue(null);
        var player = new BazaarGameClient.Domain.Models.Player();
        var id = new InstanceId("owned");
        var duplicate = new InstanceId("shop");
        var card = new ItemCard
        {
            InstanceId = id,
            Tier = ETier.Silver,
            Owner = player,
            TemplateId = Guid.NewGuid(),
        };
        var action = new DesktopReplayActions();
        var observe = AccessTools.DeclaredMethod(typeof(DesktopReplayActions), "ObserveUpgrade");
        try
        {
            run.SetValue(null, new BazaarGameClient.Domain.Models.Run { Player = player });
            Data.Entities.Add(id, card);
            Data.Entities.Add(
                duplicate,
                new ItemCard
                {
                    InstanceId = duplicate,
                    Tier = ETier.Gold,
                    TemplateId = card.TemplateId,
                }
            );
            Assert.False(TheBazaar.CardExtensions.CanFuse(card));
            card.Tier = ETier.Gold;
            var upgrade = new GameSimEventCardUpgraded("owned", ETier.Gold);
            observe.Invoke(action, [upgrade]);
            Data.Entities.Remove(duplicate);
            Assert.False(TheBazaar.CardExtensions.CanFuse(card));
            observe.Invoke(action, [upgrade]);
            Assert.Equal(
                ["owned"],
                Assert.IsType<List<string>>(
                    AccessTools
                        .Field(typeof(DesktopReplayActions), "_skippedUpgrades")
                        .GetValue(action)
                )
            );
            AssertAsyncOrder(
                typeof(DesktopReplayActions),
                "FinishAsync",
                "CardController.get_VFXController",
                "ItemController.UpdateCard",
                "SkillController.UpdateCard"
            );
        }
        finally
        {
            Data.Entities.Remove(id);
            Data.Entities.Remove(duplicate);
            run.SetValue(null, previous);
        }
    }

    [Fact]
    public void RestoreChecksForMissingRigBeforeResettingSoldCard()
    {
        var calls = Members(AccessTools.DeclaredMethod(typeof(DesktopReplayActions), "Restore"))
            .Select(m => m.Name);
        Assert.Equal(["get_Rig", "ResetRig"], calls.Where(m => m is "get_Rig" or "ResetRig"));
    }

    [Fact]
    public void ReplayHeroTakesPrecedenceOverPausedCurrentRunAndRestoresTheGetter()
    {
        var owner = new ReplayPlayerHeroOverride();
        var paused = EHero.Vanessa;
        var currentRunReads = 0;
        EHero Selected()
        {
            var result = EHero.Common;
            if (CombatReplaySelectedHeroPatch.Prefix(ref result))
            {
                currentRunReads++;
                result = paused;
            }
            return result;
        }
        try
        {
            owner.Apply("Jules");
            Assert.Equal(EHero.Jules, Selected());
            Assert.Equal(0, currentRunReads);
        }
        finally
        {
            owner.Restore();
        }
        Assert.Equal(paused, Selected());
    }

    [Fact]
    public void OpponentSetupAndEveryVisibilityRefreshRestoreTheFaceUpAnimator()
    {
        AssertAsyncOrder(
            typeof(OpponentPortraitController),
            "EnsureTemporaryOpponentPortraitAsync",
            "HealthBarBinder.ShowHeroPortrait",
            "CardController.LockToSocket",
            "CardController.AssignSocketController",
            "EncounterController.SetupHero",
            "Transform.SetLocalPositionAndRotation",
            "Transform.set_localScale",
            "HealthBarBinder.ShowHeroPortrait"
        );
        var calls = Members(AccessTools.DeclaredMethod(typeof(HealthBarBinder), "ShowHeroPortrait"))
            .Select(m => m.Name);
        Assert.Equal(
            ["GetAnchor", "SetParent", "SetActive", "ShowCard", "CardFaceUpParam", "SetParamSafe"],
            calls.Where(m =>
                m
                    is "GetAnchor"
                        or "SetParent"
                        or "SetActive"
                        or "ShowCard"
                        or "CardFaceUpParam"
                        or "SetParamSafe"
            )
        );
    }

    [Fact]
    public void ColdBoardWaitsForRevealBeforeInstantUnlockAndCompletesSynchronousUnlocks()
    {
        AssertAsyncOrder(
            typeof(DesktopFullRunReplayHost),
            "ReconcileAsync",
            "FullRunReplayBoard.WaitForOpeningAsync",
            "DesktopFullRunReplayHost.ReconcilePresentationAfterStateSyncAsync"
        );
        var calls = Members(AccessTools.DeclaredMethod(typeof(FullRunCarpetPatch), "Postfix"))
            .Select(m => m.Name);
        Assert.Equal(
            ["get_IsCompleted", "_isUnrolling", "playerCarpet", "CarpetUnrolled"],
            calls.Where(m =>
                m is "get_IsCompleted" or "_isUnrolling" or "playerCarpet" or "CarpetUnrolled"
            )
        );
    }
}

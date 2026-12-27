using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Core;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Infra.Messages.GameSimEvents;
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

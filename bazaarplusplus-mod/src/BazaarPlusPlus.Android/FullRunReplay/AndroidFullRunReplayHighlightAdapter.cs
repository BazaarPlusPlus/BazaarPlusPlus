using System.Diagnostics.CodeAnalysis;
using BazaarPlusPlus.Game.FullRunReplay;
using Il2Cpp;
using Il2CppTheBazaar;
using Il2CppTheBazaar.Game.Cards;
using Il2CppTheBazaar.Inputs.Navigation;
using UnityEngine;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayHighlightAdapter
    : IFullRunHighlightAdapter<Component, EncounterCardVFXController, CardVFXController>
{
    internal static readonly AndroidFullRunReplayHighlightAdapter Instance = new();

    private static bool IsUnityAlive([NotNullWhen(true)] UnityEngine.Object? value) =>
        value is { WasCollected: false } && value != null;

    public static Vector3? TryGetTargetWorldPosition(FullRunReplayTargetHint hint)
    {
        try
        {
            if (ResolveTarget(hint) is { } controller && IsUnityAlive(controller.transform))
                return controller.transform.position;
        }
        catch (Exception) { }
        return null;
    }

    private static Component? ResolveTarget(FullRunReplayTargetHint hint) =>
        hint.Kind == FullRunReplayStepKind.Reroll
            ? Instance.ResolveReroll()
            : Instance.ResolveLiveCard(hint.InstanceId!);

    public Component? ResolveReroll()
    {
        var board = BoardManager.Instance;
        if (board == null)
            return null;
        var button = board.ActiveBoardButtons?.Reroll;
        return button != null && button.isActiveAndEnabled ? button : null;
    }

    internal static CardController? TryResolveCardController(string instanceId)
    {
        try
        {
            if (
                IsUnityAlive(BoardManager.Instance)
                && Data.ContainsCard(instanceId)
                && Data.GetCard(instanceId) is { WasCollected: false } card
                && Data.CardAndSkillLookup?.GetCardController(card) is { } controller
                && IsUnityAlive(controller)
                && IsUnityAlive(controller.gameObject)
                && controller.gameObject.activeInHierarchy
            )
                return controller;
        }
        catch (Exception) { }
        return null;
    }

    public Component? ResolveLiveCard(string instanceId)
    {
        var controller = TryResolveCardController(instanceId);
        // Newly dealt choices already have transforms on the sign before they are shown.
        if (
            (controller?.TryCast<EncounterController>()) is { } encounter
            && (
                !encounter.IsSelectableEncounter
                || Data.TransitionIn?.IsProcessing == true
                || Data.TransitionOut?.IsProcessing == true
            )
        )
            return null;
        return controller;
    }

    public bool IsCardAlive(Component? card)
    {
        try
        {
            return IsUnityAlive(card)
                && IsUnityAlive(card.gameObject)
                && card.gameObject.activeInHierarchy;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool IsSameCard(Component? first, Component? second) =>
        IsUnityAlive(first) && IsUnityAlive(second) && first.Pointer == second.Pointer;

    public EncounterCardVFXController? FindEncounterVfx(Component card)
    {
        try
        {
            var vfx = card.GetComponentInChildren<EncounterCardVFXController>(true);
            return IsUnityAlive(vfx) ? vfx : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool IsEncounterVfxAlive(EncounterCardVFXController? vfx) => IsUnityAlive(vfx);

    public bool TryStartEncounterHighlight(EncounterCardVFXController vfx)
    {
        try
        {
            if (
                !IsUnityAlive(vfx)
                || !IsUnityAlive(vfx.highlightEffect)
                || !IsUnityAlive(vfx.highlightEffect.gameObject)
            )
                return false;
            vfx.OnHoverEnter();
            if (IsEncounterHighlightActive(vfx))
                return true;
            vfx.OnHoverExit();
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool IsEncounterHighlightActive(EncounterCardVFXController vfx)
    {
        try
        {
            return IsUnityAlive(vfx) && IsParticleVisiblyPlaying(vfx.highlightEffect);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void StopEncounterHighlight(EncounterCardVFXController vfx)
    {
        try
        {
            if (IsUnityAlive(vfx))
                vfx.OnHoverExit();
        }
        catch (Exception) { }
    }

    public CardVFXController? FindHintVfx(Component card)
    {
        try
        {
            var vfx = card.TryCast<CardController>()?.VFXController;
            return
                IsUnityAlive(vfx)
                && IsUnityAlive(vfx.hintEffectVFX)
                && IsUnityAlive(vfx.hintEffectVFX.gameObject)
                ? vfx
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool IsCardVfxAlive(CardVFXController? vfx) => IsUnityAlive(vfx);

    public bool TryStartHintHighlight(CardVFXController vfx)
    {
        try
        {
            if (
                !IsUnityAlive(vfx)
                || !IsUnityAlive(vfx.hintEffectVFX)
                || !IsUnityAlive(vfx.hintEffectVFX.gameObject)
            )
                return false;
            var particle = vfx.hintEffectVFX;
            var go = particle.gameObject;
            try
            {
                vfx.PlayHintEffectVFX();
            }
            catch (Exception)
            {
                // Native PlayHintEffectVFX calls StopHintEffectVFX first, which throws if
                // sibling hintPrereqVFX / hintTriggerVFX are unassigned on the prefab.
            }
            if (!IsParticleVisiblyPlaying(particle))
            {
                if (!go.activeSelf)
                    go.SetActive(true);
                particle.Play();
            }
            return IsParticleVisiblyPlaying(particle);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool IsHintHighlightActive(CardVFXController vfx)
    {
        try
        {
            return IsUnityAlive(vfx) && IsParticleVisiblyPlaying(vfx.hintEffectVFX);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void StopHintHighlight(CardVFXController vfx)
    {
        if (!IsUnityAlive(vfx))
            return;
        try
        {
            vfx.StopHintEffectVFX();
        }
        catch (Exception) { }
        try
        {
            if (IsUnityAlive(vfx.hintEffectVFX) && IsUnityAlive(vfx.hintEffectVFX.gameObject))
            {
                vfx.hintEffectVFX.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                vfx.hintEffectVFX.gameObject.SetActive(false);
            }
        }
        catch (Exception) { }
    }

    public bool TryShowFocusIndicator(Component card)
    {
        try
        {
            var indicator = FocusIndicator.Instance;
            if (!IsUnityAlive(indicator) || !IsUnityAlive(indicator.icon))
                return false;
            FocusIndicator.Show(card, FocusSide.Up);
            return IsFocusIndicatorShowing(card);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool IsFocusIndicatorShowing(Component card)
    {
        try
        {
            var indicator = FocusIndicator.Instance;
            return IsUnityAlive(indicator)
                && IsUnityAlive(indicator.icon)
                && IsUnityAlive(indicator.icon.gameObject)
                && indicator.icon.gameObject.activeInHierarchy
                && IsUnityAlive(indicator._worldTarget)
                && IsUnityAlive(card)
                && indicator._worldTarget.Pointer == card.Pointer;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void HideFocusIndicatorIfShowing(Component card)
    {
        try
        {
            if (IsFocusIndicatorShowing(card))
                FocusIndicator.Hide();
        }
        catch (Exception) { }
    }

    private static bool IsParticleVisiblyPlaying(ParticleSystem? particle) =>
        IsUnityAlive(particle)
        && IsUnityAlive(particle.gameObject)
        && particle.gameObject.activeInHierarchy
        && particle.isPlaying;
}

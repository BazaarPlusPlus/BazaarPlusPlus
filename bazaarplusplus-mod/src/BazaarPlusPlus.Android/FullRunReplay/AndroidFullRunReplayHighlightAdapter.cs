using System.Diagnostics.CodeAnalysis;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Mobile.FullRunReplay;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTheBazaar;
using Il2CppTheBazaar.Game.Cards;
using Il2CppTheBazaar.Inputs.Navigation;
using UnityEngine;
using PanelBounds = BazaarPlusPlus.Game.FullRunReplay.FullRunBoardButtonAnchor.Bounds;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayHighlightAdapter
    : IFullRunHighlightAdapter<Component, EncounterCardVFXController, CardVFXController>
{
    internal static readonly AndroidFullRunReplayHighlightAdapter Instance = new();

    private static bool IsUnityAlive([NotNullWhen(true)] UnityEngine.Object? value) =>
        value is { WasCollected: false } && value != null;

    public static bool IsVisible(FullRunReplayTargetHint hint)
    {
        try
        {
            return Instance.IsCardAlive(ResolveTarget(hint));
        }
        catch (Exception)
        {
            // The target may despawn during a scene change.
            return false;
        }
    }

    private static Component? ResolveTarget(FullRunReplayTargetHint hint) =>
        hint.Kind switch
        {
            FullRunReplayStepKind.Reroll => Instance.ResolveReroll(),
            FullRunReplayStepKind.ExitState => Instance.ResolveExit(),
            _ => Instance.ResolveLiveCard(hint.InstanceId!),
        };

    private static BoardButtonsManager? ActiveButtons()
    {
        var board = BoardManager.Instance;
        var buttons = IsUnityAlive(board) ? board.ActiveBoardButtons : null;
        return IsUnityAlive(buttons) ? buttons : null;
    }

    private static Component? ActiveButton(BoardButton? button) =>
        IsUnityAlive(button)
        && IsUnityAlive(button.gameObject)
        && button.gameObject.activeInHierarchy
        && button.isActiveAndEnabled
            ? button
            : null;

    public Component? ResolveReroll() => ActiveButton(ActiveButtons()?.Reroll);

    public Component? ResolveExit()
    {
        try
        {
            if (ActiveButton(ActiveButtons()?.Exit) is { } exit)
                return exit;
            var board = BoardManager.Instance;
            var presentation = IsUnityAlive(board) ? board.BoardStatePresentation : null;
            return IsUnityAlive(presentation)
                ? ActiveButton(presentation.GetComponentInChildren<ExitButton>())
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static CardController? TryResolveCardController(string instanceId)
    {
        try
        {
            if (
                IsUnityAlive(BoardManager.Instance)
                && Data.ContainsCard(instanceId)
                && Data.GetCard(instanceId) is { WasCollected: false } card
                && Data.CardAndSkillLookup is { WasCollected: false } lookup
                && lookup.GetCardController(card) is { } controller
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
                !IsUnityAlive(encounter)
                || !encounter.IsSelectableEncounter
                || Data.TransitionIn is { WasCollected: false, IsProcessing: true }
                || Data.TransitionOut is { WasCollected: false, IsProcessing: true }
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
            return true;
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
            vfx.PlayHintEffectVFX();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void PlayFallback(CardVFXController vfx)
    {
        try
        {
            if (!IsUnityAlive(vfx))
                return;
            var particle = vfx.hintEffectVFX;
            if (!IsUnityAlive(particle) || !IsUnityAlive(particle.gameObject))
                return;
            if (!particle.gameObject.activeSelf)
                particle.gameObject.SetActive(true);
            particle.Play();
        }
        catch (Exception)
        { /* Optional native particles can disappear with the board. */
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

    private static Bounds? RerollIcon(Component button, PanelBounds stall)
    {
        var reroll = button.TryCast<RerollButton>();
        if (
            !IsUnityAlive(reroll)
            || !IsUnityAlive(reroll.rerollPlatform)
            || BoardButtonFocus.Localized(reroll.rerollPlatform, stall) is not { } bounds
        )
            return null;
        var tag = reroll.spawnPoint;
        if (IsUnityAlive(tag) && tag.gameObject.activeInHierarchy)
        {
            var corners = new Il2CppStructArray<Vector3>(4L);
            tag.GetWorldCorners(corners);
            foreach (var corner in corners)
                bounds.Encapsulate(corner);
        }
        return bounds;
    }

    private static Bounds? ExitIcon(Component button, PanelBounds stall)
    {
        Bounds? icon = null;
        if (button.TryCast<BoardButton>()?._highlightObjects is { WasCollected: false } objects)
            foreach (var obj in objects)
                if (IsUnityAlive(obj))
                    BoardButtonFocus.IncludeHighlight(ref icon, obj, stall);
        return icon;
    }

    private static Component? FocusTarget(Component card, bool create)
    {
        if (card.TryCast<BoardButton>() == null)
            return card;
        if (!create)
            return BoardButtonFocus.Find(card);
        return card.TryCast<RerollButton>() != null
            ? BoardButtonFocus.Place(card, FullRunReplayStepKind.Reroll, RerollIcon)
            : BoardButtonFocus.Place(card, FullRunReplayStepKind.ExitState, ExitIcon);
    }

    public bool TryShowFocusIndicator(Component card)
    {
        try
        {
            var indicator = FocusIndicator.Instance;
            if (!IsUnityAlive(indicator) || !IsUnityAlive(indicator.icon))
                return false;
            FocusIndicator.Show(FocusTarget(card, true)!, FocusSide.Up);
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
                && IsSameCard(indicator._worldTarget, FocusTarget(card, false));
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

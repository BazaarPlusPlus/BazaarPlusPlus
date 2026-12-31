#nullable enable
using TheBazaar;
using TheBazaar.Game.Cards;
using TheBazaar.Inputs.Navigation;
using UnityEngine;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayHighlightAdapter
    : IFullRunHighlightAdapter<Component, EncounterCardVFXController, CardVFXController>
{
    internal static readonly DesktopFullRunReplayHighlightAdapter Instance = new();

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

    public Component? ResolveReroll()
    {
        var board = Singleton<BoardManager>.Instance;
        if (board == null)
            return null;
        var button = ActiveButtons?.GetValue(board) is BoardButtonsManager buttons
            ? buttons.Reroll
            : null;
        return button != null && button.gameObject.activeInHierarchy && button.isActiveAndEnabled
            ? button
            : null;
    }

    private static readonly System.Reflection.PropertyInfo? ExitButton =
        typeof(BoardButtonsManager).GetProperty("Exit");

    public Component? ResolveExit()
    {
        try
        {
            var board = Singleton<BoardManager>.Instance;
            if (board != null && ActiveButtons?.GetValue(board) is BoardButtonsManager buttons)
                return
                    ExitButton?.GetValue(buttons) is Behaviour exit
                    && exit != null
                    && exit.gameObject.activeInHierarchy
                    && exit.isActiveAndEnabled
                    ? exit
                    : null;
        }
        catch (Exception)
        { /* Optional across game versions. */
        }
        return null;
    }

    private static readonly System.Reflection.PropertyInfo? ActiveButtons =
        typeof(BoardManager).GetProperty(
            "ActiveBoardButtons",
            System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Public
        );

    internal static CardController? TryResolveCardController(string instanceId)
    {
        if (Singleton<BoardManager>.Instance == null)
            return null;
        if (DesktopFullRunReplayHost.FindCard(instanceId) is not { } card)
            return null;
        var controller = Data.CardAndSkillLookup?.GetCardController(card);
        return controller != null && controller.gameObject.activeInHierarchy ? controller : null;
    }

    public Component? ResolveLiveCard(string instanceId)
    {
        var controller = TryResolveCardController(instanceId);
        // Newly dealt choices already have transforms on the sign before they are shown.
        if (
            (controller as EncounterController) is { } encounter
            && (
                !encounter.IsSelectableEncounter
                || Data.TransitionIn?.IsProcessing == true
                || Data.TransitionOut?.IsProcessing == true
            )
        )
            return null;
        return controller;
    }

    public bool IsCardAlive(Component? card) => card != null && card.gameObject.activeInHierarchy;

    public bool IsSameCard(Component? first, Component? second) => ReferenceEquals(first, second);

    public EncounterCardVFXController? FindEncounterVfx(Component card)
    {
        var vfx = card.GetComponentInChildren<EncounterCardVFXController>(true);
        return vfx != null ? vfx : null;
    }

    public bool IsEncounterVfxAlive(EncounterCardVFXController? vfx) => vfx != null;

    public bool TryStartEncounterHighlight(EncounterCardVFXController vfx)
    {
        try
        {
            if (vfx.highlightEffect == null || vfx.highlightEffect.gameObject == null)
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
            return IsParticleVisiblyPlaying(vfx.highlightEffect);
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
            vfx.OnHoverExit();
        }
        catch (Exception) { }
    }

    public CardVFXController? FindHintVfx(Component card)
    {
        var vfx = (card as CardController)?.VFXController;
        return vfx != null && vfx.hintEffectVFX != null && vfx.hintEffectVFX.gameObject != null
            ? vfx
            : null;
    }

    public bool IsCardVfxAlive(CardVFXController? vfx) => vfx != null;

    public bool TryStartHintHighlight(CardVFXController vfx)
    {
        try
        {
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
            if (vfx == null)
                return;
            var particle = vfx.hintEffectVFX;
            if (particle == null || particle.gameObject == null)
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
            return IsParticleVisiblyPlaying(vfx.hintEffectVFX);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void StopHintHighlight(CardVFXController vfx)
    {
        try
        {
            vfx.StopHintEffectVFX();
        }
        catch (Exception) { }
        try
        {
            var particle = vfx.hintEffectVFX;
            if (particle != null && particle.gameObject != null)
            {
                particle.Stop(withChildren: true, ParticleSystemStopBehavior.StopEmittingAndClear);
                particle.gameObject.SetActive(false);
            }
        }
        catch (Exception) { }
    }

    public bool TryShowFocusIndicator(Component card)
    {
        try
        {
            var indicator = FocusIndicator.Instance;
            if (indicator == null || indicator.icon == null)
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
            return indicator != null
                && indicator.icon != null
                && indicator.icon.gameObject.activeInHierarchy
                && indicator._worldTarget == card;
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
        particle != null
        && particle.gameObject != null
        && particle.gameObject.activeInHierarchy
        && particle.isPlaying;
}

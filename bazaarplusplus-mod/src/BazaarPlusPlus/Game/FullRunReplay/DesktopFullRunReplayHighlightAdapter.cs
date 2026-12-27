#nullable enable
using TheBazaar;
using TheBazaar.Game.Cards;
using TheBazaar.Inputs.Navigation;
using UnityEngine;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayHighlightAdapter
    : IFullRunHighlightAdapter<CardController, EncounterCardVFXController, CardVFXController>
{
    internal static readonly DesktopFullRunReplayHighlightAdapter Instance = new();

    public static Vector3? TryGetCardWorldPosition(string instanceId)
    {
        var controller = TryResolveCardController(instanceId);
        return controller != null ? controller.transform.position : null;
    }

    internal static CardController? TryResolveCardController(string instanceId)
    {
        if (Singleton<BoardManager>.Instance == null)
            return null;
        if (DesktopFullRunReplayHost.FindCard(instanceId) is not { } card)
            return null;
        var controller = Data.CardAndSkillLookup?.GetCardController(card);
        return controller != null && controller.gameObject.activeInHierarchy ? controller : null;
    }

    public CardController? ResolveLiveCard(string instanceId) =>
        TryResolveCardController(instanceId);

    public bool IsCardAlive(CardController? card) =>
        card != null && card.gameObject.activeInHierarchy;

    public bool IsSameCard(CardController? first, CardController? second) =>
        ReferenceEquals(first, second);

    public EncounterCardVFXController? FindEncounterVfx(CardController card)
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

    public CardVFXController? FindHintVfx(CardController card)
    {
        var vfx = card.VFXController;
        return vfx != null && vfx.hintEffectVFX != null && vfx.hintEffectVFX.gameObject != null
            ? vfx
            : null;
    }

    public bool IsCardVfxAlive(CardVFXController? vfx) => vfx != null;

    public bool TryStartHintHighlight(CardVFXController vfx)
    {
        try
        {
            var particle = vfx.hintEffectVFX;
            if (particle == null || particle.gameObject == null)
                return false;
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
                if (!particle.gameObject.activeSelf)
                    particle.gameObject.SetActive(true);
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

    public bool TryShowFocusIndicator(CardController card)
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

    public bool IsFocusIndicatorShowing(CardController card)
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

    public void HideFocusIndicatorIfShowing(CardController card)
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

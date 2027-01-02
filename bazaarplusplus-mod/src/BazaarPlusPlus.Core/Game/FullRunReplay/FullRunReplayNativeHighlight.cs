#nullable enable

namespace BazaarPlusPlus.Game.FullRunReplay;

public interface IFullRunHighlightAdapter<TCard, TEncounterVfx, TCardVfx>
    where TCard : class
    where TEncounterVfx : class
    where TCardVfx : class
{
    TCard? ResolveLiveCard(string instanceId);
    TCard? ResolveReroll();
    TCard? ResolveExit();

    bool IsCardAlive(TCard? card);

    bool IsSameCard(TCard? first, TCard? second);

    TEncounterVfx? FindEncounterVfx(TCard card);

    bool IsEncounterVfxAlive(TEncounterVfx? vfx);

    /// <summary>
    /// Starts the native encounter highlight ONLY if the effect can actually display visibly
    /// (for example, <c>highlightEffect != null</c>) and returns <see langword="true"/> only when
    /// the highlight particle is visibly active.
    /// </summary>
    bool TryStartEncounterHighlight(TEncounterVfx vfx);

    bool IsEncounterHighlightActive(TEncounterVfx vfx);

    void StopEncounterHighlight(TEncounterVfx vfx);

    TCardVfx? FindHintVfx(TCard card);

    bool IsCardVfxAlive(TCardVfx? vfx);

    /// <summary>
    /// Starts the native card hint highlight and returns <see langword="true"/> only when
    /// <c>hintEffectVFX</c> is visibly playing.
    /// </summary>
    bool TryStartHintHighlight(TCardVfx vfx);

    void PlayFallback(TCardVfx vfx) { }
    bool IsHintHighlightActive(TCardVfx vfx);

    void StopHintHighlight(TCardVfx vfx);

    /// <summary>
    /// Shows the 3D <c>FocusIndicator</c> on <paramref name="card"/> and returns
    /// <see langword="true"/> only when the indicator is visibly active and targeting it.
    /// </summary>
    bool TryShowFocusIndicator(TCard card);

    /// <summary>
    /// Returns <see langword="true"/> only while the 3D <c>FocusIndicator</c> is visibly active
    /// and still targeting <paramref name="card"/>.
    /// </summary>
    bool IsFocusIndicatorShowing(TCard card);

    /// <summary>
    /// Hides the 3D <c>FocusIndicator</c> ONLY if it is still visibly targeting
    /// <paramref name="card"/>; never clears unrelated native focus.
    /// </summary>
    void HideFocusIndicatorIfShowing(TCard card);
}

public static class FullRunReplayHighlightCoordinator
{
    public static IFullRunReplayHighlight Create<TCard, TEncounter, TCardVfx>(
        IFullRunHighlightAdapter<TCard, TEncounter, TCardVfx> adapter
    )
        where TCard : class
        where TEncounter : class
        where TCardVfx : class =>
        new FullRunReplayHighlightCoordinator<TCard, TEncounter, TCardVfx>(adapter);
}

public interface IFullRunReplayHighlight
{
    bool IsVisible(FullRunReplayTargetHint hint);
    bool UpdateHint(FullRunReplayTargetHint? hint);
    void Clear();
}

/// <summary>
/// Tracks native 3D highlight ownership for the upcoming full-run replay target so
/// card/encounter VFX and <c>FocusIndicator</c> attach once a card spawns, verify real
/// visual activation alongside the action tag, relinquish ownership cleanly
/// if native interaction displaces them, and always clean up on step change, PvP start,
/// fault, or exit.
/// </summary>
public sealed class FullRunReplayHighlightCoordinator<TCard, TEncounterVfx, TCardVfx>(
    IFullRunHighlightAdapter<TCard, TEncounterVfx, TCardVfx> adapter
) : IFullRunReplayHighlight
    where TCard : class
    where TEncounterVfx : class
    where TCardVfx : class
{
    private string? _highlightedInstanceId;
    private TCard? _highlightedCard;
    private TEncounterVfx? _highlightedEncounterVfx;
    private TCardVfx? _highlightedCardVfx;
    private bool _ownsFocusIndicator;
    private bool _focusIndicatorDisplaced;

    public bool NativeHighlightActive =>
        _highlightedEncounterVfx != null || _highlightedCardVfx != null || _ownsFocusIndicator;

    /// <summary>
    /// Synchronizes the native 3D highlight with <paramref name="targetInstanceId"/>.
    /// Returns <see langword="true"/> only when native VFX or the 3D focus indicator is
    /// verified visibly active on the live card.
    /// </summary>
    public bool Update(string? targetInstanceId) => Update(targetInstanceId, null);

    public bool UpdateHint(FullRunReplayTargetHint? hint) => Update(hint?.InstanceId, hint?.Kind);

    public bool IsVisible(FullRunReplayTargetHint hint)
    {
        try
        {
            return adapter.IsCardAlive(ResolveTarget(hint.InstanceId, hint.Kind));
        }
        catch (Exception)
        {
            // The target may despawn during a scene change.
            return false;
        }
    }

    private TCard? ResolveTarget(string? targetInstanceId, FullRunReplayStepKind? kind) =>
        kind switch
        {
            FullRunReplayStepKind.Reroll => adapter.ResolveReroll(),
            FullRunReplayStepKind.ExitState => adapter.ResolveExit(),
            _ => adapter.ResolveLiveCard(targetInstanceId!),
        };

    private bool Update(string? targetInstanceId, FullRunReplayStepKind? kind)
    {
        var button = kind is FullRunReplayStepKind.Reroll or FullRunReplayStepKind.ExitState;
        if (!button && string.IsNullOrEmpty(targetInstanceId))
        {
            Clear();
            return false;
        }

        var liveCard = ResolveTarget(targetInstanceId, kind);
        if (liveCard == null)
        {
            Clear();
            return false;
        }

        if (
            string.Equals(_highlightedInstanceId, targetInstanceId, StringComparison.Ordinal)
            && adapter.IsCardAlive(_highlightedCard)
            && adapter.IsSameCard(_highlightedCard, liveCard)
        )
        {
            RefreshActiveState(liveCard);
            return NativeHighlightActive;
        }

        Clear();
        _highlightedInstanceId = targetInstanceId;
        _highlightedCard = liveCard;

        if (
            !button
            && adapter.FindEncounterVfx(liveCard) is { } encounterVfx
            && StartEncounter(encounterVfx)
        )
            _highlightedEncounterVfx = encounterVfx;
        else if (!button && adapter.FindHintVfx(liveCard) is { } cardVfx && StartHint(cardVfx))
            _highlightedCardVfx = cardVfx;

        if (adapter.TryShowFocusIndicator(liveCard) && adapter.IsFocusIndicatorShowing(liveCard))
            _ownsFocusIndicator = true;

        return NativeHighlightActive;
    }

    private bool StartEncounter(TEncounterVfx vfx)
    {
        if (!adapter.TryStartEncounterHighlight(vfx))
            return false;
        if (adapter.IsEncounterHighlightActive(vfx))
            return true;
        adapter.StopEncounterHighlight(vfx);
        return false;
    }

    private bool StartHint(TCardVfx vfx)
    {
        if (!adapter.TryStartHintHighlight(vfx) || !adapter.IsHintHighlightActive(vfx))
            adapter.PlayFallback(vfx);
        return adapter.IsHintHighlightActive(vfx);
    }

    private void RefreshActiveState(TCard liveCard)
    {
        if (
            _highlightedEncounterVfx is { } encounterVfx
            && (
                !adapter.IsEncounterVfxAlive(encounterVfx)
                || !adapter.IsEncounterHighlightActive(encounterVfx)
            )
        )
            _highlightedEncounterVfx = null;

        if (
            _highlightedCardVfx is { } cardVfx
            && (!adapter.IsCardVfxAlive(cardVfx) || !adapter.IsHintHighlightActive(cardVfx))
        )
            _highlightedCardVfx = null;

        if (_ownsFocusIndicator)
        {
            if (!adapter.IsFocusIndicatorShowing(liveCard))
            {
                // Native navigation hid or retargeted FocusIndicator; relinquish ownership
                // without fighting native focus or clearing an unrelated target later.
                _ownsFocusIndicator = false;
                _focusIndicatorDisplaced = true;
            }
        }
        else if (
            !_focusIndicatorDisplaced
            && adapter.TryShowFocusIndicator(liveCard)
            && adapter.IsFocusIndicatorShowing(liveCard)
        )
        {
            _ownsFocusIndicator = true;
        }
    }

    public void Clear()
    {
        if (_highlightedEncounterVfx is { } encounterVfx)
        {
            _highlightedEncounterVfx = null;
            if (
                adapter.IsEncounterVfxAlive(encounterVfx)
                && adapter.IsEncounterHighlightActive(encounterVfx)
            )
                adapter.StopEncounterHighlight(encounterVfx);
        }

        if (_highlightedCardVfx is { } cardVfx)
        {
            _highlightedCardVfx = null;
            if (adapter.IsCardVfxAlive(cardVfx))
                adapter.StopHintHighlight(cardVfx);
        }

        if (_ownsFocusIndicator)
        {
            _ownsFocusIndicator = false;
            if (_highlightedCard is { } ownedCard)
                adapter.HideFocusIndicatorIfShowing(ownedCard);
        }

        _focusIndicatorDisplaced = false;
        _highlightedCard = null;
        _highlightedInstanceId = null;
    }
}

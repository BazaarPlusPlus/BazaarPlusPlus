#nullable enable

namespace BazaarPlusPlus.Game.FullRunReplay;

public interface IFullRunHighlightAdapter<TCard, TEncounterVfx, TCardVfx>
    where TCard : class
    where TEncounterVfx : class
    where TCardVfx : class
{
    TCard? ResolveLiveCard(string instanceId);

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

/// <summary>
/// Tracks native 3D highlight ownership for the upcoming full-run replay target so
/// card/encounter VFX and <c>FocusIndicator</c> attach once a card spawns, verify real
/// visual activation before suppressing the 2D fallback badge, relinquish ownership cleanly
/// if native interaction displaces them, and always clean up on step change, PvP start,
/// fault, or exit.
/// </summary>
public sealed class FullRunReplayHighlightCoordinator<TCard, TEncounterVfx, TCardVfx>(
    IFullRunHighlightAdapter<TCard, TEncounterVfx, TCardVfx> adapter
)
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
    private bool _nativeHighlightActive;

    public string? HighlightedInstanceId => _highlightedInstanceId;

    public bool OwnsFocusIndicator => _ownsFocusIndicator;

    public bool NativeHighlightActive => _nativeHighlightActive;

    /// <summary>
    /// Synchronizes the native 3D highlight with <paramref name="targetInstanceId"/>.
    /// Returns <see langword="true"/> only when native VFX or the 3D focus indicator is
    /// verified visibly active on the live card (so a 2D fallback badge should stay hidden).
    /// </summary>
    public bool Update(string? targetInstanceId)
    {
        if (string.IsNullOrEmpty(targetInstanceId))
        {
            Clear();
            return false;
        }

        var liveCard = adapter.ResolveLiveCard(targetInstanceId);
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
            return _nativeHighlightActive;
        }

        Clear();
        _highlightedInstanceId = targetInstanceId;
        _highlightedCard = liveCard;

        if (
            adapter.FindEncounterVfx(liveCard) is { } encounterVfx
            && adapter.TryStartEncounterHighlight(encounterVfx)
        )
            _highlightedEncounterVfx = encounterVfx;
        else if (
            adapter.FindHintVfx(liveCard) is { } cardVfx
            && adapter.TryStartHintHighlight(cardVfx)
        )
            _highlightedCardVfx = cardVfx;

        if (adapter.TryShowFocusIndicator(liveCard))
            _ownsFocusIndicator = true;

        _nativeHighlightActive =
            _highlightedEncounterVfx != null || _highlightedCardVfx != null || _ownsFocusIndicator;
        return _nativeHighlightActive;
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
        else if (!_focusIndicatorDisplaced && adapter.TryShowFocusIndicator(liveCard))
        {
            _ownsFocusIndicator = true;
        }

        _nativeHighlightActive =
            _highlightedEncounterVfx != null || _highlightedCardVfx != null || _ownsFocusIndicator;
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
        _nativeHighlightActive = false;
    }
}

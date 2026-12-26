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

    void EnterEncounterHover(TEncounterVfx vfx);

    void ExitEncounterHover(TEncounterVfx vfx);

    TCardVfx? FindHintVfx(TCard card);

    bool IsCardVfxAlive(TCardVfx? vfx);

    void PlayHintVfx(TCardVfx vfx);

    void StopHintVfx(TCardVfx vfx);

    bool TryShowFocusIndicator(TCard card);

    void HideFocusIndicator();
}

/// <summary>
/// Tracks native 3D highlight ownership for the upcoming full-run replay target so
/// card/encounter VFX and <c>FocusIndicator</c> attach once a card spawns, avoid
/// per-frame churn, and always clean up on step change, PvP start, fault, or exit.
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
    private bool _nativeHighlightActive;

    public string? HighlightedInstanceId => _highlightedInstanceId;

    public bool OwnsFocusIndicator => _ownsFocusIndicator;

    public bool NativeHighlightActive => _nativeHighlightActive;

    /// <summary>
    /// Synchronizes the native 3D highlight with <paramref name="targetInstanceId"/>.
    /// Returns <see langword="true"/> when native VFX or the 3D focus indicator is
    /// actively highlighting the live card (so a 2D fallback badge should stay hidden).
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
            if (!_ownsFocusIndicator && adapter.TryShowFocusIndicator(liveCard))
            {
                _ownsFocusIndicator = true;
                _nativeHighlightActive = true;
            }
            return _nativeHighlightActive;
        }

        Clear();
        _highlightedInstanceId = targetInstanceId;
        _highlightedCard = liveCard;

        var vfxActive = false;
        if (adapter.FindEncounterVfx(liveCard) is { } encounterVfx)
        {
            adapter.EnterEncounterHover(encounterVfx);
            _highlightedEncounterVfx = encounterVfx;
            vfxActive = true;
        }
        else if (adapter.FindHintVfx(liveCard) is { } cardVfx)
        {
            adapter.PlayHintVfx(cardVfx);
            _highlightedCardVfx = cardVfx;
            vfxActive = true;
        }

        var focusActive = adapter.TryShowFocusIndicator(liveCard);
        if (focusActive)
            _ownsFocusIndicator = true;

        _nativeHighlightActive = vfxActive || focusActive;
        return _nativeHighlightActive;
    }

    public void Clear()
    {
        if (_highlightedEncounterVfx is { } encounterVfx)
        {
            _highlightedEncounterVfx = null;
            if (adapter.IsEncounterVfxAlive(encounterVfx))
                adapter.ExitEncounterHover(encounterVfx);
        }

        if (_highlightedCardVfx is { } cardVfx)
        {
            _highlightedCardVfx = null;
            if (adapter.IsCardVfxAlive(cardVfx))
                adapter.StopHintVfx(cardVfx);
        }

        if (_ownsFocusIndicator)
        {
            _ownsFocusIndicator = false;
            adapter.HideFocusIndicator();
        }

        _highlightedCard = null;
        _highlightedInstanceId = null;
        _nativeHighlightActive = false;
    }
}

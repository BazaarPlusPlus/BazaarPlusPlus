#nullable enable
namespace BazaarPlusPlus.Mobile.Previews;

/// <summary>
/// Decides which frames actually re-check the card panel position.
/// </summary>
/// <remarks>
/// Re-checking every frame is wasted work: the native detours already re-dock the column right
/// after the game places it, and a panel that is already on the requested side is left untouched.
/// So a pass is only worth running
/// <list type="bullet">
/// <item>right after a placement, frame by frame, because the game often re-lays the column out
/// again in the next one or two frames, and</item>
/// <item>otherwise as a slow poll, as a safety net for a placement entry point that was not
/// found on this build.</item>
/// </list>
/// When any native entry point is missing the poll is dropped and every frame is checked, because
/// then the detours cannot be trusted to be the last writer.
/// </remarks>
internal struct TooltipDockPace
{
    /// <summary>
    /// Frames of per-frame checking after a placement. At 60 fps this is about 0.6 s, which covers
    /// the open animation; a slower device simply keeps the window open a little longer.
    /// </summary>
    public const int SettleFrames = 36;

    /// <summary>
    /// Frames between two safety-net checks once the column has settled. At 60 fps that is four
    /// checks per second instead of sixty.
    /// </summary>
    public const int PollEveryFrames = 15;

    private int _settle;
    private int _poll;

    /// <summary>True while the per-frame follow-up window after a placement is open.</summary>
    public readonly bool Settling => _settle > 0;

    /// <summary>Opens the per-frame follow-up window. Called after every native placement.</summary>
    public void Arm() => _settle = SettleFrames;

    /// <summary>Closes the follow-up window, e.g. when the panel is gone and nothing is in flight.</summary>
    public void Disarm() => _settle = 0;

    /// <summary>
    /// Advances one frame.
    /// </summary>
    /// <param name="everyEntryHooked">
    /// True when every native placement entry point was found and hooked, so the per-frame detours
    /// are the ones that write the position.
    /// </param>
    /// <param name="poll">
    /// True when this pass is a slow-poll pass; the caller can use it to also refresh values it
    /// would otherwise read every frame.
    /// </param>
    /// <returns>True when this frame should re-check the panel.</returns>
    public bool Advance(bool everyEntryHooked, out bool poll)
    {
        poll = false;
        if (_settle > 0)
        {
            _settle--;
            return true;
        }
        if (!everyEntryHooked)
            return true;
        if (++_poll < PollEveryFrames)
            return false;
        _poll = 0;
        poll = true;
        return true;
    }
}

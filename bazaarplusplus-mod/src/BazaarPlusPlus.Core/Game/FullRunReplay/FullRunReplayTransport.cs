using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Game.FullRunReplay;

public sealed class FullRunReplayAutoPlayController
{
    internal bool StudyActive { get; set; }
    private float elapsed;
    public bool Playing { get; private set; }
    public int Speed { get; private set; } = 1;

    public void Toggle()
    {
        Playing = !StudyActive && !Playing;
        elapsed = 0;
    }

    public void Pause()
    {
        Playing = false;
        elapsed = 0;
    }

    public void ToggleSpeed() => Speed = 3 - Speed;

    public bool Tick(FullRunReplayHudSnapshot snapshot, float seconds)
    {
        if (!Playing)
            return false;
        if (snapshot.Phase.IsPlayingCombat() || snapshot.Phase == Stepping)
        {
            elapsed = 0;
            return false;
        }
        if (snapshot.Phase != Ready || !snapshot.CanStepNext)
        {
            Pause();
            return false;
        }
        elapsed += seconds;
        if (elapsed < 1.1f / Speed)
            return false;
        elapsed = 0;
        return true;
    }
}

public sealed class ReplayKeyRepeat
{
    private float next;

    public bool Press(bool down, bool held, float time, bool available)
    {
        if (!held && !down)
        {
            next = float.PositiveInfinity;
            return false;
        }
        if (!down && time < next)
            return false;
        next = time + (down ? .35f : .14f);
        return available;
    }
}

public static class ReplayTrack
{
    public static int Index(float x, int total) =>
        total <= 0 ? -1 : (int)MathF.Floor(Math.Clamp(x, 0, 1) * (total - 1) + .5f);

    public static float Position(int index, int total) =>
        total <= 1 ? 0 : Math.Clamp((float)index / (total - 1), 0, 1);
}

public readonly record struct ReplayDayLayout(float Viewport, float Pitch, int Count)
{
    public static ReplayDayLayout Measure(float width, float minimum, int count) =>
        new(width, Math.Max(minimum, width / Math.Max(1, count)), count);

    public float Overflow => Math.Max(0, Count * Pitch - Viewport);

    public bool CanLeft(float offset) => offset > .5f;

    public bool CanRight(float offset) => offset < Overflow - .5f;

    public float Page(float offset, int direction) =>
        Math.Clamp(offset + direction * 3 * Pitch, 0, Overflow);

    public float Reveal(float offset, int index) =>
        Math.Clamp(
            Math.Min(index * Pitch, Math.Max(offset, (index + 1) * Pitch - Viewport)),
            0,
            Overflow
        );
}

public enum ReplayBackAction
{
    Pass,
    Collapse,
    Exit,
}

public sealed class FullRunReplayTransport(FullRunReplaySession session, Func<Task> exit)
{
    public FullRunReplayAutoPlayController Auto { get; } = new();
    private FullRunReplayStudyController? study;
    public FullRunReplayStudyController Study =>
        study ??= new(() => session.Snapshot, session.StepAt, Auto);
    public FullRunReplayDrawerState Drawer { get; } = new();
    public int? ScrubIndex { get; private set; }
    public FullRunReplayStep? Preview => ScrubIndex is int i ? session.StepAt(i) : null;

    public static bool PassNativeEscape(bool popup, bool settings, bool overlay) =>
        popup || settings || overlay;

    public static ReplayBackAction Back(bool overlay, bool native, bool expanded) =>
        overlay || native ? ReplayBackAction.Pass
        : expanded ? ReplayBackAction.Collapse
        : ReplayBackAction.Exit;

    public void UpdateDrawer(FullRunReplayHudSnapshot s)
    {
        Drawer.OnPhaseChanged(s.Phase);
        if (s.Phase == Faulted)
            Drawer.Collapse();
    }

    public void Tick(float seconds)
    {
        if (
            ScrubIndex == null
            && (Study.Enabled ? Study.Tick(seconds) : Auto.Tick(session.Snapshot, seconds))
        )
            _ = ObserveAsync(session.StepNextAsync());
    }

    public void Scrub(float fraction, bool release)
    {
        var s = session.Snapshot;
        if (!s.CanNavigate || s.TotalSteps <= 0)
        {
            ScrubIndex = null;
            return;
        }
        var target = ReplayTrack.Index(fraction, s.TotalSteps);
        if (release)
        {
            if (ScrubIndex.HasValue)
                Manual(() => session.JumpToStepAsync(target));
            return;
        }
        Auto.Pause();
        Study.CancelPending();
        Drawer.Collapse();
        ScrubIndex = target;
    }

    public void Previous()
    {
        var index = session.Snapshot.CurrentIndex;
        // Otherwise move skipping would immediately return us to the same decision.
        while (
            Study.Enabled
            && index > 0
            && session.StepAt(index)?.Kind == FullRunReplayStepKind.MoveItem
        )
            index--;
        Manual(() => session.JumpToStepAsync(Math.Max(0, index - 1)));
    }

    public void Next() => Manual(() => session.StepNextAsync());

    public void PreviousCombat() => Manual(() => session.StepToPreviousCombatAsync());

    public void NextCombat() => Manual(() => session.StepToNextCombatAsync());

    public void Day(int day)
    {
        Drawer.OnDaySelected();
        Manual(() => session.JumpToDayAsync(day));
    }

    public void Exit() => Manual(exit);

    public void Reset()
    {
        Study.Reset();
        Auto.Pause();
        Drawer.Collapse();
        ScrubIndex = null;
    }

    private void Manual(Func<Task> action)
    {
        Auto.Pause();
        Study.CancelPending();
        ScrubIndex = null;
        _ = ObserveAsync(action());
    }

    private static async Task ObserveAsync(Task action)
    {
        try
        {
            await action;
        }
        catch (Exception)
        { /* Session publishes navigation failures in its snapshot. */
        }
    }
}

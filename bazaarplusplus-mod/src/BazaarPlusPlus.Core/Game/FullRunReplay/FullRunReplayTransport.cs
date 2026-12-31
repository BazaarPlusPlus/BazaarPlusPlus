using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Game.FullRunReplay;

public sealed class FullRunReplayAutoPlayController
{
    internal bool StudyActive { get; set; }
    private float elapsed;
    public bool Playing { get; private set; }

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
        if (elapsed < 1.1f)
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

public enum ReplayBackAction
{
    Pass,
    Collapse,
    Exit,
}

public enum FullRunReplayMode
{
    Replay,
    Quiz,
}

public sealed class FullRunReplayTransport(FullRunReplaySession session, Func<Task> exit)
{
    public FullRunReplayAutoPlayController Auto { get; } = new();
    private FullRunReplayStudyController? study;
    public FullRunReplayStudyController Study =>
        study ??= new(() => session.Snapshot, session.StepAt, Auto, SyncStoragePolicy);

    private void SyncStoragePolicy()
    {
        session.SuppressUpcomingStorage = Study.Enabled
            ? Study.ShouldSuppressUpcomingStorage
            : null;
        _ = ObserveAsync(session.SyncUpcomingStorageAsync());
    }

    public FullRunReplayMode Mode =>
        Study.Enabled ? FullRunReplayMode.Quiz : FullRunReplayMode.Replay;

    public void SetMode(FullRunReplayMode mode) => Study.SetEnabled(mode == FullRunReplayMode.Quiz);

    public FullRunReplayDrawerState Drawer { get; } = new();
    public bool Collapsed { get; private set; }

    public void ToggleCard()
    {
        Collapsed = !Collapsed;
        Drawer.Collapse();
    }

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
        Collapsed = false;
        Study.Reset();
        session.SuppressUpcomingStorage = null;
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

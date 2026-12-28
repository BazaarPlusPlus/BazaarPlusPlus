#nullable enable
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Game.FullRunReplay;

/// <summary>
/// Manages the collapsible Day Strip drawer for both Desktop and Mobile full-run replay HUDs.
/// Always starts collapsed by default and auto-collapses on day jump or combat playback start.
/// </summary>
public sealed class FullRunReplayDrawerState
{
    public bool IsExpanded { get; private set; }
    public bool ShowAction => !IsExpanded;

    public bool Toggle(int daySegmentCount)
    {
        if (daySegmentCount <= 0)
        {
            IsExpanded = false;
            return false;
        }
        IsExpanded = !IsExpanded;
        return IsExpanded;
    }

    public void Collapse() => IsExpanded = false;

    public void OnDaySelected() => IsExpanded = false;

    public void OnPhaseChanged(FullRunReplayPhase phase)
    {
        if (phase.IsPlayingCombat() || phase is Idle or Exiting)
            IsExpanded = false;
    }
}

public static class FullRunReplayHudText
{
    public static string FormatDayToggle(FullRunReplayStep step, bool hasDays, bool expanded)
    {
        var day = step.Day is { } d ? $"D{d}" : "D?";
        var hour = step.Hour is { } h ? $"{h}h" : "0h";
        var baseText = $"{day} · {hour}";
        return hasDays ? baseText + (expanded ? " ▼" : " ▲") : baseText;
    }

    public static string FormatNextButton(FullRunReplayHudSnapshot snapshot, bool isChinese)
    {
        if (snapshot.Phase.IsPlayingCombat())
            return isChinese ? "跳过 ▶" : "Skip ▶";
        if (snapshot.IsCurrentStepPlayableCombat)
            return isChinese ? "播放 ▶" : "Play ▶";
        return isChinese ? "▶ 下一步" : "▶ Next";
    }

    public static string FormatPreview(
        FullRunReplayHudSnapshot snapshot,
        bool isChinese,
        Func<string, string?>? resolveCardName = null
    )
    {
        if (snapshot.StatusMessage is { Length: > 0 } message)
            return message;
        if (snapshot.CurrentStep is not { } step)
            return string.Empty;
        if (
            snapshot.UpcomingStep == null
            && !snapshot.IsCurrentStepPlayableCombat
            && !snapshot.Phase.IsPlayingCombat()
        )
            return isChinese ? "对局结束" : "Run complete";
        if (step.Kind is FullRunReplayStepKind.PveCombat or FullRunReplayStepKind.PvpCombat)
            return step.FormatUpcomingAction(isChinese);
        return snapshot.UpcomingStep is { } upcoming
                ? upcoming.FormatUpcomingAction(isChinese, resolveCardName)
            : isChinese ? "对局结束"
            : "Run complete";
    }
}

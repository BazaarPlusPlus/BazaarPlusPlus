#nullable enable
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Game.FullRunReplay;

/// <summary>
/// Manages the collapsible day grid drawer for both Desktop and Mobile full-run replay HUDs.
/// Always starts collapsed by default and auto-collapses on day jump or combat playback start.
/// </summary>
public sealed class FullRunReplayDrawerState
{
    private FullRunReplayPhase previousPhase;

    public bool IsExpanded { get; private set; }

    public bool TryCollapse()
    {
        if (!IsExpanded)
            return false;
        Collapse();
        return true;
    }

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
        var enteringCombat = phase != previousPhase && phase.IsPlayingCombat();
        previousPhase = phase;
        if (enteringCombat || phase is Idle or Exiting)
            IsExpanded = false;
    }
}

public enum FullRunReplayStatusCode
{
    NavigationCancelled,
    PlaybackCancelled,
    PveFailed,
    PvpFailed,
    MissingBattle,
    MissingReplay,
    StorageBusy,
    StartFailed,
    Failed,
}

public sealed record FullRunReplayStatus(FullRunReplayStatusCode Code, string? Detail = null);

internal sealed class FullRunReplayException(FullRunReplayStatusCode code)
    : Exception(code.ToString())
{
    public FullRunReplayStatusCode Code { get; } = code;
}

public static class FullRunReplayHudText
{
    public static string FormatStatus(FullRunReplayStatus status, bool chinese)
    {
        var (zh, en) = status.Code switch
        {
            FullRunReplayStatusCode.NavigationCancelled => ("已取消跳转", "Navigation cancelled."),
            FullRunReplayStatusCode.PlaybackCancelled => (
                "已取消战斗回放",
                "Combat playback cancelled."
            ),
            FullRunReplayStatusCode.PveFailed => ("野怪战斗回放失败", "PvE playback failed."),
            FullRunReplayStatusCode.PvpFailed => ("玩家战斗回放失败", "PvP playback failed."),
            FullRunReplayStatusCode.MissingBattle => ("找不到战斗记录", "Missing battle."),
            FullRunReplayStatusCode.MissingReplay => ("缺少回放数据", "Missing replay."),
            FullRunReplayStatusCode.StorageBusy => ("回放存储正忙", "Replay storage busy."),
            FullRunReplayStatusCode.StartFailed => ("无法启动回放", "Could not start replay."),
            _ => ("回放失败", "Replay failed."),
        };
        return chinese ? zh
            : status.Detail is { Length: > 0 } detail ? en + " " + detail
            : en;
    }

    public static string FormatDayToggle(FullRunReplayStep step, bool hasDays, bool expanded)
    {
        var day = step.Day is { } d ? $"D{d}" : "D?";
        var hour = step.Hour is { } h ? $"{h}h" : "0h";
        var baseText = $"{day} · {hour}";
        return hasDays ? baseText + (expanded ? " ▲" : " ▼") : baseText;
    }

    public const string Collapse = "▶";

    public static string Tab(int? day) =>
        $"◀\nD{day?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}";

    public static string Replay(bool zh) => zh ? "回放" : "Replay";

    public static string Quiz(bool zh) => zh ? "跟打" : "Quiz";

    public static string Reveal(bool zh) => zh ? "揭晓" : "Reveal";

    public static string Auto(bool playing, bool zh) =>
        playing
            ? zh
                ? "|| 暂停"
                : "|| Pause"
            : zh
                ? "▶ 自动"
                : "▶ Auto";

    public static string FormatNextButton(FullRunReplayHudSnapshot snapshot, bool isChinese)
    {
        if (snapshot.Phase.IsPlayingCombat())
            return isChinese ? "跳过 ▶" : "Skip ▶";
        if (snapshot.IsCurrentStepPlayableCombat)
            return isChinese ? "播放 ▶" : "Play ▶";
        return isChinese ? "下一步 ▶" : "Next ▶";
    }

    public static FullRunReplayActionBadge? CardBadge(
        FullRunReplayActionBadge? badge,
        StudyFeedback? feedback,
        int? scrubIndex
    ) => feedback == null && scrubIndex == null ? badge : null;

    public static FullRunReplayActionBadge? StripBadge(
        FullRunReplayHudSnapshot s,
        FullRunReplayTargetHint? hint
    )
    {
        if (s.Status != null || (s.Phase != Ready && !s.Phase.IsPlayingCombat()))
            return null;
        return PreviewStep(s)?.Kind switch
        {
            FullRunReplayStepKind.PvpCombat => new(FullRunReplayActionTag.Pvp, "PvP"),
            FullRunReplayStepKind.PveCombat => new(FullRunReplayActionTag.Pve, "PvE"),
            _ => s.Phase == Ready ? hint?.Badge : null,
        };
    }

    private static FullRunReplayStep? PreviewStep(FullRunReplayHudSnapshot s) =>
        !s.HasCompletedCurrentCombat
        && s.CurrentStep?.Kind is FullRunReplayStepKind.PveCombat or FullRunReplayStepKind.PvpCombat
            ? s.CurrentStep
            : s.UpcomingStep;

    public static string WithoutBadge(string text, FullRunReplayActionBadge? badge)
    {
        if (badge == null)
            return text;
        var separator = text.IndexOfAny(new[] { ':', '：' });
        return separator > 0 ? text.Substring(separator + 1).TrimStart() : text;
    }

    public static string FormatScrub(
        FullRunReplayStep target,
        int total,
        bool chinese,
        Func<string, string?>? resolve = null
    ) =>
        $"D{target.Day?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"} · {target.Index + 1}/{total}  {target.FormatUpcomingAction(chinese, resolve)}";

    public static string FormatPreview(
        FullRunReplayHudSnapshot snapshot,
        bool isChinese,
        Func<string, string?>? resolveCardName = null
    )
    {
        if (snapshot.Phase == Starting)
            return isChinese ? "正在加载整局回放..." : "Loading full-run replay...";
        if (snapshot.Phase == Stepping)
            return isChinese ? "跳转中..." : "Seeking...";
        if (snapshot.Phase == Faulted)
        {
            var failure = snapshot.Status ?? new(FullRunReplayStatusCode.Failed);
            return FormatStatus(failure with { Detail = null }, isChinese)
                + (
                    isChinese
                        ? " · 点击上一步或选择天数恢复"
                        : " Step back or pick a day to recover"
                );
        }
        if (snapshot.Status is { } status)
            return FormatStatus(status, isChinese);
        if (snapshot.CurrentStep == null)
            return string.Empty;
        return PreviewStep(snapshot) is { } upcoming
                ? upcoming.FormatUpcomingAction(isChinese, resolveCardName)
            : isChinese ? "对局结束"
            : "Run complete";
    }
}

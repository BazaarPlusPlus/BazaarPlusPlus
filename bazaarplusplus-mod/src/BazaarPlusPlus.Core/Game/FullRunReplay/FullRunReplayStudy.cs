using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStudyVerdict;

namespace BazaarPlusPlus.Game.FullRunReplay;

public sealed record FullRunReplayStudyGuess(
    FullRunReplayStepKind Kind,
    string? TargetInstanceId,
    string? TargetName = null
);

public enum FullRunReplayStudyVerdict
{
    Match,
    OrderDifference,
    Mismatch,
    Reveal,
}

public enum StudyStepState
{
    Inactive,
    AwaitingGuess,
    Answered,
    Complete,
}

public static class FullRunReplayStudyClassifier
{
    public static StudyPointerTarget? ClassifyTarget(
        string id,
        string? name,
        string? state,
        bool isEncounterCard,
        bool isSkillOffer,
        bool isOwnedPlayerItem,
        bool isActiveSkill = false,
        bool isInStash = false
    )
    {
        // Preserve monster choices without turning the player's inventory into click targets.
        var choice = state == "Choice" && isOwnedPlayerItem ? null : state;
        var guess = Classify(
            id,
            name,
            choice,
            isEncounterCard,
            isSkillOffer,
            isOwnedPlayerItem,
            isActiveSkill
        );
        if (guess == null)
            return null;
        var origin = guess.Kind switch
        {
            SelectEncounter or SelectSkill => StudyCardOrigin.ClickTarget,
            SelectItem => StudyCardOrigin.ShopOrLootItem,
            _ => isInStash ? StudyCardOrigin.OwnedStashItem : StudyCardOrigin.OwnedHandItem,
        };
        return new(origin, guess, state, state is "Loot" or "LevelUp");
    }

    public static FullRunReplayStudyGuess? Classify(
        string id,
        string? name,
        string? state,
        bool isEncounterCard,
        bool isSkillOffer,
        bool isOwnedPlayerItem,
        bool isActiveSkill = false
    ) =>
        isActiveSkill || string.IsNullOrWhiteSpace(id)
            ? null
            : new(
                isEncounterCard || state == "Choice" ? SelectEncounter
                    : isSkillOffer ? SelectSkill
                    : !isOwnedPlayerItem ? SelectItem
                    : state == "Pedestal" ? CommitToPedestal
                    : SellCard,
                id,
                name
            );
}

public sealed record StudyFeedback(
    string Headline,
    string Score,
    string Details = "",
    string? Confirm = null
);

public sealed class FullRunReplayStudyController(
    Func<FullRunReplayHudSnapshot> snapshot,
    Func<int, FullRunReplayStep?> stepAt,
    FullRunReplayAutoPlayController auto,
    Action? onStoragePolicyChanged = null
)
{
    private sealed record Answer(
        FullRunReplayStudyVerdict Verdict,
        FullRunReplayStudyGuess? Guess,
        FullRunReplayStepKind Kind
    );

    // Keep the first comparison as well as its score when seeking back.
    private readonly Dictionary<int, Answer> answers = new();
    private int? advanceIndex;
    private float elapsed;
    private float tappedAt;
    private int? stagedIndex;
    private FullRunReplayStudyGuess? candidate;
    public bool Enabled => auto.StudyActive;
    public int Revision { get; private set; }
    public int Matched { get; private set; }
    public int Revealed { get; private set; }
    public int OrderDifferences { get; private set; }
    public int Streak { get; private set; }
    public int Answered => answers.Count - Revealed;
    public int Wrong => Answered - Matched - OrderDifferences;
    public string Score =>
        Answered == 0 ? "0/0" : $"{Matched}/{Answered} · {Math.Round(100d * Matched / Answered)}%";

    public static bool CanReadTouchInput(
        bool awaitingGuess,
        bool drawerExpanded,
        string? openPanelId,
        bool hasPopup
    ) => awaitingGuess && !drawerExpanded && openPanelId == null && !hasPopup;

    public static bool IsMonsterChoice(FullRunReplayStep? step) =>
        step is { Kind: PveCombat, Command: "SendSelectEncounter" }
        && !string.IsNullOrWhiteSpace(step.TargetInstanceId);

    private static FullRunReplayStepKind DecisionKind(FullRunReplayStep step) =>
        IsMonsterChoice(step) ? SelectEncounter : step.Kind;

    public bool ShouldSuppressUpcomingStorage(int currentIndex, FullRunReplayStep? upcoming) =>
        Enabled && IsDecisionStep(upcoming) && !answers.ContainsKey(currentIndex);

    public static bool IsDecisionStep(FullRunReplayStep? step) =>
        IsMonsterChoice(step)
        || step?.Kind
            is SelectEncounter
                or SelectItem
                or SelectSkill
                or SellCard
                or CommitToPedestal
                or Reroll
                or ExitState;

    private bool Ready(FullRunReplayHudSnapshot s) =>
        Enabled && s.Phase == FullRunReplayPhase.Ready && !s.IsCurrentStepPlayableCombat;

    public StudyStepState State
    {
        get
        {
            var s = snapshot();
            if (!Ready(s))
                return StudyStepState.Inactive;
            if (s.CurrentStep?.Kind == EndRun)
                return StudyStepState.Complete;
            if (!IsDecisionStep(s.UpcomingStep))
                return StudyStepState.Inactive;
            return answers.ContainsKey(s.CurrentIndex)
                ? StudyStepState.Answered
                : StudyStepState.AwaitingGuess;
        }
    }

    private string? BoardState =>
        snapshot().UpcomingStep?.StateBefore ?? snapshot().CurrentStep?.StateName;
    public bool CanReveal => AwaitingGuess;
    public bool CanLeave => AwaitingGuess && BoardState != "Choice";
    public bool CanReroll => AwaitingGuess && BoardState is "Encounter" or null;

    public bool AwaitingGuess => State == StudyStepState.AwaitingGuess;
    public FullRunReplayStudyVerdict? Verdict =>
        State == StudyStepState.Answered ? answers[snapshot().CurrentIndex].Verdict : null;
    public FullRunReplayStudyGuess? PendingCandidate =>
        AwaitingGuess && stagedIndex == snapshot().CurrentIndex ? candidate : null;

    public FullRunReplayTargetHint? TargetHint(
        bool chinese,
        Func<FullRunReplayTargetHint, bool> visible
    )
    {
        var s = snapshot();
        if (Enabled && IsDecisionStep(s.UpcomingStep))
        {
            if (State != StudyStepState.Answered)
                return null;
            return s.TargetHint(chinese);
        }
        return s.TargetHint(chinese, visible);
    }

    public void Toggle() => SetEnabled(!Enabled);

    public void SetEnabled(bool enabled)
    {
        if (enabled == Enabled)
            return;
        CancelPending();
        auto.StudyActive = enabled;
        auto.Pause();
        onStoragePolicyChanged?.Invoke();
    }

    internal void Reset()
    {
        CancelPending();
        auto.StudyActive = false;
        answers.Clear();
        Matched = Revealed = OrderDifferences = Streak = 0;
    }

    internal void CancelPending()
    {
        advanceIndex = stagedIndex = null;
        candidate = null;
        Revision++;
    }

    public void Tap(FullRunReplayStudyGuess guess, float now, Func<string, string?> resolve)
    {
        if (!AwaitingGuess)
            return;
        if (
            PendingCandidate is { } previous
            && previous.TargetInstanceId == guess.TargetInstanceId
            && previous.Kind == guess.Kind
            && now - tappedAt <= .45f
        )
        {
            SubmitGuess(guess, resolve);
            return;
        }
        candidate = guess;
        stagedIndex = snapshot().CurrentIndex;
        tappedAt = now;
        Revision++;
    }

    public void Confirm(Func<string, string?> resolve)
    {
        if (PendingCandidate is { } pick)
            SubmitGuess(pick, resolve);
    }

    public void RevealAnswer()
    {
        if (!AwaitingGuess)
            return;
        Record(Reveal, null);
        Revealed++;
    }

    public void SubmitGuess(FullRunReplayStudyGuess guess, Func<string, string?>? resolve = null)
    {
        if (!AwaitingGuess)
            return;
        var s = snapshot();
        var actual = s.UpcomingStep!;
        if (Matches(actual, guess, resolve))
        {
            Record(Match, guess);
            Matched++;
            Streak++;
            advanceIndex = s.CurrentIndex;
            elapsed = 0;
        }
        else if (LaterThisVisit(actual, guess, s.TotalSteps))
        {
            Record(OrderDifference, guess);
            OrderDifferences++;
        }
        else
        {
            Record(Mismatch, guess);
            Streak = 0;
        }
    }

    private void Record(FullRunReplayStudyVerdict verdict, FullRunReplayStudyGuess? guess)
    {
        var s = snapshot();
        answers.Add(s.CurrentIndex, new(verdict, guess, DecisionKind(s.UpcomingStep!)));
        CancelPending();
        onStoragePolicyChanged?.Invoke();
    }

    private static bool Matches(
        FullRunReplayStep actual,
        FullRunReplayStudyGuess guess,
        Func<string, string?>? resolve
    )
    {
        var kind = DecisionKind(actual);
        if (kind != guess.Kind)
            return false;
        if (kind is Reroll or ExitState)
            return true;
        if (
            string.IsNullOrWhiteSpace(actual.TargetInstanceId)
            || string.IsNullOrWhiteSpace(guess.TargetInstanceId)
        )
            return false;
        if (actual.TargetInstanceId == guess.TargetInstanceId)
            return true;
        // Only interchangeable offers on the live board, never two different owned items.
        if (kind is SellCard or CommitToPedestal || resolve == null)
            return false;
        var name = resolve(actual.TargetInstanceId)?.Trim();
        return !string.IsNullOrEmpty(name)
            && name.Equals(
                resolve(guess.TargetInstanceId)?.Trim(),
                StringComparison.OrdinalIgnoreCase
            );
    }

    private bool LaterThisVisit(FullRunReplayStep actual, FullRunReplayStudyGuess guess, int total)
    {
        if (
            guess.Kind is not (SelectItem or SellCard)
            || string.IsNullOrWhiteSpace(guess.TargetInstanceId)
        )
            return false;
        for (var i = actual.Index + 1; i < total; i++)
        {
            var later = stepAt(i);
            if (
                later == null
                || later.Day != actual.Day
                || later.Hour != actual.Hour
                || later.Kind
                    is Reroll
                        or ExitState
                        or SelectEncounter
                        or PvpCombat
                        or PveCombat
                        or EndRun
            )
                break;
            if (later.Kind == guess.Kind && later.TargetInstanceId == guess.TargetInstanceId)
                return true;
        }
        return false;
    }

    public bool Tick(float seconds)
    {
        var s = snapshot();
        if (!Ready(s) || advanceIndex != s.CurrentIndex)
            advanceIndex = null;
        if (!Ready(s))
            return false;
        if (s.UpcomingStep?.Kind == MoveItem)
            return true;
        if (advanceIndex == null)
            return false;
        elapsed += seconds;
        if (elapsed < .8f)
            return false;
        advanceIndex = null;
        return true;
    }

    public StudyFeedback? Feedback(bool zh, bool touch, Func<string, string?> resolve)
    {
        switch (State)
        {
            case StudyStepState.Inactive:
                return null;
            case StudyStepState.Complete:
                return new(zh ? "跟打完成" : "Quiz complete", Score, Summary(zh));
            case StudyStepState.AwaitingGuess:
                if (PendingCandidate is { } pick)
                {
                    var name =
                        ButtonName(pick.Kind, zh)
                        ?? pick.TargetName
                        ?? (pick.TargetInstanceId is { } id ? resolve(id) ?? id : null);
                    return new(
                        zh ? "确认选择" : "Confirm pick",
                        Score,
                        Confirm: (zh ? "选：" : "Pick: ") + name
                    );
                }
                if (CanLeave || CanReroll)
                    return new(
                        zh ? "轮到你决策" : "Your move",
                        Score,
                        BoardState == "Pedestal"
                                ? (zh ? "拖牌强化/出售 · 或点离开" : "Drag item up · or Leave")
                            : CanReroll
                                ? (
                                    zh ? "拖牌买卖 · 点技能/刷新/离开"
                                    : touch ? "Drag items · Tap Reroll/Leave"
                                    : "Drag items · Click Reroll/Leave"
                                )
                            : zh ? "拖物品 · 点选项或离开"
                            : touch ? "Drag items · Tap pick or Leave"
                            : "Drag items · Click pick or Leave"
                    );
                return new(
                    touch
                        ? (zh ? "点卡牌选择" : "Tap a card")
                        : (zh ? "点击卡牌选择" : "Click a card"),
                    Score,
                    zh ? "也可以点下方「揭晓」" : "Or use Reveal below"
                );
        }
        var s = snapshot();
        var answer = answers[s.CurrentIndex];
        var step = s.UpcomingStep!;
        var guess = answer.Guess;
        var namesOnly = answer.Verdict == Mismatch && guess?.Kind == DecisionKind(step);
        var actual = CompactAction(step, zh, namesOnly, resolve);
        if (answer.Verdict == Reveal)
            return new(zh ? "答案" : "Answer", Score, actual);
        if (answer.Verdict == Match)
            return new(zh ? "一致" : "Match", Score, actual);
        var yours = CompactAction(
            step with
            {
                Kind = guess!.Kind,
                TargetInstanceId = guess.TargetInstanceId,
            },
            zh,
            namesOnly,
            id => guess.TargetName ?? resolve(id)
        );
        var headline =
            answer.Verdict == OrderDifference
                ? zh
                    ? "顺序差异"
                    : "Order diff"
                : zh
                    ? "不同"
                    : "Miss";
        return new(
            headline,
            Score,
            zh ? $"你选：{yours}\n原局：{actual}" : $"You: {yours}\nActual: {actual}"
        );
    }

    private static string? ButtonName(FullRunReplayStepKind kind, bool zh) =>
        kind switch
        {
            Reroll => zh ? "刷新" : "Reroll",
            ExitState => zh ? "离开" : "Leave",
            _ => null,
        };

    private static string CompactAction(
        FullRunReplayStep step,
        bool zh,
        bool namesOnly,
        Func<string, string?> resolve
    )
    {
        var kind = DecisionKind(step);
        if (ButtonName(kind, zh) is { } button)
            return button;
        var verb = kind switch
        {
            SelectEncounter => zh ? "选" : "Pick",
            SelectItem when step.IsLoot => zh ? "拾取" : "Loot",
            SelectItem => zh ? "买" : "Buy",
            SellCard => zh ? "卖" : "Sell",
            SelectSkill => zh ? "技能" : "Skill",
            CommitToPedestal => zh ? "强化" : "Upgrade",
            _ => step.FormatUpcomingAction(zh),
        };
        var name = step.TargetInstanceId is { } id ? resolve(id) : null;
        if (string.IsNullOrWhiteSpace(name))
            return verb;
        return namesOnly ? name : $"{verb} {name}";
    }

    private string Summary(bool zh)
    {
        var parts = new List<string>();
        foreach (
            var group in answers
                .Values.Where(a => a.Verdict != Reveal)
                .GroupBy(a =>
                    a.Kind switch
                    {
                        SelectEncounter => zh ? "遭遇" : "Encounters",
                        SelectItem => zh ? "买拿" : "Items",
                        SelectSkill => zh ? "技能" : "Skills",
                        SellCard or CommitToPedestal => zh ? "卖/强化" : "Sell/Upgrade",
                        _ => zh ? "刷新/离开" : "Reroll/Leave",
                    }
                )
        )
            parts.Add($"{group.Key} {group.Count(a => a.Verdict == Match)}/{group.Count()}");
        return string.Join(" · ", parts);
    }
}

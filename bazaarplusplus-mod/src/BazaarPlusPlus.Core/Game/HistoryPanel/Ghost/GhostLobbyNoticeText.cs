#nullable enable
using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public readonly record struct GhostLobbyNoticeCopy(
    string? AccentCountPrefix,
    string TitleBody,
    string RelativeTime,
    string ActionLabel,
    string BadgeLabel
)
{
    public string PlainTitle =>
        string.IsNullOrEmpty(AccentCountPrefix) ? TitleBody : AccentCountPrefix + TitleBody;

    public string SingleLinePlain => $"{PlainTitle} · {RelativeTime}";

    public string BuildRichTitle(string accentHex)
    {
        if (string.IsNullOrEmpty(AccentCountPrefix))
            return TitleBody;
        return $"<color=#{accentHex}>{AccentCountPrefix}</color>{TitleBody}";
    }

    public string BuildSingleLineRich(
        string accentHex,
        string mutedHex,
        float timeSizeRatio = 0.857f
    )
    {
        var pct = Math.Clamp((int)MathF.Round(timeSizeRatio * 100f), 60, 100);
        return $"{BuildRichTitle(accentHex)}<color=#{mutedHex}><size={pct}%> · {RelativeTime}</size></color>";
    }
}

public static class GhostLobbyNoticeText
{
    private static readonly LocalizedTextSet SingleTitle = new(
        "New Ghost Battle",
        "新的幽灵对局",
        "新的幽靈對局"
    );

    private static readonly LocalizedTextSet MultiTitleSuffix = new(
        " New Ghost Battles",
        " 场新的幽灵对局",
        " 場新的幽靈對局"
    );

    private static readonly LocalizedTextSet WatchReplayAction = new(
        "Watch Replay",
        "观看回放",
        "觀看重播"
    );

    private static readonly LocalizedTextSet ViewAction = new("View", "查看", "查看");

    private static readonly LocalizedTextSet JustNowText = new("Just now", "刚刚", "剛剛");

    public static string FormatBadge(int unreadCount, bool hasMore)
    {
        if (unreadCount <= 0)
            return string.Empty;
        if (hasMore || unreadCount >= 10)
            return "9+";
        return unreadCount.ToString(CultureInfo.InvariantCulture);
    }

    public static GhostLobbyNoticeCopy Format(
        int unreadCount,
        bool hasMore,
        DateTimeOffset newestCreatedAtUtc,
        DateTimeOffset nowUtc
    ) =>
        Format(
            unreadCount,
            hasMore,
            newestCreatedAtUtc,
            nowUtc,
            L.CurrentLanguageCode,
            L.CurrentMode
        );

    public static GhostLobbyNoticeCopy Format(
        int unreadCount,
        bool hasMore,
        DateTimeOffset newestCreatedAtUtc,
        DateTimeOffset nowUtc,
        string languageCode,
        BppChineseLocaleMode mode
    )
    {
        var isSingle = unreadCount == 1 && !hasMore;
        var badge = FormatBadge(unreadCount, hasMore);
        var relativeTime = FormatRelativeTime(newestCreatedAtUtc, nowUtc, languageCode, mode);

        if (isSingle)
        {
            return new GhostLobbyNoticeCopy(
                AccentCountPrefix: null,
                TitleBody: SingleTitle.Resolve(languageCode, mode),
                RelativeTime: relativeTime,
                ActionLabel: WatchReplayAction.Resolve(languageCode, mode),
                BadgeLabel: badge
            );
        }

        var countToken =
            hasMore || unreadCount >= 10
                ? "9+"
                : Math.Max(2, unreadCount).ToString(CultureInfo.InvariantCulture);

        return new GhostLobbyNoticeCopy(
            AccentCountPrefix: countToken,
            TitleBody: MultiTitleSuffix.Resolve(languageCode, mode),
            RelativeTime: relativeTime,
            ActionLabel: ViewAction.Resolve(languageCode, mode),
            BadgeLabel: badge
        );
    }

    public static string FormatRelativeTime(
        DateTimeOffset createdAtUtc,
        DateTimeOffset nowUtc,
        string languageCode,
        BppChineseLocaleMode mode
    )
    {
        var delta = nowUtc - createdAtUtc;
        if (delta < TimeSpan.FromMinutes(1))
            return JustNowText.Resolve(languageCode, mode);

        if (delta < TimeSpan.FromHours(1))
        {
            var minutes = Math.Max(1, (int)delta.TotalMinutes);
            return new LocalizedTextSet(
                $"{minutes} min ago",
                $"{minutes} 分钟前",
                $"{minutes} 分鐘前"
            ).Resolve(languageCode, mode);
        }

        if (delta < TimeSpan.FromDays(1))
        {
            var hours = Math.Max(1, (int)delta.TotalHours);
            var en = hours == 1 ? "1 hour ago" : $"{hours} hours ago";
            return new LocalizedTextSet(en, $"{hours} 小时前", $"{hours} 小時前").Resolve(
                languageCode,
                mode
            );
        }

        var days = Math.Max(1, (int)delta.TotalDays);
        var enDays = days == 1 ? "1 day ago" : $"{days} days ago";
        return new LocalizedTextSet(enDays, $"{days} 天前", $"{days} 天前").Resolve(
            languageCode,
            mode
        );
    }
}

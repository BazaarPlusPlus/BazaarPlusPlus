#nullable enable
using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.NetworkLatency;

public enum NetworkLatencyTier
{
    Unknown,
    Good,
    Slow,
    Bad,
    Error,
}

public enum NetworkLatencyFailureKind
{
    None,
    Timeout,
    Offline,
    HttpError,
    Transport,
}

public enum NetworkLatencyVerdict
{
    Waiting,
    Good,
    Slow,
    Bad,
    ServerError,
    Unreachable,
}

public readonly record struct NetworkLatencySnapshot(
    int? PingMs,
    NetworkLatencyTier Tier,
    bool? LastSucceeded,
    NetworkLatencyFailureKind LastFailureKind,
    string? EdgePop,
    DateTimeOffset? LastSampleAtUtc,
    int Revision
)
{
    public bool HasSample => LastSampleAtUtc.HasValue;
}

public readonly record struct NetworkLatencyInlineView(
    int LitBars,
    NetworkLatencyTier Tier,
    bool IsStale,
    bool HasSample
);

public readonly record struct NetworkLatencyPopoverView(
    int HeaderLitBars,
    NetworkLatencyTier HeaderTier,
    string Title,
    string? Tip,
    string PingLabel,
    string PingNumberText,
    string PingUnitText,
    string? PingFailureText,
    string NodeLabel,
    string? NodeCity,
    string? NodeCode
);

public static class NetworkLatencyPolicy
{
    // Pure HTTP ping RTT thresholds to game.playthebazaar.com (2-byte health root).
    public const int GoodMaxExclusiveMs = 200;
    public const int SlowMaxExclusiveMs = 450;
    public const int WarmupRetryThresholdMs = 200;
    public const int PingTimeoutSeconds = 5;
    public const int MaxRecordedMs = 60_000;

    public static readonly TimeSpan DesktopPingInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MobilePingInterval = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan WarmupFollowUpDelay = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan StaleSampleAge = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan DesktopHoverOpenDelay = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan DesktopHoverCloseDelay = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan MobilePopoverAutoHideDelay = TimeSpan.FromSeconds(4);

    public static NetworkLatencyTier ClassifyPing(int pingMs)
    {
        if (pingMs < 0)
            return NetworkLatencyTier.Unknown;
        if (pingMs < GoodMaxExclusiveMs)
            return NetworkLatencyTier.Good;
        if (pingMs < SlowMaxExclusiveMs)
            return NetworkLatencyTier.Slow;
        return NetworkLatencyTier.Bad;
    }

    public static int LitBarsFor(NetworkLatencyTier tier) =>
        tier switch
        {
            NetworkLatencyTier.Good => 3,
            NetworkLatencyTier.Slow => 2,
            NetworkLatencyTier.Bad => 1,
            _ => 0,
        };

    public static NetworkLatencyVerdict ResolveVerdict(NetworkLatencySnapshot snapshot)
    {
        if (!snapshot.HasSample)
            return NetworkLatencyVerdict.Waiting;

        if (snapshot.LastSucceeded == false)
        {
            return snapshot.LastFailureKind == NetworkLatencyFailureKind.HttpError
                ? NetworkLatencyVerdict.ServerError
                : NetworkLatencyVerdict.Unreachable;
        }

        return snapshot.Tier switch
        {
            NetworkLatencyTier.Good => NetworkLatencyVerdict.Good,
            NetworkLatencyTier.Slow => NetworkLatencyVerdict.Slow,
            NetworkLatencyTier.Bad => NetworkLatencyVerdict.Bad,
            NetworkLatencyTier.Error => NetworkLatencyVerdict.Unreachable,
            _ => NetworkLatencyVerdict.Waiting,
        };
    }
}

public static class NetworkLatencyFormatting
{
    private static readonly LocalizedTextSet PingRowLabel = new("Ping", "延迟", "延遲");
    private static readonly LocalizedTextSet NodeRowLabel = new("Node", "节点", "節點");

    private static readonly LocalizedTextSet GoodTitle = new(
        "Connection is good",
        "网络通畅",
        "網路順暢"
    );
    private static readonly LocalizedTextSet SlowTitle = new(
        "Connection is slow",
        "网络偏慢",
        "網路偏慢"
    );
    private static readonly LocalizedTextSet BadTitle = new(
        "Connection is poor",
        "网络很卡",
        "網路很卡"
    );
    private static readonly LocalizedTextSet SlowBadTip = new(
        "Try another network or proxy",
        "可尝试切换网络或代理节点",
        "可嘗試切換網路或代理節點"
    );
    private static readonly LocalizedTextSet ServerErrorTitle = new(
        "Server is having trouble",
        "服务器暂时异常",
        "伺服器暫時異常"
    );
    private static readonly LocalizedTextSet ServerErrorTip = new(
        "It should recover shortly",
        "稍后会自动恢复",
        "稍後會自動恢復"
    );
    private static readonly LocalizedTextSet UnreachableTitle = new(
        "Can't reach the server",
        "连不上服务器",
        "連不上伺服器"
    );
    private static readonly LocalizedTextSet UnreachableTip = new(
        "Check your network or proxy",
        "请检查网络或代理",
        "請檢查網路或代理"
    );
    private static readonly LocalizedTextSet WaitingTitle = new(
        "Checking connection…",
        "正在检测网络…",
        "正在檢測網路…"
    );

    private static readonly LocalizedTextSet TimeoutShort = new("Timeout", "超时", "逾時");
    private static readonly LocalizedTextSet OfflineShort = new("Offline", "离线", "離線");
    private static readonly LocalizedTextSet ErrorShort = new("Error", "异常", "異常");

    public static NetworkLatencyInlineView FormatInline(
        NetworkLatencySnapshot snapshot,
        DateTimeOffset nowUtc
    )
    {
        if (!snapshot.HasSample)
            return new NetworkLatencyInlineView(
                LitBars: 0,
                Tier: NetworkLatencyTier.Unknown,
                IsStale: false,
                HasSample: false
            );

        var stale =
            snapshot.LastSampleAtUtc is { } at
            && nowUtc - at >= NetworkLatencyPolicy.StaleSampleAge;
        var tier = snapshot.LastSucceeded == false ? NetworkLatencyTier.Error : snapshot.Tier;
        return new NetworkLatencyInlineView(
            LitBars: NetworkLatencyPolicy.LitBarsFor(tier),
            Tier: tier,
            IsStale: stale,
            HasSample: true
        );
    }

    public static NetworkLatencyPopoverView FormatPopover(
        NetworkLatencySnapshot snapshot,
        string languageCode,
        BppChineseLocaleMode chineseMode
    )
    {
        var verdict = NetworkLatencyPolicy.ResolveVerdict(snapshot);
        var (titleSet, tipSet, headerTier) = verdict switch
        {
            NetworkLatencyVerdict.Good => (
                GoodTitle,
                (LocalizedTextSet?)null,
                NetworkLatencyTier.Good
            ),
            NetworkLatencyVerdict.Slow => (SlowTitle, SlowBadTip, NetworkLatencyTier.Slow),
            NetworkLatencyVerdict.Bad => (BadTitle, SlowBadTip, NetworkLatencyTier.Bad),
            NetworkLatencyVerdict.ServerError => (
                ServerErrorTitle,
                ServerErrorTip,
                NetworkLatencyTier.Error
            ),
            NetworkLatencyVerdict.Unreachable => (
                UnreachableTitle,
                UnreachableTip,
                NetworkLatencyTier.Error
            ),
            _ => (WaitingTitle, null, NetworkLatencyTier.Unknown),
        };

        string pingNum;
        string pingUnit;
        string? pingFailure = null;
        if (!snapshot.HasSample)
        {
            pingNum = "--";
            pingUnit = string.Empty;
        }
        else if (snapshot.LastSucceeded == false)
        {
            pingNum = string.Empty;
            pingUnit = string.Empty;
            pingFailure = FormatFailureShort(snapshot.LastFailureKind, languageCode, chineseMode);
        }
        else if (snapshot.PingMs is { } ms)
        {
            (pingNum, pingUnit) = FormatMilliseconds(ms);
        }
        else
        {
            pingNum = "--";
            pingUnit = string.Empty;
        }

        var (city, code) = EdgeLocations.Resolve(snapshot.EdgePop, languageCode, chineseMode);

        return new NetworkLatencyPopoverView(
            HeaderLitBars: NetworkLatencyPolicy.LitBarsFor(headerTier),
            HeaderTier: headerTier,
            Title: titleSet.Resolve(languageCode, chineseMode),
            Tip: tipSet?.Resolve(languageCode, chineseMode),
            PingLabel: PingRowLabel.Resolve(languageCode, chineseMode),
            PingNumberText: pingNum,
            PingUnitText: pingUnit,
            PingFailureText: pingFailure,
            NodeLabel: NodeRowLabel.Resolve(languageCode, chineseMode),
            NodeCity: city,
            NodeCode: code
        );
    }

    public static string FormatFailureShort(
        NetworkLatencyFailureKind kind,
        string languageCode,
        BppChineseLocaleMode chineseMode
    ) =>
        (
            kind switch
            {
                NetworkLatencyFailureKind.Timeout => TimeoutShort,
                NetworkLatencyFailureKind.Offline => OfflineShort,
                _ => ErrorShort,
            }
        ).Resolve(languageCode, chineseMode);

    public static (string Number, string Unit) FormatMilliseconds(int ms)
    {
        var clamped = Math.Max(0, ms);
        if (clamped >= 1000)
        {
            var seconds = clamped / 1000.0;
            return (seconds.ToString("0.0", CultureInfo.InvariantCulture), "s");
        }

        return (clamped.ToString(CultureInfo.InvariantCulture), "ms");
    }
}

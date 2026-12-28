#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.GameInterop.Heroes;
using TheBazaar;

namespace BazaarPlusPlus.GameInterop.RunSnapshot;

internal sealed class RunBasicsSnapshotCache
{
    private bool _hasValue;
    private int? _day;
    private int? _hour;
    private int _victories;
    private int _losses;
    private bool _hasPlayer;
    private EHero _hero;
    private EPlayMode _playMode;
    private RunBasicsSnapshot? _snapshot;

    internal RunBasicsSnapshot GetOrCreate(
        int? day,
        int? hour,
        int victories,
        int losses,
        bool hasPlayer,
        EHero hero,
        EPlayMode playMode,
        Func<EHero, string> formatHero,
        Func<EPlayMode, string> formatPlayMode
    )
    {
        if (
            _hasValue
            && _snapshot != null
            && _day == day
            && _hour == hour
            && _victories == victories
            && _losses == losses
            && _hasPlayer == hasPlayer
            && (!hasPlayer || _hero == hero)
            && _playMode == playMode
        )
        {
            return _snapshot;
        }

        var snapshot = new RunBasicsSnapshot
        {
            Day = day,
            Hour = hour,
            Victories = victories,
            Losses = losses,
            Hero = hasPlayer ? formatHero(hero) : null,
            GameMode = formatPlayMode(playMode),
        };
        _hasValue = true;
        _day = day;
        _hour = hour;
        _victories = victories;
        _losses = losses;
        _hasPlayer = hasPlayer;
        _hero = hero;
        _playMode = playMode;
        _snapshot = snapshot;
        return snapshot;
    }

    internal void Clear()
    {
        _hasValue = false;
        _snapshot = null;
    }
}

internal sealed class RunSnapshotProbe : IRunSnapshotProbe
{
    private readonly RunBasicsSnapshotCache _basicsCache = new();

    public bool TryGetRunBasics(out RunBasicsSnapshot basics)
    {
        var run = Data.Run;
        if (run == null)
        {
            _basicsCache.Clear();
            basics = null!;
            return false;
        }

        var player = run.Player;
        basics = _basicsCache.GetOrCreate(
            (int?)run.Day,
            (int?)run.Hour,
            unchecked((int)run.Victories),
            unchecked((int)run.Losses),
            hasPlayer: player != null,
            hero: player != null ? player.Hero : default,
            playMode: Data.SelectedPlayMode,
            TheDragonsHeroIdentity.ToCanonicalId,
            static mode => mode.ToString()
        );
        return true;
    }

    public bool TryGetPlayerStats(out PlayerStatsSnapshot stats)
    {
        stats = null!;
        var player = Data.Run?.Player;
        if (player == null)
            return false;

        stats = new PlayerStatsSnapshot
        {
            MaxHealth = player.GetAttributeValue(EPlayerAttributeType.HealthMax),
            Prestige = player.GetAttributeValue(EPlayerAttributeType.Prestige),
            Level = player.GetAttributeValue(EPlayerAttributeType.Level),
            Income = player.GetAttributeValue(EPlayerAttributeType.Income),
            Gold = player.GetAttributeValue(EPlayerAttributeType.Gold),
        };
        return true;
    }

    public bool TryGetRankSnapshot(string? hero, out RankSnapshot rank)
    {
        rank = null!;
        if (
            !BppClientCacheBridge.TryGetPlayerRankSnapshot(
                hero,
                out var name,
                out var rating,
                out var peakRating
            )
        )
            return false;

        rank = new RankSnapshot
        {
            Rank = name,
            Rating = rating,
            PeakRating = peakRating,
        };
        return true;
    }

    public bool TryGetLeaderboardPosition(out int? position) =>
        BppClientCacheBridge.TryGetPlayerLeaderboardPosition(out position);
}

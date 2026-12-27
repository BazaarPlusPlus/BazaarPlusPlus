using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;

namespace BazaarPlusPlus.Game.CombatReplay;

public enum ReplayMusicTrack
{
    Silent,
    Soundtrack,
    Combat,
}

public interface IReplayMusicPlayer
{
    ReplayMusicTrack Playing { get; }
    void StartSoundtrack();
    void PauseSoundtrack();
    void ResumeSoundtrack();
    void StartCombat(bool pvp);
    void Stop();
}

// The native Finish marker can resume the playlist before replay cleanup runs.
public sealed class ReplayMusicSession(IReplayMusicPlayer player)
{
    private readonly List<Action> _releaseBanks = [];
    private bool _run;
    private bool? _savedCombatPvp;
    private bool _active;
    public bool InCombat { get; private set; }

    public void StartRun()
    {
        _active = _run = true;
        TryPlay(() =>
        {
            if (player.Playing == ReplayMusicTrack.Silent)
                player.StartSoundtrack();
        });
    }

    public void BeginCombat(bool pvp)
    {
        if (InCombat)
            return;
        if (!_run)
            _savedCombatPvp = pvp;
        _active = InCombat = true;
        TryPlay(() =>
        {
            if (player.Playing == ReplayMusicTrack.Combat)
                return;
            if (player.Playing == ReplayMusicTrack.Soundtrack)
                player.PauseSoundtrack();
            player.StartCombat(pvp);
        });
    }

    // Native Replay and Record Video reuse the saved battle and its warmed banks
    // until Exit. A failed warmup has no track to restart.
    public void OnReplayCombatStart()
    {
        if (!_run && _savedCombatPvp is { } pvp)
            BeginCombat(pvp);
    }

    public void EndCombat(bool resume)
    {
        if (!InCombat)
            return;
        InCombat = false;
        TryPlay(() =>
        {
            var track = player.Playing;
            if (!resume || !_run)
            {
                if (track != ReplayMusicTrack.Silent)
                    player.Stop();
                return;
            }
            if (track == ReplayMusicTrack.Combat)
                player.Stop();
            if (player.Playing == ReplayMusicTrack.Silent)
                player.ResumeSoundtrack();
        });
    }

    public void ReleaseOnExit(Action releaseBank) => _releaseBanks.Add(releaseBank);

    public void Exit()
    {
        _savedCombatPvp = null;
        if (_active)
        {
            _active = _run = InCombat = false;
            TryPlay(() =>
            {
                if (player.Playing != ReplayMusicTrack.Silent)
                    player.Stop();
            });
        }
        foreach (var release in _releaseBanks)
            TryPlay(release);
        _releaseBanks.Clear();
    }

    public static void TryPlay(Action play)
    {
        try
        {
            play();
        }
        catch (Exception ex)
        {
            BppLog.DebugEvent(
                new BppLogEvent(BppLogFeatureScope.CombatReplay, "combat_replay.audio.unavailable"),
                ex,
                () => []
            );
        }
    }
}

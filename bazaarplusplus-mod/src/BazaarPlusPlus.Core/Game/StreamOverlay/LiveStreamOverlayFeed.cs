#nullable enable
using BazaarPlusPlus.Core.Events;

namespace BazaarPlusPlus.Game.StreamOverlay;

public sealed class LiveStreamOverlayFeed(
    LiveStreamOverlayWriter writer,
    Func<LiveStreamOverlaySnapshot> capture,
    Func<bool> isSavedReplay
)
{
    private LiveStreamOverlaySnapshot _latest = LiveStreamOverlaySnapshot.Inactive;
    private float _nextPoll;

    public void Tick(float now)
    {
        if (isSavedReplay())
            return;

        if (now >= _nextPoll)
        {
            _nextPoll = now + 0.25f;
            var snapshot = capture();
            if (snapshot.InRun && _latest.InPvpCombat)
                snapshot = snapshot with
                {
                    InPvpCombat = true,
                    ActivePvpBattleId = _latest.ActivePvpBattleId,
                    ActivePvpDay = _latest.ActivePvpDay,
                };
            _latest = snapshot;
            writer.Observe(snapshot);
        }
        writer.FlushIfDue();
    }

    public void OnPvpCaptured(PvpBattleCaptured battle)
    {
        if (isSavedReplay())
            return;

        // Capture can precede both the first poll and entry into PVPCombatState.
        // Reuse the latest stash instead of probing mutable game data in Receive.
        var snapshot = _latest.InRun ? _latest : new LiveStreamOverlaySnapshot();
        _latest = snapshot with
        {
            RunId = battle.RunId ?? snapshot.RunId,
            Day = battle.Day ?? snapshot.Day,
            InPvpCombat = true,
            ActivePvpBattleId = battle.BattleId,
            ActivePvpDay = battle.Day ?? snapshot.Day,
        };
        writer.Observe(_latest, immediate: true);
    }

    public void SetPvpCombat(bool active)
    {
        if (!_latest.InRun || _latest.InPvpCombat == active || isSavedReplay())
            return;

        _latest = _latest with
        {
            InPvpCombat = active,
            ActivePvpBattleId = null,
            ActivePvpDay = active ? _latest.Day : null,
        };
        writer.Observe(_latest, immediate: true);
    }
}

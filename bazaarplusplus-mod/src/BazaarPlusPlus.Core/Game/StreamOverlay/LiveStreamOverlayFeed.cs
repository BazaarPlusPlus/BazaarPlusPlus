#nullable enable
using BazaarPlusPlus.Core.Events;

namespace BazaarPlusPlus.Game.StreamOverlay;

public sealed class LiveStreamOverlayFeed(
    LiveStreamOverlayWriter writer,
    Func<LiveStreamOverlaySnapshot> capture,
    Func<bool> isSavedReplay,
    Func<bool>? inRun = null
)
{
    private LiveStreamOverlaySnapshot _latest = LiveStreamOverlaySnapshot.Inactive;
    private float _nextPoll;
    private float _nextRefresh;
    private int _dirtyPollsRemaining = 1;

    public void Invalidate() => Volatile.Write(ref _dirtyPollsRemaining, 2);

    public void Tick(float now)
    {
        if (isSavedReplay())
            return;

        if (inRun != null && !inRun())
        {
            if (_latest.InRun || now >= _nextPoll)
            {
                _nextPoll = now + 0.25f;
                _latest = LiveStreamOverlaySnapshot.Inactive;
                writer.MarkInactive();
            }
            return;
        }

        // Message dispatch precedes mutation. Sample after dispatch, with a sparse
        // fallback for local stash edits and late rank updates without a message.
        var dirty = Volatile.Read(ref _dirtyPollsRemaining);
        if (
            now >= _nextPoll
            && (inRun == null || dirty > 0 || !_latest.InRun || now >= _nextRefresh)
        )
        {
            // Unity can apply the mutation just after the first capture.
            if (dirty > 0)
                Interlocked.CompareExchange(ref _dirtyPollsRemaining, dirty - 1, dirty);
            _nextRefresh = now + 2f;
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

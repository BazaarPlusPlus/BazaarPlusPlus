using BazaarPlusPlus.Game.BundlePipeline;
using Xunit;

// Not BundleSealConvergence.Tests: that namespace would hide the Core type of the same name.
namespace BundleSeal.Tests;

public sealed class BundleSealConvergenceTests
{
    [Fact]
    public void Pending_replay_before_deadline_waits() =>
        Assert.Equal(
            BundleSealConvergenceDecision.Wait,
            Resolve(1f, BundleSealInputGate.ReplayPersistence, false)
        );

    [Fact]
    public void Pending_replay_at_deadline_continues() =>
        Assert.Equal(
            BundleSealConvergenceDecision.Continue,
            Resolve(0f, BundleSealInputGate.ReplayPersistence, false)
        );

    [Fact]
    public void Pending_replay_after_deadline_continues() =>
        Assert.Equal(
            BundleSealConvergenceDecision.Continue,
            Resolve(-1f, BundleSealInputGate.ReplayPersistence, false)
        );

    [Fact]
    public void Missing_account_before_deadline_waits() =>
        Assert.Equal(
            BundleSealConvergenceDecision.Wait,
            Resolve(1f, BundleSealInputGate.PlayerAccount, false)
        );

    [Fact]
    public void Missing_account_at_deadline_is_terminal() =>
        Assert.Equal(
            BundleSealConvergenceDecision.MarkTerminal,
            Resolve(0f, BundleSealInputGate.PlayerAccount, false)
        );

    [Fact]
    public void Replay_omission_before_deadline_waits() =>
        Assert.Equal(
            BundleSealConvergenceDecision.Wait,
            BundleSealConvergence.Resolve(1f, BundleSealInputObservation.ReplayPayload(1))
        );

    [Fact]
    public void Replay_omission_at_deadline_continues() =>
        Assert.Equal(
            BundleSealConvergenceDecision.Continue,
            BundleSealConvergence.Resolve(0f, BundleSealInputObservation.ReplayPayload(1))
        );

    [Fact]
    public void Remembered_replay_omission_without_persistence_skips_the_attempt() =>
        Assert.Equal(
            BundleSealConvergenceDecision.Wait,
            BundleSealConvergence.Resolve(
                1f,
                BundleSealInputObservation.RememberedReplayPayload(
                    1,
                    persistenceChangedSince: false
                )
            )
        );

    [Fact]
    public void Replay_persistence_since_the_remembered_omission_recomposes() =>
        Assert.Equal(
            BundleSealConvergenceDecision.Continue,
            BundleSealConvergence.Resolve(
                1f,
                BundleSealInputObservation.RememberedReplayPayload(1, persistenceChangedSince: true)
            )
        );

    [Fact]
    public void Remembered_replay_omission_at_deadline_recomposes() =>
        Assert.Equal(
            BundleSealConvergenceDecision.Continue,
            BundleSealConvergence.Resolve(
                0f,
                BundleSealInputObservation.RememberedReplayPayload(
                    1,
                    persistenceChangedSince: false
                )
            )
        );

    [Fact]
    public void Minimal_payload_overflow_is_terminal() =>
        Assert.Equal(
            BundleSealConvergenceDecision.MarkTerminal,
            BundleSealConvergence.Resolve(10f, BundleSealInputObservation.EncodedPayload(true))
        );

    private static BundleSealConvergenceDecision Resolve(
        float seconds,
        BundleSealInputGate gate,
        bool available
    ) =>
        BundleSealConvergence.Resolve(
            seconds,
            BundleSealInputObservation.Availability(gate, available)
        );
}

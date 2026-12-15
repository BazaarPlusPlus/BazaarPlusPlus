#nullable enable

namespace BazaarPlusPlus.Game.CombatReplay;

public enum ReplayPlaybackReasonCode
{
    None,
    StartException,
    StartingPublishFailed,
    EndedPublishFailed,
    MenuReturnFailed,
    BootstrapRollbackFailed,
    SocketResolutionFailed,
    SocketCleanupFailed,
    PlayerAttributesUnavailable,
    PlayerSnapshotUnavailable,
    OpponentSnapshotUnavailable,
    PlayerSkillsUnavailable,
    OpponentSkillsUnavailable,
    OpponentIdentityUnavailable,
    OpponentPortraitUnavailable,
    PresentationWarmupFailed,
    AudioWarmupFailed,
    SoundtrackWarmupFailed,
    CombatVfxWarmupFailed,
    RecordingRestartPromotionFailed,
    RecordingRestartPublishFailed,
    RecordingRestartInvokeFailed,
    RecordingRestartRejected,
}

public enum ReplayPlaybackEndReasonCode
{
    StateExit,
    SavedReplayExit,
    StartFailed,
    RuntimeDestroyed,
}

public enum ReplayRollbackStatus
{
    NotRequired,
    Succeeded,
    Failed,
}

public enum ReplayRequestRejectionReasonCode
{
    InvalidBattleId,
    RuntimeUnavailable,
    ReplayAlreadyStarting,
    ActiveRun,
    TournamentSpectating,
    ReplayAlreadyActive,
    PayloadUnavailable,
    PayloadOperationBusy,
}

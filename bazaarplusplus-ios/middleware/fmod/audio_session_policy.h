#pragma once

namespace bpp {

enum class AudioCategory { Other, Ambient, SoloAmbient, Playback };

constexpr bool needsPlaybackCategory(AudioCategory category, bool hasMixWithOthers) {
    return category != AudioCategory::Playback || !hasMixWithOthers;
}

enum class MixerAction { None, Suspend, Resume };

struct SessionState {
    bool background;
    bool interrupted;
    bool managedPaused;
    bool suspended;
};

constexpr bool shouldSessionBeActive(bool background, bool interrupted, bool anyUnpausedSystem) {
    return !background && !interrupted && anyUnpausedSystem;
}

constexpr MixerAction decideMixerAction(const SessionState &state) {
    bool wantSuspend = state.background || state.interrupted || state.managedPaused;
    if (wantSuspend == state.suspended) return MixerAction::None;
    return wantSuspend ? MixerAction::Suspend : MixerAction::Resume;
}

constexpr bool shouldReconcileOnRouteChange(bool isCategoryChange, AudioCategory category,
                                            bool hasMixWithOthers, bool anySuspended,
                                            bool sessionShouldBeActive) {
    bool needsCategory = needsPlaybackCategory(category, hasMixWithOthers);
    // Ignore notifications from our own setCategory, even with suspended mixers.
    if (isCategoryChange) return needsCategory;
    return sessionShouldBeActive && (needsCategory || anySuspended);
}

} // namespace bpp

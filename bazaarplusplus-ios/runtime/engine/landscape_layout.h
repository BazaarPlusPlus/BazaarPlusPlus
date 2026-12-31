#pragma once

#include <algorithm>
#include <cmath>

namespace bpp {

constexpr double kMaxBackbufferPixels = 2560000.0;

enum class SceneEvent { GeometryChanged, Started, EnteringForeground, BecameActive };

constexpr bool resetsPortraitRecovery(SceneEvent event) {
    return event == SceneEvent::EnteringForeground || event == SceneEvent::BecameActive;
}

constexpr bool settledInLandscape(double width, double height, int side) {
    return width >= height && (side == 1 || side == 3);
}

// Unity's activation callback may change the view and engine load state.
// Evaluate surface and display-link work only after that callback returns.
template<class Activate, class RepairSurface, class Resume>
void becomeActive(Activate activate, RepairSurface repairSurface, Resume resume) {
    activate();
    repairSurface();
    resume();
}

template<class Pause, class Finish, class Resign>
void resignActive(bool metal, Pause pause, Finish finish, Resign resign) {
    if (!metal) {
        pause();
        finish();
    }
    resign();
}

constexpr bool shouldRequestSplashLandscape(bool isPhone, bool isPortrait, bool transitioning) {
    return isPhone && isPortrait && !transitioning;
}

constexpr int kMaxPortraitRecoveryAttempts = 2;

constexpr bool shouldRequestLandscapeSceneGeometry(
    int sceneSide, bool isForegroundActive, bool inTransition, bool requestInFlight,
    int attemptsInCurrentPortraitEpisode
) {
    return (sceneSide == 0 || sceneSide == 2) && isForegroundActive && !inTransition
        && !requestInFlight && attemptsInCurrentPortraitEpisode < kMaxPortraitRecoveryAttempts;
}

constexpr bool shouldSkipCadisplayLinkRepaint(bool usesMetalDisplayLink, bool didResignActive, bool unityPaused) {
    return !usesMetalDisplayLink && (didResignActive || unityPaused);
}

constexpr bool shouldDeferUnitySurfaceWork(bool usesMetalDisplayLink, bool didResignActive) {
    return !usesMetalDisplayLink && didResignActive;
}

struct LandscapeLayout {
    double canvasWidth;
    double canvasHeight;
    int quarterTurn;
    int lastWideSide;
};

struct PixelSize {
    double width;
    double height;
};

// Matches UnityView.mm (CGFloat bounds * float contentScaleFactor -> ::roundf).
inline PixelSize computeBackbufferPixelSize(
    double canvasWidth,
    double canvasHeight,
    double scale
) {
    const float fscale = static_cast<float>(scale);
    const double w = static_cast<double>(std::roundf(static_cast<float>(canvasWidth * static_cast<double>(fscale))));
    const double h = static_cast<double>(std::roundf(static_cast<float>(canvasHeight * static_cast<double>(fscale))));
    return PixelSize{w, h};
}

// Caps UIView.contentScaleFactor so the Metal backbuffer (CGFloat * float -> roundf,
// matching UnityView.mm) stays within maxPixels while leaving smaller displays at nativeScale.
inline double computeBackbufferScale(
    double canvasWidth,
    double canvasHeight,
    double nativeScale,
    double maxPixels = kMaxBackbufferPixels
) {
    if (nativeScale <= 0.0 || !std::isfinite(nativeScale)) return 1.0;
    if (canvasWidth <= 0.0 || canvasHeight <= 0.0 || maxPixels <= 0.0
        || !std::isfinite(canvasWidth) || !std::isfinite(canvasHeight)
        || !std::isfinite(maxPixels)) {
        return nativeScale;
    }

    auto roundedPixels = [canvasWidth, canvasHeight](double s) {
        const PixelSize px = computeBackbufferPixelSize(canvasWidth, canvasHeight, s);
        return px.width * px.height;
    };

    if (roundedPixels(nativeScale) <= maxPixels) {
        return nativeScale;
    }

    double scale = std::sqrt(maxPixels / (canvasWidth * canvasHeight));
    if (scale > nativeScale) {
        scale = nativeScale;
    }
    for (int i = 0; i < 64 && scale > 0.0 && roundedPixels(scale) > maxPixels; ++i) {
        scale -= std::max(1e-4, scale * 1e-4);
    }
    return scale > 0.0 ? scale : nativeScale;
}

inline double computeBackbufferScaleRatio(double effectiveScale, double nativeScale) {
    if (nativeScale <= 0.0 || effectiveScale <= 0.0
        || !std::isfinite(nativeScale) || !std::isfinite(effectiveScale)) {
        return 1.0;
    }
    double ratio = effectiveScale / nativeScale;
    if (ratio > 1.0) return 1.0;
    return ratio > 0.0 ? ratio : 1.0;
}

inline int normalizeQuarterTurn(int delta) {
    int r = delta % 4;
    if (r < 0) r += 4;
    if (r == 3) return -1;
    if (r == 2) return 2;
    return r;
}

inline int signedQuarterTurn(int delta) {
    int r = normalizeQuarterTurn(delta);
    return (r == -1 || r == 1) ? r : 1;
}

inline int sanitizeWideSide(int side) {
    return (side == 1 || side == 3) ? side : 1;
}

inline int advanceSceneSide(int fromSide, int deltaQuarter) {
    if (fromSide < 0 || fromSide > 3) return -1;
    int next = (fromSide + deltaQuarter) % 4;
    return next < 0 ? next + 4 : next;
}

// Clockwise quarter-turns from UIDeviceOrientationPortrait:
// 1 (Portrait) -> 0, 3 (LandscapeLeft) -> 1, 2 (PortraitUpsideDown) -> 2, 4 (LandscapeRight) -> 3.
// FaceUp (5), FaceDown (6), Unknown (0) -> -1.
inline int clockwiseQuarterForDeviceOrientation(int deviceOrientation) {
    switch (deviceOrientation) {
        case 1: return 0;
        case 3: return 1;
        case 2: return 2;
        case 4: return 3;
        default: return -1;
    }
}

// Calibrates the panel-to-chassis quarter-turn offset between UIDeviceOrientation and
// UIWindowScene interfaceOrientation when the OS is unlocked and chose sceneSide directly.
// Standard iPhone/iPad: offset = 0. iPhone Duo inner display (LCD-1, 270 deg): offset = 3.
inline int calibrateDeviceToSceneOffset(int unlockedSceneSide, int deviceOrientation) {
    if (unlockedSceneSide < 0 || unlockedSceneSide > 3) return -1;
    int devQ = clockwiseQuarterForDeviceOrientation(deviceOrientation);
    if (devQ < 0) return -1;
    int off = (unlockedSceneSide - devQ) % 4;
    return off < 0 ? off + 4 : off;
}

inline int predictedSceneSideForDeviceOrientation(int deviceOrientation, int deviceToSceneOffset) {
    if (deviceToSceneOffset < 0 || deviceToSceneOffset > 3) return -1;
    int devQ = clockwiseQuarterForDeviceOrientation(deviceOrientation);
    if (devQ < 0) return -1;
    return (devQ + deviceToSceneOffset) % 4;
}

// Only lock the scene's interface orientation when the container is genuinely wide (W >= H)
// and not actively performing a 180-degree horizontal flip. Never lock a tall/portrait scene.
inline bool shouldLockSceneOrientation(
    double containerWidth,
    double containerHeight,
    int sceneSide,
    bool unlockForHorizontalFlip
) {
    if (unlockForHorizontalFlip) return false;
    if (containerWidth <= 0.0 || containerHeight <= 0.0) return false;
    if (containerWidth < containerHeight) return false;
    if (sceneSide == 0 || sceneSide == 2) return false;
    return true;
}

// Control Center leaves the scene visible but inactive. Keep an existing phone
// lock only while the live geometry still confirms landscape.
inline bool keepInactiveLandscapeLock(
    bool isPhone, bool wasLocked, double width, double height, int liveSide, bool unlockingForFlip
) {
    return isPhone && wasLocked && settledInLandscape(width, height, liveSide)
        && shouldLockSceneOrientation(width, height, liveSide, unlockingForFlip);
}

// Returns the target wide sceneSide (1 or 3) if the physical device orientation corresponds
// to the opposite wide side (180-degree horizontal flip) or to a wide side while tall.
// Returns -1 for portrait tilts, upside-down portrait tilts, flat orientations, or same side.
inline int horizontalFlipTargetSide(
    double containerWidth,
    double containerHeight,
    int currentSceneSide,
    int deviceOrientation,
    int deviceToSceneOffset
) {
    int predictedSide = predictedSceneSideForDeviceOrientation(deviceOrientation, deviceToSceneOffset);
    if (predictedSide != 1 && predictedSide != 3) return -1;
    if (containerWidth < containerHeight) return predictedSide;
    if (currentSceneSide == predictedSide) return -1;
    return predictedSide;
}

inline int resolveTransitionSceneSide(
    int lastKnownSide,
    int liveSide,
    int deltaQuarter,
    double targetWidth,
    double targetHeight
) {
    const bool targetWide = targetWidth >= targetHeight;
    const auto matchesShape = [targetWide](int side) {
        if (side == 1 || side == 3) return targetWide;
        if (side == 0 || side == 2) return !targetWide;
        return false;
    };

    if (deltaQuarter == 0) {
        if (matchesShape(liveSide)) return liveSide;
        if (matchesShape(lastKnownSide)) return lastKnownSide;
        return liveSide >= 0 ? liveSide : lastKnownSide;
    }

    if (liveSide >= 0 && liveSide != lastKnownSide && matchesShape(liveSide)) {
        return liveSide;
    }

    if (lastKnownSide >= 0 && lastKnownSide <= 3) {
        int advanced = advanceSceneSide(lastKnownSide, deltaQuarter);
        if (matchesShape(advanced)) return advanced;
    }

    if (matchesShape(liveSide)) return liveSide;
    return liveSide >= 0 ? liveSide : lastKnownSide;
}

inline LandscapeLayout computeLandscapeLayout(
    double containerWidth,
    double containerHeight,
    int sceneSide,
    int previousWideSide,
    int previousQuarterTurn
) {
    const double maxDim = containerWidth >= containerHeight ? containerWidth : containerHeight;
    const double minDim = containerWidth >= containerHeight ? containerHeight : containerWidth;
    int wideSide = sanitizeWideSide(previousWideSide);

    if (containerWidth >= containerHeight) {
        if (sceneSide == 1 || sceneSide == 3) {
            wideSide = sceneSide;
        }
        return LandscapeLayout{maxDim, minDim, 0, wideSide};
    }

    int turn;
    if (sceneSide == 0 || sceneSide == 2) {
        turn = signedQuarterTurn(wideSide - sceneSide);
    } else if (previousQuarterTurn == -1 || previousQuarterTurn == 1) {
        turn = previousQuarterTurn;
    } else {
        turn = 1;
    }
    return LandscapeLayout{maxDim, minDim, turn, wideSide};
}

}  // namespace bpp

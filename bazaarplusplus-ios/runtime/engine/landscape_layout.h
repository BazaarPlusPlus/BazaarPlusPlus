#pragma once

namespace bpp {

struct LandscapeLayout {
    double canvasWidth;
    double canvasHeight;
    int quarterTurn;
    int lastWideSide;
};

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

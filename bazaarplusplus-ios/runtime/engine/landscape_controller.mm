#if PLATFORM_IOS

#import <UIKit/UIKit.h>
#import <objc/runtime.h>
#include <atomic>
#import <cmath>

#import "UnityAppController.h"
#import "UnityAppController+Rendering.h"
#import "Unity/UnityInterface.h"
#import "UI/UnityAppController+ViewHandling.h"
#import "UI/UnityView.h"
#import "UI/UnityViewControllerBase.h"
#import "UI/OrientationSupport.h"
#import "Unity/DisplayManager.h"
#import "PluginBase/UnityViewControllerListener.h"

#include "landscape_layout.h"

@interface UnityAppController (BPPLandscapePrivate)
- (void)updateAppOrientation:(UIInterfaceOrientation)orientation;
@end

static int bppSideForInterfaceOrientation(UIInterfaceOrientation orientation) {
    switch (orientation) {
        case UIInterfaceOrientationPortrait:            return 0;
        case UIInterfaceOrientationLandscapeRight:      return 1;
        case UIInterfaceOrientationPortraitUpsideDown:  return 2;
        case UIInterfaceOrientationLandscapeLeft:       return 3;
        default:                                        return -1;
    }
}

static UIInterfaceOrientation bppInterfaceOrientationForWideSide(int side) {
    return side == 3 ? UIInterfaceOrientationLandscapeLeft : UIInterfaceOrientationLandscapeRight;
}

static UIInterfaceOrientation bppNormalizeLandscapeOrientation(
    UIInterfaceOrientation candidate,
    UIInterfaceOrientation fallback
) {
    if (candidate == UIInterfaceOrientationLandscapeLeft || candidate == UIInterfaceOrientationLandscapeRight) {
        return candidate;
    }
    return (fallback == UIInterfaceOrientationLandscapeLeft || fallback == UIInterfaceOrientationLandscapeRight)
        ? fallback
        : UIInterfaceOrientationLandscapeRight;
}

static int bppSideForWindowScene(UIWindowScene *scene) {
    if (!scene) return -1;
    UIInterfaceOrientation orientation = UIInterfaceOrientationUnknown;
    if (@available(iOS 26.0, *)) {
        orientation = scene.effectiveGeometry.interfaceOrientation;
    } else {
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
        orientation = scene.interfaceOrientation;
#pragma clang diagnostic pop
    }
    return bppSideForInterfaceOrientation(orientation);
}

static int bppQuarterDeltaFromTransform(CGAffineTransform transform) {
    return (int)llround(atan2((double)transform.b, (double)transform.a) / M_PI_2);
}

static std::atomic<float> gBppBackbufferScaleRatio{1.0f};

extern "C" __attribute__((visibility("default"), used))
float bpp_ios_backbuffer_scale_ratio(void) {
    float r = gBppBackbufferScaleRatio.load(std::memory_order_relaxed);
    return (r > 0.0f && r <= 1.0f && std::isfinite(r)) ? r : 1.0f;
}

@interface BPPLandscapeUnityView : UnityView
@property (nonatomic, assign) BOOL needsSurfaceRecreateOnActive;
@property (nonatomic, assign) UIInterfaceOrientation preferredLandscapeOrientation;
- (BOOL)bppApplyBackbufferScaleForNativeScale:(CGFloat)nativeScale;
@end

@implementation BPPLandscapeUnityView

- (void)recreateRenderingSurface {
    UnityAppController *controller = GetAppController();
    if (bpp::shouldDeferUnitySurfaceWork(controller.unityUsesMetalDisplayLink, controller.didResignActive)) {
        _needsSurfaceRecreateOnActive = YES;
        return;
    }
    _needsSurfaceRecreateOnActive = NO;
    [super recreateRenderingSurface];
}

- (id)initWithFrame:(CGRect)frame scaleFactor:(CGFloat)scale {
    _preferredLandscapeOrientation = UIInterfaceOrientationLandscapeRight;
    if ((self = [super initWithFrame:frame scaleFactor:scale])) {
        [super willRotateToOrientation:_preferredLandscapeOrientation
                       fromOrientation:UIInterfaceOrientationUnknown];
    }
    return self;
}

- (BOOL)bppApplyBackbufferScaleForNativeScale:(CGFloat)nativeScale {
    CGSize size = self.bounds.size;
    if (size.width <= 0.0 || size.height <= 0.0 || nativeScale <= 0.0 || !std::isfinite(nativeScale)) {
        return NO;
    }
    double capped = bpp::computeBackbufferScale(size.width, size.height, nativeScale);
    bpp::PixelSize currentPx = bpp::computeBackbufferPixelSize(size.width, size.height, self.contentScaleFactor);
    bpp::PixelSize targetPx = bpp::computeBackbufferPixelSize(size.width, size.height, capped);
    BOOL needsUpdate = fabs(self.contentScaleFactor - (CGFloat)capped) > 0.0005
        || fabs(currentPx.width - targetPx.width) > 0.5
        || fabs(currentPx.height - targetPx.height) > 0.5
        || (currentPx.width * currentPx.height > bpp::kMaxBackbufferPixels);
    if (needsUpdate) {
        [super setContentScaleFactor:(CGFloat)capped];
    }
    double ratio = bpp::computeBackbufferScaleRatio(self.contentScaleFactor, nativeScale);
    gBppBackbufferScaleRatio.store((float)ratio, std::memory_order_relaxed);
    return needsUpdate;
}

- (void)setContentScaleFactor:(CGFloat)contentScaleFactor {
    CGSize size = self.bounds.size;
    if (size.width <= 0.0 || size.height <= 0.0) {
        if (contentScaleFactor > 0.0 && std::isfinite(contentScaleFactor)) {
            [super setContentScaleFactor:contentScaleFactor];
        }
        return;
    }
    UIScreen *screen = self.window.windowScene.screen ?: [UIScreen mainScreen];
    CGFloat screenScale = UnityScreenScaleFactor(screen);
    CGFloat nativeScale = (screenScale > 0.0 && std::isfinite(screenScale)) ? screenScale : contentScaleFactor;
    CGFloat requested = (contentScaleFactor > 0.0 && std::isfinite(contentScaleFactor)) ? contentScaleFactor : nativeScale;
    double capped = bpp::computeBackbufferScale(size.width, size.height, requested);
    [super setContentScaleFactor:(CGFloat)capped];
    double ratio = bpp::computeBackbufferScaleRatio(self.contentScaleFactor, nativeScale);
    gBppBackbufferScaleRatio.store((float)ratio, std::memory_order_relaxed);
}

- (void)willRotateToOrientation:(UIInterfaceOrientation)toOrientation
                fromOrientation:(UIInterfaceOrientation)fromOrientation {
    UIInterfaceOrientation normalized = bppNormalizeLandscapeOrientation(
        toOrientation, self.preferredLandscapeOrientation);
    [super willRotateToOrientation:normalized fromOrientation:UIInterfaceOrientationUnknown];
}

@end

@interface BPPLandscapeContainerView : UIView
@property (nonatomic, strong, readonly) BPPLandscapeUnityView *unityView;
@property (nonatomic, readonly) UIInterfaceOrientation preferredLandscapeOrientation;
@property (nonatomic, readonly) BOOL shouldLockOrientation;
@property (nonatomic, weak) UIViewController *ownerViewController;

- (instancetype)initWithFrame:(CGRect)frame unityView:(BPPLandscapeUnityView *)unityView;
- (void)syncWithWindowScene:(UIWindowScene *)scene notifyUnity:(BOOL)notifyUnity;
- (void)beginTransitionToSize:(CGSize)size transform:(CGAffineTransform)transform;
- (void)applyTransitionLayout;
- (void)endTransitionAndSync;
- (void)resetPortraitRecoveryBudget;
- (void)bppHandleDidEnterBackground;
@end

@implementation BPPLandscapeContainerView {
    int _lastWideSide;
    int _lastSceneSide;
    int _lastQuarterTurn;
    int _deviceToSceneOffset;
    double _calibratedLongEdge;
    BOOL _inTransition;
    BOOL _portraitRecoveryInFlight;
    int _portraitRecoveryAttempts;
    NSUInteger _portraitRecoveryGeneration;
    CGSize _transitionSize;
    int _transitionSceneSide;
    BOOL _unlockForFlip;
    int _flipTargetSide;
    NSUInteger _flipGeneration;
    BOOL _observingDeviceOrientation;
    BOOL _lastPrefersLocked;
    CGSize _lastNotifiedPixelSize;
    CGSize _lastLoggedContainerSize;
    CGFloat _lastLoggedScale;
    int _lastLoggedSide;
    int _lastLoggedTurn;
    int _lastLoggedWide;
    int _lastLoggedLocked;
    int _lastLoggedOffset;
}

- (instancetype)initWithFrame:(CGRect)frame unityView:(BPPLandscapeUnityView *)unityView {
    if ((self = [super initWithFrame:frame])) {
        _unityView = unityView;
        _lastWideSide = 1;
        _lastSceneSide = -1;
        _lastQuarterTurn = 0;
        _deviceToSceneOffset = -1;
        _calibratedLongEdge = 0.0;
        _flipTargetSide = -1;
        _lastNotifiedPixelSize = CGSizeZero;
        _lastLoggedScale = -1.0;
        _lastLoggedSide = -2;
        _lastLoggedTurn = -2;
        _lastLoggedWide = -2;
        _lastLoggedLocked = -2;
        _lastLoggedOffset = -2;
        self.backgroundColor = UIColor.blackColor;
        self.clipsToBounds = YES;
        self.autoresizingMask = UIViewAutoresizingFlexibleWidth | UIViewAutoresizingFlexibleHeight;
        _unityView.autoresizingMask = UIViewAutoresizingNone;
        [self addSubview:_unityView];
        if (@available(iOS 26.0, *)) {
            _observingDeviceOrientation = YES;
            [[UIDevice currentDevice] beginGeneratingDeviceOrientationNotifications];
            [[NSNotificationCenter defaultCenter] addObserver:self
                                                     selector:@selector(handleDeviceOrientationDidChange:)
                                                         name:UIDeviceOrientationDidChangeNotification
                                                       object:nil];
        }
    }
    return self;
}

- (void)dealloc {
    if (_observingDeviceOrientation) {
        [[NSNotificationCenter defaultCenter] removeObserver:self
                                                        name:UIDeviceOrientationDidChangeNotification
                                                      object:nil];
        [[UIDevice currentDevice] endGeneratingDeviceOrientationNotifications];
    }
}

- (UIInterfaceOrientation)preferredLandscapeOrientation {
    return bppInterfaceOrientationForWideSide(_lastWideSide);
}

- (BOOL)shouldLockOrientation {
    CGSize size = self.bounds.size;
    UIWindowScene *scene = self.window.windowScene;
    int liveSide = bppSideForWindowScene(scene);
    if (scene.activationState == UISceneActivationStateForegroundInactive) {
        return bpp::keepInactiveLandscapeLock(
            UIDevice.currentDevice.userInterfaceIdiom == UIUserInterfaceIdiomPhone,
            _lastPrefersLocked, size.width, size.height, liveSide, _unlockForFlip);
    }
    if (scene.activationState != UISceneActivationStateForegroundActive) return NO;
    int effectiveSide = liveSide >= 0 ? liveSide : _lastSceneSide;
    return bpp::shouldLockSceneOrientation(size.width, size.height, effectiveSide, _unlockForFlip);
}

- (void)refreshOrientationLockPreferenceIfNeeded {
    if (@available(iOS 26.0, *)) {
        BOOL desired = self.shouldLockOrientation;
        if (desired != _lastPrefersLocked) {
            _lastPrefersLocked = desired;
            [self.ownerViewController setNeedsUpdateOfPrefersInterfaceOrientationLocked];
        }
    }
}

- (void)maybeCalibrateDeviceOffsetForSize:(CGSize)size sceneSide:(int)sceneSide isSystemLocked:(BOOL)isSystemLocked {
    double longEdge = MAX(size.width, size.height);
    if (_calibratedLongEdge > 0.0 && fabs(longEdge - _calibratedLongEdge) > 20.0) {
        // Switched between Duo outer and inner displays (different panel nativeRotation).
        _deviceToSceneOffset = -1;
        _calibratedLongEdge = 0.0;
    }
    if (isSystemLocked || _unlockForFlip || _deviceToSceneOffset >= 0) {
        return;
    }
    int dev = (int)UIDevice.currentDevice.orientation;
    int calibrated = bpp::calibrateDeviceToSceneOffset(sceneSide, dev);
    if (calibrated >= 0) {
        _deviceToSceneOffset = calibrated;
        _calibratedLongEdge = longEdge;
    }
}

- (void)handleDeviceOrientationDidChange:(NSNotification *)notification {
    if (@available(iOS 26.0, *)) {
        UIWindowScene *scene = self.window.windowScene;
        if (!scene || scene.activationState != UISceneActivationStateForegroundActive) return;
        CGSize size = self.bounds.size;
        int liveSide = bppSideForWindowScene(scene);
        BOOL isLocked = scene.effectiveGeometry.isInterfaceOrientationLocked;
        [self maybeCalibrateDeviceOffsetForSize:size sceneSide:liveSide isSystemLocked:isLocked];
        if (_deviceToSceneOffset < 0) return;

        int dev = (int)UIDevice.currentDevice.orientation;
        int targetSide = bpp::horizontalFlipTargetSide(size.width, size.height, liveSide, dev, _deviceToSceneOffset);
        if (targetSide < 0) {
            int predicted = bpp::predictedSceneSideForDeviceOrientation(dev, _deviceToSceneOffset);
            if (_unlockForFlip && (predicted == 1 || predicted == 3) && predicted == liveSide && size.width >= size.height) {
                _unlockForFlip = NO;
                _flipTargetSide = -1;
                [self refreshOrientationLockPreferenceIfNeeded];
            }
            return;
        }
        if (_unlockForFlip && _flipTargetSide == targetSide) {
            return;
        }

        // Physical device rotated 180 degrees to the opposite wide side: unlock briefly so iOS
        // natively performs the 180-degree horizontal flip, then re-lock on arrival.
        _unlockForFlip = YES;
        _flipTargetSide = targetSide;
        NSUInteger gen = ++_flipGeneration;
        _lastPrefersLocked = NO;
        [self.ownerViewController setNeedsUpdateOfPrefersInterfaceOrientationLocked];

        __weak BPPLandscapeContainerView *weakSelf = self;
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(1.0 * NSEC_PER_SEC)), dispatch_get_main_queue(), ^{
            BPPLandscapeContainerView *strongSelf = weakSelf;
            if (!strongSelf || strongSelf->_flipGeneration != gen) return;
            strongSelf->_unlockForFlip = NO;
            strongSelf->_flipTargetSide = -1;
            [strongSelf refreshOrientationLockPreferenceIfNeeded];
        });
    }
}

- (void)resetPortraitRecoveryBudget {
    _portraitRecoveryInFlight = NO;
    _portraitRecoveryAttempts = 0;
    ++_portraitRecoveryGeneration;
}

- (void)bppHandleDidEnterBackground {
    [self resetPortraitRecoveryBudget];
    ++_flipGeneration;
    _unlockForFlip = NO;
    _flipTargetSide = -1;
    [self refreshOrientationLockPreferenceIfNeeded];
}

- (void)maybeRequestLandscapeGeometryForScene:(UIWindowScene *)scene {
    int side = bppSideForWindowScene(scene);
    if (!bpp::shouldRequestLandscapeSceneGeometry(
            side, scene.activationState == UISceneActivationStateForegroundActive,
            _inTransition, _portraitRecoveryInFlight, _portraitRecoveryAttempts)) return;

    if (@available(iOS 16.0, *)) {
        _portraitRecoveryInFlight = YES;
        ++_portraitRecoveryAttempts;
        NSUInteger gen = ++_portraitRecoveryGeneration;
        [self refreshOrientationLockPreferenceIfNeeded];
        [self.ownerViewController setNeedsUpdateOfSupportedInterfaceOrientations];
        NSLog(@"[BppOrient] requestGeometry side=%d attempt=%d", side, _portraitRecoveryAttempts);
        __weak BPPLandscapeContainerView *weakSelf = self;
        UIWindowSceneGeometryPreferencesIOS *preferences = [[UIWindowSceneGeometryPreferencesIOS alloc]
            initWithInterfaceOrientations:UIInterfaceOrientationMaskLandscape];
        [scene requestGeometryUpdateWithPreferences:preferences errorHandler:^(NSError *error) {
            BPPLandscapeContainerView *container = weakSelf;
            if (!container || container->_portraitRecoveryGeneration != gen) return;
            container->_portraitRecoveryInFlight = NO;
            NSLog(@"[BppOrient] requestGeometry failed: %@", error);
        }];

        // UIKit has no success callback. Recheck the live scene once the rotation has had time to start.
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW, NSEC_PER_SEC / 4), dispatch_get_main_queue(), ^{
            BPPLandscapeContainerView *container = weakSelf;
            if (!container || container->_portraitRecoveryGeneration != gen) return;
            container->_portraitRecoveryInFlight = NO;
            [container maybeRequestLandscapeGeometryForScene:container.window.windowScene];
        });
    }
}

- (void)applyLayoutForSize:(CGSize)size sceneSide:(int)sceneSide notifyUnity:(BOOL)notifyUnity {
    if (size.width <= 0.0 || size.height <= 0.0 || !_unityView) {
        return;
    }

    BOOL isSystemLocked = NO;
    CGSize effSize = CGSizeZero;
    if (@available(iOS 26.0, *)) {
        isSystemLocked = self.window.windowScene.effectiveGeometry.isInterfaceOrientationLocked;
        effSize = self.window.windowScene.effectiveGeometry.coordinateSpace.bounds.size;
    }

    if (!_inTransition) {
        [self maybeCalibrateDeviceOffsetForSize:size sceneSide:sceneSide isSystemLocked:isSystemLocked];
    }

    bpp::LandscapeLayout layout = bpp::computeLandscapeLayout(
        size.width, size.height, sceneSide, _lastWideSide, _lastQuarterTurn);
    _lastWideSide = layout.lastWideSide;
    _lastQuarterTurn = layout.quarterTurn;
    if (sceneSide >= 0) {
        _lastSceneSide = sceneSide;
    }

    CGRect targetBounds = CGRectMake(0.0, 0.0, layout.canvasWidth, layout.canvasHeight);
    CGPoint targetCenter = CGPointMake(size.width * 0.5, size.height * 0.5);
    CGAffineTransform targetTransform = layout.quarterTurn == 0
        ? CGAffineTransformIdentity
        : CGAffineTransformMakeRotation((CGFloat)layout.quarterTurn * (CGFloat)M_PI_2);

    BOOL boundsChanged = fabs(_unityView.bounds.size.width - targetBounds.size.width) > 0.5
        || fabs(_unityView.bounds.size.height - targetBounds.size.height) > 0.5;
    if (boundsChanged) {
        _unityView.bounds = targetBounds;
    }
    if (fabs(_unityView.center.x - targetCenter.x) > 0.5 || fabs(_unityView.center.y - targetCenter.y) > 0.5) {
        _unityView.center = targetCenter;
    }
    if (!CGAffineTransformEqualToTransform(_unityView.transform, targetTransform)) {
        _unityView.transform = targetTransform;
    }

    UIScreen *screen = self.window.windowScene.screen ?: [UIScreen mainScreen];
    CGFloat nativeScale = UnityScreenScaleFactor(screen);
    BOOL scaleChanged = [_unityView bppApplyBackbufferScaleForNativeScale:nativeScale];
    CGFloat effectiveScale = _unityView.contentScaleFactor;
    bpp::PixelSize targetPx = bpp::computeBackbufferPixelSize(
        _unityView.bounds.size.width,
        _unityView.bounds.size.height,
        effectiveScale
    );
    CGSize targetPixelSize = CGSizeMake((CGFloat)targetPx.width, (CGFloat)targetPx.height);
    BOOL pixelSizeChanged = fabs(_lastNotifiedPixelSize.width - targetPixelSize.width) > 0.5
        || fabs(_lastNotifiedPixelSize.height - targetPixelSize.height) > 0.5;

    UIInterfaceOrientation targetOrient = bppInterfaceOrientationForWideSide(_lastWideSide);
    _unityView.preferredLandscapeOrientation = targetOrient;

    if (!_inTransition) {
        if (_unlockForFlip && size.width >= size.height && sceneSide == _flipTargetSide) {
            _unlockForFlip = NO;
            _flipTargetSide = -1;
        }
        [self refreshOrientationLockPreferenceIfNeeded];
        if (bpp::settledInLandscape(size.width, size.height, sceneSide)) {
            [self resetPortraitRecoveryBudget];
        } else {
            [self maybeRequestLandscapeGeometryForScene:self.window.windowScene];
        }
    }

    if (notifyUnity) {
        UnityAppController *controller = GetAppController();
        if (bpp::shouldDeferUnitySurfaceWork(controller.unityUsesMetalDisplayLink, controller.didResignActive)) {
            _lastNotifiedPixelSize = CGSizeZero;
        } else if (controller && controller.engineLoadState >= kUnityEngineLoadStateAppReady) {
            ScreenOrientation expectedUnityOrient = ConvertToUnityScreenOrientation(targetOrient);
            if (_unityView.contentOrientation != expectedUnityOrient) {
                [controller updateAppOrientation:targetOrient];
                _lastNotifiedPixelSize = targetPixelSize;
            } else if (boundsChanged || scaleChanged || pixelSizeChanged) {
                [_unityView updateLayerDrawableSizeFromBounds];
                [_unityView updateUnityBackbufferSize];
                _lastNotifiedPixelSize = targetPixelSize;
            }
        }
    }

    int isLocked = isSystemLocked ? 1 : 0;
    if (fabs(_lastLoggedContainerSize.width - size.width) > 0.5
        || fabs(_lastLoggedContainerSize.height - size.height) > 0.5
        || fabs(_lastLoggedScale - effectiveScale) > 0.002
        || _lastLoggedSide != sceneSide
        || _lastLoggedTurn != layout.quarterTurn
        || _lastLoggedWide != _lastWideSide
        || _lastLoggedLocked != isLocked
        || _lastLoggedOffset != _deviceToSceneOffset) {
        _lastLoggedContainerSize = size;
        _lastLoggedScale = effectiveScale;
        _lastLoggedSide = sceneSide;
        _lastLoggedTurn = layout.quarterTurn;
        _lastLoggedWide = _lastWideSide;
        _lastLoggedLocked = isLocked;
        _lastLoggedOffset = _deviceToSceneOffset;
        NSLog(@"[BppOrient] container=%.0fx%.0f eff=%.0fx%.0f side=%d dev=%ld off=%d locked=%d prefLock=%d flip=%d canvas=%.0fx%.0f scale=%.3f/%.1f px=%.0fx%.0f turn=%d wide=%d",
              size.width, size.height, effSize.width, effSize.height,
              sceneSide, (long)UIDevice.currentDevice.orientation, _deviceToSceneOffset,
              isLocked, self.shouldLockOrientation ? 1 : 0, _unlockForFlip ? 1 : 0,
              layout.canvasWidth, layout.canvasHeight,
              effectiveScale, nativeScale, targetPixelSize.width, targetPixelSize.height,
              layout.quarterTurn, _lastWideSide);
    }
}

- (void)syncWithWindowScene:(UIWindowScene *)scene notifyUnity:(BOOL)notifyUnity {
    if (_inTransition) return;
    UIWindowScene *effectiveScene = scene ?: self.window.windowScene;
    [self applyLayoutForSize:self.bounds.size
                   sceneSide:bppSideForWindowScene(effectiveScene)
                 notifyUnity:notifyUnity];
}

- (void)beginTransitionToSize:(CGSize)size transform:(CGAffineTransform)transform {
    int liveSide = bppSideForWindowScene(self.window.windowScene);
    int delta = bppQuarterDeltaFromTransform(transform);
    _transitionSceneSide = bpp::resolveTransitionSceneSide(
        _lastSceneSide, liveSide, delta, size.width, size.height);
    _transitionSize = size;
    _inTransition = YES;
}

- (void)applyTransitionLayout {
    if (!_inTransition) return;
    [self applyLayoutForSize:_transitionSize sceneSide:_transitionSceneSide notifyUnity:NO];
}

- (void)endTransitionAndSync {
    _inTransition = NO;
    [self syncWithWindowScene:self.window.windowScene notifyUnity:YES];
}

- (void)layoutSubviews {
    [super layoutSubviews];
    if (_inTransition) {
        [self applyLayoutForSize:self.bounds.size sceneSide:_transitionSceneSide notifyUnity:NO];
    } else {
        [self syncWithWindowScene:self.window.windowScene notifyUnity:YES];
    }
}

- (void)didMoveToWindow {
    [super didMoveToWindow];
    if (self.window) {
        [self syncWithWindowScene:self.window.windowScene notifyUnity:YES];
    }
}

@end

@interface BPPLandscapeViewController : UnityDefaultViewController
@end

@implementation BPPLandscapeViewController

- (BPPLandscapeContainerView *)landscapeContainer {
    return [self.viewIfLoaded isKindOfClass:[BPPLandscapeContainerView class]]
        ? (BPPLandscapeContainerView *)self.viewIfLoaded
        : nil;
}

- (NSUInteger)supportedInterfaceOrientations {
    if (UIDevice.currentDevice.userInterfaceIdiom == UIUserInterfaceIdiomPad) {
        return UIInterfaceOrientationMaskAll;
    }
    return UIInterfaceOrientationMaskLandscape;
}

- (UIInterfaceOrientation)preferredInterfaceOrientationForPresentation {
    BPPLandscapeContainerView *container = self.landscapeContainer;
    return container ? container.preferredLandscapeOrientation : UIInterfaceOrientationLandscapeRight;
}

- (BOOL)prefersInterfaceOrientationLocked API_AVAILABLE(ios(26.0)) {
    BPPLandscapeContainerView *container = self.landscapeContainer;
    return container ? container.shouldLockOrientation : NO;
}

- (void)viewDidAppear:(BOOL)animated {
    [super viewDidAppear:animated];
    [self.landscapeContainer syncWithWindowScene:self.view.window.windowScene notifyUnity:YES];
    if (@available(iOS 26.0, *)) {
        [self setNeedsUpdateOfPrefersInterfaceOrientationLocked];
    }
}

- (void)viewWillTransitionToSize:(CGSize)size
       withTransitionCoordinator:(id<UIViewControllerTransitionCoordinator>)coordinator {
    // Bypass UnityDefaultViewController's relative orientation math and 150ms render skip;
    // the container keeps the Unity canvas landscape across tall/wide window transitions.
    typedef void (*TransitionIMP)(id, SEL, CGSize, id<UIViewControllerTransitionCoordinator>);
    TransitionIMP baseImpl = (TransitionIMP)[UnityViewControllerBase instanceMethodForSelector:_cmd];
    if (baseImpl) {
        baseImpl(self, _cmd, size, coordinator);
    }

    BPPLandscapeContainerView *container = self.landscapeContainer;
    if (!container) return;

    if (!coordinator) {
        [container endTransitionAndSync];
        return;
    }

    [container beginTransitionToSize:size transform:coordinator.targetTransform];
    __weak BPPLandscapeContainerView *weakContainer = container;
    [coordinator animateAlongsideTransition:^(id<UIViewControllerTransitionCoordinatorContext> context) {
        [weakContainer applyTransitionLayout];
    } completion:^(id<UIViewControllerTransitionCoordinatorContext> context) {
        [weakContainer endTransitionAndSync];
    }];
}

@end

@interface BPPUnityAppController : UnityAppController
- (void)bppSyncLandscapeLayoutForScene:(UIWindowScene *)scene resetRecovery:(BOOL)resetRecovery;
@end

@implementation BPPUnityAppController

- (void)applicationWillResignActive:(UIApplication *)application {
    bpp::resignActive(self.unityUsesMetalDisplayLink, ^{
        [self pauseDisplayLink];
        NSLog(@"[BppOrient] applicationWillResignActive paused CADisplayLink");
    }, ^{
        if (self.engineLoadState >= kUnityEngineLoadStateAppReady) UnityFinishRendering();
    }, ^{
        [super applicationWillResignActive:application];
    });
}

- (void)applicationDidBecomeActive:(UIApplication *)application {
    bpp::becomeActive(^{
        [super applicationDidBecomeActive:application];
    }, ^{
        if ([_unityView isKindOfClass:[BPPLandscapeUnityView class]]
                && ((BPPLandscapeUnityView *)_unityView).needsSurfaceRecreateOnActive) {
            [_unityView recreateRenderingSurfaceIfNeeded];
        }
    }, ^{
        // Dismissing Notification Center skips applicationWillEnterForeground.
        if (!self.unityUsesMetalDisplayLink && self.engineLoadState >= kUnityEngineLoadStateAppReady) {
            [self unpauseDisplayLink];
            NSLog(@"[BppOrient] applicationDidBecomeActive resumed CADisplayLink");
        }
    });
}

- (void)repaint {
    if (bpp::shouldSkipCadisplayLinkRepaint(self.unityUsesMetalDisplayLink, self.didResignActive, UnityIsPaused())) {
        return;
    }
    [super repaint];
}

- (void)bppHandleDidEnterBackground {
    if ([_rootView isKindOfClass:[BPPLandscapeContainerView class]]) {
        [(BPPLandscapeContainerView *)_rootView bppHandleDidEnterBackground];
    }
}

- (UnityView *)createUnityView {
    UIScreen *screen = self.window.windowScene.screen ?: [UIScreen mainScreen];
    CGSize size = self.window.bounds.size;
    if (size.width <= 0.0 || size.height <= 0.0) {
        size = screen.bounds.size;
    }
    CGFloat maxDim = MAX(size.width, size.height);
    CGFloat minDim = MIN(size.width, size.height);
    CGFloat nativeScale = UnityScreenScaleFactor(screen);
    CGFloat scale = (CGFloat)bpp::computeBackbufferScale(maxDim, minDim, nativeScale);
    return [[BPPLandscapeUnityView alloc] initWithFrame:CGRectMake(0.0, 0.0, maxDim, minDim)
                                            scaleFactor:scale];
}

- (UIViewController *)createUnityViewControllerDefault {
    BOOL handleFixed = NO;
    if (@available(iOS 16.0, *)) {
        handleFixed = YES;
    }
    BPPLandscapeViewController *controller =
        [[BPPLandscapeViewController alloc] initShouldHandleFixedOrientation:handleFixed];
    controller.notificationDelegate = [[UnityViewControllerNotificationsDefaultSender alloc] init];
    return controller;
}

- (void)willStartWithViewController:(UIViewController *)controller {
    CGRect initialBounds = self.window.bounds;
    if (initialBounds.size.width <= 0.0 || initialBounds.size.height <= 0.0) {
        initialBounds = (self.window.windowScene.screen ?: [UIScreen mainScreen]).bounds;
    }
    BPPLandscapeContainerView *container =
        [[BPPLandscapeContainerView alloc] initWithFrame:initialBounds
                                               unityView:(BPPLandscapeUnityView *)_unityView];
    container.ownerViewController = controller;
    _rootController.view = _rootView = container;
    [container syncWithWindowScene:self.window.windowScene notifyUnity:NO];
}

- (void)bppSyncLandscapeLayoutForScene:(UIWindowScene *)scene resetRecovery:(BOOL)resetRecovery {
    if ([_rootView isKindOfClass:[BPPLandscapeContainerView class]]) {
        BPPLandscapeContainerView *container = (BPPLandscapeContainerView *)_rootView;
        if (resetRecovery) [container resetPortraitRecoveryBudget];
        [container syncWithWindowScene:scene notifyUnity:YES];
    }
    if (@available(iOS 26.0, *)) {
        [self.rootViewController setNeedsUpdateOfPrefersInterfaceOrientationLocked];
    }
}

@end

IMPL_APP_CONTROLLER_SUBCLASS(BPPUnityAppController)

#endif  // PLATFORM_IOS

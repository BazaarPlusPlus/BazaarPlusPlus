#import <UIKit/UIKit.h>
#import <UnityFramework/UnityFramework.h>
#import <mach-o/ldsyms.h>
#import <objc/runtime.h>

static int savedArgc;
static char **savedArgv;
static UnityFramework *engine;
static BOOL gAllowOrientationTransition = NO;

static UIInterfaceOrientationMask bppSupportedLandscape(id self, SEL _cmd) {
    return UIInterfaceOrientationMaskLandscape;
}

static UIInterfaceOrientation bppPreferredLandscape(id self, SEL _cmd) {
    return UIInterfaceOrientationLandscapeRight;
}

static UIInterfaceOrientation bppLandscapeForDeviceOrientation(UIDeviceOrientation deviceOrientation) {
    switch (deviceOrientation) {
        case UIDeviceOrientationLandscapeLeft:
            return UIInterfaceOrientationLandscapeRight;
        case UIDeviceOrientationLandscapeRight:
            return UIInterfaceOrientationLandscapeLeft;
        default:
            return UIInterfaceOrientationUnknown;
    }
}

static BOOL bppPrefersOrientationLocked(id self, SEL _cmd) {
    if (gAllowOrientationTransition) {
        return NO;
    }
    if (@available(iOS 26.0, *)) {
        UIWindowScene *ws = ((UIViewController *)self).viewIfLoaded.window.windowScene;
        if (ws && UIInterfaceOrientationIsPortrait(ws.effectiveGeometry.interfaceOrientation)) {
            return NO;
        }
    }
    return YES;
}

static void bppLockUnityViewControllersToLandscape(void) {
    const char *maskTypes = [NSString stringWithFormat:@"%s@:", @encode(UIInterfaceOrientationMask)].UTF8String;
    const char *orientTypes = [NSString stringWithFormat:@"%s@:", @encode(UIInterfaceOrientation)].UTF8String;
    const char *boolTypes = [NSString stringWithFormat:@"%s@:", @encode(BOOL)].UTF8String;
    for (NSString *name in @[@"UnityViewControllerBase", @"UnityDefaultViewController", @"UnityFixedOrientationViewController"]) {
        Class cls = NSClassFromString(name);
        if (!cls) continue;
        class_replaceMethod(cls, @selector(supportedInterfaceOrientations), (IMP)bppSupportedLandscape, maskTypes);
        class_replaceMethod(cls, @selector(preferredInterfaceOrientationForPresentation), (IMP)bppPreferredLandscape, orientTypes);
        if (@available(iOS 26.0, *)) {
            class_replaceMethod(cls, @selector(prefersInterfaceOrientationLocked), (IMP)bppPrefersOrientationLocked, boolTypes);
        }
    }
}

@protocol BPPFoldGuarding <NSObject>
- (instancetype)initWithScene:(UIWindowScene *)scene hingeView:(UIView *)view pause:(void (^)(BOOL))pause;
@end

@interface LandscapeSplashViewController : UIViewController
@end
@implementation LandscapeSplashViewController
- (UIInterfaceOrientationMask)supportedInterfaceOrientations {
    return UIInterfaceOrientationMaskLandscape;
}
- (UIInterfaceOrientation)preferredInterfaceOrientationForPresentation {
    return UIInterfaceOrientationLandscapeRight;
}
- (BOOL)prefersInterfaceOrientationLocked API_AVAILABLE(ios(26.0)) {
    return bppPrefersOrientationLocked(self, _cmd);
}
@end

@interface GameScene : UIResponder <UIWindowSceneDelegate>
@property(nonatomic, strong) UIWindow *window;
@property(nonatomic, strong) id<BPPFoldGuarding> foldGuard;
@property(nonatomic, strong) UIActivityIndicatorView *loading;
@property(nonatomic, assign) BOOL landscapeRequestInFlight;
@property(nonatomic, assign) UIInterfaceOrientation pendingLandscapeOrientation;
@property(nonatomic, assign) NSUInteger transitionToken;
@property(nonatomic, assign) BOOL observingDeviceOrientation;
@end

@implementation GameScene
- (void)refreshOrientationPreferences {
    if (@available(iOS 16.0, *)) {
        [self.window.rootViewController setNeedsUpdateOfSupportedInterfaceOrientations];
        if (@available(iOS 26.0, *)) {
            [self.window.rootViewController setNeedsUpdateOfPrefersInterfaceOrientationLocked];
        }
        if (engine) {
            UIViewController *unityVC = [(id)engine.appController rootViewController];
            [unityVC setNeedsUpdateOfSupportedInterfaceOrientations];
            if (@available(iOS 26.0, *)) {
                [unityVC setNeedsUpdateOfPrefersInterfaceOrientationLocked];
            }
        }
    }
}

- (void)requestMask:(UIInterfaceOrientationMask)mask onScene:(UIWindowScene *)windowScene {
    if (!windowScene || self.landscapeRequestInFlight) return;
    if (@available(iOS 16.0, *)) {
        self.landscapeRequestInFlight = YES;
        UIWindowSceneGeometryPreferencesIOS *prefs =
            [[UIWindowSceneGeometryPreferencesIOS alloc] initWithInterfaceOrientations:mask];
        __weak GameScene *weakSelf = self;
        [windowScene requestGeometryUpdateWithPreferences:prefs errorHandler:^(NSError *error) {
            weakSelf.landscapeRequestInFlight = NO;
            if (error) {
                NSLog(@"Landscape geometry request error: %@", error.localizedDescription);
                weakSelf.pendingLandscapeOrientation = UIInterfaceOrientationUnknown;
                gAllowOrientationTransition = NO;
                [weakSelf refreshOrientationPreferences];
            }
        }];
        dispatch_async(dispatch_get_main_queue(), ^{ weakSelf.landscapeRequestInFlight = NO; });
    }
}

- (void)enforceLandscape:(UIWindowScene *)windowScene {
    if (!windowScene) return;
    [self refreshOrientationPreferences];
    if (@available(iOS 16.0, *)) {
        BOOL needsUpdate = YES;
        if (@available(iOS 26.0, *)) {
            UIInterfaceOrientation orientation = windowScene.effectiveGeometry.interfaceOrientation;
            needsUpdate = orientation == UIInterfaceOrientationUnknown || UIInterfaceOrientationIsPortrait(orientation);
        }
        if (!needsUpdate) return;
        UIInterfaceOrientation desired = bppLandscapeForDeviceOrientation(UIDevice.currentDevice.orientation);
        UIInterfaceOrientationMask mask =
            desired != UIInterfaceOrientationUnknown ? (1UL << desired) : UIInterfaceOrientationMaskLandscape;
        [self requestMask:mask onScene:windowScene];
    }
}

- (void)handleDeviceOrientationDidChange:(NSNotification *)notification {
    if (@available(iOS 26.0, *)) {
        UIWindowScene *windowScene = self.window.windowScene;
        if (!windowScene || windowScene.activationState != UISceneActivationStateForegroundActive) return;
        UIInterfaceOrientation desired = bppLandscapeForDeviceOrientation(UIDevice.currentDevice.orientation);
        if (desired == UIInterfaceOrientationUnknown) return;
        UIInterfaceOrientation current = windowScene.effectiveGeometry.interfaceOrientation;
        if (desired == current) {
            if (self.pendingLandscapeOrientation != UIInterfaceOrientationUnknown || gAllowOrientationTransition) {
                self.pendingLandscapeOrientation = UIInterfaceOrientationUnknown;
                gAllowOrientationTransition = NO;
                [self refreshOrientationPreferences];
            }
            return;
        }
        self.pendingLandscapeOrientation = desired;
        gAllowOrientationTransition = YES;
        NSUInteger token = ++self.transitionToken;
        [self refreshOrientationPreferences];
        __weak GameScene *weakSelf = self;
        dispatch_async(dispatch_get_main_queue(), ^{
            GameScene *strongSelf = weakSelf;
            if (!strongSelf || strongSelf.transitionToken != token) return;
            [strongSelf requestMask:(1UL << desired) onScene:strongSelf.window.windowScene];
        });
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.8 * NSEC_PER_SEC)), dispatch_get_main_queue(), ^{
            GameScene *strongSelf = weakSelf;
            if (!strongSelf || strongSelf.transitionToken != token) return;
            strongSelf.pendingLandscapeOrientation = UIInterfaceOrientationUnknown;
            gAllowOrientationTransition = NO;
            [strongSelf refreshOrientationPreferences];
        });
    }
}

- (void)stopObservingDeviceOrientation {
    if (!self.observingDeviceOrientation) return;
    self.observingDeviceOrientation = NO;
    [[NSNotificationCenter defaultCenter] removeObserver:self name:UIDeviceOrientationDidChangeNotification object:nil];
    [[UIDevice currentDevice] endGeneratingDeviceOrientationNotifications];
}

- (UIInterfaceOrientationMask)supportedInterfaceOrientationsForWindowScene:(UIWindowScene *)windowScene {
    return UIInterfaceOrientationMaskLandscape;
}

- (void)windowScene:(UIWindowScene *)windowScene didUpdateEffectiveGeometry:(UIWindowSceneGeometry *)previousEffectiveGeometry API_AVAILABLE(ios(26.0)) {
    UIInterfaceOrientation orientation = windowScene.effectiveGeometry.interfaceOrientation;
    BOOL locked = windowScene.effectiveGeometry.isInterfaceOrientationLocked;
    if (UIInterfaceOrientationIsPortrait(orientation)) {
        self.pendingLandscapeOrientation = UIInterfaceOrientationUnknown;
        gAllowOrientationTransition = NO;
        [self enforceLandscape:windowScene];
        return;
    }
    if (self.pendingLandscapeOrientation != UIInterfaceOrientationUnknown) {
        if (orientation == self.pendingLandscapeOrientation) {
            self.pendingLandscapeOrientation = UIInterfaceOrientationUnknown;
            gAllowOrientationTransition = NO;
            [self refreshOrientationPreferences];
        } else if (!locked) {
            [self requestMask:(1UL << self.pendingLandscapeOrientation) onScene:windowScene];
        }
        return;
    }
    [self refreshOrientationPreferences];
}

- (void)scene:(UIScene *)scene willConnectToSession:(UISceneSession *)session options:(UISceneConnectionOptions *)options {
    UIWindowScene *windowScene = (UIWindowScene *)scene;
    self.window = [[UIWindow alloc] initWithWindowScene:windowScene];
    UIViewController *splash = [LandscapeSplashViewController new];
    splash.view.backgroundColor = UIColor.blackColor;
    self.loading = [[UIActivityIndicatorView alloc] initWithActivityIndicatorStyle:UIActivityIndicatorViewStyleLarge];
    self.loading.center = splash.view.center;
    self.loading.autoresizingMask = UIViewAutoresizingFlexibleLeftMargin | UIViewAutoresizingFlexibleRightMargin |
                               UIViewAutoresizingFlexibleTopMargin | UIViewAutoresizingFlexibleBottomMargin;
    [splash.view addSubview:self.loading];
    [self.loading startAnimating];
    self.window.rootViewController = splash;
    self.window.windowLevel = UIWindowLevelNormal + 1;
    [self.window makeKeyAndVisible];
    if (@available(iOS 26.0, *)) {
        if (!self.observingDeviceOrientation) {
            self.observingDeviceOrientation = YES;
            [[UIDevice currentDevice] beginGeneratingDeviceOrientationNotifications];
            [[NSNotificationCenter defaultCenter] addObserver:self
                                                     selector:@selector(handleDeviceOrientationDidChange:)
                                                         name:UIDeviceOrientationDidChangeNotification
                                                       object:nil];
        }
    }
    [self enforceLandscape:windowScene];
}

- (void)sceneDidBecomeActive:(UIScene *)scene {
    [self enforceLandscape:(UIWindowScene *)scene];
    [self handleDeviceOrientationDidChange:nil];
    if (engine) {
        [(id)engine.appController applicationDidBecomeActive:UIApplication.sharedApplication];
        return;
    }
    // Allow UIKit to present the spinner before Unity loads its first scene synchronously.
    [self performSelector:@selector(startUnity) withObject:nil afterDelay:0];
}

- (void)startUnity {
    NSBundle *app = NSBundle.mainBundle;
    NSString *root = [app.bundlePath stringByAppendingPathComponent:@"GameData"];
    setenv("BPP_GAME_ROOT", root.fileSystemRepresentation, 1);
    // Unity reads Application.version from the main bundle. Keep the signed plist numeric.
    NSString *version = [app objectForInfoDictionaryKey:@"BPPGameVersion"];
    @try {
        [(NSMutableDictionary *)app.infoDictionary setObject:version forKey:@"CFBundleShortVersionString"];
    } @catch (NSException *error) {
        NSLog(@"Unable to expose game version %@ to Unity: %@", version, error.reason);
    }
    NSBundle *framework = [NSBundle bundleWithPath:[app.privateFrameworksPath stringByAppendingPathComponent:@"UnityFramework.framework"]];
    [framework load];
    bppLockUnityViewControllersToLandscape();
    engine = [framework.principalClass getInstance];
    [engine setExecuteHeader:&_mh_execute_header];
    // Screen.sleepTimeout manages UIApplication.idleTimerDisabled so iOS can dim/lock when idle.
    [engine runEmbeddedWithArgc:savedArgc argv:savedArgv appLaunchOpts:nil];
    self.window.windowLevel = UIWindowLevelNormal - 1;
    [self.loading stopAnimating];
    [self enforceLandscape:self.window.windowScene];
    [self handleDeviceOrientationDidChange:nil];
    self.foldGuard = [(id<BPPFoldGuarding>)[NSClassFromString(@"BPPFoldGuard") alloc]
        initWithScene:self.window.windowScene hingeView:self.window.rootViewController.view
        pause:^(BOOL paused) { [engine pause:paused]; }];
}
- (void)sceneDidDisconnect:(UIScene *)scene { [self stopObservingDeviceOrientation]; }
- (void)dealloc { [self stopObservingDeviceOrientation]; }
- (void)sceneDidEnterBackground:(UIScene *)scene { [(id)engine.appController applicationDidEnterBackground:UIApplication.sharedApplication]; }
- (void)sceneWillEnterForeground:(UIScene *)scene { [(id)engine.appController applicationWillEnterForeground:UIApplication.sharedApplication]; }
- (void)sceneWillResignActive:(UIScene *)scene { [(id)engine.appController applicationWillResignActive:UIApplication.sharedApplication]; }
@end

@interface GameDelegate : UIResponder <UIApplicationDelegate>
@end
@implementation GameDelegate
- (UIInterfaceOrientationMask)application:(UIApplication *)application supportedInterfaceOrientationsForWindow:(UIWindow *)window {
    return UIInterfaceOrientationMaskLandscape;
}
@end

int main(int argc, char **argv) {
    savedArgc = argc;
    savedArgv = argv;
    @autoreleasepool { return UIApplicationMain(argc, argv, nil, NSStringFromClass(GameDelegate.class)); }
}

#import <UIKit/UIKit.h>
#import <UnityFramework/UnityFramework.h>
#import <mach-o/ldsyms.h>

static int savedArgc;
static char **savedArgv;
static UnityFramework *engine;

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
@end

@interface GameScene : UIResponder <UIWindowSceneDelegate>
@property(nonatomic, strong) UIWindow *window;
@property(nonatomic, strong) id<BPPFoldGuarding> foldGuard;
@property(nonatomic, strong) UIActivityIndicatorView *loading;
@property(nonatomic, assign) BOOL landscapeRequestInFlight;
@end

@implementation GameScene
- (void)enforceLandscape:(UIWindowScene *)windowScene {
    if (!windowScene) return;
    if (@available(iOS 16.0, *)) {
        [self.window.rootViewController setNeedsUpdateOfSupportedInterfaceOrientations];
        if (engine) {
            UIViewController *unityVC = [(id)engine.appController rootViewController];
            [unityVC setNeedsUpdateOfSupportedInterfaceOrientations];
        }
        BOOL needsUpdate = YES;
        if (@available(iOS 26.0, *)) {
            UIInterfaceOrientation orientation = windowScene.effectiveGeometry.interfaceOrientation;
            needsUpdate = orientation == UIInterfaceOrientationUnknown || UIInterfaceOrientationIsPortrait(orientation);
        }
        if (!needsUpdate || self.landscapeRequestInFlight) return;
        self.landscapeRequestInFlight = YES;
        UIWindowSceneGeometryPreferencesIOS *prefs =
            [[UIWindowSceneGeometryPreferencesIOS alloc] initWithInterfaceOrientations:UIInterfaceOrientationMaskLandscape];
        __weak typeof(self) weakSelf = self;
        [windowScene requestGeometryUpdateWithPreferences:prefs errorHandler:^(NSError *error) {
            weakSelf.landscapeRequestInFlight = NO;
            if (error) NSLog(@"Landscape geometry request error: %@", error.localizedDescription);
        }];
        dispatch_async(dispatch_get_main_queue(), ^{ weakSelf.landscapeRequestInFlight = NO; });
    }
}

- (UIInterfaceOrientationMask)supportedInterfaceOrientationsForWindowScene:(UIWindowScene *)windowScene {
    return UIInterfaceOrientationMaskLandscape;
}

- (void)windowScene:(UIWindowScene *)windowScene didUpdateEffectiveGeometry:(UIWindowSceneGeometry *)previousEffectiveGeometry API_AVAILABLE(ios(26.0)) {
    if (UIInterfaceOrientationIsPortrait(windowScene.effectiveGeometry.interfaceOrientation)) {
        [self enforceLandscape:windowScene];
    }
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
    [self enforceLandscape:windowScene];
}

- (void)sceneDidBecomeActive:(UIScene *)scene {
    [self enforceLandscape:(UIWindowScene *)scene];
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
    engine = [framework.principalClass getInstance];
    [engine setExecuteHeader:&_mh_execute_header];
    // Screen.sleepTimeout manages UIApplication.idleTimerDisabled so iOS can dim/lock when idle.
    [engine runEmbeddedWithArgc:savedArgc argv:savedArgv appLaunchOpts:nil];
    self.window.windowLevel = UIWindowLevelNormal - 1;
    [self.loading stopAnimating];
    [self enforceLandscape:self.window.windowScene];
    self.foldGuard = [(id<BPPFoldGuarding>)[NSClassFromString(@"BPPFoldGuard") alloc]
        initWithScene:self.window.windowScene hingeView:self.window.rootViewController.view
        pause:^(BOOL paused) { [engine pause:paused]; }];
}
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

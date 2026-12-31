#import <UIKit/UIKit.h>
#import <UnityFramework/UnityFramework.h>
#import <mach-o/ldsyms.h>
#import "GhostPushHost.h"
#include "../../runtime/engine/landscape_layout.h"

static int savedArgc;
static char **savedArgv;
static UnityFramework *engine;

@protocol BPPFoldGuarding <NSObject>
- (instancetype)initWithScene:(UIWindowScene *)scene hingeView:(UIView *)view pause:(void (^)(BOOL))pause;
@end

@protocol BPPLandscapeSyncing <NSObject>
@optional
- (void)bppSyncLandscapeLayoutForScene:(UIWindowScene *)scene resetRecovery:(BOOL)resetRecovery;
- (void)bppHandleDidEnterBackground;
@end

static UIInterfaceOrientationMask defaultOrientations(void) {
    return UIDevice.currentDevice.userInterfaceIdiom == UIUserInterfaceIdiomPad
        ? UIInterfaceOrientationMaskAll : UIInterfaceOrientationMaskLandscape;
}

@interface BPPSplashViewController : UIViewController
@end

@implementation BPPSplashViewController
- (UIInterfaceOrientationMask)supportedInterfaceOrientations {
    return defaultOrientations();
}

- (UIInterfaceOrientation)preferredInterfaceOrientationForPresentation {
    return UIInterfaceOrientationLandscapeRight;
}
@end

@interface GameScene : UIResponder <UIWindowSceneDelegate>
@property(nonatomic, strong) UIWindow *window;
@property(nonatomic, strong) id<BPPFoldGuarding> foldGuard;
@property(nonatomic, strong) UIActivityIndicatorView *loading;
@end

@implementation GameScene
- (void)scene:(UIScene *)scene willConnectToSession:(UISceneSession *)session options:(UISceneConnectionOptions *)options {
    (void)session;
    if (options.notificationResponse != nil) {
        [[BPPGhostPushHost shared] handleNotificationResponse:options.notificationResponse];
    }
    self.window = [[UIWindow alloc] initWithWindowScene:(UIWindowScene *)scene];
    UIViewController *splash = [BPPSplashViewController new];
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
}

- (void)syncLandscapeLayoutForScene:(UIScene *)scene event:(bpp::SceneEvent)event {
    if (!engine || ![scene isKindOfClass:[UIWindowScene class]]) return;
    id<BPPLandscapeSyncing> controller = (id<BPPLandscapeSyncing>)engine.appController;
    if ([controller respondsToSelector:@selector(bppSyncLandscapeLayoutForScene:resetRecovery:)]) {
        [controller bppSyncLandscapeLayoutForScene:(UIWindowScene *)scene resetRecovery:bpp::resetsPortraitRecovery(event)];
    }
}

- (void)windowScene:(UIWindowScene *)windowScene didUpdateEffectiveGeometry:(UIWindowSceneGeometry *)previousEffectiveGeometry API_AVAILABLE(ios(26.0)) {
    [self syncLandscapeLayoutForScene:windowScene event:bpp::SceneEvent::GeometryChanged];
}

- (void)sceneDidBecomeActive:(UIScene *)scene {
    if (engine) {
        [(id)engine.appController applicationDidBecomeActive:UIApplication.sharedApplication];
        [self syncLandscapeLayoutForScene:scene event:bpp::SceneEvent::BecameActive];
        return;
    }
    // Give UIKit a chance to rotate the actual scene before Unity starts.
    if (@available(iOS 16.0, *)) {
        UIWindowScene *windowScene = self.window.windowScene;
        UIViewController *splash = self.window.rootViewController;
        if (windowScene != nil && splash != nil) {
            UIInterfaceOrientation orientation;
            if (@available(iOS 26.0, *)) {
                orientation = windowScene.effectiveGeometry.interfaceOrientation;
            } else {
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
                orientation = windowScene.interfaceOrientation;
#pragma clang diagnostic pop
            }
            if (bpp::shouldRequestSplashLandscape(
                    UIDevice.currentDevice.userInterfaceIdiom == UIUserInterfaceIdiomPhone,
                    UIInterfaceOrientationIsPortrait(orientation),
                    splash.transitionCoordinator != nil)) {
                [splash setNeedsUpdateOfSupportedInterfaceOrientations];
                UIWindowSceneGeometryPreferencesIOS *preferences = [[UIWindowSceneGeometryPreferencesIOS alloc]
                    initWithInterfaceOrientations:UIInterfaceOrientationMaskLandscape];
                [windowScene requestGeometryUpdateWithPreferences:preferences errorHandler:^(NSError *error) {
                    NSLog(@"[BppOrient] splash requestGeometry failed: %@", error);
                }];
            }
        }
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
    UIWindow *splashWindow = self.window;
    UIWindow *unityWindow = engine.appController.window;
    [self.loading stopAnimating];
    if (unityWindow && unityWindow != splashWindow) {
        self.window = unityWindow;
        splashWindow.hidden = YES;
        splashWindow.rootViewController = nil;
        splashWindow.windowScene = nil;
    } else {
        self.window.windowLevel = UIWindowLevelNormal - 1;
    }
    UIView *hingeView = self.window.rootViewController.view ?: self.window;
    self.foldGuard = [(id<BPPFoldGuarding>)[NSClassFromString(@"BPPFoldGuard") alloc]
        initWithScene:self.window.windowScene hingeView:hingeView
        pause:^(BOOL paused) { [engine pause:paused]; }];
    [self syncLandscapeLayoutForScene:self.window.windowScene event:bpp::SceneEvent::Started];
}
- (void)sceneDidEnterBackground:(UIScene *)scene {
    id<BPPLandscapeSyncing> controller = (id<BPPLandscapeSyncing>)engine.appController;
    if ([controller respondsToSelector:@selector(bppHandleDidEnterBackground)]) {
        [controller bppHandleDidEnterBackground];
    }
    [(id)engine.appController applicationDidEnterBackground:UIApplication.sharedApplication];
}
- (void)sceneWillEnterForeground:(UIScene *)scene {
    [(id)engine.appController applicationWillEnterForeground:UIApplication.sharedApplication];
    [self syncLandscapeLayoutForScene:scene event:bpp::SceneEvent::EnteringForeground];
}
- (void)sceneWillResignActive:(UIScene *)scene { [(id)engine.appController applicationWillResignActive:UIApplication.sharedApplication]; }
@end

@interface GameDelegate : UIResponder <UIApplicationDelegate>
@end
@implementation GameDelegate
- (BOOL)application:(UIApplication *)application
        didFinishLaunchingWithOptions:(NSDictionary<UIApplicationLaunchOptionsKey, id> *)launchOptions {
    (void)application;
    [[BPPGhostPushHost shared] installOnLaunchWithOptions:launchOptions];
    return YES;
}

- (void)application:(UIApplication *)application
        didRegisterForRemoteNotificationsWithDeviceToken:(NSData *)deviceToken {
    (void)application;
    [[BPPGhostPushHost shared] handleDeviceTokenData:deviceToken];
}

- (void)application:(UIApplication *)application
        didFailToRegisterForRemoteNotificationsWithError:(NSError *)error {
    (void)application;
    [[BPPGhostPushHost shared] handleRemoteNotificationRegistrationError:error];
}

- (UIInterfaceOrientationMask)application:(UIApplication *)application
        supportedInterfaceOrientationsForWindow:(UIWindow *)window {
    UIViewController *root = window.rootViewController;
    return root ? root.supportedInterfaceOrientations : defaultOrientations();
}
@end

int main(int argc, char **argv) {
    savedArgc = argc;
    savedArgv = argv;
    @autoreleasepool { return UIApplicationMain(argc, argv, nil, NSStringFromClass(GameDelegate.class)); }
}

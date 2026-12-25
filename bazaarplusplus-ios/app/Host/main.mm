#import <UIKit/UIKit.h>
#import <UnityFramework/UnityFramework.h>
#import <mach-o/ldsyms.h>

static int savedArgc;
static char **savedArgv;
static UnityFramework *engine;

@protocol BPPFoldGuarding <NSObject>
- (instancetype)initWithScene:(UIWindowScene *)scene hingeView:(UIView *)view pause:(void (^)(BOOL))pause;
@end

@interface GameScene : UIResponder <UIWindowSceneDelegate>
@property(nonatomic, strong) UIWindow *window;
@property(nonatomic, strong) id<BPPFoldGuarding> foldGuard;
@property(nonatomic, strong) UIActivityIndicatorView *loading;
@end

@implementation GameScene
- (void)scene:(UIScene *)scene willConnectToSession:(UISceneSession *)session options:(UISceneConnectionOptions *)options {
    self.window = [[UIWindow alloc] initWithWindowScene:(UIWindowScene *)scene];
    UIViewController *splash = [UIViewController new];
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

- (void)sceneDidBecomeActive:(UIScene *)scene {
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

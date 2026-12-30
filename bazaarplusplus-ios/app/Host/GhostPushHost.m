#import "GhostPushHost.h"

#import <TargetConditionals.h>
#import <UIKit/UIKit.h>
#import <os/lock.h>
#include "../../runtime/bridge/ghost_push_core.h"

static int bpp_map_authorization_status(UNAuthorizationStatus status) {
    switch (status) {
        case UNAuthorizationStatusDenied:
            return BPP_GHOST_PUSH_PERMISSION_DENIED;
        case UNAuthorizationStatusAuthorized:
        case UNAuthorizationStatusProvisional:
#if TARGET_OS_IOS
        case UNAuthorizationStatusEphemeral:
#endif
            return BPP_GHOST_PUSH_PERMISSION_AUTHORIZED;
        case UNAuthorizationStatusNotDetermined:
        default:
            return BPP_GHOST_PUSH_PERMISSION_UNKNOWN;
    }
}

@implementation BPPGhostPushHost {
    os_unfair_lock _lock;
    NSString *_apnsTokenHex;
    NSString *_pendingLocator;
    NSString *_lastConsumedNotificationId;
    int _permissionState;
    BOOL _installed;
    BOOL _environmentChecked;
    BOOL _environmentSupported;
    id<NSObject> _activeObserver;
}

+ (instancetype)shared {
    static BPPGhostPushHost *instance = nil;
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        instance = [[self alloc] initPrivate];
    });
    return instance;
}

- (instancetype)initPrivate {
    self = [super init];
    if (self != nil) {
        _lock = OS_UNFAIR_LOCK_INIT;
        _permissionState = BPP_GHOST_PUSH_PERMISSION_UNKNOWN;
    }
    return self;
}

+ (BOOL)isDevelopmentProvisioningProfileData:(nullable NSData *)profileData {
    if (profileData == nil || profileData.length == 0) {
        return NO;
    }
    NSData *startTag = [@"<plist" dataUsingEncoding:NSUTF8StringEncoding];
    NSData *endTag = [@"</plist>" dataUsingEncoding:NSUTF8StringEncoding];
    NSRange startRange = [profileData rangeOfData:startTag
                                          options:0
                                            range:NSMakeRange(0, profileData.length)];
    if (startRange.location == NSNotFound) {
        return NO;
    }
    NSRange searchEnd = NSMakeRange(startRange.location, profileData.length - startRange.location);
    NSRange endRange = [profileData rangeOfData:endTag options:0 range:searchEnd];
    if (endRange.location == NSNotFound) {
        return NO;
    }
    NSUInteger plistLength = (endRange.location + endRange.length) - startRange.location;
    NSData *plistSlice = [profileData subdataWithRange:NSMakeRange(startRange.location, plistLength)];
    id parsed = [NSPropertyListSerialization propertyListWithData:plistSlice
                                                          options:NSPropertyListImmutable
                                                           format:NULL
                                                            error:nil];
    if (![parsed isKindOfClass:[NSDictionary class]]) {
        return NO;
    }
    id entitlements = ((NSDictionary *)parsed)[@"Entitlements"];
    if (![entitlements isKindOfClass:[NSDictionary class]]) {
        return NO;
    }
    id apsEnv = ((NSDictionary *)entitlements)[@"aps-environment"];
    return [apsEnv isKindOfClass:[NSString class]] &&
           [(NSString *)apsEnv isEqualToString:@"development"];
}

- (BOOL)bppIsPushEnvironmentSupported {
    os_unfair_lock_lock(&_lock);
    if (_environmentChecked) {
        BOOL supported = _environmentSupported;
        os_unfair_lock_unlock(&_lock);
        return supported;
    }
    os_unfair_lock_unlock(&_lock);

    // Development-signed builds emit sandbox APNs tokens that fail against the production APNs
    // topic unless explicitly opted into a dev server via BPP_ALLOW_DEV_APNS=1.
    BOOL supported = YES;
    NSString *allowDev = NSProcessInfo.processInfo.environment[@"BPP_ALLOW_DEV_APNS"];
    if (![allowDev isEqualToString:@"1"]) {
        NSString *profilePath = [NSBundle.mainBundle pathForResource:@"embedded"
                                                              ofType:@"mobileprovision"];
        if (profilePath != nil) {
            NSData *profileData = [NSData dataWithContentsOfFile:profilePath];
            if ([BPPGhostPushHost isDevelopmentProvisioningProfileData:profileData]) {
                supported = NO;
                NSLog(@"[BPPGhostPush] Disabled on development aps-environment unless BPP_ALLOW_DEV_APNS=1");
            }
        }
    }

    os_unfair_lock_lock(&_lock);
    _environmentChecked = YES;
    _environmentSupported = supported;
    os_unfair_lock_unlock(&_lock);
    return supported;
}

- (void)installOnLaunchWithOptions:(nullable NSDictionary *)launchOptions {
    BOOL shouldInstall = NO;
    os_unfair_lock_lock(&_lock);
    if (!_installed) {
        _installed = YES;
        shouldInstall = YES;
    }
    os_unfair_lock_unlock(&_lock);

    // Must attach before didFinishLaunchingWithOptions returns so cold-launch taps are not dropped.
    [UNUserNotificationCenter currentNotificationCenter].delegate = self;

    if (launchOptions != nil) {
        id remotePayload = launchOptions[UIApplicationLaunchOptionsRemoteNotificationKey];
        if ([remotePayload isKindOfClass:[NSDictionary class]]) {
            [self handleNotificationUserInfo:(NSDictionary *)remotePayload];
        }
    }

    if (shouldInstall) {
        __weak typeof(self) weakSelf = self;
        _activeObserver = [[NSNotificationCenter defaultCenter]
            addObserverForName:UIApplicationDidBecomeActiveNotification
                        object:nil
                         queue:[NSOperationQueue mainQueue]
                    usingBlock:^(__unused NSNotification *note) {
                        [weakSelf refreshPermissionAndRegistration];
                    }];
    }

    [self refreshPermissionAndRegistration];
}

- (void)refreshPermissionAndRegistration {
    __weak typeof(self) weakSelf = self;
    [[UNUserNotificationCenter currentNotificationCenter]
        getNotificationSettingsWithCompletionHandler:^(UNNotificationSettings *settings) {
            __strong typeof(weakSelf) strongSelf = weakSelf;
            if (strongSelf == nil) {
                return;
            }
            int mapped = bpp_map_authorization_status(settings.authorizationStatus);
            os_unfair_lock_lock(&strongSelf->_lock);
            strongSelf->_permissionState = mapped;
            os_unfair_lock_unlock(&strongSelf->_lock);

            if (mapped == BPP_GHOST_PUSH_PERMISSION_AUTHORIZED &&
                [strongSelf bppIsPushEnvironmentSupported]) {
                dispatch_async(dispatch_get_main_queue(), ^{
                    [[UIApplication sharedApplication] registerForRemoteNotifications];
                });
            }
        }];
}

- (void)handleDeviceTokenData:(NSData *)deviceToken {
    if (deviceToken == nil || deviceToken.length == 0) {
        return;
    }
    char hex[(BPP_GHOST_PUSH_MAX_TOKEN_BYTES * 2) + 1];
    size_t hexLen = bpp_ghost_push_format_token_hex(
        (const uint8_t *)deviceToken.bytes,
        (size_t)deviceToken.length,
        hex,
        sizeof(hex)
    );
    if (hexLen == 0) {
        return;
    }
    NSString *tokenString = [[NSString alloc] initWithBytes:hex
                                                     length:hexLen
                                                   encoding:NSUTF8StringEncoding];
    if (tokenString == nil) {
        return;
    }
    os_unfair_lock_lock(&_lock);
    _apnsTokenHex = tokenString;
    os_unfair_lock_unlock(&_lock);
}

- (void)handleRemoteNotificationRegistrationError:(NSError *)error {
    os_unfair_lock_lock(&_lock);
    _apnsTokenHex = nil;
    os_unfair_lock_unlock(&_lock);
    if (error == nil) {
        return;
    }
    NSLog(
        @"[BPPGhostPush] APNs registration failed domain=%@ code=%ld",
        error.domain,
        (long)error.code
    );
}

- (BOOL)handleNotificationResponse:(nullable UNNotificationResponse *)response {
    if (response == nil) {
        return NO;
    }
    if ([response.actionIdentifier isEqualToString:UNNotificationDismissActionIdentifier]) {
        return NO;
    }
    NSString *requestId = response.notification.request.identifier;
    if (requestId.length > 0) {
        os_unfair_lock_lock(&_lock);
        BOOL duplicate = [_lastConsumedNotificationId isEqualToString:requestId];
        os_unfair_lock_unlock(&_lock);
        if (duplicate) {
            return NO;
        }
    }
    BOOL accepted = [self handleNotificationUserInfo:response.notification.request.content.userInfo];
    if (accepted && requestId.length > 0) {
        os_unfair_lock_lock(&_lock);
        _lastConsumedNotificationId = [requestId copy];
        os_unfair_lock_unlock(&_lock);
    }
    return accepted;
}

- (BOOL)handleNotificationUserInfo:(nullable NSDictionary *)userInfo {
    if (userInfo == nil) {
        return NO;
    }
    id raw = userInfo[@"id"];
    if (![raw isKindOfClass:[NSString class]]) {
        return NO;
    }
    NSString *locator = (NSString *)raw;
    NSData *utf8 = [locator dataUsingEncoding:NSUTF8StringEncoding];
    if (utf8 == nil || !bpp_ghost_push_is_valid_locator((const char *)utf8.bytes, (size_t)utf8.length)) {
        return NO;
    }
    NSString *copy = [locator copy];
    os_unfair_lock_lock(&_lock);
    _pendingLocator = copy;
    os_unfair_lock_unlock(&_lock);
    return YES;
}

- (void)userNotificationCenter:(UNUserNotificationCenter *)center
       willPresentNotification:(UNNotification *)notification
         withCompletionHandler:(void (^)(UNNotificationPresentationOptions options))completionHandler {
    (void)center;
    (void)notification;
    // Never overlay alerts over active foreground gameplay.
    completionHandler(0);
}

- (void)userNotificationCenter:(UNUserNotificationCenter *)center
didReceiveNotificationResponse:(UNNotificationResponse *)response
         withCompletionHandler:(void (^)(void))completionHandler {
    (void)center;
    [self handleNotificationResponse:response];
    completionHandler();
}

- (int)bppPermissionState {
    os_unfair_lock_lock(&_lock);
    int state = _permissionState;
    os_unfair_lock_unlock(&_lock);
    return state;
}

- (void)bppRequestPermissionAndRegister {
    if (![self bppIsPushEnvironmentSupported]) {
        return;
    }
    __weak typeof(self) weakSelf = self;
    UNAuthorizationOptions options =
        UNAuthorizationOptionAlert | UNAuthorizationOptionSound | UNAuthorizationOptionBadge;
    [[UNUserNotificationCenter currentNotificationCenter]
        requestAuthorizationWithOptions:options
                      completionHandler:^(BOOL granted, NSError * _Nullable error) {
                          (void)granted;
                          (void)error;
                          [weakSelf refreshPermissionAndRegistration];
                      }];
}

- (nullable NSString *)bppCopyDeviceTokenHex {
    os_unfair_lock_lock(&_lock);
    NSString *copy = [_apnsTokenHex copy];
    os_unfair_lock_unlock(&_lock);
    return copy;
}

- (nullable NSString *)bppDequeuePendingLocator {
    os_unfair_lock_lock(&_lock);
    NSString *locator = _pendingLocator;
    _pendingLocator = nil;
    os_unfair_lock_unlock(&_lock);
    return locator;
}

@end

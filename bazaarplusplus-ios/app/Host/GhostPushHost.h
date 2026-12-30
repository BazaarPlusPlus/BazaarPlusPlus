#import <Foundation/Foundation.h>
#import <UserNotifications/UserNotifications.h>

NS_ASSUME_NONNULL_BEGIN

@interface BPPGhostPushHost : NSObject <UNUserNotificationCenterDelegate>

+ (instancetype)shared;

- (void)installOnLaunchWithOptions:(nullable NSDictionary *)launchOptions;
- (void)handleDeviceTokenData:(NSData *)deviceToken;
- (void)handleRemoteNotificationRegistrationError:(NSError *)error;
- (BOOL)handleNotificationResponse:(nullable UNNotificationResponse *)response;
- (BOOL)handleNotificationUserInfo:(nullable NSDictionary *)userInfo;

- (BOOL)bppIsPushEnvironmentSupported;
- (int)bppPermissionState;
- (void)bppRequestPermissionAndRegister;
- (nullable NSString *)bppCopyDeviceTokenHex;
- (nullable NSString *)bppDequeuePendingLocator;

+ (BOOL)isDevelopmentProvisioningProfileData:(nullable NSData *)profileData;

@end

NS_ASSUME_NONNULL_END

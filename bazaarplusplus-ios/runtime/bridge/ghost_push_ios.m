#import <Foundation/Foundation.h>
#import <Security/Security.h>
#include "ghost_push_core.h"

static NSString *const kGhostPushKeychainService = @"com.bazaarplusplus.ios.ghost-push";
static NSString *const kGhostPushKeychainAccount = @"grant-credentials-v1";

@protocol BPPGhostPushHosting <NSObject>
+ (instancetype)shared;
- (BOOL)bppIsPushEnvironmentSupported;
- (int)bppPermissionState;
- (void)bppRequestPermissionAndRegister;
- (nullable NSString *)bppCopyDeviceTokenHex;
- (nullable NSString *)bppDequeuePendingLocator;
@end

static id<BPPGhostPushHosting> bpp_ghost_push_host(void) {
    Class cls = NSClassFromString(@"BPPGhostPushHost");
    if (cls == Nil || ![cls respondsToSelector:@selector(shared)]) {
        return nil;
    }
    return [(id)cls shared];
}

static NSDictionary *bpp_ghost_push_keychain_base_query(void) {
    return @{
        (__bridge id)kSecClass: (__bridge id)kSecClassGenericPassword,
        (__bridge id)kSecAttrService: kGhostPushKeychainService,
        (__bridge id)kSecAttrAccount: kGhostPushKeychainAccount,
    };
}

__attribute__((visibility("default"), used))
int bpp_ios_push_is_available(void) {
    @autoreleasepool {
        id<BPPGhostPushHosting> host = bpp_ghost_push_host();
        if (host == nil) {
            return 0;
        }
        if ([host respondsToSelector:@selector(bppIsPushEnvironmentSupported)] &&
            ![host bppIsPushEnvironmentSupported]) {
            return 0;
        }
        return 1;
    }
}

__attribute__((visibility("default"), used))
int bpp_ios_push_get_permission_state(void) {
    @autoreleasepool {
        id<BPPGhostPushHosting> host = bpp_ghost_push_host();
        if (host == nil || ![host respondsToSelector:@selector(bppPermissionState)]) {
            return BPP_GHOST_PUSH_PERMISSION_UNKNOWN;
        }
        int state = [host bppPermissionState];
        if (state != BPP_GHOST_PUSH_PERMISSION_DENIED &&
            state != BPP_GHOST_PUSH_PERMISSION_AUTHORIZED) {
            return BPP_GHOST_PUSH_PERMISSION_UNKNOWN;
        }
        return state;
    }
}

__attribute__((visibility("default"), used))
void bpp_ios_push_request_permission(void) {
    @autoreleasepool {
        id<BPPGhostPushHosting> host = bpp_ghost_push_host();
        if (host == nil || ![host respondsToSelector:@selector(bppRequestPermissionAndRegister)]) {
            return;
        }
        [host bppRequestPermissionAndRegister];
    }
}

__attribute__((visibility("default"), used))
int bpp_ios_push_copy_device_token(uint8_t *buffer, int capacity) {
    @autoreleasepool {
        if (buffer == NULL || capacity <= 0) {
            return 0;
        }
        id<BPPGhostPushHosting> host = bpp_ghost_push_host();
        if (host == nil || ![host respondsToSelector:@selector(bppCopyDeviceTokenHex)]) {
            return 0;
        }
        NSString *token = [host bppCopyDeviceTokenHex];
        if (token == nil || token.length == 0) {
            return 0;
        }
        NSData *utf8 = [token dataUsingEncoding:NSUTF8StringEncoding];
        if (utf8 == nil) {
            return 0;
        }
        return bpp_ghost_push_copy_utf8((const char *)utf8.bytes, (size_t)utf8.length, buffer, capacity);
    }
}

__attribute__((visibility("default"), used))
int bpp_ios_push_dequeue_locator(uint8_t *buffer, int capacity) {
    @autoreleasepool {
        // Refuse undersized buffers before dequeuing so a valid tap is never lost.
        if (buffer == NULL || capacity < BPP_GHOST_PUSH_LOCATOR_LEN) {
            return 0;
        }
        id<BPPGhostPushHosting> host = bpp_ghost_push_host();
        if (host == nil || ![host respondsToSelector:@selector(bppDequeuePendingLocator)]) {
            return 0;
        }
        NSString *locator = [host bppDequeuePendingLocator];
        if (locator == nil || locator.length == 0) {
            return 0;
        }
        NSData *utf8 = [locator dataUsingEncoding:NSUTF8StringEncoding];
        if (utf8 == nil ||
            !bpp_ghost_push_is_valid_locator((const char *)utf8.bytes, (size_t)utf8.length)) {
            return 0;
        }
        return bpp_ghost_push_copy_utf8((const char *)utf8.bytes, (size_t)utf8.length, buffer, capacity);
    }
}

__attribute__((visibility("default"), used))
int bpp_ios_push_load_credentials(uint8_t *buffer, int capacity) {
    @autoreleasepool {
        if (buffer == NULL || capacity <= 0) {
            return -1;
        }
        NSMutableDictionary *query = [bpp_ghost_push_keychain_base_query() mutableCopy];
        query[(__bridge id)kSecReturnData] = @YES;
        query[(__bridge id)kSecMatchLimit] = (__bridge id)kSecMatchLimitOne;

        CFTypeRef result = NULL;
        OSStatus status = SecItemCopyMatching((__bridge CFDictionaryRef)query, &result);
        NSData *data = CFBridgingRelease(result);
        if (status == errSecItemNotFound) {
            return 0;
        }
        if (status != errSecSuccess) {
            NSLog(@"[BPPGhostPush] Keychain read failed (OSStatus %d)", (int)status);
            return -1;
        }
        if (![data isKindOfClass:[NSData class]] ||
            data.length == 0 ||
            data.length > BPP_GHOST_PUSH_MAX_CREDENTIALS_BYTES ||
            data.length > (NSUInteger)capacity) {
            return -1;
        }
        return bpp_ghost_push_copy_utf8((const char *)data.bytes, (size_t)data.length, buffer, capacity);
    }
}

__attribute__((visibility("default"), used))
int bpp_ios_push_save_credentials(const uint8_t *utf8_bytes, int length) {
    @autoreleasepool {
        if (utf8_bytes == NULL || length <= 0 || length > BPP_GHOST_PUSH_MAX_CREDENTIALS_BYTES) {
            return 0;
        }
        NSData *data = [NSData dataWithBytes:utf8_bytes length:(NSUInteger)length];
        NSDictionary *query = bpp_ghost_push_keychain_base_query();
        NSDictionary *updates = @{
            (__bridge id)kSecValueData: data,
            (__bridge id)kSecAttrAccessible: (__bridge id)kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
        };

        OSStatus status = SecItemUpdate((__bridge CFDictionaryRef)query, (__bridge CFDictionaryRef)updates);
        if (status == errSecItemNotFound) {
            NSMutableDictionary *addQuery = [query mutableCopy];
            addQuery[(__bridge id)kSecValueData] = data;
            addQuery[(__bridge id)kSecAttrAccessible] =
                (__bridge id)kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly;
            status = SecItemAdd((__bridge CFDictionaryRef)addQuery, NULL);
            if (status == errSecDuplicateItem) {
                status = SecItemUpdate((__bridge CFDictionaryRef)query, (__bridge CFDictionaryRef)updates);
            }
        }
        return status == errSecSuccess ? 1 : 0;
    }
}

__attribute__((visibility("default"), used))
int bpp_ios_push_clear_credentials(void) {
    @autoreleasepool {
        NSDictionary *query = bpp_ghost_push_keychain_base_query();
        OSStatus status = SecItemDelete((__bridge CFDictionaryRef)query);
        return (status == errSecSuccess || status == errSecItemNotFound) ? 1 : 0;
    }
}

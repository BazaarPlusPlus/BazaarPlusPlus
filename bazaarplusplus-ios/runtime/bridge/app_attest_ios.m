#import <CommonCrypto/CommonDigest.h>
#import <DeviceCheck/DCAppAttestService.h>
#import <Foundation/Foundation.h>
#import <Security/Security.h>
#include <dlfcn.h>

#define BPP_EXPORT __attribute__((visibility("default"), used))

static DCAppAttestService *service(void) {
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        dlopen("/System/Library/Frameworks/DeviceCheck.framework/DeviceCheck", RTLD_LAZY);
    });
    return [NSClassFromString(@"DCAppAttestService") sharedService];
}

static NSString *decode(const uint8_t *bytes, int len) {
    if (!bytes || len <= 0) return nil;
    return [[NSString alloc] initWithBytes:bytes length:len encoding:NSUTF8StringEncoding];
}

static NSMutableDictionary *query(NSString *account) {
    return [@{
        (__bridge id)kSecClass: (__bridge id)kSecClassGenericPassword,
        (__bridge id)kSecAttrService: @"com.bazaarplusplus.ios.app-attest",
        (__bridge id)kSecAttrAccount: [@"key-v1:" stringByAppendingString:account],
    } mutableCopy];
}

static NSDictionary *readKey(NSString *account) {
    NSMutableDictionary *q = query(account);
    q[(__bridge id)kSecReturnData] = @YES;
    CFTypeRef result = NULL;
    if (SecItemCopyMatching((__bridge CFDictionaryRef)q, &result) != errSecSuccess) return nil;
    id record = [NSJSONSerialization JSONObjectWithData:CFBridgingRelease(result) options:0 error:nil];
    return [record isKindOfClass:NSDictionary.class] ? record : nil;
}

static BOOL saveKey(NSString *account, NSString *key, BOOL attested) {
    NSData *data = [NSJSONSerialization dataWithJSONObject:@{@"key_id": key, @"attested": @(attested)}
                                                   options:0 error:nil];
    NSMutableDictionary *q = query(account);
    NSDictionary *attributes = @{(__bridge id)kSecValueData: data};
    OSStatus status = SecItemUpdate((__bridge CFDictionaryRef)q, (__bridge CFDictionaryRef)attributes);
    if (status == errSecItemNotFound) {
        [q addEntriesFromDictionary:attributes];
        q[(__bridge id)kSecAttrAccessible] = (__bridge id)kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly;
        status = SecItemAdd((__bridge CFDictionaryRef)q, NULL);
    }
    return status == errSecSuccess;
}

BPP_EXPORT int bpp_ios_attest_is_supported(void) {
    @autoreleasepool {
        return service().supported ? 1 : 0;
    }
}

BPP_EXPORT void bpp_ios_attest_mark_attested(const uint8_t *accountBytes, int len,
                                             const uint8_t *keyBytes, int keyLen) {
    @autoreleasepool {
        NSString *account = decode(accountBytes, len);
        NSString *key = decode(keyBytes, keyLen);
        if (account && key && [key isEqual:readKey(account)[@"key_id"]])
            saveKey(account, key, YES);
    }
}

BPP_EXPORT void bpp_ios_attest_reset_key(const uint8_t *accountBytes, int len) {
    @autoreleasepool {
        NSString *account = decode(accountBytes, len);
        if (account) SecItemDelete((__bridge CFDictionaryRef)query(account));
    }
}

BPP_EXPORT int bpp_ios_attest_sign_challenge(const uint8_t *idBytes, int idLen,
                                             const uint8_t *nonceBytes, int nonceLen,
                                             const uint8_t *accountBytes, int accountLen,
                                             uint8_t *output, int capacity) {
    @autoreleasepool {
        if ([NSThread isMainThread] || !output || capacity <= 0) return 0;
        NSString *challenge = decode(idBytes, idLen);
        NSString *nonce = decode(nonceBytes, nonceLen);
        NSString *account = decode(accountBytes, accountLen);
        DCAppAttestService *api = service();
        if (!challenge || !nonce || !account || !api.supported) return 0;

        NSString *text = [NSString stringWithFormat:@"bpp-ios-attest:v1:%@:%@:%@", challenge, nonce, account];
        NSData *input = [text dataUsingEncoding:NSUTF8StringEncoding];
        uint8_t digest[CC_SHA256_DIGEST_LENGTH];
        CC_SHA256(input.bytes, (CC_LONG)input.length, digest);
        NSData *hash = [NSData dataWithBytes:digest length:sizeof(digest)];

        NSDictionary *record = readKey(account);
        __block NSString *key = record[@"key_id"];
        BOOL registered = [key isKindOfClass:NSString.class] && key.length && [record[@"attested"] isEqual:@YES];
        dispatch_time_t deadline = dispatch_time(DISPATCH_TIME_NOW, 8 * NSEC_PER_SEC);
        dispatch_semaphore_t ready = dispatch_semaphore_create(0);
        if (!registered) {
            [api generateKeyWithCompletionHandler:^(NSString *value, NSError *error) {
                key = error ? nil : value;
                dispatch_semaphore_signal(ready);
            }];
            if (dispatch_semaphore_wait(ready, deadline) || !key.length) return 0;
        }

        __block NSData *proof;
        void (^finish)(NSData *, NSError *) = ^(NSData *value, NSError *error) {
            proof = error ? nil : value;
            dispatch_semaphore_signal(ready);
        };
        if (registered)
            [api generateAssertion:key clientDataHash:hash completionHandler:finish];
        else
            [api attestKey:key clientDataHash:hash completionHandler:finish];
        if (dispatch_semaphore_wait(ready, deadline) || !proof.length) return 0;

        NSDictionary *payload = @{
            @"provider": @"apple_app_attest",
            @"mode": registered ? @"assert" : @"attest",
            @"challenge_id": challenge,
            @"key_id": key,
            (registered ? @"assertion" : @"attestation_object"): [proof base64EncodedStringWithOptions:0],
        };
        NSData *json = [NSJSONSerialization dataWithJSONObject:payload options:0 error:nil];
        if (!json.length || json.length > (NSUInteger)capacity) return 0;
        if (!registered && !saveKey(account, key, NO)) return 0;
        memcpy(output, json.bytes, json.length);
        return (int)json.length;
    }
}

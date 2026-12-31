#import <Foundation/Foundation.h>
#import <Security/Security.h>
#import <DeviceCheck/DCAppAttestService.h>
#include <assert.h>

static NSData *stored;
static int generated;
static BOOL supported;

@interface FakeService : NSObject
@end
@implementation FakeService
+ (instancetype)sharedService { return [self new]; }
- (BOOL)isSupported { return supported; }
- (void)generateKeyWithCompletionHandler:(void (^)(NSString *, NSError *))done {
    done([NSString stringWithFormat:@"k%d", ++generated], nil);
}
- (void)attestKey:(NSString *)key clientDataHash:(NSData *)hash completionHandler:(void (^)(NSData *, NSError *))done {
    const uint8_t expected[] = { EXPECTED_DIGEST };
    assert([hash isEqualToData:[NSData dataWithBytes:expected length:sizeof(expected)]]);
    assert([key hasPrefix:@"k"]);
    done([@"abc" dataUsingEncoding:NSUTF8StringEncoding], nil);
}
- (void)generateAssertion:(NSString *)key clientDataHash:(NSData *)hash completionHandler:(void (^)(NSData *, NSError *))done {
    assert([key isEqual:@"k2"]);
    done([@"xyz" dataUsingEncoding:NSUTF8StringEncoding], nil);
}
@end

static OSStatus load(CFDictionaryRef q, CFTypeRef *result) {
    NSDictionary *fields = (__bridge NSDictionary *)q;
    assert([fields[(__bridge id)kSecAttrAccount] isEqual:@"key-v1:acct"]);
    assert([fields[(__bridge id)kSecAttrService] isEqual:@"com.bazaarplusplus.ios.app-attest"]);
    if (!stored) return errSecItemNotFound;
    *result = CFBridgingRetain(stored);
    return errSecSuccess;
}

static OSStatus store(CFDictionaryRef fields) {
    stored = ((__bridge NSDictionary *)fields)[(__bridge id)kSecValueData];
    return errSecSuccess;
}

#define NSClassFromString(name) FakeService.class
#define SecItemCopyMatching load
#define SecItemAdd(q, result) store(q)
#define SecItemUpdate(q, fields) (stored ? store(fields) : errSecItemNotFound)
#define SecItemDelete(q) (stored = nil)
#import "../runtime/bridge/app_attest_ios.m"

#define ACCOUNT (const uint8_t *)"acct", 4
static NSDictionary *signProof(void) {
    uint8_t buffer[1024];
    int len = bpp_ios_attest_sign_challenge((const uint8_t *)"ch-7", 4, (const uint8_t *)"ñ", 2,
                                            ACCOUNT, buffer, sizeof(buffer));
    if (!len) return nil;
    return [NSJSONSerialization JSONObjectWithData:[NSData dataWithBytes:buffer length:len] options:0 error:nil];
}

int main(void) {
    assert(!bpp_ios_attest_is_supported());
    supported = YES;
    assert(bpp_ios_attest_is_supported());
    assert(!signProof());
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_DEFAULT, 0), ^{
        @autoreleasepool {
            NSDictionary *first = signProof();
            assert([first[@"provider"] isEqual:@"apple_app_attest"]);
            assert([first[@"mode"] isEqual:@"attest"]);
            assert([first[@"challenge_id"] isEqual:@"ch-7"]);
            assert([first[@"attestation_object"] isEqual:@"YWJj"]);
            assert([first[@"key_id"] isEqual:@"k1"]);
            assert([signProof()[@"key_id"] isEqual:@"k2"]);
            bpp_ios_attest_mark_attested(ACCOUNT, (const uint8_t *)"k1", 2);
            assert([readKey(@"acct")[@"attested"] isEqual:@NO]);
            bpp_ios_attest_mark_attested(ACCOUNT, (const uint8_t *)"k2", 2);
            NSDictionary *next = signProof();
            assert([next[@"mode"] isEqual:@"assert"]);
            assert([next[@"assertion"] isEqual:@"eHl6"]);
            assert(!next[@"attestation_object"]);
            assert([next[@"key_id"] isEqual:@"k2"]);
            bpp_ios_attest_reset_key(ACCOUNT);
            assert(!stored);
            assert([signProof()[@"key_id"] isEqual:@"k3"]);
            exit(0);
        }
    });
    dispatch_main();
}

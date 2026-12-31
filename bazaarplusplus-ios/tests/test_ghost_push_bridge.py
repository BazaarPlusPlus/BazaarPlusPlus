import os
from pathlib import Path
import plistlib
import re
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]

EXPECTED_EXPORTS = {
    '_bpp_ios_push_is_available',
    '_bpp_ios_push_get_permission_state',
    '_bpp_ios_push_request_permission',
    '_bpp_ios_push_copy_device_token',
    '_bpp_ios_push_dequeue_locator',
    '_bpp_ios_push_load_credentials',
    '_bpp_ios_push_save_credentials',
    '_bpp_ios_push_clear_credentials',
}


def sdk_path(sdk):
    return subprocess.check_output(['xcrun', '--sdk', sdk, '--show-sdk-path'], text=True).strip()


class GhostPushBridgeTests(unittest.TestCase):
    def test_xcodeproj_compiles_push_host_and_links_user_notifications(self):
        pbxproj = plistlib.loads((ROOT / 'app/BazaarPlusPlus.xcodeproj/project.pbxproj').read_bytes())
        objects = pbxproj['objects']
        compiled = set()
        for obj in objects.values():
            if obj.get('isa') == 'PBXSourcesBuildPhase':
                for build_file_id in obj.get('files', []):
                    file_ref_id = objects[build_file_id]['fileRef']
                    compiled.add(objects[file_ref_id]['path'])
        self.assertIn('Host/GhostPushHost.m', compiled)

        app_target = next(
            v for v in objects.values() if v.get('isa') == 'PBXNativeTarget' and v.get('name') == 'BazaarPlusPlus'
        )
        for cfg_id in objects[app_target['buildConfigurationList']]['buildConfigurations']:
            ldflags = objects[cfg_id]['buildSettings'].get('OTHER_LDFLAGS', [])
            self.assertIn('UserNotifications', ldflags)

    def test_build_static_and_audit_wire_all_push_symbols(self):
        build_static = (ROOT / 'runtime/build-static.sh').read_text()
        self.assertIn('runtime/bridge/ghost_push_ios.m', build_static)
        metadata_src = (ROOT / 'tools/app_metadata.py').read_text()
        for sym in EXPECTED_EXPORTS:
            self.assertIn(f"'{sym}'", metadata_src)
        audit_src = (ROOT / 'tools/audit-device.py').read_text()
        self.assertIn('app_metadata.REQUIRED_PUSH_EXPORTS', audit_src)
        tf_src = (ROOT / 'tools/testflight.py').read_text()
        self.assertIn('verify_push_exports', tf_src)

    def test_core_header_validation_and_hex_formatting(self):
        if shutil.which('clang') is None:
            self.skipTest('clang unavailable')
        with tempfile.TemporaryDirectory() as tmp:
            driver = Path(tmp) / 'test_core.c'
            binary = Path(tmp) / 'test_core'
            driver.write_text(
                f'#include "{ROOT / "runtime/bridge/ghost_push_core.h"}"\n'
                r"""
#include <assert.h>
#include <string.h>

int main(void) {
    assert(bpp_ghost_push_is_valid_locator("loc_0123456789ABCDEF-_", 22));
    assert(!bpp_ghost_push_is_valid_locator("loc_0123456789ABCDEF-", 21));
    assert(!bpp_ghost_push_is_valid_locator("loc_0123456789ABCDEF-_x", 23));
    assert(!bpp_ghost_push_is_valid_locator("loc_0123456789ABCDEF+/", 22));
    assert(!bpp_ghost_push_is_valid_locator("loc_0123456789ABCDE\0xy", 22));
    assert(!bpp_ghost_push_is_valid_locator(NULL, 22));

    uint8_t raw[32];
    for (int i = 0; i < 32; i++) raw[i] = (uint8_t)(i * 8 + (i & 7));
    char hex[65];
    size_t n = bpp_ghost_push_format_token_hex(raw, sizeof(raw), hex, sizeof(hex));
    assert(n == 64);
    assert(strncmp(hex, "0009121b242d363f", 16) == 0);
    assert(bpp_ghost_push_format_token_hex(raw, 31, hex, sizeof(hex)) == 0);
    assert(bpp_ghost_push_format_token_hex(raw, sizeof(raw), hex, 64) == 0);

    uint8_t oversized[129];
    memset(oversized, 0xAB, sizeof(oversized));
    char big_hex[300];
    assert(bpp_ghost_push_format_token_hex(oversized, 129, big_hex, sizeof(big_hex)) == 0);
    assert(bpp_ghost_push_format_token_hex(oversized, 128, big_hex, sizeof(big_hex)) == 256);

    uint8_t dst[22];
    assert(bpp_ghost_push_copy_utf8("loc_0123456789ABCDEF-_", 22, dst, 22) == 22);
    assert(memcmp(dst, "loc_0123456789ABCDEF-_", 22) == 0);
    assert(bpp_ghost_push_copy_utf8("loc_0123456789ABCDEF-_", 22, dst, 21) == 0);
    assert(bpp_ghost_push_copy_utf8("loc_0123456789ABCDEF-_", 22, NULL, 22) == 0);
    return 0;
}
"""
            )
            subprocess.run(
                ['clang', '-std=gnu11', '-Wall', '-Wextra', '-Werror', str(driver), '-o', str(binary)],
                check=True,
            )
            subprocess.run([str(binary)], check=True)

    @unittest.skipUnless(shutil.which('xcrun'), 'requires Xcode')
    def test_ios_targets_compile_cleanly_and_export_exact_c_abi(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp)
            for sdk, target in [
                ('iphonesimulator', 'arm64-apple-ios15.0-simulator'),
                ('iphoneos', 'arm64-apple-ios15.0'),
            ]:
                sysroot = sdk_path(sdk)
                for src_rel in ('app/Host/GhostPushHost.m', 'runtime/bridge/ghost_push_ios.m'):
                    obj = out / f'{sdk}-{Path(src_rel).stem}.o'
                    subprocess.run(
                        [
                            'xcrun', '--sdk', sdk, 'clang',
                            '-target', target, '-isysroot', sysroot,
                            '-O2', '-std=gnu11', '-fvisibility=hidden', '-fobjc-arc',
                            '-Wall', '-Wextra', '-Werror',
                            '-c', str(ROOT / src_rel), '-o', str(obj),
                        ],
                        check=True,
                    )
                bridge_obj = out / f'{sdk}-ghost_push_ios.o'
                exported = set(
                    subprocess.check_output(['xcrun', 'nm', '-gjU', str(bridge_obj)], text=True).splitlines()
                )
                self.assertEqual(exported, EXPECTED_EXPORTS)

    @unittest.skipUnless(shutil.which('xcrun'), 'requires Xcode')
    def test_bridge_c_abi_runtime_behavior_and_keychain_contract(self):
        with tempfile.TemporaryDirectory() as tmp:
            driver = Path(tmp) / 'test_bridge_runtime.m'
            binary = Path(tmp) / 'test_bridge_runtime'
            bridge_src = (ROOT / 'runtime/bridge/ghost_push_ios.m').read_text()
            driver.write_text(
                r"""
#import <Foundation/Foundation.h>
#import <Security/Security.h>
#include <assert.h>
#include <string.h>

static NSMutableDictionary *g_keychain_store = nil;
static int g_update_calls = 0;
static int g_add_calls = 0;
static int g_delete_calls = 0;
static BOOL g_simulate_duplicate_on_add = NO;
static BOOL g_fail_delete = NO;
static BOOL g_fail_copy = NO;

static OSStatus mock_SecItemCopyMatching(CFDictionaryRef query, CFTypeRef *result) {
    if (g_fail_copy) return errSecInteractionNotAllowed;
    NSDictionary *q = (__bridge NSDictionary *)query;
    assert([q[(__bridge id)kSecClass] isEqual:(__bridge id)kSecClassGenericPassword]);
    assert([q[(__bridge id)kSecAttrService] isEqual:@"com.bazaarplusplus.ios.ghost-push"]);
    assert([q[(__bridge id)kSecAttrAccount] isEqual:@"grant-credentials-v1"]);
    NSData *stored = g_keychain_store[@"data"];
    if (stored == nil) return errSecItemNotFound;
    *result = CFBridgingRetain([stored copy]);
    return errSecSuccess;
}

static OSStatus mock_SecItemUpdate(CFDictionaryRef query, CFDictionaryRef attrs) {
    g_update_calls++;
    NSDictionary *q = (__bridge NSDictionary *)query;
    NSDictionary *u = (__bridge NSDictionary *)attrs;
    assert([q[(__bridge id)kSecAttrService] isEqual:@"com.bazaarplusplus.ios.ghost-push"]);
    assert(q[(__bridge id)kSecAttrAccessible] == nil);
    assert([u[(__bridge id)kSecAttrAccessible] isEqual:(__bridge id)kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly]);
    if (g_keychain_store[@"data"] == nil) return errSecItemNotFound;
    g_keychain_store[@"data"] = [u[(__bridge id)kSecValueData] copy];
    g_keychain_store[@"accessible"] = u[(__bridge id)kSecAttrAccessible];
    return errSecSuccess;
}

static OSStatus mock_SecItemAdd(CFDictionaryRef attrs, CFTypeRef *result) {
    (void)result;
    g_add_calls++;
    NSDictionary *a = (__bridge NSDictionary *)attrs;
    assert([a[(__bridge id)kSecAttrService] isEqual:@"com.bazaarplusplus.ios.ghost-push"]);
    assert([a[(__bridge id)kSecAttrAccessible] isEqual:(__bridge id)kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly]);
    if (g_simulate_duplicate_on_add) {
        g_simulate_duplicate_on_add = NO;
        g_keychain_store[@"data"] = [@"raced" dataUsingEncoding:NSUTF8StringEncoding];
        return errSecDuplicateItem;
    }
    if (g_keychain_store[@"data"] != nil) return errSecDuplicateItem;
    g_keychain_store[@"data"] = [a[(__bridge id)kSecValueData] copy];
    g_keychain_store[@"accessible"] = a[(__bridge id)kSecAttrAccessible];
    return errSecSuccess;
}

static OSStatus mock_SecItemDelete(CFDictionaryRef query) {
    g_delete_calls++;
    if (g_fail_delete) return errSecInteractionNotAllowed;
    NSDictionary *q = (__bridge NSDictionary *)query;
    assert([q[(__bridge id)kSecAttrService] isEqual:@"com.bazaarplusplus.ios.ghost-push"]);
    if (g_keychain_store[@"data"] == nil) return errSecItemNotFound;
    [g_keychain_store removeAllObjects];
    return errSecSuccess;
}

#define SecItemCopyMatching mock_SecItemCopyMatching
#define SecItemUpdate mock_SecItemUpdate
#define SecItemAdd mock_SecItemAdd
#define SecItemDelete mock_SecItemDelete
"""
                + bridge_src.replace('#include "ghost_push_core.h"', f'#include "{ROOT / "runtime/bridge/ghost_push_core.h"}"')
                + r"""
@interface BPPGhostPushHost : NSObject
@property(nonatomic, assign) BOOL environmentSupported;
@property(nonatomic, assign) int state;
@property(nonatomic, assign) int permissionRequests;
@property(nonatomic, copy, nullable) NSString *token;
@property(nonatomic, copy, nullable) NSString *pendingLocator;
+ (instancetype)shared;
- (BOOL)bppIsPushEnvironmentSupported;
- (int)bppPermissionState;
- (void)bppRequestPermissionAndRegister;
- (nullable NSString *)bppCopyDeviceTokenHex;
- (nullable NSString *)bppDequeuePendingLocator;
@end

@implementation BPPGhostPushHost
+ (instancetype)shared {
    static BPPGhostPushHost *instance = nil;
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        instance = [BPPGhostPushHost new];
        instance.environmentSupported = YES;
    });
    return instance;
}
- (BOOL)bppIsPushEnvironmentSupported { return self.environmentSupported; }
- (int)bppPermissionState { return self.state; }
- (void)bppRequestPermissionAndRegister { self.permissionRequests++; }
- (nullable NSString *)bppCopyDeviceTokenHex { return [self.token copy]; }
- (nullable NSString *)bppDequeuePendingLocator {
    NSString *loc = self.pendingLocator;
    self.pendingLocator = nil;
    return loc;
}
@end

int main(void) {
    @autoreleasepool {
        g_keychain_store = [NSMutableDictionary dictionary];
        BPPGhostPushHost *host = [BPPGhostPushHost shared];

        assert(bpp_ios_push_is_available() == 1);
        host.environmentSupported = NO;
        assert(bpp_ios_push_is_available() == 0);
        host.environmentSupported = YES;
        assert(bpp_ios_push_is_available() == 1);
        host.state = 0;
        assert(bpp_ios_push_get_permission_state() == 0);
        host.state = 1;
        assert(bpp_ios_push_get_permission_state() == 1);
        host.state = 2;
        assert(bpp_ios_push_get_permission_state() == 2);
        host.state = 99;
        assert(bpp_ios_push_get_permission_state() == 0);

        bpp_ios_push_request_permission();
        assert(host.permissionRequests == 1);

        host.token = @"00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
        uint8_t tok[128];
        int tokLen = bpp_ios_push_copy_device_token(tok, sizeof(tok));
        assert(tokLen == 64);
        assert(memcmp(tok, "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff", 64) == 0);
        assert(bpp_ios_push_copy_device_token(tok, 10) == 0);

        // Undersized locator buffer must NOT consume the pending locator.
        host.pendingLocator = @"loc_0123456789ABCDEF-_";
        uint8_t loc[64];
        assert(bpp_ios_push_dequeue_locator(loc, 21) == 0);
        assert([host.pendingLocator isEqualToString:@"loc_0123456789ABCDEF-_"]);
        assert(bpp_ios_push_dequeue_locator(loc, sizeof(loc)) == 22);
        assert(memcmp(loc, "loc_0123456789ABCDEF-_", 22) == 0);
        assert(bpp_ios_push_dequeue_locator(loc, sizeof(loc)) == 0);

        // Invalid locator is discarded cleanly without leaking bytes.
        host.pendingLocator = @"invalid+locator+chars!";
        assert(bpp_ios_push_dequeue_locator(loc, sizeof(loc)) == 0);

        // Keychain save -> load -> update (atomic) -> clear.
        const char *creds1 = "{\"installation_id\":\"inst-1\",\"revoke_secret\":\"sec-1\"}";
        assert(bpp_ios_push_save_credentials((const uint8_t *)creds1, (int)strlen(creds1)) == 1);
        assert(g_update_calls == 1 && g_add_calls == 1);

        uint8_t out[4096];
        memset(out, 0xA7, sizeof(out));
        int loaded = bpp_ios_push_load_credentials(out, sizeof(out));
        assert(loaded == (int)strlen(creds1));
        assert(memcmp(out, creds1, (size_t)loaded) == 0);
        assert(out[loaded] == 0xA7);
        assert(bpp_ios_push_load_credentials(NULL, sizeof(out)) == -1);
        assert(bpp_ios_push_load_credentials(out, 0) == -1);
        memset(out, 0xB3, sizeof(out));
        assert(bpp_ios_push_load_credentials(out, loaded - 1) == -1);
        assert(out[0] == 0xB3);
        assert(bpp_ios_push_load_credentials(out, loaded) == loaded);

        const char *creds2 = "{\"installation_id\":\"inst-1\",\"revoke_secret\":\"sec-2\"}";
        assert(bpp_ios_push_save_credentials((const uint8_t *)creds2, (int)strlen(creds2)) == 1);
        assert(g_update_calls == 2 && g_add_calls == 1);
        loaded = bpp_ios_push_load_credentials(out, sizeof(out));
        assert(loaded == (int)strlen(creds2));
        assert(memcmp(out, creds2, (size_t)loaded) == 0);

        // Reject empty and >4096 byte writes.
        uint8_t huge[4097];
        memset(huge, 'a', sizeof(huge));
        assert(bpp_ios_push_save_credentials(huge, 0) == 0);
        assert(bpp_ios_push_save_credentials(huge, 4097) == 0);

        // A locked Keychain must not look like a missing record.
        g_fail_copy = YES;
        assert(bpp_ios_push_load_credentials(out, sizeof(out)) == -1);
        g_fail_copy = NO;

        // Keychain delete failure returns 0 (does NOT silently report success).
        g_fail_delete = YES;
        assert(bpp_ios_push_clear_credentials() == 0);
        g_fail_delete = NO;
        assert(bpp_ios_push_clear_credentials() == 1);
        // Deleting an already-absent item returns 1 (idempotent).
        assert(bpp_ios_push_clear_credentials() == 1);
        assert(g_delete_calls == 3);
        assert(bpp_ios_push_load_credentials(out, sizeof(out)) == 0);

        for (id invalid in @[@"not data", [NSData data], [NSMutableData dataWithLength:4097]]) {
            g_keychain_store[@"data"] = invalid;
            assert(bpp_ios_push_load_credentials(out, sizeof(out)) == -1);
        }
        g_keychain_store[@"data"] = [NSData dataWithBytes:huge length:4096];
        assert(bpp_ios_push_load_credentials(out, sizeof(out)) == 4096);
        assert(memcmp(out, huge, 4096) == 0);
        [g_keychain_store removeAllObjects];

        // Concurrent first-write race (SecItemAdd -> errSecDuplicateItem) falls back to SecItemUpdate.
        g_simulate_duplicate_on_add = YES;
        assert(bpp_ios_push_save_credentials((const uint8_t *)creds2, (int)strlen(creds2)) == 1);
        loaded = bpp_ios_push_load_credentials(out, sizeof(out));
        assert(loaded == (int)strlen(creds2) && memcmp(out, creds2, (size_t)loaded) == 0);
    }
    return 0;
}
"""
            )
            subprocess.run(
                [
                    'xcrun', 'clang', '-fobjc-arc', '-Wall', '-Wextra', '-Werror',
                    '-framework', 'Foundation', '-framework', 'Security',
                    str(driver), '-o', str(binary),
                ],
                check=True,
            )
            subprocess.run([str(binary)], check=True)

    @unittest.skipUnless(shutil.which('xcrun'), 'requires Xcode')
    def test_real_ghost_push_host_runtime_behavior(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            uikit_dir = root / 'UIKit'
            uikit_dir.mkdir()
            (uikit_dir / 'UIKit.h').write_text(
                r"""
#import <Foundation/Foundation.h>
static NSString *const UIApplicationLaunchOptionsRemoteNotificationKey = @"UIApplicationLaunchOptionsRemoteNotificationKey";
static NSString *const UIApplicationDidBecomeActiveNotification = @"UIApplicationDidBecomeActiveNotification";
@interface UIApplication : NSObject
+ (instancetype)sharedApplication;
- (void)registerForRemoteNotifications;
@end
"""
            )
            driver = root / 'test_real_host.m'
            binary = root / 'test_real_host'
            driver.write_text(
                f'#import "{ROOT / "app/Host/GhostPushHost.h"}"\n'
                r"""
#import <UIKit/UIKit.h>
#include <assert.h>
#include <string.h>

@implementation UIApplication
+ (instancetype)sharedApplication {
    static UIApplication *app = nil;
    static dispatch_once_t once;
    dispatch_once(&once, ^{ app = [UIApplication new]; });
    return app;
}
- (void)registerForRemoteNotifications {}
@end

@interface FakeContent : NSObject
@property(nonatomic, copy) NSDictionary *userInfo;
@end
@implementation FakeContent
@end

@interface FakeRequest : NSObject
@property(nonatomic, copy) NSString *identifier;
@property(nonatomic, strong) FakeContent *content;
@end
@implementation FakeRequest
@end

@interface FakeNotification : NSObject
@property(nonatomic, strong) FakeRequest *request;
@end
@implementation FakeNotification
@end

@interface FakeResponse : NSObject
@property(nonatomic, copy) NSString *actionIdentifier;
@property(nonatomic, strong) FakeNotification *notification;
@end
@implementation FakeResponse
@end

int main(int argc, const char **argv) {
    @autoreleasepool {
        BPPGhostPushHost *host = [BPPGhostPushHost shared];
        if (argc == 2 && strcmp(argv[1], "environment") == 0) {
            printf("%d", (int)[host bppIsPushEnvironmentSupported]);
            return 0;
        }

        // 2. Foreground presentation is strictly suppressed (options == 0).
        FakeContent *content = [FakeContent new];
        content.userInfo = @{@"v": @1, @"t": @"ghost_battle", @"id": @"loc_0123456789ABCDEF-_"};
        FakeRequest *req = [FakeRequest new];
        req.identifier = @"req-1";
        req.content = content;
        FakeNotification *notif = [FakeNotification new];
        notif.request = req;

        __block UNNotificationPresentationOptions presented = (UNNotificationPresentationOptions)99;
        [host userNotificationCenter:(UNUserNotificationCenter *)[NSNull null]
             willPresentNotification:(UNNotification *)notif
               withCompletionHandler:^(UNNotificationPresentationOptions opts) { presented = opts; }];
        assert(presented == 0);

        // 3. Dismiss action is ignored; default action is captured once and deduped by request id.
        FakeResponse *dismiss = [FakeResponse new];
        dismiss.actionIdentifier = UNNotificationDismissActionIdentifier;
        dismiss.notification = notif;
        assert(![host handleNotificationResponse:(UNNotificationResponse *)dismiss]);
        assert([host bppDequeuePendingLocator] == nil);

        FakeResponse *tap = [FakeResponse new];
        tap.actionIdentifier = UNNotificationDefaultActionIdentifier;
        tap.notification = notif;
        assert([host handleNotificationResponse:(UNNotificationResponse *)tap]);
        assert([[host bppDequeuePendingLocator] isEqualToString:@"loc_0123456789ABCDEF-_"]);
        assert([host bppDequeuePendingLocator] == nil);

        // Duplicate delivery of the exact same notification response (e.g. scene + delegate) is ignored.
        assert(![host handleNotificationResponse:(UNNotificationResponse *)tap]);
        assert([host bppDequeuePendingLocator] == nil);

        // A distinct notification request ID is accepted normally.
        req.identifier = @"req-2";
        content.userInfo = @{@"v": @1, @"t": @"ghost_battle", @"id": @"loc_second_0123456789A"};
        __block BOOL callbackRan = NO;
        [host userNotificationCenter:(UNUserNotificationCenter *)[NSNull null]
      didReceiveNotificationResponse:(UNNotificationResponse *)tap
               withCompletionHandler:^{ callbackRan = YES; }];
        assert(callbackRan);
        assert([[host bppDequeuePendingLocator] isEqualToString:@"loc_second_0123456789A"]);

        // 4. Device token formatting and registration error clearing.
        uint8_t raw[32];
        for (int i = 0; i < 32; i++) raw[i] = (uint8_t)i;
        [host handleDeviceTokenData:[NSData dataWithBytes:raw length:sizeof(raw)]];
        NSString *hex = [host bppCopyDeviceTokenHex];
        assert(hex != nil && hex.length == 64);
        assert([hex hasPrefix:@"0001020304050607"]);

        [host handleRemoteNotificationRegistrationError:[NSError errorWithDomain:@"Test" code:3000 userInfo:nil]];
        assert([host bppCopyDeviceTokenHex] == nil);
    }
    return 0;
}
"""
            )
            compile_host = [
                'xcrun', 'clang', '-fobjc-arc', '-Wall', '-Wextra', '-Werror',
                '-I', str(root), '-I', str(ROOT / 'app/Host'),
                '-framework', 'Foundation', '-framework', 'UserNotifications',
                str(ROOT / 'app/Host/GhostPushHost.m'), str(driver), '-o', str(binary),
            ]
            subprocess.run(compile_host, check=True)
            subprocess.run([str(binary)], check=True)

            # Each process gets a fresh singleton and a fresh main bundle resource lookup.
            def check_environment(override, expected):
                env = os.environ.copy()
                env.pop('BPP_ALLOW_DEV_APNS', None)
                if override is not None:
                    env['BPP_ALLOW_DEV_APNS'] = override
                actual = subprocess.check_output([str(binary), 'environment'], env=env)
                self.assertEqual(actual, expected)

            profile = root / 'embedded.mobileprovision'
            check_environment(None, b'1')
            for value, default, opted_in in [
                ('production', b'1', b'1'),
                ('development', b'0', b'1'),
                (None, b'0', b'0'),
                (42, b'0', b'0'),
                ('unknown', b'0', b'0'),
            ]:
                with self.subTest(aps_environment=value):
                    entitlements = {} if value is None else {'aps-environment': value}
                    plist = plistlib.dumps({'Entitlements': entitlements})
                    profile.write_bytes(b'CMS_PREFIX' + plist + b'CMS_SUFFIX')
                    check_environment(None, default)
                    check_environment('1', opted_in)
            profile.write_bytes(b'<plist><dict></plist>')
            check_environment(None, b'0')
            check_environment('1', b'0')
            profile.unlink()

            # Exercise the simulator branch natively after importing the macOS SDK headers.
            simulator = root / 'simulator.h'
            simulator.write_text(
                '#import <TargetConditionals.h>\n#undef TARGET_OS_SIMULATOR\n#define TARGET_OS_SIMULATOR 1\n'
            )
            subprocess.run(compile_host + ['-include', str(simulator)], check=True)
            check_environment(None, b'0')
            check_environment('true', b'0')
            check_environment('1', b'1')

    def test_apns_localizations_valid_and_wired_in_xcodeproj(self):
        title_key = 'New Ghost Battle'
        body_key = 'A player faced your ghost board. Tap to watch the replay.'
        expected = {
            'en': {
                title_key: 'New Ghost Battle',
                body_key: 'A player faced your ghost board. Tap to watch the replay.',
            },
            'zh-Hans': {
                title_key: '新的幽灵战报',
                body_key: '有玩家遭遇了你的幽灵阵容，点击查看回放。',
            },
            'zh-Hant': {
                title_key: '新的幽靈戰報',
                body_key: '有玩家遭遇了你的幽靈陣容，點擊查看回放。',
            },
        }

        def parse_strings_file(text: str) -> dict[str, str]:
            out: dict[str, str] = {}
            for raw_line in text.splitlines():
                line = raw_line.strip()
                if not line:
                    continue
                match = re.fullmatch(r'"((?:[^"\\]|\\.)*)"\s*=\s*"((?:[^"\\]|\\.)*)"\s*;', line)
                self.assertIsNotNone(match, f'Malformed .strings entry: {raw_line!r}')
                assert match is not None
                key = re.sub(r'\\(["\\])', r'\1', match.group(1))
                val = re.sub(r'\\(["\\])', r'\1', match.group(2))
                self.assertNotIn(key, out, f'Duplicate .strings key: {key!r}')
                out[key] = val
            return out

        for lang, table in expected.items():
            strings_path = ROOT / f'app/Resources/{lang}.lproj/Localizable.strings'
            self.assertTrue(strings_path.is_file(), f'Missing {strings_path}')
            self.assertEqual(parse_strings_file(strings_path.read_text(encoding='utf-8')), table)
            if shutil.which('plutil') is not None:
                xml = subprocess.check_output(['plutil', '-convert', 'xml1', '-o', '-', str(strings_path)])
                self.assertEqual(plistlib.loads(xml), table)

        pbxproj = plistlib.loads((ROOT / 'app/BazaarPlusPlus.xcodeproj/project.pbxproj').read_bytes())
        objects = pbxproj['objects']
        project = objects[pbxproj['rootObject']]
        for lang in expected:
            self.assertIn(lang, project['knownRegions'])

        variant_groups = []
        for obj in objects.values():
            if obj.get('isa') == 'PBXResourcesBuildPhase':
                for build_file_id in obj.get('files', []):
                    ref = objects[objects[build_file_id]['fileRef']]
                    if ref.get('isa') == 'PBXVariantGroup' and ref.get('name') == 'Localizable.strings':
                        variant_groups.append(ref)
        self.assertEqual(len(variant_groups), 1)
        child_paths = {objects[cid]['path'] for cid in variant_groups[0]['children']}
        self.assertEqual(
            child_paths,
            {f'Resources/{lang}.lproj/Localizable.strings' for lang in expected},
        )

        # Verify Foundation bundle lookup resolves every localization using real macOS/iOS CFBundle APIs.
        if shutil.which('xcrun') is not None:
            with tempfile.TemporaryDirectory() as tmp:
                bundle = Path(tmp) / 'Probe.bundle'
                contents = bundle / 'Contents'
                res = contents / 'Resources'
                res.mkdir(parents=True)
                (contents / 'Info.plist').write_bytes(plistlib.dumps({
                    'CFBundleIdentifier': 'com.bazaarplusplus.ios.l10n.test',
                    'CFBundleName': 'Probe',
                    'CFBundleDevelopmentRegion': 'en',
                }))
                for lang in expected:
                    dst = res / f'{lang}.lproj'
                    dst.mkdir()
                    shutil.copy2(ROOT / f'app/Resources/{lang}.lproj/Localizable.strings', dst / 'Localizable.strings')
                driver = Path(tmp) / 'check_l10n.m'
                binary = Path(tmp) / 'check_l10n'
                driver.write_text(
                    r"""
#import <Foundation/Foundation.h>
#import <assert.h>

int main(int argc, const char **argv) {
    @autoreleasepool {
        assert(argc == 2);
        NSURL *url = [NSURL fileURLWithPath:[NSString stringWithUTF8String:argv[1]]];
        CFBundleRef bundle = CFBundleCreate(kCFAllocatorDefault, (__bridge CFURLRef)url);
        assert(bundle != NULL);
        NSString *titleKey = @"New Ghost Battle";
        NSString *bodyKey = @"A player faced your ghost board. Tap to watch the replay.";

        NSDictionary<NSString *, NSArray<NSString *> *> *cases = @{
            @"en": @[@"New Ghost Battle", @"A player faced your ghost board. Tap to watch the replay."],
            @"zh-Hans": @[@"新的幽灵战报", @"有玩家遭遇了你的幽灵阵容，点击查看回放。"],
            @"zh-Hant": @[@"新的幽靈戰報", @"有玩家遭遇了你的幽靈陣容，點擊查看回放。"],
        };
        for (NSString *lang in cases) {
            NSArray<NSString *> *langs = @[lang];
            NSString *title = (__bridge_transfer NSString *)CFBundleCopyLocalizedStringForLocalizations(
                bundle, (__bridge CFStringRef)titleKey, (__bridge CFStringRef)titleKey,
                CFSTR("Localizable"), (__bridge CFArrayRef)langs);
            NSString *body = (__bridge_transfer NSString *)CFBundleCopyLocalizedStringForLocalizations(
                bundle, (__bridge CFStringRef)bodyKey, (__bridge CFStringRef)bodyKey,
                CFSTR("Localizable"), (__bridge CFArrayRef)langs);
            assert([title isEqualToString:cases[lang][0]]);
            assert([body isEqualToString:cases[lang][1]]);
        }
        // Unmapped locale falls back cleanly to the English key strings.
        NSString *fallbackTitle = (__bridge_transfer NSString *)CFBundleCopyLocalizedStringForLocalizations(
            bundle, (__bridge CFStringRef)titleKey, (__bridge CFStringRef)titleKey,
            CFSTR("Localizable"), (__bridge CFArrayRef)@[@"ja"]);
        NSString *fallbackBody = (__bridge_transfer NSString *)CFBundleCopyLocalizedStringForLocalizations(
            bundle, (__bridge CFStringRef)bodyKey, (__bridge CFStringRef)bodyKey,
            CFSTR("Localizable"), (__bridge CFArrayRef)@[@"ja"]);
        assert([fallbackTitle isEqualToString:titleKey]);
        assert([fallbackBody isEqualToString:bodyKey]);
        CFRelease(bundle);
    }
    return 0;
}
"""
                )
                subprocess.run(
                    ['xcrun', 'clang', '-fobjc-arc', '-Wall', '-Wextra', '-Werror',
                     '-framework', 'Foundation', str(driver), '-o', str(binary)],
                    check=True,
                )
                subprocess.run([str(binary), str(bundle)], check=True)


if __name__ == '__main__':
    unittest.main()

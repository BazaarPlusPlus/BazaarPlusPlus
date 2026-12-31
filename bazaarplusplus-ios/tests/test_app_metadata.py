from importlib import import_module
import io
import json
import os
from pathlib import Path
import plistlib
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))

import app_metadata
import build as build_tool
import testflight

package_app = import_module('package-app')
audit_device = import_module('audit-device')


def staged_game(root, target):
    out = root / 'build/ios' / target
    out.mkdir(parents=True)
    (out / 'source.json').write_text('{"version":"1.0.13639-prod"}')
    return out


class AppMetadataTests(unittest.TestCase):
    def setUp(self):
        self.enterContext(patch.dict(os.environ, {'BPP_IOS_BUILD_NUMBER': '', 'BPP_IOS_SHORT_VERSION': '1.0'}))

    def test_privacy_manifest_valid_and_complete(self):
        manifest_path = ROOT / 'app/Resources/PrivacyInfo.xcprivacy'
        declared = app_metadata.check_privacy_manifest(manifest_path)
        self.assertEqual(
            declared,
            {
                'NSPrivacyAccessedAPICategoryDiskSpace': ['E174.1'],
                'NSPrivacyAccessedAPICategoryFileTimestamp': ['C617.1'],
                'NSPrivacyAccessedAPICategorySystemBootTime': ['35F9.1'],
                'NSPrivacyAccessedAPICategoryUserDefaults': ['CA92.1'],
            },
        )

    def test_privacy_manifest_rejects_missing_file(self):
        with tempfile.TemporaryDirectory() as tmp:
            with self.assertRaises(ValueError):
                app_metadata.check_privacy_manifest(Path(tmp) / 'PrivacyInfo.xcprivacy')

    def test_xcodeproj_copies_privacy_manifest_as_resource(self):
        pbxproj = plistlib.loads((ROOT / 'app/BazaarPlusPlus.xcodeproj/project.pbxproj').read_bytes())
        objects = pbxproj['objects']
        resource_paths = set()
        for obj in objects.values():
            if obj.get('isa') == 'PBXResourcesBuildPhase':
                for build_file_id in obj.get('files', []):
                    file_ref_id = objects[build_file_id]['fileRef']
                    ref = objects[file_ref_id]
                    if 'path' in ref:
                        resource_paths.add(ref['path'])
                    elif ref.get('isa') == 'PBXVariantGroup':
                        for child_id in ref.get('children', []):
                            resource_paths.add(objects[child_id]['path'])
        self.assertIn('Resources/PrivacyInfo.xcprivacy', resource_paths)
        for lang in ('en', 'zh-Hans', 'zh-Hant'):
            self.assertIn(f'Resources/{lang}.lproj/Localizable.strings', resource_paths)

    def test_scene_orientation_and_recovery_hooks(self):
        src = (ROOT / 'app/Host/main.mm').read_text()
        self.assertIn('[BPPSplashViewController new]', src)
        self.assertIn('supportedInterfaceOrientationsForWindow:', src)
        self.assertIn('root.supportedInterfaceOrientations', src)
        self.assertIn('[controller bppHandleDidEnterBackground]', src)
        self.assertIn('didFinishLaunchingWithOptions:', src)
        self.assertIn('didRegisterForRemoteNotificationsWithDeviceToken:', src)
        self.assertIn('didFailToRegisterForRemoteNotificationsWithError:', src)
        self.assertIn('[[BPPGhostPushHost shared] installOnLaunchWithOptions:launchOptions]', src)
        self.assertIn('[[BPPGhostPushHost shared] handleNotificationResponse:options.notificationResponse]', src)
        for selector, event in [('didUpdateEffectiveGeometry', 'GeometryChanged'),
                                ('sceneDidBecomeActive', 'BecameActive'),
                                ('sceneWillEnterForeground', 'EnteringForeground')]:
            self.assertRegex(src, rf'{selector}:[^}}]*SceneEvent::{event}\b')

    def test_info_plist_app_store_metadata(self):
        info = plistlib.loads((ROOT / 'app/Resources/Info.plist').read_bytes())
        self.assertIs(info['ITSAppUsesNonExemptEncryption'], False)
        self.assertEqual(info['LSApplicationCategoryType'], 'public.app-category.games')
        self.assertIs(info['LSSupportsGameMode'], True)
        self.assertIs(info['LSRequiresIPhoneOS'], True)
        self.assertNotIn('UIRequiresFullScreen', info)
        self.assertEqual(info['UIInterfaceOrientation'], 'UIInterfaceOrientationLandscapeRight')
        self.assertEqual(info['UISupportedInterfaceOrientations~ipad'][:2],
                         ['UIInterfaceOrientationLandscapeRight', 'UIInterfaceOrientationLandscapeLeft'])
        self.assertEqual(info['UIRequiredDeviceCapabilities'], ['arm64', 'metal'])
        self.assertEqual(info['UILaunchScreen'], {})
        self.assertIs(info['CADisableMinimumFrameDurationOnPhone'], True)
        self.assertEqual(
            info['UISupportedInterfaceOrientations'],
            ['UIInterfaceOrientationLandscapeLeft', 'UIInterfaceOrientationLandscapeRight'],
        )
        self.assertEqual(
            set(info['UISupportedInterfaceOrientations~ipad']),
            {
                'UIInterfaceOrientationPortrait',
                'UIInterfaceOrientationPortraitUpsideDown',
                'UIInterfaceOrientationLandscapeLeft',
                'UIInterfaceOrientationLandscapeRight',
            },
        )

    def test_device_entitlements_do_not_hardcode_get_task_allow(self):
        entitlements = plistlib.loads((ROOT / 'app/Resources/device.entitlements').read_bytes())
        self.assertNotIn('get-task-allow', entitlements)
        self.assertEqual(entitlements['aps-environment'], 'development')
        self.assertIs(entitlements['com.apple.developer.kernel.increased-memory-limit'], True)
        self.assertIs(entitlements['com.apple.developer.kernel.extended-virtual-addressing'], True)

    def test_build_number_resolution_and_validation(self):
        self.assertEqual(app_metadata.resolve_build_number('1.0.13639-prod'), '13639')
        self.assertEqual(app_metadata.resolve_build_number('1.0.13639-prod', '13639.1'), '13639.1')
        self.assertEqual(app_metadata.resolve_build_number('1.0.13639-prod', '1363901'), '1363901')
        self.assertEqual(app_metadata.resolve_build_number('1.0.13639-prod', '13639.1.2'), '13639.1.2')
        for invalid in ['', '13639.1.2.3', '13639-beta', '13639.', '.13639', '13639..1', 'abc']:
            with self.subTest(invalid=invalid):
                with self.assertRaises(ValueError):
                    app_metadata.resolve_build_number('1.0.13639-prod', invalid)

    def test_version_precedence_and_validation(self):
        with tempfile.TemporaryDirectory() as tmp:
            version = Path(tmp) / 'VERSION'
            version.write_text('6.8.2\n')
            os.environ.pop('BPP_IOS_SHORT_VERSION')
            self.assertEqual(app_metadata.resolve_short_version(version), '6.8.2')
            os.environ.update(BPP_IOS_SHORT_VERSION='7', BPP_IOS_BUILD_NUMBER='13639.3')
            self.assertEqual(app_metadata.resolve_short_version(version), '7')
            self.assertEqual(app_metadata.resolve_short_version(version, '7.1'), '7.1')
            self.assertEqual(app_metadata.resolve_build_number('1.0.13639'), '13639.3')
            self.assertEqual(app_metadata.resolve_build_number('1.0.13639', '42'), '42')
            for invalid in ['', 'v1', '1.2.3.4', '1..3', '１', '1.', '6.8-beta']:
                with self.subTest(invalid=invalid), self.assertRaisesRegex(ValueError, 'CFBundleShortVersionString'):
                    app_metadata.resolve_short_version(version, invalid)
            os.environ.update(BPP_IOS_SHORT_VERSION='bad', BPP_IOS_BUILD_NUMBER='bad')
            with self.assertRaisesRegex(ValueError, 'CFBundleShortVersionString'):
                app_metadata.resolve_short_version(version)
            with self.assertRaisesRegex(ValueError, 'CFBundleVersion'):
                app_metadata.resolve_build_number('1.0.13639')

    def test_package_app_cli_and_xcode_environment_write_versions(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self.enterContext(patch.object(package_app, 'ROOT', root))
            self.enterContext(patch.object(package_app.subprocess, 'run'))
            out = staged_game(root, 'device')
            (out / 'fmod-stub').touch()
            (root / 'build/mono-etc/mono').mkdir(parents=True)
            (root / 'toolchain.lock.json').write_text('{"sqlite":{"folder":"sqlite"},"alembicNative":{}}')
            sqlite = root / 'build/vendor/sqlite'
            sqlite.mkdir(parents=True)
            (sqlite / 'sqlite3.c').write_text('/* license */')
            app = root / 'Test.app'
            app.mkdir()
            info = app / 'Info.plist'
            info.write_bytes(plistlib.dumps({}))
            os.environ.update(BPP_IOS_SHORT_VERSION='7.2', BPP_IOS_BUILD_NUMBER='41')
            for flags, short, number in [([], '7.2', '41'), (['--short-version', '8', '--build-number', '42'], '8', '42')]:
                package_app.main([str(app), 'device', *flags])
                self.assertEqual(plistlib.loads(info.read_bytes()), {
                    'CFBundleShortVersionString': short, 'CFBundleVersion': number, 'BPPGameVersion': '1.0.13639-prod',
                })

    def test_app_bundle_size_gate_passes_and_ignores_symlinks(self):
        self.assertEqual(app_metadata.MAX_DEVICE_APP_BUNDLE_BYTES, 3_850_000_000)
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / 'BazaarPlusPlus.app'
            nested = app / 'GameData/Data'
            nested.mkdir(parents=True)
            (app / 'BazaarPlusPlus').write_bytes(b'a' * 1_500)
            (nested / 'bundle.bin').write_bytes(b'b' * 2_500)
            (nested / 'alias.bin').symlink_to(nested / 'bundle.bin')

            self.assertEqual(app_metadata.app_bundle_size(app), 4_000)
            result = app_metadata.check_app_bundle_size(app, max_bytes=4_000)
            self.assertEqual(result, {'appBundleBytes': 4_000, 'appBundleGB': 0.0})

        with patch.object(app_metadata, 'app_bundle_size', return_value=3_412_345_678):
            self.assertEqual(
                app_metadata.check_app_bundle_size(Path('/unused')),
                {'appBundleBytes': 3_412_345_678, 'appBundleGB': 3.412},
            )

    def test_app_bundle_size_gate_fails_above_3_85_gb(self):
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / 'BazaarPlusPlus.app'
            app.mkdir()
            (app / 'payload.bin').write_bytes(b'x' * 101)
            with self.assertRaises(ValueError) as ctx:
                app_metadata.check_app_bundle_size(app, max_bytes=100)
            self.assertIn('exceeds hard limit', str(ctx.exception))

        with patch.object(app_metadata, 'app_bundle_size', return_value=3_850_000_001):
            with self.assertRaises(ValueError) as ctx:
                app_metadata.check_app_bundle_size(Path('/unused'))
            self.assertIn('3.850 GB', str(ctx.exception))
            self.assertIn('4.0 GB', str(ctx.exception))

    def test_build_enforces_device_bundle_size_gate(self):
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / 'BazaarPlusPlus.app'
            app.mkdir()
            (app / 'payload.bin').write_bytes(b'x' * 512)
            size = build_tool.enforce_device_bundle_size(app)
            self.assertEqual(size, {'appBundleBytes': 512, 'appBundleGB': 0.0})
            with patch.object(app_metadata, 'app_bundle_size', return_value=3_850_000_001):
                with self.assertRaises(ValueError) as ctx:
                    build_tool.enforce_device_bundle_size(app)
                self.assertIn('exceeds hard limit', str(ctx.exception))

    def test_no_aot_mod_overrides_environment_through_compiler(self):
        aot = build_tool.mono_aot
        argv = ['build.py', 'simulator', '--fmod-stub', '--no-aot-mod']
        with tempfile.TemporaryDirectory() as tmp, patch.object(build_tool, 'ROOT', Path(tmp)), \
                patch.dict(os.environ, {'BPP_IOS_BUILD_NUMBER': '', 'BPP_IOS_AOT_MOD': '1'}), \
                patch('sys.argv', argv), patch.object(aot, 'build') as compile_aot:
            staged_game(Path(tmp), 'simulator')
            (Path(tmp) / 'toolchain.lock.json').write_text('{"fmodRequired":{"unityPackage":{"filename":"stub"}}}')

            def run(command, **kwargs):
                if command[1].endswith('/build-aot.sh'):
                    self.assertEqual(command[4:], ['--no-aot-mod'])
                    aot.main([*command[2:4], 'compiler', 'iphonesimulator', 'arm64', *command[4:]])
                    raise StopIteration

            with patch.object(build_tool.subprocess, 'run', side_effect=run), self.assertRaises(StopIteration):
                build_tool.main()
            compile_aot.assert_called_once()
            self.assertIs(compile_aot.call_args.kwargs['aot_mod'], False)

    def test_aot_receipt_audit_and_app_only(self):
        aot = build_tool.mono_aot
        with tempfile.TemporaryDirectory() as tmp, patch.dict(os.environ, {
                'BPP_IOS_BUILD_NUMBER': '', 'BPP_IOS_AOT_MOD': '0'}), \
                patch.object(aot, 'HOT', ['mscorlib']), patch.object(aot, 'harmony_exclusions', return_value=b''), \
                patch.object(build_tool.subprocess, 'run'), patch('sys.stderr', new_callable=io.StringIO) as stderr:
            root = Path(tmp)
            self.enterContext(patch.object(build_tool, 'ROOT', root))
            (root / 'toolchain.lock.json').write_text('{"fmodRequired":{"unityPackage":{"filename":"stub"}}}')
            out = staged_game(root, 'simulator')
            managed = out / 'GameData/Data/Managed'
            managed.mkdir(parents=True)
            (managed / 'mscorlib.dll').touch()
            mod = managed / 'BazaarPlusPlus.dll'
            mod.touch()
            (out / 'fmod-stub').touch()
            path = out / 'linked-aot.json'
            argv = ['build.py', 'simulator', '--app-only', '--fmod-stub']
            for mode in (False, True):
                linked = aot.receipt(managed, b'', aot_mod=mode)
                path.write_text(json.dumps(linked))
                self.assertEqual(audit_device.verify_aot_receipt(managed, b'', path), linked)
                with patch('sys.argv', argv + (['--aot-mod'] if mode else [])):
                    build_tool.main()
            with patch('sys.argv', argv):
                with self.assertRaises(SystemExit):
                    build_tool.main()
                self.assertIn('--aot-mod', stderr.getvalue())
                os.environ['BPP_IOS_AOT_MOD'] = '1'
                build_tool.main()
                linked['mvids']['BazaarPlusPlus'] = 'stale'
                path.write_text(json.dumps(linked))
                with self.assertRaisesRegex(ValueError, 'MVID'):
                    audit_device.verify_aot_receipt(managed, b'', path)
                with self.assertRaises(SystemExit):
                    build_tool.main()
                path.write_text(json.dumps(aot.receipt(managed, b'', aot_mod=True)))
                mod.write_bytes(b'rebuilt')
                with self.assertRaises(SystemExit):
                    build_tool.main()
                self.assertIn('MVID', stderr.getvalue())
                with self.assertRaisesRegex(ValueError, 'MVID'):
                    audit_device.verify_aot_receipt(managed, b'', path)

    def test_build_main_fails_oversized_device_app_and_skips_gate_on_simulator(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / 'toolchain.lock.json').write_text(
                '{"fmodRequired": {"unityPackage": {"filename": "fmod.unitypackage"}}}'
            )
            for target in ('device', 'simulator'):
                out = staged_game(root, target)
                (out / 'GameData/Data/Managed').mkdir(parents=True)
                (out / 'linked-aot.json').write_text('{"modules": []}')
                (out / 'fmod-stub').touch()
                sdk = 'iphoneos' if target == 'device' else 'iphonesimulator'
                (out / f'app-derived/Build/Products/Release-{sdk}/BazaarPlusPlus.app').mkdir(parents=True)

            with patch.dict(os.environ, {'BPP_IOS_BUILD_NUMBER': ''}), \
                    patch.object(build_tool, 'ROOT', root), \
                    patch.object(build_tool.mono_aot, 'receipt', return_value={'modules': []}), \
                    patch.object(build_tool.subprocess, 'run') as run, \
                    patch.object(app_metadata, 'app_bundle_size', return_value=3_900_000_000):
                with patch('sys.argv', ['build.py', 'device', '--fmod-stub', '--unsigned', '--app-only']):
                    with self.assertRaises(SystemExit) as ctx:
                        build_tool.main()
                    self.assertIn('3.900 GB', str(ctx.exception))
                    self.assertIn('3.850 GB', str(ctx.exception))

                build_tool.main(['simulator', '--fmod-stub', '--app-only', '--short-version', '7.5'])
                xcode = run.call_args_list[-2].args[0]
                self.assertEqual(xcode[0], 'xcodebuild')
                for setting in ['BPP_IOS_SHORT_VERSION=7.5', 'MARKETING_VERSION=7.5',
                                'BPP_IOS_BUILD_NUMBER=13639', 'CURRENT_PROJECT_VERSION=13639']:
                    self.assertIn(setting, xcode)


class TestFlightVersionTests(unittest.TestCase):
    def setUp(self):
        self.enterContext(patch.dict(os.environ, {'BPP_IOS_SHORT_VERSION': '', 'BPP_IOS_BUILD_NUMBER': ''}))
        self.version = Path(self.enterContext(tempfile.TemporaryDirectory())) / 'VERSION'
        self.version.write_text('6.9.2\n')

    def test_mod_codes_and_rollovers(self):
        for version, code in [('6.9.1', '60901'), ('6.9.2', '60902'), ('6.10.0', '61000'),
                              ('7.0.0', '70000'), ('12.34.56', '123456'), ('1.99.99', '19999')]:
            with self.subTest(version=version):
                self.assertEqual(app_metadata.encode_mod_version(version), code)
        codes = [int(app_metadata.encode_mod_version(v)) for v in ('6.9.9', '6.10.0', '7.0.0')]
        self.assertLess(codes[0], codes[1])
        self.assertLess(codes[1], codes[2])

    def test_reject_invalid_mod_versions(self):
        for value in ['0.1.0', '6.100.0', '6.9.100', '6.9', '6.9.1.2', '6.9.1-beta', '06.9.1',
                      '6.09.1', '6.9.01', '6.-1.0', '6.9.１']:
            with self.subTest(value=value), self.assertRaisesRegex(ValueError, 'mod version'):
                app_metadata.encode_mod_version(value)

    def test_short_version_pin_and_precedence(self):
        resolve = app_metadata.resolve_testflight_short_version
        self.assertEqual(resolve(), '6.8.0')
        os.environ['BPP_IOS_SHORT_VERSION'] = '7.4.3'
        for override in [None, '6.9.1']:
            with self.subTest(override=override), self.assertRaisesRegex(
                    ValueError, '6.8.0.*External Beta.*--allow-short-version-change'):
                resolve(override)
        self.assertEqual(resolve('6.8.0'), '6.8.0')
        self.assertEqual(resolve(allow_change=True), '7.4.3')
        self.assertEqual(resolve('10.0.0', allow_change=True), '10.0.0')
        with self.assertRaises(ValueError):
            resolve('v2', allow_change=True)

    def test_build_number_order_and_revision(self):
        resolve = app_metadata.resolve_testflight_build_number
        number = resolve(self.version)
        hotfix = resolve(self.version, revision=1)
        self.assertEqual(number, '60902')
        self.assertEqual(hotfix, '60902.1')
        self.version.write_text('6.9.3')
        next_build = resolve(self.version)
        self.assertEqual(next_build, '60903')
        self.assertLess(tuple(map(int, number.split('.'))), tuple(map(int, hotfix.split('.'))))
        self.assertLess(tuple(map(int, hotfix.split('.'))), tuple(map(int, next_build.split('.'))))

    def test_build_number_exceeds_previous_game_prefixed_upload(self):
        self.version.write_text('6.9.4')
        number = app_metadata.resolve_testflight_build_number(self.version)
        self.assertEqual(number, '60904')
        self.assertGreater(tuple(map(int, number.split('.'))), (13639, 60903))

    def test_invalid_revision(self):
        for revision in [0, -1, True, 2.5, '3']:
            with self.subTest(revision=revision), self.assertRaisesRegex(ValueError, '--revision'):
                app_metadata.resolve_testflight_build_number(self.version, revision=revision)
        with self.assertRaisesRegex(ValueError, 'CFBundleVersion'):
            app_metadata.resolve_testflight_build_number(self.version, revision=10**12)

    def test_build_number_overrides(self):
        resolve = app_metadata.resolve_testflight_build_number
        self.version.unlink()
        with self.assertRaisesRegex(ValueError, '--revision'):
            resolve(self.version, '42', revision=1)
        os.environ['BPP_IOS_BUILD_NUMBER'] = '89.3'
        self.assertEqual(resolve(self.version), '89.3')
        with self.assertRaisesRegex(ValueError, '--revision'):
            resolve(self.version, revision=2)
        for value in ['0', '8.0.3', '123456789.12345678']:
            self.assertEqual(resolve(self.version, value), value)
        for value in ['', '06', '13639.060902', '1.2.03', '123456789.123456789', '1.2.3.4', '-3', '1..2']:
            with self.subTest(value=value), self.assertRaisesRegex(ValueError, 'CFBundleVersion'):
                resolve(self.version, value)


class TestFlightTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve() / 'ios'
        (self.root.parent / 'VERSION').write_text('6.9.1')
        self.enterContext(patch.object(testflight, 'ROOT', self.root))
        self.home = self.root.parent / 'config'
        self.home.mkdir()
        self.staged = self.root.parent / 'staged'
        self.staged.mkdir()
        self.enterContext(patch.dict(os.environ, {
            'BPP_IOS_SHORT_VERSION': '', 'BPP_IOS_BUILD_NUMBER': '',
            'BPP_CONFIG_HOME': str(self.home), 'BPP_SIGNING_SECRETS_DIR': '',
            'APPLE_API_KEY': '', 'APPLE_API_ISSUER': '', 'APPLE_API_KEY_PATH': '',
        }))
        self.run_command = self.enterContext(patch.object(testflight.subprocess, 'run'))
        self.output = self.enterContext(patch.object(testflight.subprocess, 'check_output'))
        self.archive = self.root / 'build/testflight/BazaarPlusPlus.xcarchive'
        self.app = self.archive / 'Products/Applications/BazaarPlusPlus.app'
        self.app.mkdir(parents=True)
        self.info = {'CFBundleShortVersionString': '6.8.0', 'CFBundleVersion': '60901'}
        (self.app / 'Info.plist').write_bytes(plistlib.dumps(self.info))
        (self.archive / 'Info.plist').write_bytes(plistlib.dumps({'ApplicationProperties': self.info}))
        resources = self.root / 'app/Resources'
        resources.mkdir(parents=True)
        self.required = resources / 'device.entitlements'
        self.required.write_bytes((ROOT / 'app/Resources/device.entitlements').read_bytes())
        (self.app / 'PrivacyInfo.xcprivacy').write_bytes((ROOT / 'app/Resources/PrivacyInfo.xcprivacy').read_bytes())
        self.config = self.root / 'app/Signing.local.xcconfig'
        self.config.write_text('DEVELOPMENT_TEAM[sdk=iphoneos*] = TEAM123 // local')
        device = staged_game(self.root, 'device')
        (device / 'GameData').mkdir()
        products = device / 'derived/Build/Products/Release-iphoneos'
        (products / 'UnityFramework.framework').mkdir(parents=True)
        dsym = products / 'UnityFramework.framework.dSYM'
        dsym.mkdir()
        (dsym / 'symbols').touch()
        self.uuid = 'UUID: 115B89C9-5802-4811-9DBE-40F9DC8497F0 (arm64) '
        self.push_exports = '\n'.join(sorted(app_metadata.REQUIRED_PUSH_EXPORTS | app_metadata.REQUIRED_ATTEST_EXPORTS)) + '\n'
        self.output.side_effect = [self.required.read_bytes(), self.push_exports, self.uuid + 'framework', self.uuid + 'symbols']

    def test_parse_options_and_signing(self):
        self.assertTrue(testflight.parse_args([]).aot_mod)
        args = testflight.parse_args(['--short-version', '8.1', '--build-number', '42', '--no-aot-mod',
                                     '--game-app', 'Game.app', '--mod-dir', 'mod', '--out-dir', 'out'])
        self.assertEqual((args.short_version, args.build_number, args.aot_mod), ('8.1', '42', False))
        self.assertEqual((args.game_app, args.mod_dir, args.out_dir), (Path('Game.app'), Path('mod'), Path('out')))
        self.config.write_text('DEVELOPMENT_TEAM = ABC123\n')
        self.assertEqual(testflight.signing_team(self.config), 'ABC123')
        self.config.unlink()
        with self.assertRaisesRegex(ValueError, '--team-id'):
            testflight.signing_team(self.config)
        for args in [['--short-version', 'v1'], ['--build-number', '1..2'], ['--skip-build', '--mod-dir', 'new'],
                     ['--revision', '0'], ['--revision', '-2'], ['--revision', '2', '--build-number', '42']]:
            with self.subTest(args=args), patch('sys.stderr', new_callable=io.StringIO), self.assertRaises(SystemExit):
                testflight.parse_args(args)

    def assert_auth(self, argv, expected=None):
        self.run_command.reset_mock()
        with patch.object(testflight, 'verify_archive'):
            testflight.main(['--skip-build', *argv])
        commands = [call.args[0] for call in self.run_command.call_args_list]
        actions = ['archive'] if '--archive-only' in argv else ['archive', '-exportArchive']
        self.assertEqual([cmd[:2] for cmd in commands], [['xcodebuild', action] for action in actions])
        for cmd in commands:
            flags = [(arg, cmd[i + 1]) for i, arg in enumerate(cmd) if arg.startswith('-authenticationKey')]
            if expected is None:
                self.assertEqual(flags, [])
            else:
                key, issuer, path = expected
                self.assertEqual(flags, [('-authenticationKeyPath', str(path)), ('-authenticationKeyID', key),
                                         ('-authenticationKeyIssuerID', issuer)])

    def test_auth_sources_in_priority_order_and_account_override(self):
        self.assert_auth([])
        local = self.home / 'keys/AuthKey_LOCAL7.p8'
        local.parent.mkdir()
        local.touch()
        config = self.home / 'config.toml'
        config.write_text('[signing]\nAPPLE_API_KEY="LOCAL7"\nAPPLE_API_ISSUER="a1-23"\n')
        self.assert_auth([], ('LOCAL7', 'a1-23', local))
        custom = self.home / 'custom.p8'
        custom.touch()
        config.write_text(config.read_text() + 'APPLE_API_KEY_PATH="custom.p8"\n')
        self.assert_auth([], ('LOCAL7', 'a1-23', custom))

        os.environ['BPP_SIGNING_SECRETS_DIR'] = str(self.staged)
        self.assert_auth([], ('LOCAL7', 'a1-23', custom))
        (self.staged / 'apple-api-key').write_text(' CI8\n')
        (self.staged / 'apple-api-issuer').write_text(' b4-56\n')
        ci = self.staged / 'AuthKey_CI8.p8'
        ci.touch()
        self.assert_auth([], ('CI8', 'b4-56', ci))
        staged = self.staged / 'alternate.p8'
        staged.touch()
        (self.staged / 'apple-api-key-path').write_text(' alternate.p8\n')
        self.assert_auth([], ('CI8', 'b4-56', staged))

        direct = self.root / 'direct.p8'
        direct.touch()
        os.environ.update(APPLE_API_KEY='ENV9', APPLE_API_ISSUER='c7-89', APPLE_API_KEY_PATH=str(direct))
        self.assert_auth([], ('ENV9', 'c7-89', direct))
        cli = self.root / 'explicit.p8'
        cli.touch()
        argv = ['--auth-key-id', 'CLI42', '--auth-key-issuer-id', 'D0-13', '--auth-key-path', str(cli)]
        self.assert_auth(argv, ('CLI42', 'D0-13', cli))
        self.assert_auth([*argv, '--archive-only'], ('CLI42', 'D0-13', cli))
        self.assert_auth(['--use-xcode-account'])

    def test_account_rejects_each_explicit_auth_option(self):
        for option in ['--auth-key-id', '--auth-key-issuer-id', '--auth-key-path']:
            with self.subTest(option=option), patch('sys.stderr', new_callable=io.StringIO), \
                    self.assertRaises(SystemExit) as error:
                testflight.main(['--use-xcode-account', option, 'abc'])
            self.assertEqual(error.exception.code, 2)
        self.run_command.assert_not_called()

    def assert_auth_error(self, argv, message):
        with self.assertRaisesRegex(ValueError, message) as error:
            testflight.main(argv)
        self.run_command.assert_not_called()
        return str(error.exception)

    def test_partial_auth_never_borrows_lower_priority_fields(self):
        config = self.home / 'config.toml'
        config.write_text('[signing]\nAPPLE_API_KEY="LOCAL5"\n')
        self.assert_auth_error([], 'together')
        (self.home / 'local.p8').touch()
        config.write_text(config.read_text() + 'APPLE_API_ISSUER="be-59"\nAPPLE_API_KEY_PATH="local.p8"\n')
        os.environ['BPP_SIGNING_SECRETS_DIR'] = str(self.staged)
        (self.staged / 'apple-api-issuer').write_text('ca-62')
        self.assert_auth_error([], 'together')
        (self.staged / 'apple-api-key').write_text('CI3')
        (self.staged / 'AuthKey_CI3.p8').touch()
        os.environ.update(APPLE_API_KEY='ENV1', APPLE_API_ISSUER='e9-42')
        self.assert_auth_error([], 'together')
        os.environ['APPLE_API_KEY_PATH'] = str(self.home / 'local.p8')
        self.assert_auth_error(['--auth-key-path', str(self.home / 'local.p8')], 'together')

    def test_invalid_auth_stops_before_build_without_disclosing_values(self):
        key = self.root / 'secret.p8'
        key.write_text('PRIVATE_CONTENT')
        for key_id, issuer, path, message in [
                ('../BAD', 'ab-37', key, 'key ID'), ('KEY4', 'bc 45', key, 'issuer ID'),
                ('KEY5', 'ef-67\n', key, 'issuer ID'), ('KEY6', '7f-81', self.root, 'regular file'),
                ('KEY7', 'af-98', self.root / 'missing.p8', 'regular file')]:
            with self.subTest(key=key_id):
                error = self.assert_auth_error(['--auth-key-id', key_id, '--auth-key-issuer-id', issuer,
                                                '--auth-key-path', str(path)], message)
                for value in [key_id, issuer.strip(), str(path), 'PRIVATE_CONTENT']:
                    self.assertNotIn(value, error)

    def test_malformed_config_reports_only_path(self):
        config = self.home / 'config.toml'
        config.write_text('[signing]\nAPPLE_API_KEY = "FAKE_SECRET')
        error = self.assert_auth_error([], 'Invalid TOML')
        self.assertEqual(error, f'Invalid TOML in {config}')
        self.assertNotIn('FAKE_SECRET', error)
        self.assert_auth(['--use-xcode-account'])

    def test_skip_build_archives_and_verifies_without_upload(self):
        testflight.main(['--skip-build', '--archive-only'])
        archive, verify = [call.args[0] for call in self.run_command.call_args_list]
        self.assertEqual(archive[:2], ['xcodebuild', 'archive'])
        for setting in ['ARCHS=arm64', 'CODE_SIGN_STYLE=Automatic', 'DEVELOPMENT_TEAM=TEAM123',
                        '-allowProvisioningUpdates', 'BPP_IOS_SHORT_VERSION=6.8.0', 'MARKETING_VERSION=6.8.0',
                        'BPP_IOS_BUILD_NUMBER=60901', 'CURRENT_PROJECT_VERSION=60901']:
            self.assertIn(setting, archive)
        self.assertEqual(verify, ['codesign', '--verify', '--deep', '--strict', str(self.app)])
        self.assertTrue((self.archive / 'dSYMs/UnityFramework.framework.dSYM/symbols').is_file())
        self.assertFalse((self.archive.parent / 'ExportOptions.plist').exists())

    def test_revision_applies_to_build_and_archive(self):
        with patch.object(testflight, 'verify_archive') as verify:
            testflight.main(['--archive-only', '--revision', '2'])
        build, archive = [call.args[0] for call in self.run_command.call_args_list]
        self.assertEqual(build[build.index('--short-version') + 1], '6.8.0')
        self.assertEqual(build[build.index('--build-number') + 1], '60901.2')
        self.assertEqual(archive[:2], ['xcodebuild', 'archive'])
        self.assertIn('CURRENT_PROJECT_VERSION=60901.2', archive)
        self.assertIn('BPP_IOS_BUILD_NUMBER=60901.2', archive)
        verify.assert_called_once_with(self.archive, '6.8.0', '60901.2')

    def test_invalid_build_number_stops_before_build(self):
        os.environ['BPP_IOS_BUILD_NUMBER'] = '060901'
        with self.assertRaisesRegex(ValueError, 'CFBundleVersion'):
            testflight.main(['--archive-only'])
        self.run_command.assert_not_called()

    def test_invalid_mod_version_stops_before_build(self):
        (self.root.parent / 'VERSION').write_text('6.9.100')
        with self.assertRaisesRegex(ValueError, 'mod version'):
            testflight.main(['--archive-only'])
        self.run_command.assert_not_called()

    def test_short_version_change_stops_before_build(self):
        with self.assertRaisesRegex(ValueError, '--allow-short-version-change'):
            testflight.main(['--short-version', '6.9.1'])
        self.run_command.assert_not_called()

    def test_build_and_upload_with_explicit_versions(self):
        with patch.object(testflight, 'verify_archive') as verify:
            testflight.main(['--team-id', 'OTHER', '--allow-short-version-change',
                             '--short-version', '10.0.0', '--build-number', '42',
                             '--mod-dir', 'mod', '--game-app', 'Game.app'])
        build, archive, export = [call.args[0] for call in self.run_command.call_args_list]
        self.assertIn('--aot-mod', build)
        for flag, value in [('--mod-dir', 'mod'), ('--game-app', 'Game.app'),
                            ('--short-version', '10.0.0'), ('--build-number', '42')]:
            self.assertEqual(build[build.index(flag) + 1], value)
        self.assertIn('DEVELOPMENT_TEAM=OTHER', archive)
        self.assertIn('MARKETING_VERSION=10.0.0', archive)
        self.assertIn('CURRENT_PROJECT_VERSION=42', archive)
        verify.assert_called_once_with(self.archive, '10.0.0', '42')
        self.assertEqual(export[:2], ['xcodebuild', '-exportArchive'])
        self.assertIn('-allowProvisioningUpdates', export)
        options = Path(export[export.index('-exportOptionsPlist') + 1])
        self.assertEqual(plistlib.loads(options.read_bytes()), {
            'destination': 'upload', 'method': 'app-store-connect', 'teamID': 'OTHER',
            'signingStyle': 'automatic', 'manageAppVersionAndBuildNumber': False, 'uploadSymbols': True,
        })

    def test_missing_or_disabled_entitlement_stops_upload(self):
        for key in plistlib.loads(self.required.read_bytes()):
            signed = plistlib.loads(self.required.read_bytes())
            del signed[key]
            for values in [signed, {**signed, key: False}]:
                self.output.side_effect = [plistlib.dumps(values)]
                with self.subTest(values=values), self.assertRaisesRegex(ValueError, key):
                    testflight.main(['--skip-build'])
        self.assertFalse(any('-exportArchive' in call.args[0] for call in self.run_command.call_args_list))

    def test_aps_environment_accepts_production_and_rejects_invalid(self):
        signed = plistlib.loads(self.required.read_bytes())
        signed['aps-environment'] = 'production'
        self.output.side_effect = [plistlib.dumps(signed), self.push_exports, self.uuid + 'framework', self.uuid + 'symbols']
        testflight.verify_archive(self.archive, '6.8.0', '60901')
        signed['aps-environment'] = 'sandbox'
        self.output.side_effect = [plistlib.dumps(signed)]
        with self.assertRaisesRegex(ValueError, 'aps-environment'):
            testflight.verify_entitlements(self.app, self.required)

    def test_missing_push_exports_stops_archive_verification(self):
        signed = plistlib.loads(self.required.read_bytes())
        incomplete = '\n'.join(sorted(app_metadata.REQUIRED_PUSH_EXPORTS - {'_bpp_ios_push_clear_credentials'}))
        self.output.side_effect = [plistlib.dumps(signed), incomplete]
        with self.assertRaisesRegex(ValueError, 'missing required push bridge exports'):
            testflight.verify_archive(self.archive, '6.8.0', '60901')

    def test_missing_or_mismatched_symbol_uuids(self):
        for symbols in ['', self.uuid.replace('115B', '115C'), self.uuid.replace('arm64', 'x86_64')]:
            self.output.side_effect = [self.uuid, symbols]
            with self.subTest(symbols=symbols), self.assertRaisesRegex(ValueError, 'UUID'):
                testflight.verify_dsym('framework', 'symbols')

    def test_both_plists_must_match_requested_versions(self):
        for path in [self.archive, self.app]:
            for key in self.info:
                info = {**self.info, key: '9'}
                plist = path / 'Info.plist'
                original = plist.read_bytes()
                plist.write_bytes(plistlib.dumps({'ApplicationProperties': info} if path == self.archive else info))
                with self.subTest(path=path, key=key), self.assertRaisesRegex(ValueError, key):
                    testflight.verify_versions(self.archive, self.app, '6.8.0', '60901')
                plist.write_bytes(original)

    def test_archive_checks_size_and_privacy_before_export(self):
        with patch.object(app_metadata, 'app_bundle_size', return_value=3_850_000_001):
            with self.assertRaisesRegex(ValueError, 'hard limit'):
                testflight.main(['--skip-build'])
        self.output.side_effect = [self.required.read_bytes()]
        (self.app / 'PrivacyInfo.xcprivacy').unlink()
        with self.assertRaisesRegex(ValueError, 'privacy manifest'):
            testflight.main(['--skip-build'])
        self.assertFalse(any('-exportArchive' in call.args[0] for call in self.run_command.call_args_list))


if __name__ == '__main__':
    unittest.main()

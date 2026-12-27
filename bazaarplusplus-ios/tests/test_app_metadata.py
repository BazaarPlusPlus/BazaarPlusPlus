import importlib.util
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


def load_tool(name, filename):
    spec = importlib.util.spec_from_file_location(name, ROOT / 'tools' / filename)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


package_app = load_tool('package_app', 'package-app.py')
audit_device = load_tool('audit_device', 'audit-device.py')
build_tool = load_tool('build_tool', 'build.py')


class AppMetadataTests(unittest.TestCase):
    def test_privacy_manifest_valid_and_complete(self):
        manifest_path = ROOT / 'app/Resources/PrivacyInfo.xcprivacy'
        declared = audit_device.check_privacy_manifest(manifest_path)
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
                audit_device.check_privacy_manifest(Path(tmp) / 'PrivacyInfo.xcprivacy')

    def test_xcodeproj_copies_privacy_manifest_as_resource(self):
        pbxproj = plistlib.loads((ROOT / 'app/BazaarPlusPlus.xcodeproj/project.pbxproj').read_bytes())
        objects = pbxproj['objects']
        resource_paths = set()
        for obj in objects.values():
            if obj.get('isa') == 'PBXResourcesBuildPhase':
                for build_file_id in obj.get('files', []):
                    file_ref_id = objects[build_file_id]['fileRef']
                    resource_paths.add(objects[file_ref_id]['path'])
        self.assertIn('Resources/PrivacyInfo.xcprivacy', resource_paths)

    def test_info_plist_app_store_metadata(self):
        info = plistlib.loads((ROOT / 'app/Resources/Info.plist').read_bytes())
        self.assertIs(info['ITSAppUsesNonExemptEncryption'], False)
        self.assertIs(info['LSRequiresIPhoneOS'], True)
        self.assertIs(info['UIRequiresFullScreen'], True)
        self.assertEqual(info['UIRequiredDeviceCapabilities'], ['arm64', 'metal'])
        self.assertEqual(info['UILaunchScreen'], {})
        self.assertIs(info['CADisableMinimumFrameDurationOnPhone'], True)

    def test_device_entitlements_do_not_hardcode_get_task_allow(self):
        entitlements = plistlib.loads((ROOT / 'app/Resources/device.entitlements').read_bytes())
        self.assertNotIn('get-task-allow', entitlements)
        self.assertIs(entitlements['com.apple.developer.kernel.increased-memory-limit'], True)
        self.assertIs(entitlements['com.apple.developer.kernel.extended-virtual-addressing'], True)

    def test_build_number_resolution_and_validation(self):
        self.assertEqual(package_app.resolve_build_number('1.0.13639-prod'), '13639')
        self.assertEqual(package_app.resolve_build_number('1.0.13639-prod', '13639.1'), '13639.1')
        self.assertEqual(package_app.resolve_build_number('1.0.13639-prod', '1363901'), '1363901')
        self.assertEqual(package_app.resolve_build_number('1.0.13639-prod', '13639.1.2'), '13639.1.2')
        for invalid in ['', '13639.1.2.3', '13639-beta', '13639.', '.13639', '13639..1', 'abc']:
            with self.subTest(invalid=invalid):
                with self.assertRaises(ValueError):
                    package_app.resolve_build_number('1.0.13639-prod', invalid)

    def test_package_app_cli_args_and_env(self):
        parsed = package_app.parse_args(['build/BazaarPlusPlus.app', 'device', '--xcode'])
        self.assertTrue(parsed.xcode)
        self.assertIsNone(parsed.build_number)
        parsed = package_app.parse_args(['build/BazaarPlusPlus.app', 'device', '--xcode', '--build-number', '13639.2'])
        self.assertEqual(parsed.build_number, '13639.2')
        with patch.dict(os.environ, {'BPP_IOS_BUILD_NUMBER': '13639.3'}):
            args = package_app.parse_args(['build/BazaarPlusPlus.app', 'device'])
            override = args.build_number if args.build_number is not None else (os.environ.get('BPP_IOS_BUILD_NUMBER') or None)
            self.assertEqual(package_app.resolve_build_number('1.0.13639', override), '13639.3')

    def test_app_bundle_size_gate_passes_and_ignores_symlinks(self):
        self.assertEqual(audit_device.MAX_DEVICE_APP_BUNDLE_BYTES, 3_850_000_000)
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / 'BazaarPlusPlus.app'
            nested = app / 'GameData/Data'
            nested.mkdir(parents=True)
            (app / 'BazaarPlusPlus').write_bytes(b'a' * 1_500)
            (nested / 'bundle.bin').write_bytes(b'b' * 2_500)
            (nested / 'alias.bin').symlink_to(nested / 'bundle.bin')

            self.assertEqual(audit_device.app_bundle_size(app), 4_000)
            result = audit_device.check_app_bundle_size(app, max_bytes=4_000)
            self.assertEqual(result, {'appBundleBytes': 4_000, 'appBundleGB': 0.0})

        with patch.object(audit_device, 'app_bundle_size', return_value=3_412_345_678):
            self.assertEqual(
                audit_device.check_app_bundle_size(Path('/unused')),
                {'appBundleBytes': 3_412_345_678, 'appBundleGB': 3.412},
            )

    def test_app_bundle_size_gate_fails_above_3_85_gb(self):
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / 'BazaarPlusPlus.app'
            app.mkdir()
            (app / 'payload.bin').write_bytes(b'x' * 101)
            with self.assertRaises(ValueError) as ctx:
                audit_device.check_app_bundle_size(app, max_bytes=100)
            self.assertIn('exceeds hard limit', str(ctx.exception))

        with patch.object(audit_device, 'app_bundle_size', return_value=3_850_000_001):
            with self.assertRaises(ValueError) as ctx:
                audit_device.check_app_bundle_size(Path('/unused'))
            self.assertIn('3.850 GB', str(ctx.exception))
            self.assertIn('4.0 GB', str(ctx.exception))

    def test_build_enforces_device_bundle_size_gate(self):
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / 'BazaarPlusPlus.app'
            app.mkdir()
            (app / 'payload.bin').write_bytes(b'x' * 512)
            with patch.object(build_tool, 'load_tool', return_value=audit_device):
                size = build_tool.enforce_device_bundle_size(app)
                self.assertEqual(size, {'appBundleBytes': 512, 'appBundleGB': 0.0})
                with patch.object(audit_device, 'app_bundle_size', return_value=3_850_000_001):
                    with self.assertRaises(ValueError) as ctx:
                        build_tool.enforce_device_bundle_size(app)
                    self.assertIn('exceeds hard limit', str(ctx.exception))

    def test_no_aot_mod_overrides_environment_through_compiler(self):
        aot = build_tool.mono_aot
        argv = ['build.py', 'simulator', '--fmod-stub', '--no-aot-mod']
        with tempfile.TemporaryDirectory() as tmp, patch.object(build_tool, 'ROOT', Path(tmp)), \
                patch.dict(os.environ, {'BPP_IOS_BUILD_NUMBER': '', 'BPP_IOS_AOT_MOD': '1'}), \
                patch('sys.argv', argv), patch.object(aot, 'build') as compile_aot:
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
            out = root / 'build/ios/simulator'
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
                out = root / 'build/ios' / target
                (out / 'GameData/Data/Managed').mkdir(parents=True)
                (out / 'linked-aot.json').write_text('{"modules": []}')
                (out / 'fmod-stub').touch()
                sdk = 'iphoneos' if target == 'device' else 'iphonesimulator'
                (out / f'app-derived/Build/Products/Release-{sdk}/BazaarPlusPlus.app').mkdir(parents=True)

            with patch.dict(os.environ, {'BPP_IOS_BUILD_NUMBER': ''}), \
                    patch.object(build_tool, 'ROOT', root), \
                    patch.object(build_tool.mono_aot, 'receipt', return_value={'modules': []}), \
                    patch.object(build_tool.subprocess, 'run'), \
                    patch.object(build_tool, 'load_tool', return_value=audit_device), \
                    patch.object(audit_device, 'app_bundle_size', return_value=3_900_000_000):
                with patch('sys.argv', ['build.py', 'device', '--fmod-stub', '--unsigned', '--app-only']):
                    with self.assertRaises(SystemExit) as ctx:
                        build_tool.main()
                    self.assertIn('3.900 GB', str(ctx.exception))
                    self.assertIn('3.850 GB', str(ctx.exception))

                with patch('sys.argv', ['build.py', 'simulator', '--fmod-stub', '--app-only']):
                    build_tool.main()


if __name__ == '__main__':
    unittest.main()

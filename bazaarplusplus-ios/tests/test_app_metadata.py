import importlib.util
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


if __name__ == '__main__':
    unittest.main()

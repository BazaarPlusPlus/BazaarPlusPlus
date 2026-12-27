"""Version settings and distribution checks shared by the iOS packaging tools."""
import os
import plistlib
import re
import stat

MAX_DEVICE_APP_BUNDLE_BYTES = 3_850_000_000  # 3.85 GB decimal (150 MB margin below App Store Connect 4.0 GB cap)
REQUIRED_PRIVACY_API_REASONS = {
    'NSPrivacyAccessedAPICategoryFileTimestamp': 'C617.1',
    'NSPrivacyAccessedAPICategorySystemBootTime': '35F9.1',
    'NSPrivacyAccessedAPICategoryDiskSpace': 'E174.1',
    'NSPrivacyAccessedAPICategoryUserDefaults': 'CA92.1',
}


def validate_version_segments(value, field_name):
    if not re.fullmatch(r'[0-9]+(?:\.[0-9]+){0,2}', value):
        raise ValueError(f'Invalid {field_name} {value!r}: expected 1 to 3 dot-separated numeric segments')
    return value


def validate_short_version(value):
    return validate_version_segments(value, 'CFBundleShortVersionString')


def validate_build_number(value):
    return validate_version_segments(value, 'CFBundleVersion')


def resolve_short_version(root_version_path, override=None):
    if override is None:
        override = os.getenv('BPP_IOS_SHORT_VERSION') or root_version_path.read_text().strip()
    return validate_short_version(override)


def resolve_build_number(game_version, override=None):
    if override is None:
        override = os.getenv('BPP_IOS_BUILD_NUMBER') or game_version.split('-')[0].split('.')[-1]
    return validate_build_number(override)


def add_version_arguments(parser):
    parser.add_argument('--short-version', type=validate_short_version,
                        help='override CFBundleShortVersionString (defaults to BPP_IOS_SHORT_VERSION or VERSION)')
    parser.add_argument('--build-number', type=validate_build_number,
                        help='override CFBundleVersion (defaults to BPP_IOS_BUILD_NUMBER or game build segment)')


def xcode_version_settings(short_version, build_number):
    return [f'BPP_IOS_SHORT_VERSION={short_version}', f'MARKETING_VERSION={short_version}',
            f'BPP_IOS_BUILD_NUMBER={build_number}', f'CURRENT_PROJECT_VERSION={build_number}']


def app_bundle_size(app):
    total = 0
    for path in app.rglob('*'):
        st = path.lstat()
        if stat.S_ISREG(st.st_mode):
            total += st.st_size
    return total


def check_app_bundle_size(app, max_bytes=MAX_DEVICE_APP_BUNDLE_BYTES):
    total = app_bundle_size(app)
    gb = round(total / 1e9, 3)
    if total > max_bytes:
        limit_gb = round(max_bytes / 1e9, 3)
        raise ValueError(
            f'Device .app bundle uncompressed size {gb:.3f} GB ({total:,} bytes) exceeds '
            f'hard limit {limit_gb:.3f} GB ({max_bytes:,} bytes; 150 MB safety margin below '
            f'Apple App Store Connect 4.0 GB limit)'
        )
    return {'appBundleBytes': total, 'appBundleGB': gb}


def check_privacy_manifest(manifest_path):
    if not manifest_path.is_file():
        raise ValueError(f'Missing privacy manifest: {manifest_path}')
    manifest = plistlib.loads(manifest_path.read_bytes())
    if manifest.get('NSPrivacyTracking') is not False:
        raise ValueError('PrivacyInfo.xcprivacy must set NSPrivacyTracking to false')
    if manifest.get('NSPrivacyTrackingDomains') != []:
        raise ValueError('PrivacyInfo.xcprivacy must declare empty NSPrivacyTrackingDomains')
    if manifest.get('NSPrivacyCollectedDataTypes') != []:
        raise ValueError('PrivacyInfo.xcprivacy must declare empty NSPrivacyCollectedDataTypes')
    entries = manifest.get('NSPrivacyAccessedAPITypes')
    if not isinstance(entries, list):
        raise ValueError('PrivacyInfo.xcprivacy missing NSPrivacyAccessedAPITypes array')
    declared = {}
    for entry in entries:
        category = entry.get('NSPrivacyAccessedAPIType')
        reasons = entry.get('NSPrivacyAccessedAPITypeReasons')
        if not category or not isinstance(reasons, list):
            raise ValueError(f'Invalid NSPrivacyAccessedAPITypes entry: {entry}')
        declared.setdefault(category, set()).update(reasons)
    missing = {
        category: reason
        for category, reason in REQUIRED_PRIVACY_API_REASONS.items()
        if reason not in declared.get(category, set())
    }
    if missing:
        raise ValueError(f'PrivacyInfo.xcprivacy missing required-reason API declarations: {missing}')
    return {category: sorted(declared[category]) for category in sorted(declared)}

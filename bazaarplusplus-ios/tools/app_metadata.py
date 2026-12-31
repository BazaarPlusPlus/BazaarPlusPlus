"""Version settings and distribution checks shared by the iOS packaging tools."""
import os
import plistlib
import re
import stat

TESTFLIGHT_SHORT_VERSION = '6.8.0'  # Stay on the approved version to avoid a new External Beta review.
MAX_BUNDLE_VERSION_LENGTH = 18  # App Store Connect CFBundleVersion limit
MAX_DEVICE_APP_BUNDLE_BYTES = 3_850_000_000  # 3.85 GB decimal (150 MB margin below App Store Connect 4.0 GB cap)
REQUIRED_PRIVACY_API_REASONS = {
    'NSPrivacyAccessedAPICategoryFileTimestamp': 'C617.1',
    'NSPrivacyAccessedAPICategorySystemBootTime': '35F9.1',
    'NSPrivacyAccessedAPICategoryDiskSpace': 'E174.1',
    'NSPrivacyAccessedAPICategoryUserDefaults': 'CA92.1',
}
REQUIRED_ATTEST_EXPORTS = frozenset({
    '_bpp_ios_attest_is_supported',
    '_bpp_ios_attest_sign_challenge',
    '_bpp_ios_attest_mark_attested',
    '_bpp_ios_attest_reset_key',
})

REQUIRED_PUSH_EXPORTS = frozenset({
    '_bpp_ios_push_is_available',
    '_bpp_ios_push_get_permission_state',
    '_bpp_ios_push_request_permission',
    '_bpp_ios_push_copy_device_token',
    '_bpp_ios_push_dequeue_locator',
    '_bpp_ios_push_load_credentials',
    '_bpp_ios_push_save_credentials',
    '_bpp_ios_push_clear_credentials',
})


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


def encode_mod_version(mod_version: str) -> str:
    if not re.fullmatch(r'[1-9][0-9]*\.(?:0|[1-9][0-9]?)\.(?:0|[1-9][0-9]?)', mod_version):
        raise ValueError(f'Invalid mod version {mod_version!r}: expected major.minor.patch with major >= 1, '
                         'minor and patch 0-99 and no leading zeros')
    major, minor, patch = map(int, mod_version.split('.'))
    return str(major * 10000 + minor * 100 + patch)


def validate_testflight_build_number(value: str) -> str:
    validate_build_number(value)
    if len(value) > MAX_BUNDLE_VERSION_LENGTH:
        raise ValueError(f'CFBundleVersion must be at most {MAX_BUNDLE_VERSION_LENGTH} characters')
    if any(len(part) > 1 and part.startswith('0') for part in value.split('.')):
        raise ValueError('CFBundleVersion segments must not have leading zeros')
    return value


def resolve_testflight_short_version(override=None, *, allow_change=False) -> str:
    if override is None:
        override = os.getenv('BPP_IOS_SHORT_VERSION') or TESTFLIGHT_SHORT_VERSION
    value = validate_short_version(override)
    if value != TESTFLIGHT_SHORT_VERSION and not allow_change:
        raise ValueError(f'Changing TestFlight CFBundleShortVersionString from {TESTFLIGHT_SHORT_VERSION} '
                         f'to {value} triggers Apple External Beta re-review. Pass --allow-short-version-change.')
    return value


def resolve_testflight_build_number(root_version_path, override=None, revision=None) -> str:
    if revision is not None and (type(revision) is not int or revision < 1):
        raise ValueError('--revision must be an integer >= 1')
    explicit = override if override is not None else (os.getenv('BPP_IOS_BUILD_NUMBER') or None)
    if explicit is not None:
        if revision is not None:
            raise ValueError('--revision cannot be combined with --build-number or BPP_IOS_BUILD_NUMBER')
        return validate_testflight_build_number(explicit)
    result = encode_mod_version(root_version_path.read_text().strip())
    if revision is not None:
        result += f'.{revision}'
    return validate_testflight_build_number(result)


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

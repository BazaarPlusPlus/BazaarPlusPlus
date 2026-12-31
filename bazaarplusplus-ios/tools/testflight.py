#!/usr/bin/env python3
"""Archive and verify the device app, then upload it to App Store Connect."""
import argparse
import os
from pathlib import Path
import plistlib
import re
import shutil
import subprocess
import sys
import tomllib

import app_metadata

ROOT = Path(__file__).resolve().parents[1]


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--short-version', type=app_metadata.validate_short_version,
                        help=f'override BPP_IOS_SHORT_VERSION (default {app_metadata.TESTFLIGHT_SHORT_VERSION})')
    parser.add_argument('--allow-short-version-change', action='store_true',
                        help=f'allow changing the pinned {app_metadata.TESTFLIGHT_SHORT_VERSION} version '
                             'even though it triggers External Beta re-review')
    parser.add_argument('--build-number', type=app_metadata.validate_testflight_build_number,
                        help='override BPP_IOS_BUILD_NUMBER (default <modCode>)')
    parser.add_argument('--revision', type=int,
                        help='hotfix number >= 1 for <modCode>.<revision>')
    parser.add_argument('--mod-dir', type=Path)
    parser.add_argument('--game-app', type=Path)
    parser.add_argument('--aot-mod', action=argparse.BooleanOptionalAction, default=True)
    parser.add_argument('--skip-build', action='store_true', help='reuse staged device GameData and UnityFramework')
    parser.add_argument('--archive-only', action='store_true', help='verify the archive without uploading')
    parser.add_argument('--team-id', help='defaults to DEVELOPMENT_TEAM in app/Signing.local.xcconfig')
    parser.add_argument('--out-dir', type=Path, default=ROOT / 'build/testflight')
    parser.add_argument('--auth-key-path', type=Path, help='App Store Connect private key (.p8)')
    parser.add_argument('--auth-key-id', help='App Store Connect key ID')
    parser.add_argument('--auth-key-issuer-id', help='App Store Connect issuer ID')
    parser.add_argument('--use-xcode-account', action='store_true', help='ignore configured API keys')
    args = parser.parse_args(argv)
    if args.use_xcode_account and any(value is not None for value in cli_auth(args)):
        parser.error('--use-xcode-account cannot be combined with --auth-key-*')
    if args.revision is not None:
        if args.revision < 1:
            parser.error('--revision must be >= 1')
        if args.build_number is not None:
            parser.error('--revision cannot be combined with --build-number')
    if args.skip_build and (args.mod_dir or args.game_app):
        parser.error('--skip-build reuses staged content and cannot take --mod-dir or --game-app')
    return args


def cli_auth(args):
    return args.auth_key_id, args.auth_key_issuer_id, args.auth_key_path


def auth_fields(values):
    return values.get('APPLE_API_KEY'), values.get('APPLE_API_ISSUER'), values.get('APPLE_API_KEY_PATH')


def configured_auth(args, env):
    fields = cli_auth(args)
    if any(value is not None for value in fields):
        return fields
    fields = auth_fields(env)
    if any(fields):
        return fields

    if env.get('BPP_SIGNING_SECRETS_DIR'):
        staged = Path(env['BPP_SIGNING_SECRETS_DIR'])

        def read(name):
            path = staged / name
            return path.read_text().strip() if path.is_file() else ''

        key, issuer, path = read('apple-api-key'), read('apple-api-issuer'), read('apple-api-key-path')
        if key or issuer or path:
            return key, issuer, staged / (path or f'AuthKey_{key}.p8')

    home = Path(env.get('BPP_CONFIG_HOME') or Path.home() / '.config/bazaarplusplus')
    config = home / 'config.toml'
    if config.is_file():
        try:
            signing = tomllib.loads(config.read_text()).get('signing', {})
        except (tomllib.TOMLDecodeError, UnicodeError):
            raise ValueError(f'Invalid TOML in {config}') from None
        if not isinstance(signing, dict):
            raise ValueError(f'Invalid [signing] table in {config}')
        fields = auth_fields(signing)
        if any(value is not None and not isinstance(value, str) for value in fields):
            raise ValueError(f'Invalid App Store Connect fields in {config}')
        key, issuer, path = fields
        if any(fields):
            return key, issuer, home / (path or f'keys/AuthKey_{key}.p8')
    return None


def resolve_auth_args(args, env=None):
    if args.use_xcode_account:
        return []
    fields = configured_auth(args, os.environ if env is None else env)
    if fields is None:
        return []
    key, issuer, path = fields
    if not (key and issuer and path):
        raise ValueError('Provide App Store Connect key ID, issuer ID and key path together')
    if not re.fullmatch(r'[A-Za-z0-9]+', key):
        raise ValueError('Invalid App Store Connect key ID')
    if not re.fullmatch(r'[0-9A-Fa-f-]+', issuer):
        raise ValueError('Invalid App Store Connect issuer ID')
    key_path = Path(path)
    try:
        regular_file = key_path.is_file()
        resolved = key_path.resolve()
    except (OSError, ValueError):
        raise ValueError('Cannot access App Store Connect key file') from None
    if not regular_file:
        raise ValueError('App Store Connect key path must point to a regular file')
    return ['-authenticationKeyPath', str(resolved), '-authenticationKeyID', key,
            '-authenticationKeyIssuerID', issuer]


def signing_team(config):
    if config.is_file():
        for line in config.read_text().splitlines():
            match = re.fullmatch(r'\s*DEVELOPMENT_TEAM(?:\[sdk=iphoneos\*\])?\s*=\s*([A-Za-z0-9]+)\s*',
                                 line.split('//')[0])
            if match:
                return match[1]
    raise ValueError(f'Set DEVELOPMENT_TEAM in {config} or pass --team-id')


def verify_entitlements(app, required_path):
    required = plistlib.loads(required_path.read_bytes())
    signed = plistlib.loads(subprocess.check_output(['codesign', '-d', '--entitlements', '-', '--xml', str(app)]))
    for key, value in required.items():
        actual = signed.get(key)
        if key == 'aps-environment':
            # Xcode rewrites development -> production when signing archives for App Store / TestFlight.
            if actual not in ('development', 'production'):
                raise ValueError(f'Missing or incorrect signed entitlement: {key}')
        elif actual != value:
            raise ValueError(f'Missing or incorrect signed entitlement: {key}')


def verify_dsym(framework, dsym):
    def uuids(path):
        output = subprocess.check_output(['dwarfdump', '--uuid', str(path)], text=True)
        found = set(re.findall(r'^UUID: (\S+) \(([^)]+)\)', output, re.MULTILINE))
        if not found:
            raise ValueError(f'No UUID in {path}')
        return found

    if uuids(framework) != uuids(dsym):
        raise ValueError(f'UnityFramework UUID mismatch with {dsym}')


def verify_versions(archive, app, short_version, build_number):
    properties = plistlib.loads((archive / 'Info.plist').read_bytes())['ApplicationProperties']
    info = plistlib.loads((app / 'Info.plist').read_bytes())
    for path, values in [(archive, properties), (app, info)]:
        for key, expected in [('CFBundleShortVersionString', short_version), ('CFBundleVersion', build_number)]:
            if values.get(key) != expected:
                raise ValueError(f'{path}/Info.plist: expected {key}={expected}, got {values.get(key)!r}')


def verify_push_exports(framework):
    exported = set(subprocess.check_output(['xcrun', 'nm', '-gjU', str(framework)], text=True).splitlines())
    missing = sorted(app_metadata.REQUIRED_PUSH_EXPORTS - exported)
    if missing:
        raise ValueError(f'UnityFramework missing required push bridge exports: {missing}')
    missing = sorted(app_metadata.REQUIRED_ATTEST_EXPORTS - exported)
    if missing:
        raise ValueError(f'UnityFramework missing required App Attest exports: {missing}')


def verify_archive(archive, short_version, build_number):
    app = archive / 'Products/Applications/BazaarPlusPlus.app'
    subprocess.run(['codesign', '--verify', '--deep', '--strict', str(app)], check=True)
    verify_entitlements(app, ROOT / 'app/Resources/device.entitlements')
    app_metadata.check_app_bundle_size(app)
    app_metadata.check_privacy_manifest(app / 'PrivacyInfo.xcprivacy')
    framework = app / 'Frameworks/UnityFramework.framework/UnityFramework'
    verify_push_exports(framework)
    verify_dsym(framework, archive / 'dSYMs/UnityFramework.framework.dSYM')
    verify_versions(archive, app, short_version, build_number)


def main(argv=None):
    args = parse_args(argv)
    short_version = app_metadata.resolve_testflight_short_version(
        args.short_version, allow_change=args.allow_short_version_change)
    build_number = app_metadata.resolve_testflight_build_number(
        ROOT.parent / 'VERSION', args.build_number, revision=args.revision)
    auth_args = resolve_auth_args(args)
    team = args.team_id or signing_team(ROOT / 'app/Signing.local.xcconfig')
    device = ROOT / 'build/ios/device'
    if not args.skip_build:
        command = [sys.executable, str(ROOT / 'tools/build.py'), 'device', '--unsigned',
                   '--aot-mod' if args.aot_mod else '--no-aot-mod', '--short-version', short_version,
                   '--build-number', build_number]
        if args.mod_dir:
            command += ['--mod-dir', str(args.mod_dir)]
        if args.game_app:
            command += ['--game-app', str(args.game_app)]
        subprocess.run(command, check=True)

    products = device / 'derived/Build/Products/Release-iphoneos'
    dsym = products / 'UnityFramework.framework.dSYM'
    for path in [device / 'GameData', device / 'source.json', products / 'UnityFramework.framework', dsym]:
        if not path.exists():
            raise ValueError(f'Missing {path}. Run a full device build first.')
    out = args.out_dir.resolve()
    out.mkdir(parents=True, exist_ok=True)
    archive = out / 'BazaarPlusPlus.xcarchive'
    subprocess.run(['xcodebuild', 'archive', '-project', str(ROOT / 'app/BazaarPlusPlus.xcodeproj'),
                    '-scheme', 'BazaarPlusPlus', '-configuration', 'Release', '-sdk', 'iphoneos',
                    '-destination', 'generic/platform=iOS', '-archivePath', str(archive),
                    '-allowProvisioningUpdates', *auth_args, 'ARCHS=arm64', 'CODE_SIGN_STYLE=Automatic',
                    f'DEVELOPMENT_TEAM={team}', *app_metadata.xcode_version_settings(short_version, build_number)],
                   check=True)
    shutil.copytree(dsym, archive / 'dSYMs' / dsym.name, dirs_exist_ok=True)
    verify_archive(archive, short_version, build_number)
    print(f'Verified {archive} ({short_version}, build {build_number})', flush=True)
    if args.archive_only:
        return

    options = out / 'ExportOptions.plist'
    options.write_bytes(plistlib.dumps({
        'method': 'app-store-connect', 'destination': 'upload', 'teamID': team, 'signingStyle': 'automatic',
        'manageAppVersionAndBuildNumber': False, 'uploadSymbols': True,
    }))
    subprocess.run(['xcodebuild', '-exportArchive', '-archivePath', str(archive),
                    '-exportPath', str(out / 'export'), '-exportOptionsPlist', str(options),
                    '-allowProvisioningUpdates', *auth_args], check=True)


if __name__ == '__main__':
    try:
        main()
    except subprocess.CalledProcessError as exc:
        # CalledProcessError includes the entire command, including authentication arguments.
        raise SystemExit(f'{exc.cmd[0]} failed with exit code {exc.returncode}') from None
    except (OSError, ValueError) as exc:
        raise SystemExit(str(exc)) from exc

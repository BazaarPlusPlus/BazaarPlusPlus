#!/usr/bin/env python3
"""Install GameData and platform resources in Xcode's app before CodeSign."""
import argparse
import json
import os
from pathlib import Path
import plistlib
import re
import shutil
import subprocess

ROOT = Path(__file__).resolve().parents[1]
BUILD_NUMBER_RE = re.compile(r'[0-9]+(?:\.[0-9]+){0,2}')


def validate_build_number(value):
    if not BUILD_NUMBER_RE.fullmatch(value):
        raise ValueError(
            f'Invalid CFBundleVersion {value!r}: expected 1 to 3 dot-separated numeric segments '
            '(e.g. 13639 or 13639.1)'
        )
    return value


def resolve_build_number(game_version, override=None):
    if override is not None:
        return validate_build_number(override)
    return game_version.split('-')[0].split('.')[-1]


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('app', type=Path)
    parser.add_argument('target', choices=['simulator', 'device'])
    parser.add_argument('--xcode', action='store_true', help='invoked from the Xcode build phase')
    parser.add_argument(
        '--build-number',
        help='override CFBundleVersion (defaults to BPP_IOS_BUILD_NUMBER or game build segment)',
    )
    return parser.parse_args(argv)


def main(argv=None):
    args = parse_args(argv)
    app = args.app
    target = args.target
    override = args.build_number if args.build_number is not None else (os.environ.get('BPP_IOS_BUILD_NUMBER') or None)
    build_number = None
    if override is not None:
        build_number = validate_build_number(override)
    out = ROOT / 'build/ios' / target
    source = json.loads((out / 'source.json').read_text())
    shutil.copytree(ROOT / 'build/mono-etc/mono', app / 'Mono/etc/mono', dirs_exist_ok=True)
    game_data = app / 'GameData'
    if game_data.exists():
        shutil.rmtree(game_data)
    subprocess.run(['cp', '-cR', str(out / 'GameData'), str(game_data)], check=True)
    info = plistlib.loads((app / 'Info.plist').read_bytes())
    info['CFBundleShortVersionString'] = (ROOT.parent / 'VERSION').read_text().strip()
    info['BPPGameVersion'] = source['version']
    info['CFBundleVersion'] = resolve_build_number(source['version'], build_number)
    (app / 'Info.plist').write_bytes(plistlib.dumps(info))
    if target == 'simulator':
        profile = json.loads((ROOT / 'game/game.json').read_text())
        burst = Path(source['game']) / profile['pluginPath'] / profile['simulatorBurst']
        frameworks = app / 'Frameworks'
        subprocess.run(['bash', str(ROOT / 'middleware/mac-plugins/retarget-macho.sh'),
                        str(burst), str(frameworks / burst.name)], check=True)
        runtime = frameworks / 'UnityFramework.framework/Frameworks/UnityRuntime.framework/UnityRuntime'
        subprocess.run(['python3', str(ROOT / 'runtime/engine/patch-simulator-runtime.py'), str(runtime)], check=True)
        for path in sorted(frameworks.rglob('*.framework'), key=lambda p: len(p.parts), reverse=True):
            subprocess.run(['codesign', '-f', '-s', '-', str(path)], check=True)

    destination = app / 'ThirdPartyNotices'
    if destination.exists():
        shutil.rmtree(destination)
    destination.mkdir()
    dependencies = json.loads((ROOT / 'toolchain.lock.json').read_text())
    if not (out / 'fmod-stub').exists():
        fmod = ROOT / ('build/vendor/fmod-' + dependencies['fmodRequired']['version'])
        shutil.copy2(fmod / 'LICENSE.txt', destination / 'FMOD-LICENSE.txt')
        shutil.copy2(ROOT / 'middleware/fmod/Apache-2.0.txt', destination / 'ResonanceAudio-Apache-2.0.txt')
        (destination / 'FMOD-attribution.txt').write_text('FMOD by Firelight Technologies Pty Ltd.\n')
    sqlite = dependencies['sqlite']
    text = (ROOT / 'build/vendor' / sqlite['folder'] / 'sqlite3.c').read_text()
    (destination / 'SQLite-notice.txt').write_text(text[:text.index('*/') + 2] + '\n')
    for name, source in dependencies['alembicNative'].items():
        root = ROOT / 'build/vendor' / source['folder']
        notices = [p for p in root.rglob('*') if p.is_file() and
                   p.name.lower() in ('license', 'license.txt', 'license.md', 'copyright', 'copying')]
        if not notices:
            raise RuntimeError('Missing native dependency notices: ' + name)
        for i, notice in enumerate(sorted(notices)):
            shutil.copy2(notice, destination / f'{name}-{i}-{notice.name}')


if __name__ == '__main__':
    main()

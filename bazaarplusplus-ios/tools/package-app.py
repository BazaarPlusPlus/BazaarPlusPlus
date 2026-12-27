#!/usr/bin/env python3
"""Install GameData and platform resources in Xcode's app before CodeSign."""
import app_metadata
import argparse
import json
from pathlib import Path
import plistlib
import shutil
import subprocess

ROOT = Path(__file__).resolve().parents[1]


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('app', type=Path)
    parser.add_argument('target', choices=['simulator', 'device'])
    parser.add_argument('--xcode', action='store_true', help='invoked from the Xcode build phase')
    app_metadata.add_version_arguments(parser)
    return parser.parse_args(argv)


def main(argv=None):
    args = parse_args(argv)
    app = args.app
    target = args.target
    out = ROOT / 'build/ios' / target
    source = json.loads((out / 'source.json').read_text())
    short_version = app_metadata.resolve_short_version(ROOT.parent / 'VERSION', args.short_version)
    build_number = app_metadata.resolve_build_number(source['version'], args.build_number)
    shutil.copytree(ROOT / 'build/mono-etc/mono', app / 'Mono/etc/mono', dirs_exist_ok=True)
    game_data = app / 'GameData'
    if game_data.exists():
        shutil.rmtree(game_data)
    subprocess.run(['cp', '-cR', str(out / 'GameData'), str(game_data)], check=True)
    info = plistlib.loads((app / 'Info.plist').read_bytes())
    info['CFBundleShortVersionString'] = short_version
    info['BPPGameVersion'] = source['version']
    info['CFBundleVersion'] = build_number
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

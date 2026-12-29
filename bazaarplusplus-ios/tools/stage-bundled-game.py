#!/usr/bin/env python3
"""Prepare an offline GameData tree for Unity before Xcode signs the app."""
import argparse
import json
import os
from pathlib import Path
import plistlib
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
PROFILE = json.loads((ROOT / 'game/game.json').read_text())
DEFAULT_GAME = Path.home() / 'Library/Application Support/Steam/steamapps/common/The Bazaar/TheBazaar.app'
HELPER = 'BazaarPlusPlus.Ios.Helper'
CORE = ROOT.parent / 'bazaarplusplus-installer/src-tauri/resources/SourceForBuild/macos/BepInEx/core'
# BepInEx types are referenced by the desktop host. The iOS host starts via IosEntry,
# so the desktop preloader and BepInEx.Harmony bootstrap stay out of the player.
CORE_LIBRARIES = json.loads((ROOT / 'tools/mod-core.json').read_text())
# Unity 6 defaults to 0 (decompress every shader chunk on load), bloating Malloc Small by
# hundreds of MiB for multi-chunk card/VFX shaders. Streaming at most 2 chunks keeps RAM low.
SHADER_MAX_CHUNKS = 2


def configure_boot_config(source, destination, max_chunks=SHADER_MAX_CHUNKS):
    lines = [
        line for line in source.read_text(encoding='utf-8-sig').splitlines()
        if line.split('=', 1)[0].strip() != 'max-chunks-per-shader'
    ]
    lines.append(f'max-chunks-per-shader={max_chunks}')
    destination.write_text('\n'.join(lines) + '\n', encoding='utf-8', newline='\n')


def register_entries(data):
    managed = data / 'Managed'
    entries = json.loads((ROOT / 'runtime/helper/entrypoints.json').read_text())
    # Mac Apple plug-ins register native GameKit callbacks before scene load. Their
    # wrappers have no iOS implementation here and abort Mono during initialization.
    owners = set(PROFILE['skipRuntimeInitializers'])
    for entry in entries:
        owners.add(entry.setdefault('assemblyName', HELPER))
        entry['isUnityClass'] = False
    assemblies = json.loads((data / 'ScriptingAssemblies.json').read_text())
    loads = json.loads((data / 'RuntimeInitializeOnLoads.json').read_text())
    loads['root'] = [e for e in loads['root'] if e.get('assemblyName') not in owners]
    for entry in entries:
        dll = entry['assemblyName'] + '.dll'
        if not (managed / dll).is_file():
            continue
        if dll not in assemblies['names']:
            assemblies['names'].append(dll)
            assemblies['types'].append(16)
        loads['root'].append(entry)
    (data / 'ScriptingAssemblies.json').write_text(json.dumps(assemblies))
    (data / 'RuntimeInitializeOnLoads.json').write_text(json.dumps(loads))


def stage_data(source, player, engine, adapter, helper, mod, data):
    managed = data / 'Managed'
    managed.mkdir(parents=True)
    shutil.copytree(player / 'Resources', data / 'Resources')
    configure_boot_config(player / 'boot.config', data / 'boot.config')
    for item in source.iterdir():
        if item.is_file() and (item.name.startswith(('globalgamemanagers', 'level', 'sharedassets', 'resources'))
                               or item.name in ('ScriptingAssemblies.json', 'RuntimeInitializeOnLoads.json')):
            shutil.copyfile(item, data / item.name)
    for dll in (source / 'Managed').glob('*.dll'):
        shutil.copyfile(dll, managed / dll.name)
    if mod and (mod / 'BazaarPlusPlus.dll').is_file():
        for name in CORE_LIBRARIES:
            shutil.copyfile(CORE / name, managed / name)
        for dll in mod.glob('*.dll'):
            if dll.name.startswith('BepInEx.'):
                continue
            # Keep the game's own dependencies (including the exact corlib used for AOT).
            if not (managed / dll.name).exists():
                shutil.copyfile(dll, managed / dll.name)
    for dll in engine.glob('UnityEngine*.dll'):
        shutil.copyfile(dll, managed / dll.name)
    shutil.copyfile(adapter, managed / 'FMODUnity.dll')
    shutil.copyfile(helper, managed / (HELPER + '.dll'))
    register_entries(data)
    # APFS makes copy-on-write clones on the same volume. Dereference all source links.
    subprocess.run(['cp', '-cRL', str(source / 'StreamingAssets'), str(data / 'Raw')], check=True)


def optimize_data(data, astc, strip_trailers, seed):
    if seed:
        shutil.copyfile(seed.expanduser(), data / 'Raw/bpp-preview-plans.json')
    if astc or strip_trailers:
        python = Path.home() / '.cache/bpp-ios/astc-venv/bin/python'
        executable = str(python) if python.exists() else sys.executable
        command = [executable, str(ROOT / 'tools/transcode-astc.py'), str(data)]
        if not astc:
            command.append('--no-astc')
        if not strip_trailers:
            command.append('--keep-trailers')
        subprocess.run(command, check=True)
        if astc:
            subprocess.run([executable, str(ROOT / 'tools/dedup_sharedassets.py'), str(data)], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('target', choices=['simulator', 'device'])
    parser.add_argument('--game-app', type=Path, default=os.getenv('BPP_IOS_GAME_APP') or DEFAULT_GAME)
    parser.add_argument('--mod-dir', type=Path)
    parser.add_argument('--no-astc', action='store_true', help='keep desktop textures')
    parser.add_argument('--strip-trailers', action=argparse.BooleanOptionalAction,
                        default=os.getenv('BPP_IOS_KEEP_TRAILERS') != '1')
    parser.add_argument('--preview-plans-seed', type=Path)
    args = parser.parse_args()
    game = args.game_app.expanduser().resolve()
    source = game / PROFILE['dataPath']
    mod = args.mod_dir.expanduser() if args.mod_dir else None
    if not (source / 'Managed/mscorlib.dll').is_file():
        parser.error(f'Missing game Managed directory in {game}. Set --game-app or BPP_IOS_GAME_APP.')
    version = plistlib.loads((game / 'Contents/Info.plist').read_bytes())['CFBundleShortVersionString']
    unity = PROFILE['unityVersion']
    with (source / 'globalgamemanagers').open('rb') as f:
        if unity.encode() + b'\0' not in f.read(512):
            parser.error(f'Game {version} requires a different Unity engine (expected {unity})')
    sim = args.target == 'simulator'
    player = ROOT / 'runtime/engine/shell/Builds' / ('iOSRelease' if sim else 'iOSDevice') / 'Data'
    engine = Path(f'/Applications/Unity/Hub/Editor/{unity}/PlaybackEngines/iOSSupport/Variations/il2cpp') / (
        'Development_simarm64_managed' if sim else 'Developmentarm64_managed')
    if not (player / 'boot.config').exists() or not (engine / 'UnityEngine.CoreModule.dll').exists():
        parser.error(f'Missing iOS player. Run python3 runtime/engine/export.py {args.target}')
    out = ROOT / 'build/ios' / args.target
    out.mkdir(parents=True, exist_ok=True)
    helper = (mod or ROOT / 'build/helper') / (HELPER + '.dll')
    if not mod or not helper.is_file():
        subprocess.run(['bash', str(ROOT / 'runtime/helper/build.sh'), str(source / 'Managed')], check=True)
        helper = ROOT / 'build/helper' / (HELPER + '.dll')
    adapter = out / 'adapter'
    subprocess.run(['dotnet', 'run', '--project', str(ROOT / 'middleware/fmod/adapter'), '-c', 'Release', '--',
                    str(ROOT / 'game/game.json'), str(source / 'Managed/FMODUnity.dll'), str(adapter)], check=True)
    with tempfile.TemporaryDirectory(dir=out) as tmp:
        data = Path(tmp) / 'Data'
        stage_data(source, player, engine, adapter / 'FMODUnity.dll', helper, mod, data)
        optimize_data(data, not args.no_astc, args.strip_trailers, args.preview_plans_seed)
        target = out / 'GameData'
        if target.exists():
            shutil.rmtree(target)
        # TemporaryDirectory defaults to 0700. Installed resources must be readable by the app.
        Path(tmp).chmod(0o755)
        Path(tmp).rename(target)
    (out / 'source.json').write_text(json.dumps({'game': str(game), 'version': version}))
    present = (target / 'Data/Managed/BazaarPlusPlus.dll').is_file()
    print(f'Staged {version} (mod={"yes" if present else "no"}) in {target}')


if __name__ == '__main__':
    main()

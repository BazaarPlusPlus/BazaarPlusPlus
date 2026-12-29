#!/usr/bin/env python3
"""Build the BazaarPlusPlus App: UnityFramework with static Mono and selective AOT, then the host that embeds it."""
import argparse
import app_metadata
import mono_aot
import os
import sys
import json
from pathlib import Path
import plistlib
import re
import shutil
import subprocess

ROOT = Path(__file__).resolve().parents[1]


def enforce_device_bundle_size(app):
    size = app_metadata.check_app_bundle_size(app)
    print(f"Device .app bundle size: {size['appBundleGB']:.3f} GB ({size['appBundleBytes']:,} bytes)", flush=True)
    return size


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('target', choices=['simulator', 'device'])
    parser.add_argument('--game-app', type=Path, help='Mac game bundle (defaults to BPP_IOS_GAME_APP or local Steam library)')
    parser.add_argument('--mod-dir', type=Path, help='directory containing BazaarPlusPlus.dll and managed dependencies')
    parser.add_argument('--fmod-stub', action='store_true', help='allow a silent demo build when the licensed package is missing')
    parser.add_argument('--unsigned', action='store_true', help='compile a device app without provisioning')
    parser.add_argument('--app-only', action='store_true', help='restage game/mod and reuse the last compiled UnityFramework')
    parser.add_argument('--aot-mod', action=argparse.BooleanOptionalAction, default=os.getenv('BPP_IOS_AOT_MOD') == '1',
                        help='AOT compile the staged mod and iOS helper for release builds')
    parser.add_argument('--no-astc', action='store_true', help='keep desktop textures')
    parser.add_argument('--no-strip-trailers', action='store_true')
    parser.add_argument('--preview-plans-seed', type=Path)
    app_metadata.add_version_arguments(parser)
    args = parser.parse_args(argv)
    try:
        short_version = app_metadata.resolve_short_version(ROOT.parent / 'VERSION', args.short_version)
    except ValueError as exc:
        parser.error(str(exc))
    sim = args.target == 'simulator'
    if sim and args.unsigned:
        parser.error('--unsigned applies only to device')
    sdk = 'iphonesimulator' if sim else 'iphoneos'
    flavor = 'sim-aot' if sim else 'device'
    source = ROOT / 'runtime/engine/shell/Builds' / ('iOSRelease' if sim else 'iOSDevice')
    out = ROOT / 'build/ios' / args.target
    (ROOT / 'build/logs').mkdir(parents=True, exist_ok=True)
    fmod = json.loads((ROOT / 'toolchain.lock.json').read_text())['fmodRequired']
    package = ROOT / 'build/vendor' / fmod['unityPackage']['filename']
    silent = not package.is_file()
    if silent and not args.fmod_stub:
        parser.error(f'Place FMOD at {package} or use --fmod-stub for a silent demo')
    if silent:
        print('FMOD package absent. Building a silent demo.', flush=True)
    stage = [sys.executable, str(ROOT / 'tools/stage-bundled-game.py'), args.target]
    if args.game_app:
        stage += ['--game-app', str(args.game_app)]
    if args.mod_dir:
        stage += ['--mod-dir', str(args.mod_dir)]
    if args.no_astc:
        stage.append('--no-astc')
    if args.no_strip_trailers:
        stage.append('--no-strip-trailers')
    if args.preview_plans_seed:
        stage += ['--preview-plans-seed', str(args.preview_plans_seed)]
    subprocess.run(stage, check=True)
    game_version = json.loads((out / 'source.json').read_text())['version']
    try:
        build_number = app_metadata.resolve_build_number(game_version, args.build_number)
    except ValueError as exc:
        parser.error(str(exc))
    managed = out / 'GameData/Data/Managed'
    marker = out / 'fmod-stub'
    log = ROOT / f'build/logs/ios-{args.target}.log'
    print(f'Xcode build log: {log}', flush=True)
    with log.open('w') as output:
        receipt = out / 'linked-aot.json'
        if args.app_only:
            if (not receipt.exists() or json.loads(receipt.read_text()) != mono_aot.receipt(managed, aot_mod=args.aot_mod)
                    or marker.exists() != silent):
                parser.error('--app-only requires the same --aot-mod setting, AOT DLLs/MVIDs, '
                             'exclusions and FMOD mode. Run a full build first.')
        else:
            build_framework(args.target, sim, sdk, flavor, source, out, managed, silent, fmod, output, args.aot_mod)
            exclusions = ROOT / f'build/aot-{args.target}/aot-exclude.txt'
            receipt.write_text(json.dumps(mono_aot.receipt(managed, exclusions.read_bytes(), aot_mod=args.aot_mod)))
            if silent:
                marker.touch()
            else:
                marker.unlink(missing_ok=True)
        subprocess.run([sys.executable, str(ROOT / 'tools/generate-xcodeproj.py')], check=True)
        signing = [] if sim else (['CODE_SIGNING_ALLOWED=NO'] if args.unsigned else ['-allowProvisioningUpdates'])
        xcode_settings = ['ARCHS=arm64', *app_metadata.xcode_version_settings(short_version, build_number)]
        subprocess.run(['xcodebuild', '-project', str(ROOT / 'app/BazaarPlusPlus.xcodeproj'),
                        '-scheme', 'BazaarPlusPlus', '-configuration', 'Release', '-sdk', sdk,
                        '-destination', 'generic/platform=' + ('iOS Simulator' if sim else 'iOS'),
                        '-derivedDataPath', str(out / 'app-derived'), *xcode_settings,
                        *signing, 'build'], stdout=output, stderr=subprocess.STDOUT, check=True)
    app = out / f'app-derived/Build/Products/Release-{sdk}/BazaarPlusPlus.app'
    if not args.unsigned:
        subprocess.run(['codesign', '--verify', '--deep', '--strict', str(app)], check=True)
    if not sim:
        try:
            enforce_device_bundle_size(app)
        except ValueError as exc:
            raise SystemExit(str(exc)) from exc
    print(app)


def build_framework(target, sim, sdk, flavor, source, out, managed, silent, fmod, output, aot_mod):
    export = out / 'export'
    export.mkdir(parents=True, exist_ok=True)
    # A generated copy keeps the stock IL2CPP export available for comparison.
    subprocess.run(['rsync', '-a', '--delete', str(source) + '/', str(export) + '/'], check=True)
    if not sim:
        prepared = out / 'engine'
        subprocess.run(['python3', str(ROOT / 'runtime/engine/prepare-device.py'),
                        str(source / 'Libraries/libiPhone-lib.a'), str(prepared)], check=True)
        shutil.copy2(prepared / 'libiPhone-lib.a', export / 'Libraries/libiPhone-lib.a')
        shutil.copy2(prepared / 'UnityICallRegistration.cpp',
                     export / 'Il2CppOutputProject/Source/il2cppOutput/UnityICallRegistration.cpp')
    if not silent:
        subprocess.run([sys.executable, str(ROOT / 'middleware/fmod/prepare.py'), target], check=True)
    for plugin in ['sqlite', 'alembic']:
        subprocess.run([sys.executable, str(ROOT / f'middleware/{plugin}/build.py'), target], check=True)
    subprocess.run(['bash', str(ROOT / 'runtime/mono/build-aot.sh'), target, str(managed),
                    '--aot-mod' if aot_mod else '--no-aot-mod'], check=True)
    subprocess.run(['bash', str(ROOT / 'runtime/build-static.sh'), target,
                    *(['--fmod-stub'] if silent else [])], check=True)
    project = export / 'Unity-iPhone.xcodeproj/project.pbxproj'
    doc = json.loads(subprocess.check_output(['plutil', '-convert', 'json', '-o', '-', str(project)]))
    objects = doc['objects']
    framework = next(v for v in objects.values() if v.get('isa') == 'PBXNativeTarget' and v.get('name') == 'UnityFramework')
    game_targets = {k for k,v in objects.items() if v.get('isa') == 'PBXNativeTarget' and v.get('name') == 'GameAssembly'}
    framework['dependencies'] = [k for k in framework.get('dependencies', []) if objects[k].get('target') not in game_targets]
    for phase_id in framework['buildPhases']:
        phase = objects[phase_id]
        phase['files'] = [k for k in phase.get('files', []) if objects.get(objects[k].get('fileRef'), {}).get('path') != 'libGameAssembly.a']
    mono = ROOT / f'build/mono-{flavor}-arm64/lib'
    archives = [ROOT / f'build/shim-static-{target}/libshim.a', mono / 'libmonoboehm-2.0.a', mono / 'libmono-native.a', ROOT / f'build/aot-{target}/libbpp_aot.a']
    archives.append(ROOT / f'build/sqlite-{target}/libsqlite.a')
    archives.append(ROOT / f'build/alembic-{target}/cmake/libabci.a')
    if not silent:
        archives.extend(ROOT / f'build/fmod-{target}' / name for name in
                        fmod['simulatorLibraries' if sim else 'deviceLibraries'])
    if not sim:
        # The device engine archive includes unused editor/encoder routines whose
        # dependencies are absent from the player. Strip those, but retain runtime
        # entry points reached via dlsym rather than ordinary linker references.
        symbols = subprocess.check_output(['xcrun', 'nm', '-gjU', *map(str, archives)], text=True)
        # Mono resolves public C entry points. Compiler block descriptors contain
        # control characters and must not become response-file linker roots.
        roots = sorted({line.strip() for line in symbols.splitlines()
                        if re.fullmatch(r'_[A-Za-z][A-Za-z0-9_]*', line.strip())}
                       | {'_bpp_ios_backbuffer_scale_ratio'})
        retained = out / 'runtime-symbols.ldflags'
        retained.write_text(''.join(f'-Wl,-u,{symbol}\n' for symbol in roots))
    for config in objects[framework['buildConfigurationList']]['buildConfigurations']:
        settings = objects[config]['buildSettings']
        flags = settings.get('OTHER_LDFLAGS', [])
        assert isinstance(flags, list)
        flags = [f for f in flags if 'il2cpp.a' not in f]
        for archive in archives:
            flags += ['-force_load', str(archive)]
        for name in ['Security', 'GSS', 'CoreAudio', 'AudioToolbox', 'AVFoundation', 'CoreHaptics']:
            flags += ['-framework', name]
        flags += ['-lz', '-liconv', '-lc++', '-Wl,-export_dynamic', '-Wl,-no_deduplicate']
        if not sim:
            flags += ['@' + str(retained)]
        settings['OTHER_LDFLAGS'] = flags
        settings['GCC_SYMBOLS_PRIVATE_EXTERN'] = 'NO'
        settings['DEAD_CODE_STRIPPING'] = 'NO' if sim else 'YES'
    sources = next(objects[k] for k in framework['buildPhases'] if objects[k]['isa'] == 'PBXSourcesBuildPhase')
    bpp_sources = export / 'Classes/BPP'
    bpp_sources.mkdir(parents=True, exist_ok=True)
    for name in ('landscape_layout.h', 'landscape_controller.mm'):
        shutil.copy2(ROOT / 'runtime/engine' / name, bpp_sources / name)
    objects['ABCDEF000000000000000100'] = {
        'isa': 'PBXFileReference',
        'lastKnownFileType': 'sourcecode.cpp.objcpp',
        'path': 'Classes/BPP/landscape_controller.mm',
        'sourceTree': 'SOURCE_ROOT',
    }
    objects['ABCDEF000000000000000101'] = {
        'isa': 'PBXBuildFile',
        'fileRef': 'ABCDEF000000000000000100',
    }
    sources['files'].append('ABCDEF000000000000000101')
    if not sim:
        for index, name in enumerate(['UnityClassRegistration.cpp', 'UnityICallRegistration.cpp']):
            ref, build = f'ABCDEF0000000000000000{index}0', f'ABCDEF0000000000000000{index}1'
            objects[ref] = {'isa': 'PBXFileReference', 'lastKnownFileType': 'sourcecode.cpp.cpp', 'path': f'Il2CppOutputProject/Source/il2cppOutput/{name}', 'sourceTree': 'SOURCE_ROOT'}
            objects[build] = {'isa': 'PBXBuildFile', 'fileRef': ref}
            sources['files'].append(build)
    filesystem = export / 'Classes/Unity/Filesystem.mm'
    contents = filesystem.read_text()
    contents = '#include <stdlib.h>\n' + contents.replace('    static const char* dir = NULL;', '    const char* override = getenv("BPP_GAME_ROOT");\n    if (override && *override) return override;\n    static const char* dir = NULL;')
    filesystem.write_text(contents)
    project.write_bytes(plistlib.dumps(doc))
    subprocess.run(['xcodebuild', '-project', str(project.parent), '-scheme', 'UnityFramework',
                    '-configuration', 'Release', '-sdk', sdk,
                    '-destination', 'generic/platform=' + ('iOS Simulator' if sim else 'iOS'),
                    '-derivedDataPath', str(out / 'derived'),
                    'ARCHS=arm64', 'DEBUG_INFORMATION_FORMAT=dwarf-with-dsym', 'CODE_SIGNING_ALLOWED=NO', 'build'],
                   stdout=output, stderr=subprocess.STDOUT, check=True)

if __name__ == '__main__':
    main()

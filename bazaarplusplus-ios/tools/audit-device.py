#!/usr/bin/env python3
"""Audit a packaged iOS build without executing its managed assemblies."""
import argparse
import collections
import hashlib
import mono_aot
import json
from pathlib import Path
import plistlib
import re
import stat
import subprocess

ROOT = Path(__file__).resolve().parents[1]
SDKS = {'simulator': 'iphonesimulator', 'device': 'iphoneos'}
MAX_DEVICE_APP_BUNDLE_BYTES = 3_850_000_000  # 3.85 GB decimal (150 MB margin below App Store Connect 4.0 GB cap)
REQUIRED_PRIVACY_API_REASONS = {
    'NSPrivacyAccessedAPICategoryFileTimestamp': 'C617.1',
    'NSPrivacyAccessedAPICategorySystemBootTime': '35F9.1',
    'NSPrivacyAccessedAPICategoryDiskSpace': 'E174.1',
    'NSPrivacyAccessedAPICategoryUserDefaults': 'CA92.1',
}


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


def exports(path):
    return set(subprocess.check_output(['xcrun', 'nm', '-gjU', str(path)], text=True,
                                       stderr=subprocess.DEVNULL).splitlines())


def check_game(app, metadata, adapter):
    data = app / 'GameData/Data'
    managed = data / 'Managed'
    if not (data / 'Raw').is_dir():
        raise ValueError('Missing bundled StreamingAssets')
    for path in data.rglob('*'):
        if path.is_symlink() or path.suffix == '.dylib' or (path.is_dir() and path.suffix == '.bundle'):
            raise ValueError(f'Unexpected link or native plugin in GameData: {path}')
    if hashlib.sha256((managed / 'FMODUnity.dll').read_bytes()).hexdigest() != adapter['patchedSha256']:
        raise ValueError('Bundled FMODUnity.dll differs from the generated adapter')
    assemblies = json.loads((data / 'ScriptingAssemblies.json').read_text())
    entries = json.loads((data / 'RuntimeInitializeOnLoads.json').read_text())['root']
    if len(assemblies['names']) != len(assemblies['types']):
        raise ValueError('Mismatched scripting assembly names and types')
    for entry in json.loads((ROOT / 'runtime/helper/entrypoints.json').read_text()):
        name = entry.setdefault('assemblyName', 'BazaarPlusPlus.Ios.Helper')
        entry['isUnityClass'] = False
        dll = name + '.dll'
        if name == 'BazaarPlusPlus' and not (managed / dll).is_file():
            if dll in assemblies['names'] or any(e['assemblyName'] == name for e in entries):
                raise ValueError('Dangling mod registration')
            continue
        if not (managed / dll).is_file() or assemblies['names'].count(dll) != 1 or entries.count(entry) != 1:
            raise ValueError(f'Invalid Unity registration for {entry}')
    info = plistlib.loads((app / 'Info.plist').read_bytes())
    result = {'version': info['BPPGameVersion'], 'mod': None}
    if (managed / 'BazaarPlusPlus.dll').is_file():
        if not metadata['hasIosEntry']:
            raise ValueError('BazaarPlusPlus.dll lacks the static iOS entry point')
        for name in json.loads((ROOT / 'tools/mod-core.json').read_text()):
            if not (managed / name).is_file():
                raise ValueError(f'Missing mod dependency: {name}')
        result['mod'] = {'version': metadata['versions']['BazaarPlusPlus'], 'iosPatches': metadata['iosPatches']}
    return result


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


def check_device_engine(out, framework):
    # Directly called registration functions can be local symbols after linking.
    retained = set(subprocess.check_output(['xcrun', 'nm', '-jU', str(framework)], text=True).splitlines())
    register = {m.group(1) for s in retained if (m := re.fullmatch(r'__Z\d+(Register_\w+)v', s))}
    source = out / 'export/Il2CppOutputProject/Source/il2cppOutput/UnityICallRegistration.cpp'
    expected = set(re.findall(r'void (Register_\w+)\(', source.read_text()))
    if expected - register:
        raise ValueError('Registered icalls were stripped from the linked framework')
    if '_bpp_engine_decompress_original' not in retained:
        raise ValueError('Missing original texture fallback')
    return {'generated': len(expected), 'retained': len(register)}


def verify_aot_receipt(managed, exclusions, path):
    linked = json.loads(path.read_text())
    if not isinstance(linked.get('aotMod'), bool):
        raise ValueError('Missing or invalid aotMod in linked-aot.json. Run a full build first.')
    receipt = mono_aot.receipt(managed, exclusions, aot_mod=linked['aotMod'])
    if receipt != linked:
        raise ValueError('Packaged AOT assemblies or MVIDs differ from the linked build')
    return receipt


def audit(target, app, game, output):
    out = ROOT / 'build/ios' / target
    tool = ROOT / 'tools/game-audit'
    subprocess.run(['dotnet', 'build', str(tool), '-c', 'Release', '--nologo'], check=True,
                   stdout=subprocess.DEVNULL)
    managed = app / 'GameData/Data/Managed'
    compiler = mono_aot.compiler_exclusions(managed)
    metadata = json.loads(subprocess.check_output([
        'dotnet', str(tool / 'bin/Release/net10.0/GameAudit.dll'), str(managed), *compiler]))
    if metadata['compilerMethods'] != compiler:
        raise ValueError('Compiler workaround MethodDefs changed. Recheck COMPILER_EXCLUDES')
    framework = app / 'Frameworks/UnityFramework.framework/UnityFramework'
    symbols = exports(framework)
    exclusions = mono_aot.exclusions(managed)
    if exclusions != (ROOT / f'build/aot-{target}/aot-exclude.txt').read_bytes():
        raise ValueError('AOT exclusion file differs from packaged Harmony and compiler targets')
    receipt = verify_aot_receipt(managed, exclusions, out / 'linked-aot.json')
    modules = receipt['modules']
    archive = ROOT / f'build/aot-{target}/libbpp_aot.a'
    # Corlib-only Release builds with FMOD, rounded up to whole MiB.
    baseline = (67 if target == 'device' else 32) * 1024**2
    growth = framework.stat().st_size - baseline
    if growth > archive.stat().st_size:
        raise ValueError('UnityFramework growth exceeds the entire AOT archive')
    expected = {'_' + mono_aot.symbol(name) for name in modules}
    for binary, names in [(archive, exports(archive)), (framework, symbols)]:
        actual = {s for s in names if s.startswith('_mono_aot_module_') and s.endswith('_info')}
        if actual != expected or '_bpp_register_aot_modules' not in names:
            raise ValueError(f'{binary}: missing {expected - actual}, unexpected {actual - expected}')
    groups = collections.defaultdict(set)
    for item in metadata['imports']:
        groups[item['library']].add(item['entry'])
    components = {}
    for name in ['steam_api', 'gilzoide-sqlite-net', 'sqlite3', 'e_sqlite3', 'abci', 'fmodstudio']:
        missing = sorted(s for s in groups[name] if '_' + s not in symbols)
        components[name] = {'requiredExports': len(groups[name]), 'resolvedExports': len(groups[name]) - len(missing),
                            'missingExports': missing}
    original = exports(game / 'Contents/PlugIns/abci.bundle/Contents/MacOS/abci')
    components['abci']['alsoMissingFromOriginalPlugin'] = sorted(s for s in groups['abci'] if '_' + s not in original)
    required = {'_bpp_native_selftest', '_SteamAPI_Init', '_mono_aot_module_mscorlib_info',
                '_bpp_fmod_selftest', '_bpp_fmod_register_resonance', '_bpp_fmod_studio_initialize',
                '_bpp_fmod_studio_release', '_bpp_fmod_mixer_suspend', '_bpp_fmod_mixer_resume'}
    silent = (out / 'fmod-stub').exists()
    if not silent:
        required.update({'_FMOD_ResonanceAudioListener_GetDSPDescription',
                         '_FMOD_ResonanceAudioSoundfield_GetDSPDescription',
                         '_FMOD_ResonanceAudioSource_GetDSPDescription'})
    if required - symbols:
        raise ValueError(f'Missing {target} entrypoints: {required - symbols}')
    for name in ('steam_api', 'gilzoide-sqlite-net', 'fmodstudio'):
        if not groups[name] or components[name]['missingExports']:
            raise ValueError(f'{name} ABI incomplete: {components[name]}')
    if set(components['abci']['missingExports']) - set(components['abci']['alsoMissingFromOriginalPlugin']):
        raise ValueError('Alembic ABI regressed from original plugin')
    if target == 'device':
        bundle_size = check_app_bundle_size(app)
    else:
        bundle_bytes = app_bundle_size(app)
        bundle_size = {'appBundleBytes': bundle_bytes, 'appBundleGB': round(bundle_bytes / 1e9, 3)}
    adapter = json.loads((out / 'adapter/manifest.json').read_text())
    report = {
        'platform': SDKS[target] + '-arm64',
        'physicalDeviceTested': False,
        **bundle_size,
        'privacyManifest': check_privacy_manifest(app / 'PrivacyInfo.xcprivacy'),
        'game': check_game(app, metadata, adapter),
        'nativeLibraries': components,
        'aot': {**receipt, 'modules': list(modules), 'archiveBytes': archive.stat().st_size,
                'frameworkBytes': framework.stat().st_size, 'growthVsCorlibEstimateBytes': growth},
        'fmodRequired': json.loads((ROOT / 'toolchain.lock.json').read_text())['fmodRequired'],
        'audio': {'sdk': 'silent stub' if silent else json.loads((ROOT / f'build/fmod-{target}/receipt.json').read_text()),
                  'managedAdapter': adapter},
    }
    if target == 'device':
        report.update({
            'engineIcalls': check_device_engine(out, framework),
            'resourceAdapter': 'linked BC1-BC7 wrapper and pinned SerializedFile target patch',
            'remaining': ['Signed device install and native startup self-check',
                          'Physical device Metal, resources, audio, input and memory validation'],
            'launchAllowed': False,
        })
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, indent=2) + '\n')
    print(output)


if __name__ == '__main__':
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--target', choices=SDKS, default='device')
    p.add_argument('--app', type=Path)
    p.add_argument('--game', type=Path)
    p.add_argument('--output', type=Path)
    a = p.parse_args()
    out = ROOT / 'build/ios' / a.target
    audit(a.target, a.app or out / f'app-derived/Build/Products/Release-{SDKS[a.target]}/BazaarPlusPlus.app',
          a.game or Path(json.loads((out / 'source.json').read_text())['game']),
          a.output or ROOT / f'build/{a.target}-audit/readiness.json')

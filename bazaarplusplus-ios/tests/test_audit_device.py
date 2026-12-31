from hashlib import sha256
from importlib import import_module
import io
import json
from pathlib import Path
import plistlib
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
device = import_module('audit-device')


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value))


class AuditTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.enterContext(patch.object(device, 'ROOT', self.root))
        for rel in ('runtime/helper/entrypoints.json', 'tools/mod-core.json', 'toolchain.lock.json'):
            (self.root / rel).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / rel, self.root / rel)
        self.app = self.root / 'Test.app'
        self.data = self.app / 'GameData/Data'
        self.managed = self.data / 'Managed'
        self.managed.mkdir(parents=True)
        (self.data / 'Raw').mkdir()
        (self.app / 'Info.plist').write_bytes(plistlib.dumps({'BPPGameVersion': '42'}))
        shutil.copyfile(ROOT / 'app/Resources/PrivacyInfo.xcprivacy', self.app / 'PrivacyInfo.xcprivacy')
        (self.managed / 'FMODUnity.dll').write_bytes(b'adapter')
        self.adapter = {'patchedSha256': sha256(b'adapter').hexdigest()}
        self.entries = json.loads((ROOT / 'runtime/helper/entrypoints.json').read_text())
        for item in self.entries:
            item.setdefault('assemblyName', 'BazaarPlusPlus.Ios.Helper')
            item['isUnityClass'] = False
        self.mod = self.entries.pop()
        self.names = ['BazaarPlusPlus.Ios.Helper.dll']
        self.register()
        (self.managed / self.names[0]).touch()
        self.metadata = dict(hasIosEntry=True, versions={'BazaarPlusPlus': '1.2'}, iosPatches=7)

    def register(self):
        write(self.data / 'ScriptingAssemblies.json', dict(names=self.names, types=[16] * len(self.names)))
        write(self.data / 'RuntimeInitializeOnLoads.json', dict(root=self.entries))

    def game(self):
        return device.check_game(self.app, self.metadata, self.adapter)

    def test_game_without_and_with_mod(self):
        self.assertEqual(self.game(), dict(version='42', mod=None))
        self.names.append('BazaarPlusPlus.dll')
        self.entries.append(self.mod)
        self.register()
        (self.managed / 'BazaarPlusPlus.dll').touch()
        self.metadata['hasIosEntry'] = False
        with self.assertRaisesRegex(ValueError, 'static iOS entry'):
            self.game()
        self.metadata['hasIosEntry'] = True
        with self.assertRaisesRegex(ValueError, 'Missing mod dependency'):
            self.game()
        for name in json.loads((ROOT / 'tools/mod-core.json').read_text()):
            (self.managed / name).touch()
        self.assertEqual(self.game(), dict(version='42', mod=dict(version='1.2', iosPatches=7)))

    def test_game_data(self):
        for name in ('plugin.dylib', 'plugin.bundle', 'link'):
            with self.subTest(name=name):
                path = self.data / 'Raw' / name
                if name == 'link':
                    path.symlink_to(self.managed)
                elif name.endswith('.bundle'):
                    path.mkdir()
                else:
                    path.touch()
                with self.assertRaisesRegex(ValueError, 'Unexpected link or native plugin'):
                    self.game()
                path.rmdir() if name.endswith('.bundle') else path.unlink()
        (self.managed / 'FMODUnity.dll').write_bytes(b'drift')
        with self.assertRaisesRegex(ValueError, 'FMODUnity.dll differs'):
            self.game()
        (self.data / 'Raw').rmdir()
        with self.assertRaisesRegex(ValueError, 'Missing bundled StreamingAssets'):
            self.game()

    def test_registration(self):
        write(self.data / 'ScriptingAssemblies.json', dict(names=self.names, types=[]))
        with self.assertRaisesRegex(ValueError, 'Mismatched'):
            self.game()
        for collection, extra, error in [
            (self.names, 'BazaarPlusPlus.dll', 'Dangling'),
            (self.entries, self.mod, 'Dangling'),
            (self.names, self.names[0], 'Invalid Unity'),
            (self.entries, self.entries[0], 'Invalid Unity'),
        ]:
            with self.subTest(extra=extra):
                collection.append(extra)
                self.register()
                with self.assertRaisesRegex(ValueError, error):
                    self.game()
                collection.pop()
        self.register()
        (self.managed / self.names[0]).unlink()
        with self.assertRaisesRegex(ValueError, 'Invalid Unity'):
            self.game()

    def prepare(self, target='device'):
        self.target = target
        self.output = self.root / 'report.json'
        self.out = self.root / 'build/ios' / target
        self.framework = self.app / 'Frameworks/UnityFramework.framework/UnityFramework'
        self.framework.parent.mkdir(parents=True)
        self.framework.touch()
        self.archive = self.root / f'build/aot-{target}/libbpp_aot.a'
        self.archive.parent.mkdir(parents=True)
        self.archive.write_bytes(bytes(64))
        write(self.out / 'adapter/manifest.json', self.adapter)
        write(self.root / f'build/fmod-{target}/receipt.json', {'version': 'fixture'})
        source = self.out / 'export/Il2CppOutputProject/Source/il2cppOutput/UnityICallRegistration.cpp'
        source.parent.mkdir(parents=True)
        source.write_text('void Register_A();\nvoid Register_B();\n')
        self.retained = {'__Z10Register_Av', '__Z10Register_Bv', '_bpp_engine_decompress_original'}
        (self.managed / 'mscorlib.dll').touch()
        (self.managed / 'MonoMod.Utils.dll').touch()
        self.enterContext(patch.object(device.mono_aot, 'harmony_exclusions', return_value=b''))
        self.enterContext(patch('sys.stderr', new_callable=io.StringIO))
        exclusions = device.mono_aot.exclusions(self.managed)
        self.exclude_file = self.archive.parent / 'aot-exclude.txt'
        self.exclude_file.write_bytes(exclusions)
        self.linked = self.out / 'linked-aot.json'
        write(self.linked, device.mono_aot.receipt(self.managed, exclusions))
        self.metadata['compilerMethods'] = device.mono_aot.compiler_exclusions(self.managed)
        self.metadata['imports'] = [dict(library=lib, entry=entry) for lib, entry in [
            ('steam_api', 'SteamAPI_RunCallbacks'), ('gilzoide-sqlite-net', 'sqlite3_open'),
            ('fmodstudio', 'FMOD_Studio_Create'), ('abci', 'Read'), ('abci', 'Optional'),
            ('sqlite3', 'sqlite3_open'), ('e_sqlite3', 'sqlite3_close')]]
        self.modules = {'_mono_aot_module_mscorlib_info', '_mono_aot_module_FMODUnity_info',
                        '_mono_aot_module_MonoMod_Utils_info', '_bpp_register_aot_modules'}
        self.symbols = self.modules | set("""
            _bpp_native_selftest _SteamAPI_Init _SteamAPI_RunCallbacks _sqlite3_open _Read
            _FMOD_Studio_Create _bpp_fmod_selftest _bpp_fmod_register_resonance
            _bpp_fmod_studio_initialize _bpp_fmod_studio_release _bpp_fmod_mixer_suspend
            _bpp_fmod_mixer_resume _bpp_ios_haptic _bpp_ios_haptic_scaled _bpp_ios_haptic_prepare
            _bpp_ios_attest_is_supported _bpp_ios_attest_sign_challenge _bpp_ios_attest_mark_attested _bpp_ios_attest_reset_key
            _bpp_ios_push_is_available _bpp_ios_push_get_permission_state
            _bpp_ios_push_request_permission _bpp_ios_push_copy_device_token
            _bpp_ios_push_dequeue_locator _bpp_ios_push_load_credentials
            _bpp_ios_push_save_credentials _bpp_ios_push_clear_credentials
            _FMOD_ResonanceAudioListener_GetDSPDescription _FMOD_ResonanceAudioSoundfield_GetDSPDescription
            _FMOD_ResonanceAudioSource_GetDSPDescription
        """.split())
        self.enterContext(patch.object(device.subprocess, 'run'))
        self.enterContext(patch.object(device.subprocess, 'check_output', side_effect=self.command))

    def command(self, args, **kwargs):
        if args[0] == 'dotnet':
            return json.dumps(self.metadata).encode()
        self.assertEqual(args[:2], ['xcrun', 'nm'])
        exports = {self.archive: self.modules, self.framework: self.symbols,
                   self.root / 'Contents/PlugIns/abci.bundle/Contents/MacOS/abci': {'_Read'}}
        return '\n'.join(self.retained if args[2] == '-jU' else exports[Path(args[3])])

    def audit(self):
        device.audit(self.target, self.app, self.root, self.output)
        return json.loads(self.output.read_text())

    def test_device_report_and_budget(self):
        self.prepare()
        with self.framework.open('wb') as f:
            f.truncate(67 * 1024**2 + 64)
        report = self.audit()
        self.assertEqual(report['engineIcalls'], dict(generated=2, retained=2))
        self.assertEqual(report['aot']['growthVsCorlibEstimateBytes'], 64)
        self.assertFalse(report['launchAllowed'])
        self.assertEqual(report['audio']['sdk'], {'version': 'fixture'})
        self.assertEqual(report['nativeLibraries']['abci']['alsoMissingFromOriginalPlugin'], ['Optional'])
        self.assertEqual(report['nativeLibraries']['e_sqlite3']['missingExports'], ['sqlite3_close'])
        with self.framework.open('ab') as f:
            f.write(b'x')
        with self.assertRaisesRegex(ValueError, 'growth exceeds'):
            self.audit()

    def test_simulator_stub(self):
        self.prepare('simulator')
        self.retained.clear()
        self.symbols.remove('_FMOD_ResonanceAudioSource_GetDSPDescription')
        (self.out / 'fmod-stub').touch()
        report = self.audit()
        self.assertEqual(report['platform'], 'iphonesimulator-arm64')
        self.assertEqual(report['audio']['sdk'], 'silent stub')
        self.assertNotIn('engineIcalls', report)

    def test_exports_and_retention(self):
        self.prepare()
        for symbols, symbol, error in [
            (self.retained, '__Z10Register_Av', 'stripped'),
            (self.retained, '_bpp_engine_decompress_original', 'texture fallback'),
            (self.modules, '_mono_aot_module_mscorlib_info', 'missing'),
            (self.symbols, '_bpp_register_aot_modules', 'missing'),
            (self.symbols, '_SteamAPI_RunCallbacks', 'steam_api ABI'),
            (self.symbols, '_sqlite3_open', 'gilzoide-sqlite-net ABI'),
            (self.symbols, '_FMOD_Studio_Create', 'fmodstudio ABI'),
            (self.symbols, '_Read', 'Alembic ABI'),
        ] + [(self.symbols, name, 'Missing device entrypoints') for name in (
            '_bpp_ios_haptic', '_bpp_ios_haptic_scaled', '_bpp_ios_haptic_prepare', '_bpp_ios_push_is_available',
            '_bpp_ios_push_get_permission_state', '_bpp_ios_push_request_permission',
            '_bpp_ios_push_copy_device_token', '_bpp_ios_push_dequeue_locator',
            '_bpp_ios_push_load_credentials', '_bpp_ios_push_save_credentials',
            '_bpp_ios_push_clear_credentials',
            '_bpp_ios_attest_is_supported', '_bpp_ios_attest_sign_challenge',
            '_bpp_ios_attest_mark_attested', '_bpp_ios_attest_reset_key', '_SteamAPI_Init',
            '_FMOD_ResonanceAudioSource_GetDSPDescription', '_bpp_fmod_selftest')]:
            with self.subTest(symbol=symbol):
                symbols.remove(symbol)
                with self.assertRaisesRegex(ValueError, error):
                    self.audit()
                symbols.add(symbol)
        self.symbols.add('_mono_aot_module_extra_info')
        with self.assertRaisesRegex(ValueError, 'unexpected.*extra'):
            self.audit()
        self.assertFalse(self.output.exists())

    def test_missing_import_group(self):
        self.prepare()
        self.metadata['imports'] = [i for i in self.metadata['imports'] if i['library'] != 'steam_api']
        with self.assertRaisesRegex(ValueError, 'steam_api ABI'):
            self.audit()

    def test_compiler_and_aot_drift(self):
        self.prepare()
        methods = self.metadata['compilerMethods']
        self.assertTrue(methods)
        self.metadata['compilerMethods'] = {}
        with self.assertRaisesRegex(ValueError, 'COMPILER_EXCLUDES'):
            self.audit()
        self.metadata['compilerMethods'] = methods
        self.exclude_file.write_bytes(b'wrong')
        with self.assertRaisesRegex(ValueError, 'AOT exclusion file'):
            self.audit()
        self.exclude_file.write_bytes(device.mono_aot.exclusions(self.managed))
        write(self.linked, {})
        with self.assertRaisesRegex(ValueError, 'invalid aotMod'):
            self.audit()
        write(self.linked, {'aotMod': False})
        with self.assertRaisesRegex(ValueError, 'MVIDs differ'):
            self.audit()

    def test_privacy_and_app_budget(self):
        self.prepare()
        (self.app / 'PrivacyInfo.xcprivacy').unlink()
        with self.assertRaisesRegex(ValueError, 'Missing privacy'):
            self.audit()
        with (self.data / 'Raw/large').open('wb') as f:
            f.truncate(device.app_metadata.MAX_DEVICE_APP_BUNDLE_BYTES)
        with self.assertRaisesRegex(ValueError, 'hard limit'):
            self.audit()

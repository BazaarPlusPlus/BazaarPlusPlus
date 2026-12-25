import errno
import struct
import subprocess
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tools'))
import mono_aot as aot


class SelectiveAotTests(unittest.TestCase):
    def test_keep_mod_and_infrastructure_interpreted(self):
        excluded = ['BazaarPlusPlus', '0Harmony', '0Harmony20', 'HarmonyXInterop',
                    'MonoMod.RuntimeDetour', 'Mono.Cecil', 'Mono.Cecil.Rocks', 'BepInEx', 'BepInEx.Core']
        with tempfile.TemporaryDirectory() as tmp, patch.object(aot, 'HOT', aot.HOT + excluded):
            managed = Path(tmp)
            for name in [*excluded, 'mscorlib', 'MessagePack', 'System.Core', 'Unknown']:
                (managed / (name + '.dll')).touch()
            before = aot.selected(managed)
            self.assertEqual(list(before), ['mscorlib', 'System.Core', 'MessagePack'])
            (managed / 'MessagePack.dll').write_bytes(b'updated')
            self.assertNotEqual(before, aot.selected(managed))

    def test_cache_identity(self):
        args = ['System', 'dll', 'compiler', 'flags', 'target', 'sdk', 'script', 'exclusions']
        key = aot.cache_key(*args)
        self.assertEqual(key, aot.cache_key(*args))
        for i in range(len(args)):
            changed = args.copy()
            changed[i] += '2'
            self.assertNotEqual(key, aot.cache_key(*changed))

    def test_registration(self):
        source = aot.registration(['mscorlib', 'UnityEngine.UI'])
        self.assertIn('extern void *mono_aot_module_UnityEngine_UI_info;', source)
        self.assertEqual(source.count('mono_aot_register_module('), 2)
        self.assertIn('return 2;', source)
        self.assertLess(source.index('module_mscorlib'), source.index('module_UnityEngine'))

    def test_symbol_punctuation(self):
        self.assertEqual(aot.symbol('A-B.C+1'), 'mono_aot_module_A_B_C_1_info')


def referencing(name):
    """Minimal PE32 with one section, CLI header, Module and AssemblyRef tables."""
    data = bytearray(1024)
    data[:2] = b'MZ'
    struct.pack_into('<I', data, 60, 64)
    struct.pack_into('<4sHH12xH', data, 64, b'PE\0\0', 0x14c, 1, 224)
    struct.pack_into('<H', data, 88, 0x10b)
    struct.pack_into('<II', data, 88 + 96 + 14 * 8, 0x2000, 72)
    struct.pack_into('<III', data, 312 + 12, 0x2000, 512, 512)
    struct.pack_into('<IIII', data, 512, 72, 0, 0x2050, 256)
    root = 592
    struct.pack_into('<4s8xI4xHH', data, root, b'BSJB', 4, 0, 2)
    struct.pack_into('<II4sII12s', data, root + 24, 64, 64, b'#~', 128, 128, b'#Strings')
    struct.pack_into('<QQII', data, root + 64 + 8, 1 | (1 << 35), 0, 1, 1)
    struct.pack_into('<H', data, root + 64 + 32 + 10 + 14, 1)
    data[root + 129:root + 129 + len(name)] = name.encode()
    return bytes(data)


class BuildTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.managed = root / 'Managed'
        self.managed.mkdir()
        self.compiler = root / 'mono-aot'
        self.compiler.touch()
        script = root / 'runtime/mono/build-aot.sh'
        script.parent.mkdir(parents=True)
        script.touch()
        (self.managed / 'mscorlib.dll').touch()
        self.calls = {}
        self.enterContext(patch.object(aot, 'ROOT', root))
        self.enterContext(patch.object(aot, 'CACHE', root / 'cache'))
        self.enterContext(patch.object(subprocess, 'check_output', return_value='/sdk'))
        self.enterContext(patch.object(subprocess, 'run', self.run_tool))

    def run_tool(self, args, **kwargs):
        if args[0] == self.compiler:
            self.calls[args[-1].stem] = args[1]
            exclude = Path(kwargs['env']['MONO_AOT_EXCLUDE_FILE'])
            count = sum(line.startswith(args[-1].stem + ':') for line in exclude.read_text().splitlines())
            print(f'Excluded {count} methods from AOT', file=kwargs['stdout'])
            Path(args[1].split('outfile=')[1]).touch()
        else:
            Path(args[args.index('-o') + 1]).touch()

    def build(self):
        aot.build('device', self.managed, self.compiler, 'iphoneos', 'arm64-apple-ios15.0')

    def test_cache_and_transitive_invalidation(self):
        (self.managed / 'System.dll').write_bytes(referencing('Middle'))
        (self.managed / 'Middle.dll').write_bytes(referencing('Leaf'))
        leaf = self.managed / 'Leaf.dll'
        leaf.write_bytes(referencing('Middle'))  # cycles terminate
        self.build()
        self.assertIn(aot.POOLS, self.calls['mscorlib'])
        self.assertNotIn('nftnptr-arg-trampolines', self.calls['mscorlib'])
        self.assertIn('nrgctx-trampolines=131072', self.calls['mscorlib'])
        self.assertIn('nimt-trampolines=32768', self.calls['mscorlib'])
        self.assertNotIn('ntrampolines=', self.calls['System'])
        self.calls.clear()
        self.build()
        self.assertFalse(self.calls)
        leaf.write_bytes(leaf.read_bytes() + b'changed')
        self.build()
        self.assertEqual(list(self.calls), ['System'])

    def test_new_target_invalidates_cross_assembly_callers(self):
        (self.managed / 'TheBazaarRuntime.dll').touch()
        (self.managed / 'BazaarGameClient.dll').write_bytes(referencing('Middle'))
        (self.managed / 'Middle.dll').write_bytes(referencing('TheBazaarRuntime'))
        (self.managed / 'System.dll').touch()
        (self.managed / 'UnityEngine.UI.dll').touch()
        self.build()
        self.calls.clear()
        with patch.object(aot, 'exclusions', return_value=b'TheBazaarRuntime:06000001\n'):
            self.build()
            self.assertEqual(set(self.calls), {'BazaarGameClient', 'TheBazaarRuntime'})
            self.calls.clear()
            self.build()
            self.assertFalse(self.calls)

    def test_missing_compiler_summary_is_fatal(self):
        with patch.object(subprocess, 'run'), self.assertRaisesRegex(RuntimeError, 'Expected 0 exclusions'):
            self.build()

    def test_concurrent_publish(self):
        for count, code in enumerate((errno.EEXIST, errno.ENOTEMPTY), 1):
            def publish_other(work, entry):
                entry.mkdir()
                (entry / 'mscorlib.o').write_bytes(b'winner')
                raise OSError(code, 'already published')

            with self.subTest(code=code), patch.object(Path, 'rename', publish_other):
                self.compiler.write_text(str(code))
                self.build()
                self.assertEqual(len(list(aot.CACHE.glob('*/mscorlib.o'))), count)
                self.calls.clear()
                self.build()
                self.assertFalse(self.calls)
                self.assertTrue(all(p.read_bytes() == b'winner' for p in aot.CACHE.glob('*/mscorlib.o')))

    def test_failure_shows_log_and_tail(self):
        def fail(args, **kwargs):
            kwargs['stdout'].write('compiler diagnostic')
            raise subprocess.CalledProcessError(1, args)

        with patch.object(subprocess, 'run', fail), self.assertRaises(RuntimeError) as error:
            self.build()
        self.assertIn('mscorlib.log', str(error.exception))
        self.assertIn('compiler diagnostic', str(error.exception))

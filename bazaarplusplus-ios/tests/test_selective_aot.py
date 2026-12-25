from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tools'))
import mono_aot as aot


class SelectiveAotTests(unittest.TestCase):
    def test_never_compile_patch_targets_even_if_added_to_hot_list(self):
        excluded = ['TheBazaarRuntime', 'Bazaar.Sdk', 'Bazaar.Sdk.Unity', 'BazaarGameClient',
                    'Unity.Cinemachine', 'BazaarPlusPlus', '0Harmony', '0Harmony20', 'HarmonyXInterop',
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
        args = ['System', 'dll', 'compiler', 'flags', 'target', 'sdk', 'script']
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

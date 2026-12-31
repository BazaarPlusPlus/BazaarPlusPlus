import importlib.util
import json
from pathlib import Path
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('stager', ROOT / 'tools/stage-bundled-game.py')
stager = importlib.util.module_from_spec(spec)
spec.loader.exec_module(stager)


class StageTests(unittest.TestCase):
    @unittest.skipUnless(sys.platform == 'darwin', 'requires macOS cp -cRL')
    def test_game_data(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            game, player, mod = root / 'game', root / 'player', root / 'mod'
            for folder in [game / 'Managed', game / 'StreamingAssets', player / 'Resources', mod]:
                folder.mkdir(parents=True)
            (player / 'boot.config').write_text('ios')
            (player / 'Resources/default').write_text('resource')
            (game / 'level0').write_text('scene')
            (game / 'StreamingAssets/level').symlink_to(game / 'level0')
            (game / 'RuntimeInitializeOnLoads.json').write_text('{"root":[{"assemblyName":"Game"},{"assemblyName":"Apple.GameKit"},{"assemblyName":"Apple.Core"}]}')
            (game / 'ScriptingAssemblies.json').write_text('{"names":["Game.dll"],"types":[16]}')
            (game / 'Managed/mscorlib.dll').write_text('game')
            (mod / 'mscorlib.dll').write_text('wrong')
            (game / 'Managed/FMODUnity.dll').write_text('mac')
            (player / 'UnityEngine.dll').write_text('ios')
            (player / 'adapter.dll').write_text('patched')
            (player / 'helper.dll').write_text('helper')
            for present in [False, True]:
                if present:
                    (mod / 'BazaarPlusPlus.dll').touch()
                    (mod / 'Dependency.dll').touch()
                    (mod / '0Harmony.dll').write_text('wrong')
                    (mod / 'BepInEx.Preloader.dll').touch()
                    (mod / 'BepInEx.Harmony.dll').touch()
                data = root / str(present) / 'Data'
                stager.stage_data(game, player, player, player / 'adapter.dll', player / 'helper.dll', mod, data)
                stager.register_entries(data)
                self.assertEqual((data / 'Managed/mscorlib.dll').read_text(), 'game')
                self.assertEqual((data / 'Managed/UnityEngine.dll').read_text(), 'ios')
                self.assertEqual((data / 'Managed/FMODUnity.dll').read_text(), 'patched')
                self.assertEqual((game / 'Managed/FMODUnity.dll').read_text(), 'mac')
                self.assertEqual((data / 'boot.config').read_text().splitlines(), ['ios', 'max-chunks-per-shader=2'])
                self.assertEqual((player / 'boot.config').read_text(), 'ios')
                self.assertEqual((data / 'Managed/Dependency.dll').exists(), present)
                for name in stager.CORE_LIBRARIES:
                    dll = data / 'Managed' / name
                    self.assertEqual(dll.is_file(), present)
                    if present:
                        self.assertEqual(dll.read_bytes(), (stager.CORE / name).read_bytes())
                self.assertFalse((data / 'Managed/BepInEx.Preloader.dll').exists())
                self.assertFalse((data / 'Managed/BepInEx.Harmony.dll').exists())
                self.assertFalse((data / 'Raw/level').is_symlink())
                self.assertEqual((data / 'Raw/level').read_text(), 'scene')
                manifest = json.loads((data / 'ScriptingAssemblies.json').read_text())
                self.assertEqual(len(manifest['names']), len(manifest['types']))
                self.assertEqual(manifest['names'].count('BazaarPlusPlus.dll'), int(present))
                entries = json.loads((data / 'RuntimeInitializeOnLoads.json').read_text())['root']
                self.assertEqual(entries[0]['assemblyName'], 'Game')
                self.assertFalse(any(e['assemblyName'] in ('Apple.GameKit', 'Apple.Core') for e in entries))
                expected = {
                    'assemblyName': 'BazaarPlusPlus', 'nameSpace': 'BazaarPlusPlus.Host.Ios',
                    'className': 'IosEntry', 'methodName': 'Start', 'loadTypes': 1, 'isUnityClass': False,
                }
                self.assertEqual([e for e in entries if e['assemblyName'] == 'BazaarPlusPlus'],
                                 [expected] if present else [])
                if present:
                    self.assertEqual(manifest['types'][manifest['names'].index('BazaarPlusPlus.dll')], 16)

    def test_configure_boot_config_replaces_existing_chunk_limit(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src = root / 'src.config'
            dst = root / 'dst.config'
            src.write_bytes(
                b'\xef\xbb\xbfgfx-threading-mode=4\r\n'
                b'max-chunks-per-shader = 4\r\n'
                b'  max-chunks-per-shader=0\r\n'
                b'gc-max-time-slice=3\r\n'
            )
            stager.configure_boot_config(src, dst)
            expected = 'gfx-threading-mode=4\ngc-max-time-slice=3\nmax-chunks-per-shader=2\n'
            self.assertEqual(dst.read_bytes(), expected.encode('utf-8'))
            stager.configure_boot_config(dst, dst)
            self.assertEqual(dst.read_bytes(), expected.encode('utf-8'))

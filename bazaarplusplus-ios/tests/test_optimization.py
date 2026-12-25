import importlib.util
import os
from pathlib import Path
import subprocess
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch
import zipfile

TOOLS = Path(__file__).resolve().parents[1] / 'tools'


def load(name):
    spec = importlib.util.spec_from_file_location(name, TOOLS / (name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


astc = load('transcode-astc')
ipa = load('package-ipa')
stage = load('stage-bundled-game')
ASTC_PYTHON = Path.home() / '.cache/bpp-ios/astc-venv/bin/python'


class OptimizationTests(unittest.TestCase):
    def test_policy(self):
        t = SimpleNamespace(m_Name='Card', m_TextureFormat=25, m_Width=256, m_Height=128, m_IsReadable=False)
        self.assertEqual(astc.policy(t, 'card_a.bundle'), 'ASTC_4x4')
        t.m_Height = 257
        for fmt in (3, 4, 10, 12, 25, 28, 29):
            t.m_TextureFormat = fmt
            self.assertEqual(astc.policy(t, 'card_a.bundle'), 'ASTC_6x6')
            for prefix in ('ui_', 'icons_', 'ranks_'):
                self.assertEqual(astc.policy(t, prefix + 'a.bundle'), 'ASTC_4x4')
        t.m_IsReadable = True
        self.assertEqual(astc.policy(t, 'ui_a.bundle'), 'IsReadable')
        t.m_IsReadable = False
        t.m_TextureFormat = 1
        self.assertEqual(astc.policy(t, 'ui_a.bundle'), 'Alpha8')
        for fmt in (17, *range(48, 55)):
            t.m_TextureFormat = fmt
            self.assertEqual(astc.policy(t, 'ui_a.bundle'), 'other')

    def test_ui_names_in_mixed_assets(self):
        t = SimpleNamespace(m_Name='Btn_Menu_Mobile_Yellow_Active_TUI', m_TextureFormat=25,
                            m_Width=512, m_Height=265, m_IsReadable=False)
        self.assertEqual(astc.policy(t, 'sharedassets0.assets'), 'ASTC_4x4')
        t.m_Name = 'Icon_Player'
        self.assertEqual(astc.policy(t, 'defaultlocalgroup_a.bundle'), 'ASTC_4x4')
        t.m_IsReadable = True
        self.assertEqual(astc.policy(t, 'defaultlocalgroup_a.bundle'), 'IsReadable')

    def test_mip_chain(self):
        self.assertEqual([astc.blocks(max(1, 17 >> n), max(1, 9 >> n), 6) * 16
                          for n in range(5)], [96, 32, 16, 16, 16])
        self.assertEqual(astc.blocks(256, 256, 4) * 16, 65536)

    def test_discovers_additional_loose_assets(self):
        with tempfile.TemporaryDirectory() as tmp:
            data = Path(tmp)
            for name in ('sharedassets1.assets', 'resources.assets', 'sharedassets1.assets.resS'):
                (data / name).touch()
            with patch.object(astc, 'CACHE', data), patch('sys.argv', ['transcode-astc.py', tmp]), \
                    patch.object(astc, 'ProcessPoolExecutor') as pool:
                astc.main()
                pool.return_value.__enter__.return_value.map.assert_called_once_with(
                    astc.process, [data / 'resources.assets', data / 'sharedassets1.assets'])

    @unittest.skipUnless(ASTC_PYTHON.is_file(), 'requires the ASTC build environment')
    def test_encoder_preserves_mip_order_rgba_and_orientation(self):
        subprocess.run([str(ASTC_PYTHON), '-c', """
import runpy
from types import SimpleNamespace
import astc_encoder as astc
api = runpy.run_path('transcode-astc.py')
red, blue, green = (bytes(rgba) for rgba in [(255, 0, 0, 96), (0, 0, 255, 0), (0, 255, 0, 255)])
for srgb in (0, 1):
    tex = SimpleNamespace(m_Width=4, m_Height=8, m_MipCount=2, m_ColorSpace=srgb, m_TextureFormat=4)
    encoded = api['encode'](tex, red * 16 + blue * 16 + green * 8, 4)
    assert len(encoded) == 48
    for w, h, data, pixels in [(4, 8, encoded[:32], red * 16 + blue * 16), (2, 4, encoded[32:], green * 8)]:
        image = astc.ASTCImage(astc.ASTCType.U8, w, h)
        api['encoder'](4, srgb).decompress(data, image, astc.ASTCSwizzle())
        assert image.data == pixels
"""], cwd=TOOLS, check=True)

    def test_cache_covers_policy_and_stream_content(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source = root / 'resources.assets'
            stream = root / 'resources.assets.resS'
            source.write_bytes(b'metadata')
            stream.write_bytes(b'pixels')
            def optimize(path, output):
                (output / path.name).write_bytes(b'converted')
                return {'ASTC_4x4': 1}
            with patch.object(astc, 'CACHE', root), patch.object(astc, 'optimize', optimize):
                self.assertEqual(astc.process(source), (False, {'ASTC_4x4': 1}))
                source.write_bytes(b'metadata')
                self.assertEqual(astc.process(source), (True, {'ASTC_4x4': 1}))
                self.assertEqual(source.read_bytes(), b'converted')
                source.write_bytes(b'metadata')
                stream.write_bytes(b'change')
                self.assertFalse(astc.process(source)[0])
                source.write_bytes(b'metadata')
                with patch.object(astc, 'POLICY', 'changed'):
                    self.assertFalse(astc.process(source)[0])
                source.write_bytes(b'metadata')
                with patch.object(astc, 'BUILD_DIGEST', b'changed'):
                    self.assertFalse(astc.process(source)[0])

    def test_concurrent_cache_publication(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source = root / 'sample.bundle'
            source.write_bytes(b'original')
            entry = root / astc.cache_key(source)

            def optimize(path, output):
                # Simulate a second build finishing while this worker encodes.
                entry.mkdir()
                (entry / 'counts.json').write_text('{"ASTC_6x6": 1}')
                (entry / path.name).write_bytes(b'published')
                return {}

            with patch.object(astc, 'CACHE', root), patch.object(astc, 'optimize', optimize):
                self.assertEqual(astc.process(source)[1], {'ASTC_6x6': 1})
            self.assertEqual(source.read_bytes(), b'published')
            self.assertEqual(set(root.iterdir()), {source, entry})

    def test_trailers_preserve_clip_references(self):
        clips = [Mock(), Mock()]
        for i, obj in enumerate(clips):
            obj.type.name = 'VideoClip'
            obj.read.return_value.m_ExternalResources = SimpleNamespace(
                m_Source='archive:/CAB/CAB.resource', m_Offset=i * 128, m_Size=128)
        env = SimpleNamespace(objects=clips, file=Mock())
        with patch.object(astc, 'blank_video', return_value=b'webm'), patch.object(astc, 'replace_stream') as replace:
            self.assertEqual(astc.strip_trailers(env), 1)
            replace.assert_called_once_with(env.file, 'CAB.resource', b'webm')
        for obj in clips:
            ref = obj.read.return_value.m_ExternalResources
            self.assertEqual((ref.m_Source, ref.m_Offset, ref.m_Size), ('archive:/CAB/CAB.resource', 0, 4))
            obj.read.return_value.save.assert_called_once()

    def test_seed_and_opt_out(self):
        with tempfile.TemporaryDirectory() as tmp:
            data = Path(tmp)
            (data / 'Raw').mkdir()
            seed = data / 'seed.json'
            seed.write_text('[]')
            with patch.object(stage.subprocess, 'run') as run:
                with patch.dict(os.environ, HOME=tmp):
                    stage.optimize_data(data, False, False, Path('~/seed.json'))
                run.assert_not_called()
                self.assertEqual((data / 'Raw/bpp-preview-plans.json').read_bytes(), seed.read_bytes())
                stage.optimize_data(data, False, True, None)
                self.assertIn('--no-astc', run.call_args.args[0])
                stage.optimize_data(data, True, False, None)
                self.assertIn('--keep-trailers', run.call_args.args[0])

    def test_ipa_interruption_preserves_previous_archive(self):
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / 'Test.app'
            app.mkdir()
            (app / 'Test').touch()
            archive = app.with_suffix('.ipa')
            archive.write_bytes(b'previous')
            with patch.object(zipfile.ZipFile, 'write', side_effect=OSError('disk full')):
                with self.assertRaises(OSError):
                    ipa.package(app, archive)
            self.assertEqual(archive.read_bytes(), b'previous')
            self.assertEqual(set(Path(tmp).iterdir()), {app, archive})

    def test_ipa_deflate(self):
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / 'Test.app'
            app.mkdir()
            executable = app / 'Test'
            executable.write_bytes(b'ios' * 10000)
            executable.chmod(0o755)
            archive = app.with_suffix('.ipa')
            ipa.package(app, archive)
            with zipfile.ZipFile(archive) as z:
                info = z.getinfo('Payload/Test.app/Test')
                self.assertIsNone(z.testzip())
                self.assertEqual(info.compress_type, zipfile.ZIP_DEFLATED)
                self.assertLess(info.compress_size, info.file_size)
                self.assertTrue(info.external_attr >> 16 & 0o111)

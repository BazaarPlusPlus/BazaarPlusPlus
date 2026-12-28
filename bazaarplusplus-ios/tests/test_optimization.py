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

    def test_policy_astc8x8_tier_and_exclusions(self):
        self.assertEqual(astc.POLICY, 'v3-vram-balanced')
        coarse_prefixes = (
            'card_', 'skin_', 'board_', 'encounter_', 'stash_', 'scenes_',
            'bank_', 'carpet_', 'cardback_', 'textures_', 'projectiles_',
        )
        for prefix in coarse_prefixes:
            for dims in ((1024, 512), (512, 1024), (1024, 1024), (2048, 2048)):
                t = SimpleNamespace(m_Name='Hero_Background_TD', m_TextureFormat=25,
                                    m_Width=dims[0], m_Height=dims[1], m_IsReadable=False)
                self.assertEqual(astc.policy(t, f'{prefix}sample_assets_all.bundle'), 'ASTC_8x8')
                self.assertEqual(astc.policy(t, f'{prefix.upper()}SAMPLE.BUNDLE'), 'ASTC_8x8')

            # <1024px in coarse bundles stays ASTC_6x6; <=256px stays ASTC_4x4.
            mid = SimpleNamespace(m_Name='Hero_Detail_TD', m_TextureFormat=25,
                                  m_Width=512, m_Height=512, m_IsReadable=False)
            self.assertEqual(astc.policy(mid, f'{prefix}sample.bundle'), 'ASTC_6x6')
            edge = SimpleNamespace(m_Name='Hero_Detail_TD', m_TextureFormat=25,
                                   m_Width=1023, m_Height=1023, m_IsReadable=False)
            self.assertEqual(astc.policy(edge, f'{prefix}sample.bundle'), 'ASTC_6x6')
            small = SimpleNamespace(m_Name='Hero_Small_TD', m_TextureFormat=25,
                                    m_Width=256, m_Height=256, m_IsReadable=False)
            self.assertEqual(astc.policy(small, f'{prefix}sample.bundle'), 'ASTC_4x4')

        # Normal maps stay ASTC_6x6 to prevent lighting banding; unrelated _Noise textures use ASTC_8x8.
        for normal_name in ('Board_Ground_N', 'Board_Ground_n', 'TrophyIcon_Diamond_TN',
                            'Skin_Cloth_Normal', 'Carpet_Weave_NRM', 'Stash_Wood_NormalMap_T', 'hero_normalmap'):
            n = SimpleNamespace(m_Name=normal_name, m_TextureFormat=25,
                                m_Width=2048, m_Height=2048, m_IsReadable=False)
            self.assertEqual(astc.policy(n, 'board_crashsite_assets_all.bundle'), 'ASTC_6x6')
        noise = SimpleNamespace(m_Name='FX_Pedestal_Noise_T', m_TextureFormat=25,
                                m_Width=1024, m_Height=1024, m_IsReadable=False)
        self.assertEqual(astc.policy(noise, 'board_crashsite_assets_all.bundle'), 'ASTC_8x8')

        # Crisp UI sprites & UI SpriteAtlases use ASTC_4x4 up to 1024px and ASTC_5x5 at >=2048px.
        for crisp_name, bundle_name in (
            ('ui_atlas', 'skin_hero_assets_all.bundle'),
            ('Icon_Large', 'skin_hero_assets_all.bundle'),
            ('Rank_Badge', 'skin_hero_assets_all.bundle'),
            ('CardUI_Frame', 'skin_hero_assets_all.bundle'),
            ('Emblem_Hero', 'skin_hero_assets_all.bundle'),
            ('Skin_Overlay_TUI', 'skin_hero_assets_all.bundle'),
            ('Collections_UI_TAtlas', 'scenes_collections_assets_all.bundle'),
            ('sactx-0-2048x2048-DXT5|BC3-Collections_UI_TAtlas-0e57ccd4', 'scenes_collections_assets_all.bundle'),
            ('sactx-0-4096x4096-DXT5|BC3-EndOfRun_TAtlas-f189afbb', 'scenes_endofrun_assets_all.bundle'),
            ('sactx-0-4096x2048-BC7-EndOfRun_NPOW2_Atlas-cedb7e4f', 'scenes_endofrun_scenes_all.bundle'),
            ('sactx-0-2048x1024-DXT5|BC3-LoadingTheBazaar_Atlas-0023402e', 'scenes_loading_scenes_all.bundle'),
            ('Hud_Panel_UI', 'scenes_collections_assets_all.bundle'),
        ):
            large_ui = SimpleNamespace(m_Name=crisp_name, m_TextureFormat=25,
                                       m_Width=2048, m_Height=2048, m_IsReadable=False)
            self.assertEqual(astc.policy(large_ui, bundle_name), 'ASTC_5x5')
            med_ui = SimpleNamespace(m_Name=crisp_name, m_TextureFormat=25,
                                     m_Width=1024, m_Height=1024, m_IsReadable=False)
            self.assertEqual(astc.policy(med_ui, bundle_name), 'ASTC_4x4')

        # Non-UI VFX flipbook atlases in projectiles_* still use ASTC_8x8.
        fx_atlas = SimpleNamespace(m_Name='FX_VortexCannon_Atlas_1_T', m_TextureFormat=25,
                                   m_Width=1024, m_Height=1024, m_IsReadable=False)
        self.assertEqual(astc.policy(fx_atlas, 'projectiles_assets_all.bundle'), 'ASTC_8x8')

        # Large card_* art uses ASTC_8x8; ui_* uses ASTC_5x5 at >=2048px and ASTC_4x4 at 1024px;
        # non-UI sharedassets0 textures stay ASTC_6x6.
        large = SimpleNamespace(m_Name='Item_Art_TD', m_TextureFormat=25,
                                m_Width=2048, m_Height=2048, m_IsReadable=False)
        self.assertEqual(astc.policy(large, 'card_items_assets_all.bundle'), 'ASTC_8x8')
        self.assertEqual(astc.policy(large, 'ui_menus_assets_all.bundle'), 'ASTC_5x5')
        self.assertEqual(astc.policy(large, 'sharedassets0.assets'), 'ASTC_6x6')
        med_ui = SimpleNamespace(m_Name='Item_Art_TD', m_TextureFormat=25,
                                 m_Width=1024, m_Height=1024, m_IsReadable=False)
        self.assertEqual(astc.policy(med_ui, 'ui_menus_assets_all.bundle'), 'ASTC_4x4')

    def test_optimize_writes_bundle_when_only_astc8x8_converted(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source = root / 'board_sample.bundle'
            output = root / 'out'
            output.mkdir()
            env = SimpleNamespace(file=Mock())
            env.file.save.return_value = b'repacked-astc8x8'

            def fake_repack(_source, _env, _output, counts):
                counts['ASTC_8x8'] += 2

            unity = Mock()
            unity.load.return_value = env
            with patch.object(astc, 'unity_py', return_value=unity), \
                    patch.object(astc, 'repack', fake_repack):
                counts = astc.optimize(source, output)
            self.assertEqual(counts['ASTC_8x8'], 2)
            env.file.save.assert_called_once_with(packer='lz4')
            self.assertEqual((output / source.name).read_bytes(), b'repacked-astc8x8')

    def test_mip_chain(self):
        self.assertEqual([astc.blocks(max(1, 17 >> n), max(1, 9 >> n), 6) * 16
                          for n in range(5)], [96, 32, 16, 16, 16])
        self.assertEqual(astc.blocks(256, 256, 4) * 16, 65536)
        self.assertEqual(astc.blocks(1024, 1024, 8) * 16, 262144)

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

    @unittest.skipUnless(ASTC_PYTHON.is_file(), 'requires the ASTC build environment')
    def test_encoder_astc5x5_roundtrip_and_format_code(self):
        subprocess.run([str(ASTC_PYTHON), '-c', """
from collections import Counter
import runpy
from types import SimpleNamespace
import astc_encoder as astc
from UnityPy.enums import TextureFormat
api = runpy.run_path('transcode-astc.py')
assert TextureFormat.ASTC_RGB_5x5.value == 49
red, blue = (bytes(rgba) for rgba in [(255, 0, 0, 128), (0, 0, 255, 64)])
# 10x5 mip0 (2x1 blocks = 32B) + 5x2 mip1 (1x1 block = 16B) = 48B
for srgb in (0, 1):
    tex = SimpleNamespace(m_Width=10, m_Height=5, m_MipCount=2, m_ColorSpace=srgb, m_TextureFormat=4)
    raw = (red * 5 + blue * 5) * 5 + red * 10
    encoded = api['encode'](tex, raw, 5)
    assert len(encoded) == 48
    for w, h, data, pixels in [(10, 5, encoded[:32], (red * 5 + blue * 5) * 5), (5, 2, encoded[32:], red * 10)]:
        image = astc.ASTCImage(astc.ASTCType.U8, w, h)
        api['encoder'](5, srgb).decompress(data, image, astc.ASTCSwizzle())
        assert image.data == pixels
tex = SimpleNamespace(
    m_Name='sactx-0-2048x2048-DXT5|BC3-Common_TAtlas-5d1a6012',
    m_Width=2048,
    m_Height=2048,
    m_MipCount=1,
    m_ColorSpace=1,
    m_TextureFormat=4,
    m_IsReadable=False,
    m_CompleteImageSize=0,
)
counts = Counter()
out = api['convert'](tex, red * (2048 * 2048), 'ui_sprite_atlas_assets_all.bundle', counts)
expected_size = api['blocks'](2048, 2048, 5) * 16
assert len(out) == expected_size == 2689600
assert tex.m_TextureFormat == 49
assert tex.m_CompleteImageSize == expected_size
assert counts['ASTC_5x5'] == 1
"""], cwd=TOOLS, check=True)

    @unittest.skipUnless(ASTC_PYTHON.is_file(), 'requires the ASTC build environment')
    def test_encoder_astc8x8_roundtrip_and_format_code(self):
        subprocess.run([str(ASTC_PYTHON), '-c', """
from collections import Counter
import runpy
from types import SimpleNamespace
import astc_encoder as astc
from UnityPy.enums import TextureFormat
api = runpy.run_path('transcode-astc.py')
assert TextureFormat.ASTC_RGB_8x8.value == 51
red, blue, green = (bytes(rgba) for rgba in [(255, 0, 0, 128), (0, 0, 255, 64), (0, 255, 0, 255)])
# 16x8 mip0 (2x1 blocks = 32B) + 8x4 mip1 (1x1 block = 16B) = 48B
for srgb in (0, 1):
    tex = SimpleNamespace(m_Width=16, m_Height=8, m_MipCount=2, m_ColorSpace=srgb, m_TextureFormat=4)
    raw = (red * 8 + blue * 8) * 8 + green * 32
    encoded = api['encode'](tex, raw, 8)
    assert len(encoded) == 48
    for w, h, data, pixels in [(16, 8, encoded[:32], (red * 8 + blue * 8) * 8), (8, 4, encoded[32:], green * 32)]:
        image = astc.ASTCImage(astc.ASTCType.U8, w, h)
        api['encoder'](8, srgb).decompress(data, image, astc.ASTCSwizzle())
        assert image.data == pixels
tex = SimpleNamespace(
    m_Name='Board_Ground_TD',
    m_Width=1024,
    m_Height=1024,
    m_MipCount=1,
    m_ColorSpace=1,
    m_TextureFormat=4,
    m_IsReadable=False,
    m_CompleteImageSize=0,
)
counts = Counter()
raw = red * (1024 * 1024)
out = api['convert'](tex, raw, 'board_crashsite_assets_all.bundle', counts)
expected_size = api['blocks'](1024, 1024, 8) * 16
assert len(out) == expected_size == 262144
assert tex.m_TextureFormat == 51
assert tex.m_CompleteImageSize == expected_size
assert counts['ASTC_8x8'] == 1
"""], cwd=TOOLS, check=True)

    @unittest.skipUnless(ASTC_PYTHON.is_file(), 'requires the ASTC build environment')
    def test_encoder_decodes_rgb24_and_bcn_without_pillow(self):
        subprocess.run([str(ASTC_PYTHON), '-c', """
import runpy
import sys
from types import SimpleNamespace
import astc_encoder as astc
import etcpak

sys.modules['PIL'] = None
sys.modules['PIL.Image'] = None
api = runpy.run_path('transcode-astc.py')

def decode_astc(data, width, height):
    image = astc.ASTCImage(astc.ASTCType.U8, width, height)
    api['encoder'](4, 0).decompress(data, image, astc.ASTCSwizzle())
    return image.data

# RGB24 -> RGBA32 across a multi-mip chain down to 1x1.
rgb_red = bytes((255, 0, 0))
rgb_blue = bytes((0, 0, 255))
rgb_tex = SimpleNamespace(m_Width=4, m_Height=2, m_MipCount=3, m_ColorSpace=0, m_TextureFormat=3)
rgb_encoded = api['encode'](rgb_tex, rgb_red * 8 + rgb_blue * 2 + rgb_red, 4)
assert len(rgb_encoded) == 48
assert decode_astc(rgb_encoded[:16], 4, 2) == bytes((255, 0, 0, 255)) * 8
assert decode_astc(rgb_encoded[16:32], 2, 1) == bytes((0, 0, 255, 255)) * 2
assert decode_astc(rgb_encoded[32:48], 1, 1) == bytes((255, 0, 0, 255))

# BC1 (10), BC3 (12), and BC7 (25) with B/R swap, alpha, and sub-block mip sizes.
solid_red = bytes((255, 0, 0, 255)) * 16
semi_blue = bytes((0, 0, 255, 128)) * 16
cases = [
    (10, etcpak.compress_bc1(solid_red, 4, 4), (255, 0, 0, 255)),
    (12, etcpak.compress_bc3(semi_blue, 4, 4), (0, 0, 255, 128)),
    (25, etcpak.compress_bc7(semi_blue, 4, 4, None), (0, 0, 255, 128)),
]
for fmt, block, expected in cases:
    tex = SimpleNamespace(m_Width=4, m_Height=4, m_MipCount=3, m_ColorSpace=0, m_TextureFormat=fmt)
    encoded = api['encode'](tex, block * 3, 4)
    assert len(encoded) == 48
    for mip, (w, h) in enumerate(((4, 4), (2, 2), (1, 1))):
        pixels = decode_astc(encoded[mip * 16:(mip + 1) * 16], w, h)
        assert len(pixels) == w * h * 4
        for i in range(0, len(pixels), 4):
            assert all(abs(pixels[i + c] - expected[c]) <= 2 for c in range(4)), (fmt, w, h, pixels[i:i + 4], expected)
    odd = SimpleNamespace(m_Width=3, m_Height=3, m_MipCount=1, m_ColorSpace=0, m_TextureFormat=fmt)
    odd_encoded = api['encode'](odd, block, 4)
    assert len(odd_encoded) == 16
    odd_pixels = decode_astc(odd_encoded, 3, 3)
    assert len(odd_pixels) == 36
    for i in range(0, len(odd_pixels), 4):
        assert all(abs(odd_pixels[i + c] - expected[c]) <= 2 for c in range(4)), (fmt, 3, 3, odd_pixels[i:i + 4], expected)

# Truncated mip payloads fail cleanly before slicing/decoding.
for fmt, payload in ((3, b'\\x00' * 11), (10, b'\\x00' * 7)):
    bad = SimpleNamespace(m_Width=2, m_Height=2, m_MipCount=1, m_ColorSpace=0, m_TextureFormat=fmt)
    try:
        api['encode'](bad, payload, 4)
    except ValueError as error:
        assert 'incomplete mip 0' in str(error), error
    else:
        raise AssertionError(f'expected ValueError for fmt={fmt}')

# BC1 punch-through alpha (c0 <= c1, index 3) must preserve alpha 0 for fmt=10 and fmt=28.
transparent_bc1 = bytes.fromhex('0000ffffffffffff')
# c0=0x0000 (black), c1=0xf800 (red): row 0 = [0, 1, 2, 3], row 1 = [3, 2, 1, 0], rows 2..3 = all 3.
import struct
mixed_bc1 = struct.pack('<HHI', 0x0000, 0xf800, 0xffff_1be4)
for fmt in (10, 28):
    def check_bc1(tex, payload, checks):
        if fmt == 28:
            import texture2ddecoder
            orig = texture2ddecoder.unpack_unity_crunch
            texture2ddecoder.unpack_unity_crunch = lambda data, level: payload[level]
            try:
                encoded = api['encode'](tex, b'crunch', 4)
            finally:
                texture2ddecoder.unpack_unity_crunch = orig
        else:
            encoded = api['encode'](tex, b''.join(payload), 4)
        for mip, (w, h, fn) in enumerate(checks):
            pixels = decode_astc(encoded[mip * 16:(mip + 1) * 16], w, h)
            fn(pixels)

    def assert_all_transparent(pixels):
        for i in range(0, len(pixels), 4):
            assert pixels[i + 3] == 0, pixels[i:i + 4]

    def assert_mixed(w, h):
        def check(pixels):
            expected_codes = (
                (0, 1, 2, 3),
                (3, 2, 1, 0),
                (3, 3, 3, 3),
                (3, 3, 3, 3),
            )
            for y in range(h):
                for x in range(w):
                    px = pixels[(y * w + x) * 4:(y * w + x + 1) * 4]
                    code = expected_codes[y][x]
                    if code == 3:
                        assert px[3] == 0, (fmt, w, h, x, y, px)
                    else:
                        assert px[3] == 255, (fmt, w, h, x, y, px)
                        expected_r = (0, 255, 127)[code]
                        assert abs(px[0] - expected_r) <= 3 and px[1] <= 3 and px[2] <= 3, (fmt, w, h, x, y, px)
        return check

    check_bc1(
        SimpleNamespace(m_Width=4, m_Height=4, m_MipCount=3, m_ColorSpace=0, m_TextureFormat=fmt),
        [transparent_bc1, transparent_bc1, transparent_bc1],
        [(4, 4, assert_all_transparent), (2, 2, assert_all_transparent), (1, 1, assert_all_transparent)],
    )
    for w, h in ((4, 4), (3, 3), (2, 2), (1, 1)):
        check_bc1(
            SimpleNamespace(m_Width=w, m_Height=h, m_MipCount=1, m_ColorSpace=0, m_TextureFormat=fmt),
            [mixed_bc1],
            [(w, h, assert_mixed(w, h))],
        )

# DXT5Crunched (fmt=29) routes through unpack_unity_crunch and decode_bc3 without PIL.
import texture2ddecoder
bc3_block = etcpak.compress_bc3(semi_blue, 4, 4)
orig_unpack = texture2ddecoder.unpack_unity_crunch
texture2ddecoder.unpack_unity_crunch = lambda data, level: bc3_block
try:
    crunch_bc3_tex = SimpleNamespace(m_Width=4, m_Height=4, m_MipCount=3, m_ColorSpace=0, m_TextureFormat=29)
    crunch_bc3_encoded = api['encode'](crunch_bc3_tex, b'crunch', 4)
finally:
    texture2ddecoder.unpack_unity_crunch = orig_unpack
assert len(crunch_bc3_encoded) == 48
for mip, (w, h) in enumerate(((4, 4), (2, 2), (1, 1))):
    pixels = decode_astc(crunch_bc3_encoded[mip * 16:(mip + 1) * 16], w, h)
    for i in range(0, len(pixels), 4):
        assert all(abs(pixels[i + c] - (0, 0, 255, 128)[c]) <= 2 for c in range(4)), (29, w, h, pixels[i:i + 4])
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

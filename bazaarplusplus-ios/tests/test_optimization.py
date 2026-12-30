import importlib.util
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch
import zipfile

TOOLS = Path(__file__).resolve().parents[1] / 'tools'


def load(name):
    spec = importlib.util.spec_from_file_location(name, TOOLS / (name + '.py'))
    module = importlib.util.module_from_spec(spec)
    with patch.object(sys, 'path', [str(TOOLS), *sys.path]):
        spec.loader.exec_module(module)
    return module


unity_assets = load('unity_assets')
astc = load('transcode-astc')
ipa = load('package-ipa')
stage = load('stage-bundled-game')
ASTC_PYTHON = Path.home() / '.cache/bpp-ios/astc-venv/bin/python'


class OptimizationTests(unittest.TestCase):
    def test_policy(self):
        t = SimpleNamespace(m_Name='Card', m_TextureFormat=25, m_Width=128, m_Height=128, m_IsReadable=False)
        self.assertEqual(astc.policy(t, 'card_a.bundle'), 'ASTC_4x4')
        t.m_Width = 256
        self.assertEqual(astc.policy(t, 'card_a.bundle'), 'ASTC_6x6')
        self.assertEqual(astc.policy(t, 'other_a.bundle'), 'ASTC_4x4')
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

    def test_policy_v4_tiers_and_exclusions(self):
        self.assertEqual(astc.POLICY, 'v4-vram-mobile')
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

            # <1024px in coarse bundles uses ASTC_6x6 down to 129px (except 512px VFX -> ASTC_8x8); <=128px stays ASTC_4x4.
            mid = SimpleNamespace(m_Name='Hero_Detail_TD', m_TextureFormat=25,
                                  m_Width=512, m_Height=512, m_IsReadable=False)
            expected_mid = 'ASTC_8x8' if prefix in ('textures_', 'projectiles_') else 'ASTC_6x6'
            self.assertEqual(astc.policy(mid, f'{prefix}sample.bundle'), expected_mid)
            edge = SimpleNamespace(m_Name='Hero_Detail_TD', m_TextureFormat=25,
                                   m_Width=1023, m_Height=1023, m_IsReadable=False)
            self.assertEqual(astc.policy(edge, f'{prefix}sample.bundle'), expected_mid)
            small = SimpleNamespace(m_Name='Hero_Small_TD', m_TextureFormat=25,
                                    m_Width=256, m_Height=256, m_IsReadable=False)
            self.assertEqual(astc.policy(small, f'{prefix}sample.bundle'), 'ASTC_6x6')
            tiny = SimpleNamespace(m_Name='Hero_Tiny_TD', m_TextureFormat=25,
                                   m_Width=128, m_Height=128, m_IsReadable=False)
            self.assertEqual(astc.policy(tiny, f'{prefix}sample.bundle'), 'ASTC_4x4')

        # Extra coarse non-UI bundles (rewards, cardframes, encounterframes) use ASTC_8x8 at >=1024px.
        for extra_bundle in ('rewards_assets_all.bundle', 'cardframes_assets_all.bundle', 'encounterframes_assets_all.bundle'):
            mrao = SimpleNamespace(m_Name='Card_Frame_Gold_M_TMRAO', m_TextureFormat=25,
                                   m_Width=1024, m_Height=1024, m_IsReadable=False)
            self.assertEqual(astc.policy(mrao, extra_bundle), 'ASTC_8x8')

        # Skills 256x256 icons use ASTC_6x6 even though names start with Icon_.
        skill = SimpleNamespace(m_Name='Icon_Skill_PYG_Endurance', m_TextureFormat=25,
                                m_Width=256, m_Height=256, m_IsReadable=False)
        self.assertEqual(astc.policy(skill, 'skills_assets_all.bundle'), 'ASTC_6x6')
        skill_tiny = SimpleNamespace(m_Name='Icon_Skill_Tiny', m_TextureFormat=25,
                                     m_Width=128, m_Height=128, m_IsReadable=False)
        self.assertEqual(astc.policy(skill_tiny, 'skills_assets_all.bundle'), 'ASTC_4x4')

        # Normal maps stay ASTC_6x6 to prevent lighting banding; unrelated _Noise textures use ASTC_8x8.
        for normal_name in ('Board_Ground_N', 'Board_Ground_n', 'TrophyIcon_Diamond_TN',
                            'Skin_Cloth_Normal', 'Carpet_Weave_NRM', 'Stash_Wood_NormalMap_T', 'hero_normalmap'):
            n = SimpleNamespace(m_Name=normal_name, m_TextureFormat=25,
                                m_Width=2048, m_Height=2048, m_IsReadable=False)
            self.assertEqual(astc.policy(n, 'board_crashsite_assets_all.bundle'), 'ASTC_6x6')
        noise = SimpleNamespace(m_Name='FX_Pedestal_Noise_T', m_TextureFormat=25,
                                m_Width=1024, m_Height=1024, m_IsReadable=False)
        self.assertEqual(astc.policy(noise, 'board_crashsite_assets_all.bundle'), 'ASTC_8x8')

        # Dense UI atlases & crisp UI use ASTC_4x4 at <1024px and ASTC_6x6 at >=1024px.
        for crisp_name, bundle_name in (
            ('ui_atlas', 'skin_hero_assets_all.bundle'),
            ('Icon_Large', 'skin_hero_assets_all.bundle'),
            ('Rank_Badge', 'skin_hero_assets_all.bundle'),
            ('CardUI_Frame', 'skin_hero_assets_all.bundle'),
            ('Emblem_Hero', 'skin_hero_assets_all.bundle'),
            ('Skin_Overlay_TUI', 'skin_hero_assets_all.bundle'),
            ('Collections_UI_TAtlas', 'scenes_collections_assets_all.bundle'),
            ('sactx-0-4096x4096-DXT5|BC3-Common_TAtlas-5d1a6012', 'sharedassets0.assets'),
            ('sactx-0-4096x4096-DXT5|BC3-Atlas_TAtlas-bc1a06c5', 'ui_sprite_atlas_assets_all.bundle'),
            ('sactx-0-2048x2048-DXT5|BC3-Collections_UI_TAtlas-0e57ccd4', 'scenes_collections_assets_all.bundle'),
            ('sactx-0-2048x1024-DXT5|BC3-LoadingTheBazaar_Atlas-0023402e', 'scenes_loading_scenes_all.bundle'),
            ('Hud_Panel_UI', 'scenes_collections_assets_all.bundle'),
        ):
            large_ui = SimpleNamespace(m_Name=crisp_name, m_TextureFormat=25,
                                       m_Width=2048, m_Height=2048, m_IsReadable=False)
            self.assertEqual(astc.policy(large_ui, bundle_name), 'ASTC_6x6')
            med_ui = SimpleNamespace(m_Name=crisp_name, m_TextureFormat=25,
                                     m_Width=1024, m_Height=1024, m_IsReadable=False)
            self.assertEqual(astc.policy(med_ui, bundle_name), 'ASTC_6x6')
            small_ui = SimpleNamespace(m_Name=crisp_name, m_TextureFormat=25,
                                       m_Width=512, m_Height=512, m_IsReadable=False)
            self.assertEqual(astc.policy(small_ui, bundle_name), 'ASTC_4x4')

        # Low-density large UI atlases & cosmetic store previews at >=2048px use ASTC_8x8.
        for coarse_ui_name, bundle_name in (
            ('sactx-0-4096x4096-DXT5|BC3-PlayerProfile_TAtlas-c5f014a0', 'sharedassets0.assets'),
            ('sactx-1-4096x4096-DXT5|BC3-PlayerProfile_TAtlas-c5f014a0', 'sharedassets0.assets'),
            ('sactx-0-4096x4096-DXT5|BC3-EndOfRun_TAtlas-f189afbb', 'scenes_endofrun_assets_all.bundle'),
            ('sactx-0-4096x2048-Crunch-Battlepass_TAtlas-c1739540', 'ui_sprite_atlas_assets_all.bundle'),
            ('Bank_AncientHand_StoreImage_TUI', 'bank_ancienthand_assets_all.bundle'),
            ('Board_Spring_PreviewCollection_TUI', 'board_palago_assets_all.bundle'),
            ('Login_BG_Right_TUI', 'sharedassets0.assets'),
            ('Checkout_Dressing_Curtain_TUI', 'sharedassets0.assets'),
            ('Checkout_Dressing_Scroll_TUI', 'sharedassets0.assets'),
        ):
            t_ui = SimpleNamespace(m_Name=coarse_ui_name, m_TextureFormat=25,
                                   m_Width=2048, m_Height=2048, m_IsReadable=False)
            self.assertEqual(astc.policy(t_ui, bundle_name), 'ASTC_8x8')

        # Data-driven SpriteAtlas density: >=2048px pages with all sprites >=100px use ASTC_8x8, else ASTC_6x6.
        tooltip_page = SimpleNamespace(m_Name='sactx-0-2048x2048-DXT5|BC3-Tooltip_TAtlas-4897b0fe',
                                       m_TextureFormat=25, m_Width=2048, m_Height=2048, m_IsReadable=False)
        self.assertEqual(astc.policy(tooltip_page, 'ui_sprite_atlas_assets_all.bundle', min_sprite_dim=196.0), 'ASTC_8x8')
        self.assertEqual(astc.policy(tooltip_page, 'ui_sprite_atlas_assets_all.bundle', min_sprite_dim=32.0), 'ASTC_6x6')

        # Non-UI VFX flipbook atlases in projectiles_* still use ASTC_8x8.
        fx_atlas = SimpleNamespace(m_Name='FX_VortexCannon_Atlas_1_T', m_TextureFormat=25,
                                   m_Width=1024, m_Height=1024, m_IsReadable=False)
        self.assertEqual(astc.policy(fx_atlas, 'projectiles_assets_all.bundle'), 'ASTC_8x8')

        # Downsampled targets keep ASTC_6x6 on cards/normals/1024 boards, ASTC_8x8 on frame diffuse/2048 boards.
        card = SimpleNamespace(m_Name='CF_M_VAN_StarChart_D', m_TextureFormat=25,
                               m_Width=1024, m_Height=1024, m_IsReadable=False)
        self.assertEqual(astc.policy(card, 'card_vanessa_assets_all.bundle', width=512, height=512, downsample='color_card'), 'ASTC_6x6')
        frame_d = SimpleNamespace(m_Name='Card_Frame_Gold_M', m_TextureFormat=25,
                                  m_Width=2048, m_Height=2048, m_IsReadable=False)
        self.assertEqual(astc.policy(frame_d, 'cardframes_assets_all.bundle', width=1024, height=1024, downsample='color'), 'ASTC_8x8')
        board = SimpleNamespace(m_Name='Board_Palago_Main_TD', m_TextureFormat=25,
                                m_Width=4096, m_Height=4096, m_IsReadable=False)
        self.assertEqual(astc.policy(board, 'board_palago_assets_all.bundle', width=2048, height=2048, downsample='color_board'), 'ASTC_8x8')
        self.assertEqual(astc.policy(board, 'board_palago_assets_all.bundle', width=1024, height=1024, downsample='color_board'), 'ASTC_6x6')

    def test_downsample_whitelist_and_safety_guards(self):
        def make_tex(**kw):
            base = dict(
                m_Name='CF_M_VAN_StarChart_D', m_TextureFormat=25, m_Width=1024, m_Height=1024,
                m_MipCount=1, m_ColorSpace=1, m_IsReadable=False, m_ImageCount=1, m_TextureDimension=2,
                m_TextureSettings=SimpleNamespace(m_FilterMode=1),
            )
            base.update(kw)
            return SimpleNamespace(**base)

        self.assertEqual(
            astc.downsample_mode(make_tex(), 'card_vanessa_assets_all.bundle', material_slots={'_MainTex'}),
            'color_card',
        )
        self.assertEqual(
            astc.downsample_mode(make_tex(m_Name='Card_Frame_Gold_M', m_Width=2048, m_Height=2048),
                                 'cardframes_assets_all.bundle', material_slots={'_Base_Color'}),
            'color',
        )
        self.assertEqual(
            astc.downsample_mode(make_tex(m_Name='RarityFrame_Gold_TD', m_Width=2048, m_Height=2048),
                                 'encounterframes_assets_all.bundle', material_slots={'_BaseMap', '_Base_Color'}),
            'color',
        )
        self.assertEqual(
            astc.downsample_mode(make_tex(m_Name='Board_Palago_Main_TD', m_Width=4096, m_Height=4096),
                                 'board_palago_assets_all.bundle', material_slots={'_Texture'}),
            'color_board',
        )
        self.assertEqual(
            astc.downsample_mode(make_tex(m_Name='Card_Frame_Gold_M_TN', m_Width=2048, m_Height=2048, m_ColorSpace=0),
                                 'cardframes_assets_all.bundle', material_slots={'_NormalMap'}),
            'normal_dxt5nm',
        )

        # Every safety guard must reject downsampling.
        self.assertIsNone(astc.downsample_mode(make_tex(), 'card_vanessa_assets_all.bundle', is_sprite=True, material_slots={'_MainTex'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_MipCount=11), 'card_vanessa_assets_all.bundle', material_slots={'_MainTex'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_IsReadable=True), 'card_vanessa_assets_all.bundle', material_slots={'_MainTex'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_TextureSettings=SimpleNamespace(m_FilterMode=0)), 'card_vanessa_assets_all.bundle', material_slots={'_MainTex'}))
        self.assertIsNone(astc.downsample_mode(make_tex(), 'card_vanessa_assets_all.bundle', material_slots=()))
        self.assertIsNone(astc.downsample_mode(make_tex(), 'card_vanessa_assets_all.bundle', material_slots={'_MainTex', '_Noise_Texture'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_Name='GlintsMask_Random'), 'card_vanessa_assets_all.bundle', material_slots={'_MainTex'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_Width=1024, m_Height=128), 'card_vanessa_assets_all.bundle', material_slots={'_MainTex'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_Width=2048, m_Height=256), 'board_palago_assets_all.bundle', material_slots={'_BaseMap'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_ImageCount=2), 'card_vanessa_assets_all.bundle', material_slots={'_MainTex'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_TextureDimension=3), 'card_vanessa_assets_all.bundle', material_slots={'_MainTex'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_Name='Card_Frame_Gold_M', m_Width=2048, m_Height=2048),
                                               'cardframes_assets_all.bundle', material_slots={'_MainTex'}))
        self.assertIsNone(astc.downsample_mode(make_tex(m_Name='Card_Frame_Gold_M_TMRAO', m_Width=2048, m_Height=2048),
                                               'cardframes_assets_all.bundle', material_slots={'_MRAO'}))
        self.assertIsNone(astc.downsample_mode(make_tex(), 'rewards_assets_all.bundle', material_slots={'_MainTex'}))
        missing_fields = SimpleNamespace(
            m_Name='CF_M_VAN_StarChart_D', m_TextureFormat=25, m_Width=1024, m_Height=1024,
            m_MipCount=1, m_ColorSpace=1, m_IsReadable=False,
        )
        self.assertIsNone(astc.downsample_mode(missing_fields, 'card_vanessa_assets_all.bundle', material_slots={'_MainTex'}))

    def test_parse_workers(self):
        for cores, expected in ((32, 16), (4, 4), (None, 1)):
            with patch('os.cpu_count', return_value=cores):
                for raw in ('', '   ', '0', '00', '+0', '-0'):
                    self.assertEqual(unity_assets.parse_workers(raw), expected)
        self.assertEqual(unity_assets.parse_workers('6'), 6)
        for bad in ('-3', 'abc', '1.5'):
            with self.assertRaises(ValueError):
                unity_assets.parse_workers(bad)

    def test_collect_texture_metadata_scopes_by_serialized_file(self):
        class FakeFile:
            def __init__(self, name, externals):
                self.name = name
                self.externals = externals

        sf_a = FakeFile('CAB-aaa', [SimpleNamespace(path='archive:/CAB-bbb/CAB-bbb')])
        sf_b = FakeFile('CAB-bbb', [SimpleNamespace(path='archive:/CAB-other/CAB-other')])
        sf_c = object()
        sprite_obj = Mock()
        sprite_obj.type.name = 'Sprite'
        sprite_obj.assets_file = sf_a
        sprite_obj.read.return_value = SimpleNamespace(
            m_RD=SimpleNamespace(
                texture=SimpleNamespace(file_id=0, path_id=10),
                alphaTexture=SimpleNamespace(file_id=0, path_id=11),
                secondaryTextures=[SimpleNamespace(texture=SimpleNamespace(file_id=0, path_id=12))],
            )
        )
        atlas_obj = Mock()
        atlas_obj.type.name = 'SpriteAtlas'
        atlas_obj.assets_file = sf_a
        atlas_obj.read.return_value = SimpleNamespace(
            m_RenderDataMap=[
                (None, SimpleNamespace(
                    texture=SimpleNamespace(file_id=0, path_id=20),
                    alphaTexture=None,
                    secondaryTextures=[],
                    textureRect=SimpleNamespace(width=320.0, height=240.0),
                )),
                (None, SimpleNamespace(
                    texture=SimpleNamespace(file_id=0, path_id=20),
                    alphaTexture=None,
                    secondaryTextures=[],
                    textureRect=SimpleNamespace(width=400.0, height=150.0),
                )),
                (None, SimpleNamespace(
                    texture=SimpleNamespace(file_id=0, path_id=10),
                    alphaTexture=None,
                    secondaryTextures=[],
                    textureRect=SimpleNamespace(width=180.0, height=180.0),
                )),
            ]
        )
        mat_obj = Mock()
        mat_obj.type.name = 'Material'
        mat_obj.assets_file = sf_b
        mat_obj.read.return_value = SimpleNamespace(
            m_SavedProperties=SimpleNamespace(
                m_TexEnvs=[
                    ('_MainTex', SimpleNamespace(m_Texture=SimpleNamespace(file_id=0, path_id=10))),
                    # External CAB-other is outside this env and must not pollute local path_id 10.
                    ('_Noise', SimpleNamespace(m_Texture=SimpleNamespace(file_id=1, path_id=10))),
                ]
            )
        )
        mat_cross_local = Mock()
        mat_cross_local.type.name = 'Material'
        mat_cross_local.assets_file = sf_a
        mat_cross_local.read.return_value = SimpleNamespace(
            m_SavedProperties=SimpleNamespace(
                m_TexEnvs=[('_BaseMap', SimpleNamespace(m_Texture=SimpleNamespace(file_id=1, path_id=77)))]
            )
        )
        mat_unresolved = Mock()
        mat_unresolved.type.name = 'Material'
        mat_unresolved.assets_file = sf_c
        mat_unresolved.read.return_value = SimpleNamespace(
            m_SavedProperties=SimpleNamespace(
                m_TexEnvs=[('_Noise', SimpleNamespace(m_Texture=SimpleNamespace(file_id=1, path_id=99)))]
            )
        )
        env = SimpleNamespace(objects=[sprite_obj, atlas_obj, mat_obj, mat_cross_local, mat_unresolved])
        sp_keys, ext_sp, mat_slots, ext_mat, atlas_min = astc.collect_texture_metadata(env)
        self.assertEqual(sp_keys, {(sf_a, 10), (sf_a, 11), (sf_a, 12), (sf_a, 20)})
        self.assertNotIn((sf_b, 10), sp_keys)
        self.assertEqual(ext_sp, set())
        self.assertEqual(mat_slots, {(sf_b, 10): {'_MainTex'}, (sf_b, 77): {'_BaseMap'}})
        self.assertEqual(ext_mat, {99})
        self.assertEqual(atlas_min, {(sf_a, 20): 150.0, (sf_a, 10): 180.0})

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
expected_size = api['blocks'](2048, 2048, 6) * 16
assert len(out) == expected_size == 1871424
assert tex.m_TextureFormat == 50
assert tex.m_CompleteImageSize == expected_size
assert counts['ASTC_6x6'] == 1
"""], cwd=TOOLS, check=True)

    @unittest.skipUnless(ASTC_PYTHON.is_file(), 'requires the ASTC build environment')
    def test_downsample_card_board_normal_and_atomic_rollback(self):
        subprocess.run([str(ASTC_PYTHON), '-c', """
from collections import Counter
import math
import runpy
from types import SimpleNamespace
import astc_encoder as astc
api = runpy.run_path('transcode-astc.py')

def decode_astc(data, w, h, block, srgb):
    image = astc.ASTCImage(astc.ASTCType.U8, w, h)
    api['encoder'](block, srgb).decompress(data, image, astc.ASTCSwizzle())
    return image.data

# 1. Card color_card: RGB artwork where A==0 MUST NOT be zeroed (A is distortion strength).
w = h = 1024
card_px = bytes((240, 120, 40, 0)) * (w * h)
card_tex = SimpleNamespace(
    m_Name='CF_M_VAN_Test_D', m_Width=w, m_Height=h, m_MipCount=1,
    m_ColorSpace=1, m_TextureFormat=4, m_IsReadable=False, m_CompleteImageSize=0,
    m_ImageCount=1, m_TextureDimension=2, m_TextureSettings=SimpleNamespace(m_FilterMode=1),
)
counts = Counter()
out = api['convert'](card_tex, card_px, 'card_vanessa_assets_all.bundle', counts, material_slots={'_MainTex'})
assert (card_tex.m_Width, card_tex.m_Height, card_tex.m_TextureFormat) == (512, 512, 50)
assert counts['ASTC_6x6'] == 1 and counts['downsampled'] == 1
dec = decode_astc(out, 512, 512, 6, 1)
assert abs(dec[0] - 240) <= 6 and abs(dec[1] - 120) <= 6 and abs(dec[2] - 40) <= 6 and dec[3] <= 2, dec[:4]

# 2. Cutout board texture (black under A==0): premultiply avoids dark edge halo & bleeds RGB into adjacent A==0.
bw = bh = 256
raw_board = bytearray(bw * bh * 4)
for y in range(bh):
    for x in range(bw):
        off = (y * bw + x) * 4
        if x < bw // 2:
            raw_board[off:off + 4] = bytes((255, 255, 255, 255))
        else:
            raw_board[off:off + 4] = bytes((0, 0, 0, 0))
ds_board, ow, oh = api['_downsample_rgba'](bytes(raw_board), bw, bh, 'color_board')
assert (ow, oh) == (128, 128)
# Pixel just inside opaque side (x=63) keeps pure white RGB=255 even across Lanczos soft alpha edge.
inside = ds_board[(64 * ow + 63) * 4:(64 * ow + 63) * 4 + 4]
assert inside[:3] == b'\\xff\\xff\\xff' and inside[3] >= 220, inside
# First fully transparent pixel next to the edge keeps alpha=0 and receives white foreground RGB bleed.
outside = next(
    ds_board[(64 * ow + x) * 4:(64 * ow + x) * 4 + 4]
    for x in range(64, 70)
    if ds_board[(64 * ow + x) * 4 + 3] == 0
)
assert outside[3] == 0 and outside[0] >= 240, outside

# 2b. Artist-dilated straight-alpha board texture (white RGB under A==0, like Board_Spring_Foliage_TD):
# must preserve colored transparent RGB instead of letting Pillow RGBA premultiply zero it to black.
raw_dilated = bytearray(bw * bh * 4)
for y in range(bh):
    for x in range(bw):
        off = (y * bw + x) * 4
        if x < bw // 2:
            raw_dilated[off:off + 4] = bytes((240, 240, 240, 255))
        else:
            raw_dilated[off:off + 4] = bytes((255, 255, 255, 0))
ds_dilated, dow, doh = api['_downsample_rgba'](bytes(raw_dilated), bw, bh, 'color_board')
assert (dow, doh) == (128, 128)
far_transparent = ds_dilated[(64 * dow + 100) * 4:(64 * dow + 100) * 4 + 4]
edge_transparent = ds_dilated[(64 * dow + 65) * 4:(64 * dow + 65) * 4 + 4]
assert far_transparent[:3] == b'\\xff\\xff\\xff' and far_transparent[3] == 0, far_transparent
assert edge_transparent[0] >= 240 and edge_transparent[1] >= 240 and edge_transparent[2] >= 240 and edge_transparent[3] == 0, edge_transparent

# 2c. 2D stratified grid catches interior faults on 2048x2048 even when x==0 (and x==1024) differ.
g2k = 2048
row_bad_norm = bytearray(bytes((128, 128, 255, 255)) * g2k)
row_bad_norm[0:4] = bytes((255, 128, 128, 128))
img_bad_norm = bytes(row_bad_norm) * g2k
assert api['_is_dxt5nm_rgba'](img_bad_norm, g2k, g2k) is False
row_cutout = bytearray(bytes((0, 0, 0, 0)) * g2k)
row_cutout[0:4] = bytes((255, 255, 255, 0))
row_cutout[1024 * 4:1024 * 4 + 4] = bytes((255, 255, 255, 0))
img_cutout = bytes(row_cutout) * g2k
assert api['_is_black_cutout_alpha'](img_cutout, g2k, g2k) is True

# 3. DXT5nm normal map: linear tangent-space average, opposing-normal cancellation & full-res fallback.
nw = nh = 512
n_ok = bytes((255, 192, 192, 128)) * (nw * nh)
ds_n = api['_downsample_rgba'](n_ok, nw, nh, 'normal_dxt5nm')
assert ds_n is not None
n_bytes, now, noh = ds_n
assert (now, noh) == (256, 256)
assert n_bytes[0] == 255 and abs(n_bytes[1] - 192) <= 2 and n_bytes[1] == n_bytes[2] and abs(n_bytes[3] - 128) <= 2, n_bytes[:4]

# Opposing tangent-plane normals (+1, 0, 0) and (-1, 0, 0) must cancel to neutral (255, 128, 128, 128).
opp_row = (bytes((255, 128, 128, 255)) + bytes((255, 128, 128, 0))) * 2
opp_rgba = opp_row * 4
opp_ds = api['_downsample_rgba'](opp_rgba, 4, 4, 'normal_dxt5nm')
assert opp_ds is not None and opp_ds[0][:4] == bytes((255, 128, 128, 128)), opp_ds[0][:4]

# Non-DXT5nm (R=128) in convert() declines downsampling and falls back cleanly to full-res ASTC_6x6.
bad_n_tex = SimpleNamespace(
    m_Name='Card_Frame_RGB_TN', m_Width=2048, m_Height=2048, m_MipCount=1,
    m_ColorSpace=0, m_TextureFormat=4, m_IsReadable=False, m_CompleteImageSize=0,
    m_ImageCount=1, m_TextureDimension=2, m_TextureSettings=SimpleNamespace(m_FilterMode=1),
)
counts_fb = Counter()
fb_out = api['convert'](
    bad_n_tex, bytes((128, 128, 255, 255)) * (2048 * 2048),
    'cardframes_assets_all.bundle', counts_fb, material_slots={'_NormalMap'},
)
assert (bad_n_tex.m_Width, bad_n_tex.m_Height, bad_n_tex.m_TextureFormat) == (2048, 2048, 50)
assert len(fb_out) == api['expected_astc_size'](2048, 2048, 1, 6)
assert counts_fb['downsampled'] == 0 and counts_fb['ASTC_6x6'] == 1

# 4. Atomic rollback: truncated payload AND short-encoded ASTC leave every Texture2D field untouched.
fail_tex = SimpleNamespace(
    m_Name='Card_Frame_Gold_M', m_Width=2048, m_Height=2048, m_MipCount=1,
    m_ColorSpace=1, m_TextureFormat=25, m_IsReadable=False, m_CompleteImageSize=999,
    m_ImageCount=1, m_TextureDimension=2, m_TextureSettings=SimpleNamespace(m_FilterMode=1),
)
counts2 = Counter()
orig_payload = b'truncated'
ret = api['convert'](fail_tex, orig_payload, 'cardframes_assets_all.bundle', counts2, material_slots={'_Base_Color'})
assert ret is orig_payload
assert (fail_tex.m_Width, fail_tex.m_Height, fail_tex.m_TextureFormat, fail_tex.m_CompleteImageSize) == (2048, 2048, 25, 999)
assert counts2['failed'] == 1 and counts2['downsampled'] == 0

short_tex = SimpleNamespace(
    m_Name='CF_M_VAN_Short_D', m_Width=1024, m_Height=1024, m_MipCount=1,
    m_ColorSpace=1, m_TextureFormat=4, m_IsReadable=False, m_CompleteImageSize=1024 * 1024 * 4,
    m_ImageCount=1, m_TextureDimension=2, m_TextureSettings=SimpleNamespace(m_FilterMode=1),
)
class ShortEncoder:
    def compress(self, *_a, **_kw):
        return b'short'
orig_enc = api['encoder']
api['convert'].__globals__['encoder'] = lambda *_a, **_kw: ShortEncoder()
try:
    counts3 = Counter()
    short_raw = bytes((200, 100, 50, 255)) * (1024 * 1024)
    ret3 = api['convert'](short_tex, short_raw, 'card_vanessa_assets_all.bundle', counts3, material_slots={'_MainTex'})
    assert ret3 is short_raw
    assert (short_tex.m_Width, short_tex.m_Height, short_tex.m_TextureFormat, short_tex.m_CompleteImageSize) == (1024, 1024, 4, 1024 * 1024 * 4)
    assert counts3['failed'] == 1 and counts3['downsampled'] == 0
finally:
    api['convert'].__globals__['encoder'] = orig_enc

# 5. Inline vs .resS stream downsampling both update dimensions, format, CompleteImageSize and packed stream length.
import tempfile
from pathlib import Path
from unittest.mock import Mock
class FakeFile:
    def __init__(self, name, externals):
        self.name = name
        self.externals = externals
sf = FakeFile('CAB-test', [])
raw_1k = bytes((180, 90, 45, 255)) * (1024 * 1024)
expected_512_len = api['expected_astc_size'](512, 512, 1, 6)

inline_tex = SimpleNamespace(
    m_Name='CF_M_VAN_Inline_D', m_Width=1024, m_Height=1024, m_MipCount=1,
    m_ColorSpace=1, m_TextureFormat=4, m_IsReadable=False, m_CompleteImageSize=len(raw_1k),
    m_ImageCount=1, m_TextureDimension=2, m_TextureSettings=SimpleNamespace(m_FilterMode=1),
    m_StreamData=SimpleNamespace(path='', offset=0, size=0),
    image_data=raw_1k,
    object_reader=SimpleNamespace(assets_file=sf, path_id=101, type=SimpleNamespace(value=28)),
    save=Mock(),
)
stream_tex = SimpleNamespace(
    m_Name='CF_M_VAN_Stream_D', m_Width=1024, m_Height=1024, m_MipCount=1,
    m_ColorSpace=1, m_TextureFormat=4, m_IsReadable=False, m_CompleteImageSize=len(raw_1k),
    m_ImageCount=1, m_TextureDimension=2, m_TextureSettings=SimpleNamespace(m_FilterMode=1),
    m_StreamData=SimpleNamespace(path='archive:/CAB-test/CAB-test.resS', offset=0, size=len(raw_1k)),
    image_data=b'',
    object_reader=SimpleNamespace(assets_file=sf, path_id=102, type=SimpleNamespace(value=28)),
    save=Mock(),
)
mat_obj = Mock()
mat_obj.type.name = 'Material'
mat_obj.assets_file = sf
mat_obj.read.return_value = SimpleNamespace(
    m_SavedProperties=SimpleNamespace(m_TexEnvs=[
        ('_MainTex', SimpleNamespace(m_Texture=SimpleNamespace(file_id=0, path_id=101))),
        ('_MainTex', SimpleNamespace(m_Texture=SimpleNamespace(file_id=0, path_id=102))),
    ])
)
tex_obj1 = Mock(assets_file=sf)
tex_obj1.type = SimpleNamespace(name='Texture2D', value=28)
tex_obj1.read.return_value = inline_tex
tex_obj2 = Mock(assets_file=sf)
tex_obj2.type = SimpleNamespace(name='Texture2D', value=28)
tex_obj2.read.return_value = stream_tex
stream_reader = SimpleNamespace(bytes=raw_1k, flags=0)
fake_env = SimpleNamespace(objects=[mat_obj, tex_obj1, tex_obj2], file=SimpleNamespace(files={'CAB-test.resS': stream_reader}))
counts4 = Counter()
with tempfile.TemporaryDirectory() as tmp:
    api['repack'](Path(tmp) / 'card_vanessa_assets_all.bundle', fake_env, Path(tmp), counts4)
assert (inline_tex.m_Width, inline_tex.m_Height, inline_tex.m_TextureFormat, inline_tex.m_CompleteImageSize) == (512, 512, 50, expected_512_len)
assert len(inline_tex.image_data) == expected_512_len
assert (stream_tex.m_Width, stream_tex.m_Height, stream_tex.m_TextureFormat, stream_tex.m_CompleteImageSize) == (512, 512, 50, expected_512_len)
assert stream_tex.m_StreamData.offset == 0 and stream_tex.m_StreamData.size == expected_512_len
assert len(fake_env.file.files['CAB-test.resS'].bytes) == ((expected_512_len + 15) & ~15)
assert counts4['downsampled'] == 2 and counts4['ASTC_6x6'] == 2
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
                self.assertEqual(run.call_count, 1)
                self.assertIn('--no-astc', run.call_args.args[0])
                run.reset_mock()
                stage.optimize_data(data, True, False, None)
                self.assertEqual(run.call_count, 2)
                self.assertIn('--keep-trailers', run.call_args_list[0].args[0])
                self.assertTrue(run.call_args_list[1].args[0][1].endswith('dedup_sharedassets.py'))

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

    def test_ipa_preserves_framework_and_dangling_links(self):
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / 'Test.app'
            frameworks = app / 'Frameworks'
            real = frameworks / 'Real.framework'
            real.mkdir(parents=True)
            (real / 'Foo').write_bytes(b'binary')
            (frameworks / 'Foo.framework').symlink_to('Real.framework')
            (real / 'Current').symlink_to('Foo')
            (real / 'Missing').symlink_to('absent')
            archive = app.with_suffix('.ipa')
            ipa.package(app, archive)
            with zipfile.ZipFile(archive) as z:
                prefix = 'Payload/Test.app/Frameworks/'
                for name, target in [('Foo.framework', b'Real.framework'),
                                     ('Real.framework/Current', b'Foo'),
                                     ('Real.framework/Missing', b'absent')]:
                    info = z.getinfo(prefix + name)
                    self.assertTrue(stat.S_ISLNK(info.external_attr >> 16))
                    self.assertEqual(z.read(info), target)
                self.assertNotIn(prefix + 'Foo.framework/Foo', z.namelist())
                self.assertEqual(z.read(prefix + 'Real.framework/Foo'), b'binary')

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

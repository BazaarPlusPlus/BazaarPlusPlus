import importlib.util
from pathlib import Path
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

TOOLS = Path(__file__).resolve().parents[1] / 'tools'
ASTC_PYTHON = Path.home() / '.cache/bpp-ios/astc-venv/bin/python'


def load(name):
    spec = importlib.util.spec_from_file_location(name, TOOLS / (name + '.py'))
    module = importlib.util.module_from_spec(spec)
    with patch.object(sys, 'path', [str(TOOLS), *sys.path]):
        spec.loader.exec_module(module)
    return module


dedup = load('dedup_sharedassets')


def _make_tex_tree(
    name='sactx-0-4096x4096-Common',
    width=64,
    height=64,
    fmt=50,
    mips=1,
    readable=False,
    color_space=1,
    lightmap=0,
    filter_mode=1,
    aniso=1,
    mip_bias=0.0,
    wrap=(1, 1, 1),
    ignore_mip_limit=False,
    mip_limit_group='',
    is_preprocessed=False,
    alpha_optional=False,
    platform_blob=b'',
    complete_size=64,
    image_data=b'\x01' * 64,
    stream=None,
):
    return {
        'm_Name': name,
        'm_Width': width,
        'm_Height': height,
        'm_CompleteImageSize': complete_size,
        'm_MipsStripped': 0,
        'm_TextureFormat': fmt,
        'm_MipCount': mips,
        'm_IsReadable': readable,
        'm_IsPreProcessed': is_preprocessed,
        'm_IgnoreMipmapLimit': ignore_mip_limit,
        'm_MipmapLimitGroupName': mip_limit_group,
        'm_StreamingMipmaps': False,
        'm_StreamingMipmapsPriority': 0,
        'm_ImageCount': 1,
        'm_TextureDimension': 2,
        'm_TextureSettings': {
            'm_FilterMode': filter_mode,
            'm_Aniso': aniso,
            'm_MipBias': mip_bias,
            'm_WrapU': wrap[0],
            'm_WrapV': wrap[1],
            'm_WrapW': wrap[2],
        },
        'm_LightmapFormat': lightmap,
        'm_ColorSpace': color_space,
        'm_PlatformBlob': platform_blob,
        'm_IsAlphaChannelOptional': alpha_optional,
        'image data': image_data,
        'm_StreamData': stream if stream is not None else {'offset': 0, 'size': 0, 'path': ''},
    }


def _fake_obj(path_id, type_name, *, tree=None, tree_error=None, sf=None):
    obj = Mock()
    obj.path_id = path_id
    obj.type = SimpleNamespace(name=type_name)
    obj.assets_file = sf
    if tree_error is not None:
        obj.read_typetree.side_effect = tree_error
    else:
        obj.read_typetree.return_value = tree if tree is not None else {}
    return obj


class DedupSharedAssetsTests(unittest.TestCase):
    def test_texture_signature_covers_full_typetree_metadata(self):
        sf = SimpleNamespace(parent=None)
        base = _make_tex_tree()
        sig_base = dedup._texture_signature(_fake_obj(1, 'Texture2D', tree=base, sf=sf))
        self.assertIsNotNone(sig_base)
        # Different m_StreamData path/offset with identical bytes still matches.
        streamed = _make_tex_tree(
            image_data=b'',
            stream={'path': 'archive:/CAB/CAB.resS', 'offset': 16, 'size': 64},
        )
        sf_stream = SimpleNamespace(
            parent=SimpleNamespace(files={'CAB.resS': SimpleNamespace(bytes=b'\x00' * 16 + b'\x01' * 64)})
        )
        self.assertEqual(
            sig_base,
            dedup._texture_signature(_fake_obj(2, 'Texture2D', tree=streamed, sf=sf_stream)),
        )
        for kwargs in (
            dict(name='Other'),
            dict(width=32),
            dict(fmt=51),
            dict(mips=2),
            dict(readable=True),
            dict(color_space=0),
            dict(filter_mode=2),
            dict(aniso=4),
            dict(mip_bias=0.5),
            dict(wrap=(0, 1, 1)),
            dict(ignore_mip_limit=True),
            dict(mip_limit_group='UIQuality'),
            dict(is_preprocessed=True),
            dict(alpha_optional=True),
            dict(platform_blob=b'\xaa'),
            dict(complete_size=128),
            dict(image_data=b'\x02' * 64),
        ):
            other = _make_tex_tree(**kwargs)
            self.assertNotEqual(
                sig_base,
                dedup._texture_signature(_fake_obj(3, 'Texture2D', tree=other, sf=sf)),
                f'difference in {kwargs} must change signature',
            )
        empty = _make_tex_tree(image_data=b'')
        self.assertIsNone(dedup._texture_signature(_fake_obj(4, 'Texture2D', tree=empty, sf=sf)))
        bad_stream = _make_tex_tree(
            image_data=b'',
            stream={'path': 'archive:/CAB/CAB.resS', 'offset': 0, 'size': 128},
        )
        sf_short = SimpleNamespace(parent=SimpleNamespace(files={'CAB.resS': SimpleNamespace(bytes=b'x' * 64)}))
        self.assertIsNone(dedup._texture_signature(_fake_obj(5, 'Texture2D', tree=bad_stream, sf=sf_short)))

    def test_discover_unity_files_and_fail_closed(self):
        with tempfile.TemporaryDirectory() as tmp:
            data = Path(tmp)
            (data / 'Resources').mkdir()
            (data / 'Raw/aa/StandaloneOSX/nested').mkdir(parents=True)
            (data / 'Raw/other').mkdir(parents=True)
            (data / 'Managed').mkdir()
            (data / 'sharedassets0.assets').write_bytes(b'x')
            (data / 'level0').write_bytes(b'x')
            (data / 'level0.resS').write_bytes(b'x')
            (data / 'globalgamemanagers').write_bytes(b'x')
            (data / 'Resources/unity_builtin_extra').write_bytes(b'x')
            (data / 'Raw/aa/StandaloneOSX/ui.bundle').write_bytes(b'x')
            (data / 'Raw/aa/StandaloneOSX/trailers_assets_all.bundle').write_bytes(b'x')
            (data / 'Raw/aa/StandaloneOSX/nested/sub.bundle').write_bytes(b'x')
            (data / 'Raw/other/magic_pack.dat').write_bytes(b'UnityFS\x00payload')
            (data / 'Managed/Assembly.dll').write_bytes(b'MZ')

            found = {p.relative_to(data).as_posix(): is_cand for p, is_cand in dedup.discover_unity_files(data)}
            self.assertEqual(found, {
                'Resources/unity_builtin_extra': False,
                'Raw/aa/StandaloneOSX/nested/sub.bundle': True,
                'Raw/aa/StandaloneOSX/trailers_assets_all.bundle': False,
                'Raw/aa/StandaloneOSX/ui.bundle': True,
                'Raw/other/magic_pack.dat': True,
                'globalgamemanagers': False,
                'level0': False,
                'sharedassets0.assets': False,
            })

            # Unreadable expected Unity file must fail closed (abort dedup with zero rewrites).
            with (
                patch.object(dedup, 'index_sharedassets0_textures', return_value={'sig': 23}),
                patch.object(
                    dedup,
                    '_scan_file',
                    side_effect=lambda task: (
                        task[0],
                        set(),
                        ({'cab-ui': {-10: 23}} if task[0].name == 'ui.bundle' else {}),
                        task[0].name == 'sub.bundle',
                    ),
                ),
                patch.object(dedup, 'rewrite_dedup_bundle') as rewrite,
            ):
                self.assertEqual(dedup.dedup_sharedassets(data, workers=1), (0, 0, []))
                rewrite.assert_not_called()

    def test_scan_file_local_safety_gates_and_version_floor(self):
        sf_empty = SimpleNamespace(parent=None)
        tex = _make_tex_tree()
        sig = dedup._texture_signature(_fake_obj(23, 'Texture2D', tree=tex, sf=sf_empty))
        s0_index = {sig: 23}

        def run_scan(objects, version=22):
            sf = SimpleNamespace(
                name='CAB-ui',
                header=SimpleNamespace(version=version),
                externals=[],
                objects={o.path_id: o for o in objects},
                parent=None,
            )
            for o in objects:
                o.assets_file = sf
            fake_unity = SimpleNamespace(load=lambda _: SimpleNamespace(assets=[sf]))
            with patch.object(dedup, 'unity_py', return_value=fake_unity):
                return dedup._scan_file((Path('ui.bundle'), True, s0_index))

        # 1. Passes when only SpriteAtlas + AssetBundle m_PreloadTable reference it (not in m_Container).
        _, _, cands, bad = run_scan([
            _fake_obj(-10, 'Texture2D', tree=tex),
            _fake_obj(100, 'SpriteAtlas', tree={'m_RenderDataMap': [(0, {'texture': {'m_FileID': 0, 'm_PathID': -10}})]}),
            _fake_obj(1, 'AssetBundle', tree={
                'm_PreloadTable': [{'m_FileID': 0, 'm_PathID': -10}],
                'm_Container': [('atlas', {'preloadIndex': 0, 'preloadSize': 1, 'asset': {'m_FileID': 0, 'm_PathID': 100}})],
                'm_MainAsset': {'preloadIndex': 0, 'preloadSize': 0, 'asset': {'m_FileID': 0, 'm_PathID': 0}},
            }),
        ])
        self.assertFalse(bad)
        self.assertEqual(cands, {'cab-ui': {-10: 23}})

        # 2. Rejected on SerializedFile version < 6 (v5 FileIdentifier omits temp_empty).
        _, _, cands_v5, bad_v5 = run_scan([
            _fake_obj(-10, 'Texture2D', tree=tex),
            _fake_obj(100, 'SpriteAtlas', tree={'m_RenderDataMap': [(0, {'texture': {'m_FileID': 0, 'm_PathID': -10}})]}),
        ], version=5)
        self.assertFalse(bad_v5)
        self.assertEqual(cands_v5, {})

        # 3. Rejected when Texture2D is in AssetBundle m_Container or m_MainAsset.
        for ab_tree in (
            {'m_Container': [('tex', {'preloadIndex': 0, 'preloadSize': 1, 'asset': {'m_FileID': 0, 'm_PathID': -10}})]},
            {'m_Container': [], 'm_MainAsset': {'preloadIndex': 0, 'preloadSize': 1, 'asset': {'m_FileID': 0, 'm_PathID': -10}}},
        ):
            _, _, cands, _ = run_scan([
                _fake_obj(-10, 'Texture2D', tree=tex),
                _fake_obj(100, 'SpriteAtlas', tree={'m_RenderDataMap': [(0, {'texture': {'m_FileID': 0, 'm_PathID': -10}})]}),
                _fake_obj(1, 'AssetBundle', tree=ab_tree),
            ])
            self.assertEqual(cands, {})

        # 4. Rejected when a MonoBehaviour (e.g. TMP_FontAsset) also references it.
        _, _, cands, _ = run_scan([
            _fake_obj(-10, 'Texture2D', tree=tex),
            _fake_obj(100, 'SpriteAtlas', tree={'m_RenderDataMap': [(0, {'texture': {'m_FileID': 0, 'm_PathID': -10}})]}),
            _fake_obj(200, 'MonoBehaviour', tree={'m_AtlasTextures': [{'m_FileID': 0, 'm_PathID': -10}]}),
        ])
        self.assertEqual(cands, {})

        # 5. Rejected conservatively if any object has an unreadable typetree.
        _, _, cands, _ = run_scan([
            _fake_obj(-10, 'Texture2D', tree=tex),
            _fake_obj(100, 'SpriteAtlas', tree={'m_RenderDataMap': [(0, {'texture': {'m_FileID': 0, 'm_PathID': -10}})]}),
            _fake_obj(300, 'UnknownType', tree_error=RuntimeError('no typetree')),
        ])
        self.assertEqual(cands, {})

        # 6. Rejected if no SpriteAtlas references it.
        _, _, cands, _ = run_scan([
            _fake_obj(-10, 'Texture2D', tree=tex),
            _fake_obj(1, 'AssetBundle', tree={'m_PreloadTable': [{'m_FileID': 0, 'm_PathID': -10}], 'm_Container': []}),
        ])
        self.assertEqual(cands, {})

        # 7. Empty env.assets flags file unreadable (fail closed).
        fake_empty = SimpleNamespace(load=lambda _: SimpleNamespace(assets=[]))
        with patch.object(dedup, 'unity_py', return_value=fake_empty):
            _, _, _, unreadable = dedup._scan_file((Path('corrupt.bundle'), False, {}))
        self.assertTrue(unreadable)

    def test_find_external_blocked(self):
        cand_by_cab = {'cab-ui': {-10: 23, -20: 24}}
        ext_list = [SimpleNamespace(path='archive:/CAB-ui/CAB-ui')]
        sf_ref = SimpleNamespace(
            externals=ext_list,
            objects={
                1: _fake_obj(1, 'PreloadData', tree={'m_Assets': [
                    {'m_FileID': 1, 'm_PathID': 100},
                    {'m_FileID': 1, 'm_PathID': -10},
                ]}),
            },
        )
        fake_unity = SimpleNamespace(load=lambda _: SimpleNamespace(assets=[sf_ref]))
        with patch.object(dedup, 'unity_py', return_value=fake_unity):
            self.assertEqual(
                dedup._find_external_blocked([Path('scene.bundle')], cand_by_cab),
                {('cab-ui', -10)},
            )

        sf_bad = SimpleNamespace(
            externals=ext_list,
            objects={1: _fake_obj(1, 'Unknown', tree_error=ValueError('boom'))},
        )
        fake_unity_bad = SimpleNamespace(load=lambda _: SimpleNamespace(assets=[sf_bad]))
        with patch.object(dedup, 'unity_py', return_value=fake_unity_bad):
            self.assertEqual(
                dedup._find_external_blocked([Path('scene.bundle')], cand_by_cab),
                {('cab-ui', -10), ('cab-ui', -20)},
            )

        fake_unity_empty = SimpleNamespace(load=lambda _: SimpleNamespace(assets=[]))
        with patch.object(dedup, 'unity_py', return_value=fake_unity_empty):
            self.assertEqual(
                dedup._find_external_blocked([Path('scene.bundle')], cand_by_cab),
                {('cab-ui', -10), ('cab-ui', -20)},
            )

    def test_rewrite_and_strict_verification_with_unitypy(self):
        python = str(ASTC_PYTHON) if ASTC_PYTHON.is_file() else sys.executable
        probe = 'import importlib.util, sys; sys.exit(importlib.util.find_spec("UnityPy") is None)'
        if subprocess.run([python, '-c', probe]).returncode:
            self.skipTest('requires UnityPy')
        subprocess.run([python, Path(__file__).with_name('unityfs_roundtrip.py')], check=True)
        subprocess.run([python, '-c', """
from types import SimpleNamespace
from unittest.mock import Mock, patch
from UnityPy.files.SerializedFile import FileIdentifier
from UnityPy.streams import EndianBinaryReader, EndianBinaryWriter
import dedup_sharedassets as mod

# 1. FileIdentifier binary roundtrip + v5 missing temp_empty guard.
for endian in ('<', '>'):
    header = SimpleNamespace(version=22, endian=endian)
    ext = mod._make_sharedassets_external(header)
    assert (ext.temp_empty, ext.guid, ext.type, ext.path) == ('', b'\\x00' * 16, 0, 'sharedassets0.assets')
    writer = EndianBinaryWriter(endian=endian)
    ext.write(header, writer)
    reread = FileIdentifier(header, EndianBinaryReader(writer.bytes, endian=endian))
    assert (reread.temp_empty, reread.guid, reread.type, reread.path) == ('', b'\\x00' * 16, 0, 'sharedassets0.assets')

    sf = SimpleNamespace(header=header, externals=[], mark_changed=Mock())
    fid1 = mod._ensure_sharedassets_external(sf)
    assert fid1 == 1 and sf.mark_changed.call_count == 1
    fid2 = mod._ensure_sharedassets_external(sf)
    assert fid2 == 1 and len(sf.externals) == 1 and sf.mark_changed.call_count == 1

v5_ext = SimpleNamespace(path='sharedassets0.assets', type=0, guid=b'\\x00' * 16)
assert mod._is_canonical_sharedassets_external(v5_ext)

"""], cwd=TOOLS, check=True)


if __name__ == '__main__':
    unittest.main()

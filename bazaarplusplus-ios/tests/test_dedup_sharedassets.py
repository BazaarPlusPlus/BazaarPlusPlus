import importlib.util
from pathlib import Path
import subprocess
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

TOOLS = Path(__file__).resolve().parents[1] / 'tools'
ASTC_PYTHON = Path.home() / '.cache/bpp-ios/astc-venv/bin/python'


def load(name):
    spec = importlib.util.spec_from_file_location(name, TOOLS / (name + '.py'))
    module = importlib.util.module_from_spec(spec)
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
    def test_parse_workers(self):
        with patch.object(dedup.os, 'cpu_count', return_value=8):
            self.assertEqual(dedup.parse_workers(''), 8)
            self.assertEqual(dedup.parse_workers('0'), 8)
            self.assertEqual(dedup.parse_workers('00'), 8)
            self.assertEqual(dedup.parse_workers('+0'), 8)
            self.assertEqual(dedup.parse_workers('-0'), 8)
            self.assertEqual(dedup.parse_workers('4'), 4)
        for bad in ('-1', 'abc', '1.5'):
            with self.assertRaises(ValueError):
                dedup.parse_workers(bad)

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

    @unittest.skipUnless(ASTC_PYTHON.is_file(), 'requires the ASTC build environment')
    def test_rewrite_and_strict_verification_with_unitypy(self):
        subprocess.run([str(ASTC_PYTHON), '-c', """
import hashlib
import tempfile
from pathlib import Path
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

# 2. Shared stream across TWO SerializedFiles (cab-main modified + cab-sibling untouched):
#    repack shifts sibling texture cleanly and verification catches BOTH preload-slot swaps
#    AND 1-byte corruption in the unmodified sibling CAB's texture!
mesh_bytes = b'M' * 20
rm_tex_bytes = b'R' * 48
kept_tex_bytes = b'K' * 36
sibling_tex_bytes = b'S' * 24
# Layout: [0..20)+12 -> [32..80) -> [80..116)+12 -> [128..152)+8 -> total 160
orig_stream = (
    mesh_bytes + b'\\x00' * 12
    + rm_tex_bytes
    + kept_tex_bytes + b'\\x00' * 12
    + sibling_tex_bytes + b'\\x00' * 8
)

bundle_files = {'CAB-shared.resS': EndianBinaryReader(orig_stream)}
bundle_files['CAB-shared.resS'].flags = 0
bundle_file = SimpleNamespace(files=bundle_files)

sf_main = SimpleNamespace(
    name='CAB-main', header=SimpleNamespace(version=22, endian='<'),
    externals=[], objects={}, parent=bundle_file, mark_changed=Mock(),
)
sf_sibling = SimpleNamespace(
    name='CAB-sibling', header=SimpleNamespace(version=22, endian='<'),
    externals=[], objects={}, parent=bundle_file, mark_changed=Mock(),
)

def mk_stream_asset(sf_owner, pid, kind, name, off, size):
    a = SimpleNamespace(
        m_Name=name, m_Width=8, m_Height=8, m_TextureFormat=50, m_MipCount=1,
        m_StreamData=SimpleNamespace(path='archive:/CAB-shared/CAB-shared.resS', offset=off, size=size),
        save=Mock(),
    )
    o = SimpleNamespace(
        path_id=pid, type=SimpleNamespace(name=kind), assets_file=sf_owner,
        read=lambda a=a: a, read_typetree=lambda: {}, save_typetree=Mock(),
    )
    a.object_reader = o
    return o, a

mesh_obj, mesh_asset = mk_stream_asset(sf_main, 10, 'Mesh', 'BoardMesh', 0, len(mesh_bytes))
rm_obj, rm_asset = mk_stream_asset(sf_main, -99, 'Texture2D', 'Common_TAtlas', 32, len(rm_tex_bytes))
kept_obj, kept_asset = mk_stream_asset(sf_main, 20, 'Texture2D', 'Unique_TAtlas', 80, len(kept_tex_bytes))
sib_obj, sib_asset = mk_stream_asset(sf_sibling, 30, 'Texture2D', 'Sibling_Tex', 128, len(sibling_tex_bytes))

atlas_tree = {
    'm_Name': 'Common_TAtlas',
    'm_RenderDataMap': [
        (1, {'texture': {'m_FileID': 0, 'm_PathID': -99}}),
        (2, {'texture': {'m_FileID': 0, 'm_PathID': 20}}),
    ],
}
ab_tree = {
    'm_PreloadTable': [
        {'m_FileID': 0, 'm_PathID': -99},
        {'m_FileID': 0, 'm_PathID': 20},
    ],
    'm_Container': [
        ('Common', {'preloadIndex': 0, 'preloadSize': 2, 'asset': {'m_FileID': 0, 'm_PathID': 100}}),
    ],
    'm_MainAsset': {'preloadIndex': 0, 'preloadSize': 0, 'asset': {'m_FileID': 0, 'm_PathID': 0}},
}

def mk_tree_obj(sf_owner, pid, kind, tree):
    state = {'tree': tree}
    return SimpleNamespace(
        path_id=pid, type=SimpleNamespace(name=kind), assets_file=sf_owner,
        read_typetree=lambda: state['tree'],
        save_typetree=lambda nt: state.__setitem__('tree', nt),
    )

atlas_obj = mk_tree_obj(sf_main, 100, 'SpriteAtlas', atlas_tree)
ab_obj = mk_tree_obj(sf_main, 1, 'AssetBundle', ab_tree)
sf_main.objects = {o.path_id: o for o in (mesh_obj, rm_obj, kept_obj, atlas_obj, ab_obj)}
sf_sibling.objects = {sib_obj.path_id: sib_obj}
bundle_file.save = lambda packer='lz4': b'SYNTHETIC_LZ4'
fake_env = SimpleNamespace(
    assets=[sf_main, sf_sibling],
    objects=list(sf_main.objects.values()) + list(sf_sibling.objects.values()),
    file=bundle_file,
)

with tempfile.TemporaryDirectory() as tmp:
    out_file = Path(tmp) / 'ui.bundle'
    out_file.write_bytes(b'old')
    fake_unity = SimpleNamespace(load=lambda src: fake_env)
    with patch.object(mod, 'unity_py', return_value=fake_unity):
        removed, saved = mod.rewrite_dedup_bundle(out_file, {'cab-main': {-99: 23}})
    assert removed == 1 and saved == len(rm_tex_bytes)
    assert mesh_asset.m_StreamData.offset == 0
    assert kept_asset.m_StreamData.offset == 32
    assert sib_asset.m_StreamData.offset == 80 and sf_sibling.mark_changed.call_count == 1
    repacked = bundle_file.files['CAB-shared.resS'].bytes
    assert repacked[80:104] == sibling_tex_bytes and len(repacked) == 112

    expected_cab = {
        'cab-main': {
            'version': 22,
            's0_file_id': 1,
            'removed_pids': {-99},
            's0_pids': {23},
            'expected_ext_counts': {23: 2},
            'ab_snapshots': {1: mod._assetbundle_snapshot(ab_obj.read_typetree())},
        }
    }
    expected_streamed = {
        ('cab-main', 10): ('Mesh', 'CAB-shared.resS', len(mesh_bytes), hashlib.sha256(mesh_bytes).digest()),
        ('cab-main', 20): ('Texture2D', 'CAB-shared.resS', len(kept_tex_bytes), hashlib.sha256(kept_tex_bytes).digest()),
        ('cab-sibling', 30): ('Texture2D', 'CAB-shared.resS', len(sibling_tex_bytes), hashlib.sha256(sibling_tex_bytes).digest()),
    }

    # Counterexample A: swapping m_PreloadTable slots must fail verification!
    ab_tree['m_PreloadTable'][0], ab_tree['m_PreloadTable'][1] = ab_tree['m_PreloadTable'][1], ab_tree['m_PreloadTable'][0]
    with patch.object(mod, 'unity_py', return_value=fake_unity):
        try:
            mod._verify_deduped_bundle(b'SYNTHETIC_LZ4', expected_cab, expected_streamed)
        except ValueError as err:
            assert 'preload/container changed' in str(err), err
        else:
            raise AssertionError('expected preload slot swap to fail verification')
    ab_tree['m_PreloadTable'][0], ab_tree['m_PreloadTable'][1] = ab_tree['m_PreloadTable'][1], ab_tree['m_PreloadTable'][0]

    # Counterexample B: flipping 1 byte of sibling CAB texture in shared .resS must fail verification!
    corrupted = bytearray(repacked)
    corrupted[80] ^= 0xFF
    bundle_file.files['CAB-shared.resS'] = EndianBinaryReader(bytes(corrupted))
    with patch.object(mod, 'unity_py', return_value=fake_unity):
        try:
            mod._verify_deduped_bundle(b'SYNTHETIC_LZ4', expected_cab, expected_streamed)
        except ValueError as err:
            assert 'surviving streamed/inline asset mismatch' in str(err), err
        else:
            raise AssertionError('expected sibling CAB stream corruption to fail verification')
"""], cwd=TOOLS, check=True)


if __name__ == '__main__':
    unittest.main()

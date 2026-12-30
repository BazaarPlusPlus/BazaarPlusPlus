"""Run with the ASTC environment. Build a stripped v22 SerializedFile using UnityPy's release trees."""
from hashlib import sha256
from pathlib import Path
from struct import pack
import sys
import tempfile
import unittest

import UnityPy
from UnityPy.enums import ArchiveFlags, ClassIDType
from UnityPy.files.BundleFile import BundleFile
from UnityPy.helpers.Tpk import get_typetree_node
from UnityPy.helpers.TypeTreeHelper import read_typetree, write_typetree
from UnityPy.helpers.UnityVersion import UnityVersion
from UnityPy.streams import EndianBinaryReader, EndianBinaryWriter

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tools'))
import dedup_sharedassets as dedup

VERSION = '2022.3.20f1'
STREAM = 'CAB-shared.resS'


def pointer(pid, file_id=0):
    return {'m_FileID': file_id, 'm_PathID': pid}


def encode(kind, offset=None):
    node = get_typetree_node(kind, UnityVersion.from_str(VERSION))
    # Empty release fields, except one render-data pair after the atlas name and two vectors.
    seed = bytearray(1024)
    if kind == ClassIDType.SpriteAtlas:
        seed[12] = 1
    tree = read_typetree(node, EndianBinaryReader(bytes(seed), endian='<'), check_read=False)
    if kind == ClassIDType.Texture2D:
        tree['m_StreamData'] = dict(offset=offset, size=16, path='archive:/CAB-main/' + STREAM)
    elif kind == ClassIDType.SpriteAtlas:
        tree['m_RenderDataMap'][0][1]['texture'] = pointer(-99)
    elif kind == ClassIDType.AssetBundle:
        tree['m_PreloadTable'] = [pointer(-99), pointer(20)]
        tree['m_Container'] = [('Atlas', dict(preloadIndex=0, preloadSize=2, asset=pointer(100)))]
    writer = EndianBinaryWriter(endian='<')
    write_typetree(tree, node, writer)
    return writer.bytes


def serialized(objects):
    kinds = list(dict.fromkeys(kind for _, kind, _ in objects))
    meta = bytearray(VERSION.encode() + b'\0' + pack('<i?i', 13, False, len(kinds)))
    for kind in kinds:
        meta += pack('<i?h16x', kind, False, -1)
    meta += pack('<i', len(objects))
    data = bytearray()
    for pid, kind, offset in objects:
        raw = encode(kind, offset)
        meta += bytes(-len(meta) % 4)
        meta += pack('<qqIi', pid, len(data), len(raw), kinds.index(kind))
        data += raw
        data += bytes(-len(data) % 8)
    meta += bytes(13)  # no scripts, externals, reference types or user information
    start = 48 + len(meta) + (-len(meta) % 16)
    header = pack('>8xI8xIQQ8x', 22, len(meta), start + len(data), start)
    return (header + meta).ljust(start, b'\0') + data


def fixture():
    tex = ClassIDType.Texture2D
    main = serialized([(-99, tex, 0), (20, tex, 16), (100, ClassIDType.SpriteAtlas, None),
                       (1, ClassIDType.AssetBundle, None)])
    sibling = serialized([(30, tex, 32)])
    bundle = BundleFile.__new__(BundleFile)
    bundle.signature, bundle.version = 'UnityFS', 7
    bundle.version_player, bundle.version_engine = '5.x.x', VERSION
    bundle.dataflags = ArchiveFlags(64)
    bundle._uses_block_alignment = True
    bundle.files = {}
    for name, raw in [('CAB-main', main), ('CAB-sibling', sibling),
                      (STREAM, b'R' * 16 + b'K' * 16 + b'S' * 16)]:
        reader = EndianBinaryReader(raw)
        reader.flags = 0 if name == STREAM else 4
        bundle.files[name] = reader
    return bundle.save(packer='lz4')


class RoundTrip(unittest.TestCase):
    def test_rewrite(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / 'ui.bundle'
            path.write_bytes(fixture())
            self.assertEqual(dedup.rewrite_dedup_bundle(path, {'cab-main': {-99: 23}}), (1, 16))
            env = UnityPy.load(str(path))
            main, sibling = (env.file.files[key] for key in ('CAB-main', 'CAB-sibling'))
            ext, = main.externals
            self.assertEqual((ext.temp_empty, ext.guid, ext.type, ext.path),
                             ('', bytes(16), 0, 'sharedassets0.assets'))
            self.assertEqual(set(main.objects), {1, 20, 100})
            atlas = main.objects[100].read_typetree()
            self.assertEqual(atlas['m_RenderDataMap'][0][1]['texture'], pointer(23, 1))
            ab = main.objects[1].read_typetree()
            self.assertEqual(ab['m_PreloadTable'], [pointer(23, 1), pointer(20)])
            self.assertEqual(ab['m_Container'][0][1]['asset'], pointer(100))
            raw = env.file.files[STREAM].bytes
            self.assertEqual(len(raw), 32)
            streams = {}
            for sf, pid, offset, expected in [(main, 20, 0, b'K' * 16), (sibling, 30, 16, b'S' * 16)]:
                info = sf.objects[pid].read().m_StreamData
                self.assertEqual((info.offset, info.size), (offset, 16))
                digest = sha256(expected).digest()
                self.assertEqual(sha256(raw[offset:offset+16]).digest(), digest)
                streams[sf.name.lower(), pid] = ('Texture2D', STREAM, 16, digest)

            expected = {'cab-main': dict(version=22, s0_file_id=1, removed_pids={-99},
                                         s0_pids={23}, expected_ext_counts={23: 2},
                                         ab_snapshots={1: dedup._assetbundle_snapshot(ab)})}
            ab['m_PreloadTable'].reverse()
            main.objects[1].save_typetree(ab)
            with self.assertRaisesRegex(ValueError, 'preload/container changed'):
                dedup._verify_deduped_bundle(env.file.save(), expected, streams)
            env = UnityPy.load(str(path))
            dedup.replace_stream(env.file, STREAM, raw[:16] + b'X' + raw[17:])
            with self.assertRaisesRegex(ValueError, 'surviving streamed/inline asset mismatch'):
                dedup._verify_deduped_bundle(env.file.save(), expected, streams)


if __name__ == '__main__':
    unittest.main()

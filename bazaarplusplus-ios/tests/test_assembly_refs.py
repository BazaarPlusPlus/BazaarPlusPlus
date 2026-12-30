from pathlib import Path
from struct import pack, pack_into
import sys
import unittest
from uuid import UUID

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
from assembly_refs import assembly_metadata

CORE = ROOT.parent / 'bazaarplusplus-installer/src-tauri/resources/SourceForBuild/macos/BepInEx/core'


class AssemblyMetadataTests(unittest.TestCase):
    def test_shipping_assemblies(self):
        # Mono Assembly.ReflectionOnlyLoadFrom, ManifestModule.ModuleVersionId and GetReferencedAssemblies.
        for name, mvid, refs in [
            ('0Harmony', 'adfd7627-ade7-4a84-bdb4-b80c40e4fb14', [
                'mscorlib', 'System.Core', 'Mono.Cecil', 'MonoMod.Backports', 'System',
                'MonoMod.Utils', 'MonoMod.RuntimeDetour', 'MonoMod.Core', 'Mono.Cecil.Mdb',
                'Mono.Cecil.Pdb', 'Mono.Cecil.Rocks']),
            ('Mono.Cecil', '6034b380-a22b-41a5-96c9-dc29d282c0a9', ['mscorlib', 'System.Core', 'System']),
        ]:
            with self.subTest(name=name):
                self.assertEqual(assembly_metadata((CORE / (name + '.dll')).read_bytes()), (mvid, refs))

    def test_pe32_plus_wide_heaps(self):
        mvid = UUID('decafbad-1234-5678-abcd-000102030405')
        # II.22 rows in table order. Exercise high bits of the string and GUID indices.
        rows = {
            0: [pack('<HIIII', 0, 1, 65537, 0, 0)],
            2: [pack('<IIIHHH', 1, 1, 0, 0, 1, 1)],
            6: [pack('<IHHIIH', 0, 0, 6, 1, 65536, 1)],
            10: [pack('<HII', 8, 1, 65536)],
            12: [pack('<HHI', 32, 11, 65536)],
            32: [pack('<I4HIIII', 0, 1, 0, 0, 0, 0, 0, 1, 0)],
            35: [pack('<4HIIIII', 1, 0, 0, 0, 0, 65536, i, 0, 0) for i in (65536, 65542)],
        }
        tables = pack('<IBBBBQQ', 0, 2, 0, 7, 1, sum(1 << t for t in rows), 0)
        tables += b''.join(pack('<I', len(group)) for group in rows.values())
        tables += b''.join(row for group in rows.values() for row in group)
        streams = {b'#~': tables, b'#Strings': b'\0Test\0'.ljust(65536, b'\0') + b'Alpha\0Beta\0',
                   b'#GUID': bytes(65536 * 16) + mvid.bytes_le, b'#Blob': bytes(65536) + b'\1x'}
        root = bytearray(pack('<4sHHII12sHH', b'BSJB', 1, 1, 0, 12, b'v4.0.30319', 0, len(streams)))
        body = bytearray()
        for name, raw in streams.items():
            root += pack('<II', 128 + len(body), len(raw)) + name.ljust((len(name) + 4) & ~3, b'\0')
            body += raw
            body += bytes(-len(body) % 4)
        metadata = root.ljust(128, b'\0') + body
        pe = bytearray(0x250)
        pe[:2] = b'MZ'
        pack_into('<I', pe, 60, 0x80)
        pack_into('<4sHH12xH', pe, 0x80, b'PE\0\0', 0x8664, 1, 240)
        pack_into('<H', pe, 0x98, 0x20b)
        pack_into('<I', pe, 0x98 + 108, 16)
        pack_into('<II', pe, 0x98 + 112 + 14 * 8, 0x2000, 72)
        pack_into('<8sIIII', pe, 0x98 + 240, b'.text', len(metadata)+80, 0x2000, len(metadata)+80, 0x200)
        pack_into('<IHHII', pe, 0x200, 72, 2, 5, 0x2050, len(metadata))
        self.assertEqual(assembly_metadata(bytes(pe + metadata)), (str(mvid), ['Alpha', 'Beta']))

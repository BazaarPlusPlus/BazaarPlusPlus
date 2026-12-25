"""Read ECMA-335 Module MVID and AssemblyRef names without loading or executing game assemblies."""
from struct import unpack_from
from uuid import UUID


def assembly_metadata(data):
    if not data.startswith(b'MZ'):
        return None, []

    def u16(offset):
        return unpack_from('<H', data, offset)[0]

    def u32(offset):
        return unpack_from('<I', data, offset)[0]

    pe = u32(60)
    optional = pe + 24
    sections = optional + u16(pe + 20)

    def file_offset(rva):
        for i in range(u16(pe + 6)):
            start, size, raw = unpack_from('<III', data, sections + 40 * i + 12)
            if start <= rva < start + size:
                return raw + rva - start
        raise ValueError(f'Unmapped PE address {rva:#x}')

    directories = optional + {0x10b: 96, 0x20b: 112}[u16(optional)]
    cli = u32(directories + 14 * 8)
    if not cli:
        return None, []
    root = file_offset(u32(file_offset(cli) + 8))
    if data[root:root + 4] != b'BSJB':
        raise ValueError('Invalid CLI metadata signature')
    pos = root + 16 + u32(root + 12)
    count = u16(pos + 2)
    pos += 4
    streams = {}
    for _ in range(count):
        end = data.index(b'\0', pos + 8)
        streams[data[pos + 8:end]] = root + u32(pos)
        pos = (end + 4) & ~3

    tables = streams[b'#~'] if b'#~' in streams else streams[b'#-']
    heaps = data[tables + 6]
    valid = unpack_from('<Q', data, tables + 8)[0]
    rows = [0] * 64
    pos = tables + 24
    for i in range(64):
        if valid & (1 << i):
            rows[i] = u32(pos)
            pos += 4

    # II.24.2.6: heap widths come from HeapSizes, table indices from row counts.
    string, guid, blob = (4 if heaps & bit else 2 for bit in (1, 2, 4))

    # Module is the first table. Its Mvid indexes the 1-based GUID heap.
    mvid = None
    if rows[0]:
        offset = pos + 2 + string
        slot = u16(offset) if guid == 2 else u32(offset)
        if slot:
            start = streams[b'#GUID'] + 16 * (slot - 1)
            mvid = str(UUID(bytes_le=data[start:start + 16]))
    if not rows[35]:
        return mvid, []

    def index(*targets, bits=0):
        return 4 if max(rows[i] for i in targets) >= 1 << (16 - bits) else 2

    typedef = index(2)
    field = index(4)
    method = index(6)
    param = index(8)
    event = index(20)
    prop = index(23)
    type_ref = index(2, 1, 27, bits=2)
    method_ref = index(6, 10, bits=1)
    attribute = index(6, 4, 1, 2, 8, 9, 10, 0, 14, 23, 20, 17, 26, 27, 32,
                      35, 38, 39, 40, 42, 44, 43, bits=5)
    # II.22, in table ID order. Only tables preceding AssemblyRef affect its offset.
    widths = [
        2 + string + 3 * guid, index(0, 26, 35, 1, bits=2) + 2 * string,  # Module, TypeRef
        4 + 2 * string + type_ref + field + method,  # TypeDef
        field, 2 + string + blob, method, 8 + string + blob + param,  # FieldPtr..MethodDef
        param, 4 + string, typedef + type_ref,  # ParamPtr..InterfaceImpl
        index(2, 1, 26, 6, 27, bits=3) + string + blob,  # MemberRef
        2 + index(4, 8, 23, bits=2) + blob,  # Constant
        attribute + index(6, 10, bits=3) + blob,  # CustomAttribute
        index(4, 8, bits=1) + blob, 2 + index(2, 6, 32, bits=2) + blob,  # Marshal, Security
        6 + typedef, 4 + field, blob,  # ClassLayout, FieldLayout, StandAloneSig
        typedef + event, event, 2 + string + type_ref,  # EventMap..Event
        typedef + prop, prop, 2 + string + blob,  # PropertyMap..Property
        2 + method + index(20, 23, bits=1), typedef + 2 * method_ref,  # MethodSemantics, MethodImpl
        string, blob, 2 + index(4, 6, bits=1) + string + index(26),  # ModuleRef..ImplMap
        4 + field, 8, 4,  # FieldRVA, ENCLog, ENCMap
        16 + blob + 2 * string, 4, 12,  # Assembly, AssemblyProcessor, AssemblyOS
    ]
    pos += sum(width * rows[i] for i, width in enumerate(widths))
    names = []
    for _ in range(rows[35]):
        offset = pos + 12 + blob
        start = streams[b'#Strings'] + (u16(offset) if string == 2 else u32(offset))
        names.append(data[start:data.index(b'\0', start)].decode())
        pos += 12 + 2 * blob + 2 * string
    return mvid, names

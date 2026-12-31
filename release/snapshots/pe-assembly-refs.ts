import fs from 'node:fs';
import path from 'node:path';

function slice(bytes: Buffer, start: number, size: number): Buffer {
  if (start + size > bytes.length) throw new Error('truncated data');
  return bytes.subarray(start, start + size);
}

function streams(pe: Buffer): Map<string, Buffer> {
  const header = pe.readUInt32LE(0x3c);
  if (pe.readUInt16LE(0) !== 0x5a4d || pe.readUInt32LE(header) !== 0x4550)
    throw new Error('missing PE signature');
  const optional = header + 24;
  const sections = optional + pe.readUInt16LE(header + 20);
  const magic = pe.readUInt16LE(optional);
  if (magic !== 0x10b && magic !== 0x20b) throw new Error('unknown PE format');
  const cli = optional + (magic === 0x10b ? 96 : 112) + 14 * 8;
  if (cli + 8 > sections || pe.readUInt32LE(cli + 4) < 72)
    throw new Error('missing CLI header');
  function directory(offset: number): Buffer {
    const rva = pe.readUInt32LE(offset);
    const size = pe.readUInt32LE(offset + 4);
    for (let i = 0; i < pe.readUInt16LE(header + 6); i++) {
      const section = sections + 40 * i;
      const delta = rva - pe.readUInt32LE(section + 12);
      if (delta >= 0 && delta + size <= pe.readUInt32LE(section + 16))
        return slice(pe, pe.readUInt32LE(section + 20) + delta, size);
    }
    throw new Error('unmapped directory');
  }
  const cliHeader = directory(cli);
  // The metadata directory uses an RVA relative to the image, like the CLI header.
  const metadata = directory(cliHeader.byteOffset - pe.byteOffset + 8);
  if (metadata.readUInt32LE(0) !== 0x424a5342)
    throw new Error('missing CLI metadata');
  let pos = 16 + metadata.readUInt32LE(12);
  const count = metadata.readUInt16LE(pos + 2);
  pos += 4;
  const result = new Map<string, Buffer>();
  for (let i = 0; i < count; i++) {
    const end = metadata.indexOf(0, pos + 8);
    if (end < 0) throw new Error('unterminated stream name');
    result.set(
      metadata.toString('ascii', pos + 8, end),
      slice(
        metadata,
        metadata.readUInt32LE(pos),
        metadata.readUInt32LE(pos + 4)
      )
    );
    pos = Math.ceil((end + 1) / 4) * 4;
  }
  return result;
}

function references(tables: Buffer, strings: Buffer): string[] {
  const heaps = tables.readUInt8(6);
  const valid = tables.readBigUInt64LE(8);
  let pos = 24;
  const rows = Array.from({ length: 64 }, (_, id) => {
    if (!(valid & (1n << BigInt(id)))) return 0;
    pos += 4;
    return tables.readUInt32LE(pos - 4);
  });
  if (heaps & 0x40) pos += 4;
  if (rows[32] !== 1) throw new Error('missing Assembly table');
  // ECMA-335 II.22 and II.24.2.6. Coded indices reserve low bits for the table tag.
  const index = (bits: number, ...ids: number[]) =>
    ids.some((id) => (rows[id] ?? 0) >= 2 ** (16 - bits)) ? 4 : 2;
  const str = heaps & 1 ? 4 : 2;
  const guid = heaps & 2 ? 4 : 2;
  const blob = heaps & 4 ? 4 : 2;
  const type = index(2, 2, 1, 27);
  const field = index(0, 4);
  const method = index(0, 6);
  const param = index(0, 8);
  const definition = index(0, 2);
  const member = index(1, 6, 10);
  const moduleRef = index(0, 26);
  const attribute = index(
    5,
    6,
    4,
    1,
    2,
    8,
    9,
    10,
    0,
    14,
    23,
    20,
    17,
    26,
    27,
    32,
    35,
    38,
    39,
    40,
    42,
    44,
    43
  );
  // Row widths in table order, up to (but excluding) AssemblyRef (0x23).
  const widths = [
    2 + str + 3 * guid, // Module
    index(2, 0, 26, 35, 1) + 2 * str, // TypeRef
    4 + 2 * str + type + field + method, // TypeDef
    field, // FieldPtr
    2 + str + blob, // Field
    method, // MethodPtr
    8 + str + blob + param, // MethodDef
    param, // ParamPtr
    4 + str, // Param
    definition + type, // InterfaceImpl
    index(3, 2, 1, 26, 6, 27) + str + blob, // MemberRef
    2 + index(2, 4, 8, 23) + blob, // Constant
    attribute + index(3, 6, 10) + blob, // CustomAttribute
    index(1, 4, 8) + blob, // FieldMarshal
    2 + index(2, 2, 6, 32) + blob, // DeclSecurity
    6 + definition, // ClassLayout
    4 + field, // FieldLayout
    blob, // StandAloneSig
    definition + index(0, 20), // EventMap
    index(0, 20), // EventPtr
    2 + str + type, // Event
    definition + index(0, 23), // PropertyMap
    index(0, 23), // PropertyPtr
    2 + str + blob, // Property
    2 + method + index(1, 20, 23), // MethodSemantics
    definition + 2 * member, // MethodImpl
    str, // ModuleRef
    blob, // TypeSpec
    2 + index(1, 4, 6) + str + moduleRef, // ImplMap
    4 + field, // FieldRVA
    8, // ENCLog
    4, // ENCMap
    16 + blob + 2 * str, // Assembly
    4, // AssemblyProcessor
    12 // AssemblyOS
  ];
  widths.forEach((width, id) => {
    pos += width * (rows[id] ?? 0);
  });
  const width = 12 + 2 * blob + 2 * str;
  const refs = slice(tables, pos, width * (rows[35] ?? 0));
  const names = new Set<string>();
  for (let offset = 0; offset < refs.length; offset += width) {
    const start = refs.readUIntLE(offset + 12 + blob, str);
    const end = strings.indexOf(0, start);
    if (end <= start) throw new Error('invalid AssemblyRef name');
    names.add(strings.toString('utf8', start, end));
  }
  return [...names].sort();
}

export function assemblyRefs(bytes: Buffer): string[] {
  try {
    const metadata = streams(bytes);
    const tables = metadata.get('#~') ?? metadata.get('#-');
    const strings = metadata.get('#Strings');
    if (!tables || !strings) throw new Error('missing metadata streams');
    return references(tables, strings);
  } catch (error) {
    throw new Error('Invalid PE/CLI assembly: ' + (error as Error).message);
  }
}

export function reachableInteropAssemblies(
  interopPath: string,
  rootAssemblies: readonly string[],
  extraSeeds: readonly string[] = []
): Set<string> {
  const pending = new Set([
    'Il2Cppmscorlib',
    'Il2CppSystem',
    'Il2CppSystem.Core',
    'UnityEngine.CoreModule',
    ...extraSeeds
  ]);
  function enqueue(file: string) {
    for (const name of assemblyRefs(fs.readFileSync(file))) pending.add(name);
  }
  for (const file of rootAssemblies) enqueue(file);
  const files = new Set(fs.readdirSync(interopPath));
  const reachable = new Set<string>();
  // Set iteration visits newly inserted references once, in insertion order.
  for (const name of pending) {
    if (!files.has(name + '.dll')) continue;
    reachable.add(name);
    enqueue(path.join(interopPath, name + '.dll'));
  }
  return reachable;
}

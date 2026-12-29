// A single PE section containing the CLI header, Assembly and AssemblyRef tables.
export function peFixture(refs: string[], plus = false): Buffer {
  const pe = Buffer.alloc(1024);
  pe.write('MZ');
  pe.writeUInt32LE(64, 60);
  pe.write('PE', 64);
  pe.writeUInt16LE(1, 70);
  const optionalSize = plus ? 240 : 224;
  pe.writeUInt16LE(optionalSize, 84);
  pe.writeUInt16LE(plus ? 0x20b : 0x10b, 88);
  const section = 88 + optionalSize;
  pe.writeUInt32LE(0x2000, section - 16);
  pe.writeUInt32LE(72, section - 12);
  pe.writeUInt32LE(0x2000, section + 12);
  pe.writeUInt32LE(512, section + 16);
  pe.writeUInt32LE(512, section + 20);
  pe.writeUInt32LE(72, 512);
  pe.writeUInt32LE(0x2048, 520);
  pe.writeUInt32LE(440, 524);
  const metadata = pe.subarray(584);
  metadata.write('BSJB');
  metadata.writeUInt32LE(4, 12);
  metadata.writeUInt16LE(2, 22);
  metadata.writeUInt32LE(64, 24);
  metadata.writeUInt32LE(192, 28);
  metadata.write(plus ? '#-' : '#~', 32);
  metadata.writeUInt32LE(256, 36);
  metadata.writeUInt32LE(184, 40);
  metadata.write('#Strings', 44);
  const tables = metadata.subarray(64);
  tables.writeBigUInt64LE((1n << 32n) | (1n << 35n), 8);
  tables.writeUInt32LE(1, 24);
  tables.writeUInt32LE(refs.length, 28);
  let name = 1;
  for (const [i, ref] of refs.entries()) {
    tables.writeUInt16LE(name, 32 + 22 + i * 20 + 14);
    name += metadata.write(ref, 256 + name) + 1;
  }
  return pe;
}

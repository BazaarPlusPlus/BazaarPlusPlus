import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';
import {
  assemblyRefs,
  reachableInteropAssemblies
} from './pe-assembly-refs.ts';
import { peFixture } from '../test-support/pe-fixture.ts';

test.each([false, true])(
  'reads unique sorted AssemblyRefs (PE32+ %s)',
  (plus) => {
    expect(assemblyRefs(peFixture(['Z', 'A', 'Z'], plus))).toEqual(['A', 'Z']);
    expect(assemblyRefs(peFixture([], plus))).toEqual([]);
  }
);

test('rejects non-CLI and truncated assemblies', () => {
  const pe = peFixture(['Test']);
  for (const size of [0, 65, 350, 600, 1023])
    expect(() => assemblyRefs(pe.subarray(0, size))).toThrow(/Invalid PE\/CLI/);
  pe.fill(0, 584, 588);
  expect(() => assemblyRefs(pe)).toThrow(/metadata/);
});

test('walks multiple roots, loader seeds, extra seeds and cycles, ignoring external references', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-refs-'));
  const write = (name: string, refs: string[]) => {
    const file = path.join(dir, name + '.dll');
    fs.writeFileSync(file, peFixture(refs));
    return file;
  };
  const roots = [write('Mod', ['A', 'External']), write('Support', ['B'])];
  write('A', ['C']);
  write('C', ['A']);
  write('B', []);
  write('UnityEngine.CoreModule', ['D']);
  write('D', []);
  write('Extra', []);
  write('Unused', []);
  expect([...reachableInteropAssemblies(dir, roots, ['Extra'])].sort()).toEqual(
    ['A', 'B', 'C', 'D', 'Extra', 'UnityEngine.CoreModule']
  );
});

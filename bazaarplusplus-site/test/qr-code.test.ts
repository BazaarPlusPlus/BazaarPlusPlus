import { describe, expect, test } from 'vite-plus/test';

import { encodeQr } from '../src/features/runs/qr-code';
import { QR_GOLDENS } from './fixtures/qr-golden';

const rows = (modules: boolean[][]) =>
  modules.map((row) => row.map((dark) => (dark ? '1' : '0')).join(''));

describe('encodeQr', () => {
  test.each(QR_GOLDENS)(
    'matches the reference modules for $version-M mask $mask',
    ({ text, mask, version, rows: expected }) => {
      const qr = encodeQr(text, { mask });
      expect(qr.version).toBe(version);
      expect(qr.size).toBe(version * 4 + 17);
      expect(rows(qr.modules)).toEqual(expected);
    }
  );

  test('picks a mask by penalty and keeps the finder patterns', () => {
    const qr = encodeQr('https://bazaarplusplus.com/r/AbCdEfGh12345678');
    expect(qr.version).toBe(4);
    expect(qr.mask).toBeGreaterThanOrEqual(0);
    expect(qr.mask).toBeLessThan(8);
    const finder = [
      '1111111',
      '1000001',
      '1011101',
      '1011101',
      '1011101',
      '1000001',
      '1111111'
    ];
    const corner = (x: number, y: number) =>
      qr.modules.slice(y, y + 7).map((row) => rows([row.slice(x, x + 7)])[0]);
    expect(corner(0, 0)).toEqual(finder);
    expect(corner(qr.size - 7, 0)).toEqual(finder);
    expect(corner(0, qr.size - 7)).toEqual(finder);
  });

  test('refuses text beyond version 10', () => {
    expect(() => encodeQr('x'.repeat(300))).toThrow(RangeError);
  });
});

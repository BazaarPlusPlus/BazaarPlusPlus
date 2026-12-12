import fs from 'node:fs';
import path from 'node:path';
import { encode, type Raster } from './kit-art.ts';

const EMAIL_MARK_SCALE = 3;

export function brandAssets(): Record<string, string | Buffer> {
  const assets = path.join(import.meta.dirname, 'assets');
  const mark = fs.readFileSync(path.join(assets, 'Logos/bpp-mark.svg'), 'utf8');
  const res = 'bazaarplusplus-android/app/src/main/res';
  const outputs: Record<string, string | Buffer> = {
    'bazaarplusplus-installer/static/brand/bpp-mark.svg': mark,
    [`${res}/drawable/bpp_mark.xml`]: buildAndroidMark(mark),
    'bazaarplusplus-server/src/modules/email-mark.g.ts': buildEmailMark(mark)
  };
  // Android must decode the covers at their own pixel size.
  for (const name of ['library_hero.jpg', 'hero_capsule_2x.jpg']) {
    outputs[`${res}/drawable-nodpi/${name}`] = fs.readFileSync(
      path.join(assets, 'Covers/the-bazaar', name)
    );
  }
  return outputs;
}

function buildAndroidMark(svg: string): string {
  const box = /viewBox="0 0 (\d+) (\d+)"/.exec(svg);
  const paths = [
    ...svg.matchAll(/<path fill="(#[0-9a-f]{6})" d="([^"]+)"\/>/gi)
  ];
  if (!box || paths.length === 0)
    throw new Error('bpp-mark.svg is not the flat viewBox-and-paths shape');
  return [
    '<?xml version="1.0" encoding="utf-8"?>',
    '<!-- The BazaarPlusPlus brand mark, generated from design/assets/Logos/bpp-mark.svg',
    '     by `just design::build`. Do not edit. -->',
    '<vector xmlns:android="http://schemas.android.com/apk/res/android"',
    `    android:width="${box[1]}dp"`,
    `    android:height="${box[2]}dp"`,
    `    android:viewportWidth="${box[1]}"`,
    `    android:viewportHeight="${box[2]}">`,
    ...paths.map(
      ([, fill, d]) =>
        `  <path android:fillColor="#FF${fill.slice(1).toUpperCase()}" android:pathData="${d}" />`
    ),
    '</vector>',
    ''
  ].join('\n');
}

function rasterizeMark(svg: string, scale: number): Raster {
  const box = /viewBox="0 0 (\d+) (\d+)"/.exec(svg);
  const paths = [
    ...svg.matchAll(/<path fill="#([0-9a-f]{6})" d="([^"]+)"\/>/gi)
  ];
  if (!box || paths.length === 0)
    throw new Error('bpp-mark.svg is not the flat viewBox-and-paths shape');
  const width = Number(box[1]) * scale;
  const height = Number(box[2]) * scale;
  const shapes = paths.map(([, hex, d]) => {
    if (!/^M[\d.\sLZ]+Z$/.test(d.trim()))
      throw new Error(`bpp-mark.svg path is not M/L/Z only: ${d}`);
    const numbers = (d.match(/[\d.]+/g) ?? []).map(Number);
    const points: [number, number][] = [];
    for (let i = 0; i + 1 < numbers.length; i += 2)
      points.push([numbers[i] * scale, numbers[i + 1] * scale]);
    const rgb = [0, 2, 4].map(
      (at) => parseInt(hex.slice(at, at + 2), 16) / 255
    );
    return { points, rgb };
  });
  const inside = (points: [number, number][], x: number, y: number) => {
    let hit = false;
    for (let i = 0, j = points.length - 1; i < points.length; j = i++) {
      const [xi, yi] = points[i];
      const [xj, yj] = points[j];
      if (yi > y !== yj > y && x < ((xj - xi) * (y - yi)) / (yj - yi) + xi)
        hit = !hit;
    }
    return hit;
  };
  const SAMPLES = 8;
  const data = new Float32Array(width * height * 4);
  for (let py = 0; py < height; py++) {
    for (let px = 0; px < width; px++) {
      let [r, g, b, a] = [0, 0, 0, 0];
      for (const shape of shapes) {
        let covered = 0;
        for (let sy = 0; sy < SAMPLES; sy++)
          for (let sx = 0; sx < SAMPLES; sx++)
            if (
              inside(
                shape.points,
                px + (sx + 0.5) / SAMPLES,
                py + (sy + 0.5) / SAMPLES
              )
            )
              covered++;
        const coverage = covered / (SAMPLES * SAMPLES);
        if (coverage === 0) continue;
        const out = coverage + a * (1 - coverage);
        const mix = (top: number, under: number) =>
          (top * coverage + under * a * (1 - coverage)) / out;
        [r, g, b, a] = [
          mix(shape.rgb[0], r),
          mix(shape.rgb[1], g),
          mix(shape.rgb[2], b),
          out
        ];
      }
      data.set([r, g, b, a], (py * width + px) * 4);
    }
  }
  return { width, height, data };
}

function buildEmailMark(svg: string): string {
  const raster = rasterizeMark(svg, EMAIL_MARK_SCALE);
  return [
    '// The BazaarPlusPlus brand mark as a PNG for emails, generated from',
    '// design/assets/Logos/bpp-mark.svg by `just design::build`. Do not edit.',
    `export const BPP_MARK_PNG_SIZE = ${raster.width};`,
    `export const BPP_MARK_PNG_BASE64 =`,
    `  '${encode(raster).toString('base64')}';`,
    ''
  ].join('\n');
}

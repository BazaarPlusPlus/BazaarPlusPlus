import contract from '../../catalog/contract.json';
import { catalogVersions } from '../../catalog';
import type { Enchantment } from '../types';

export type FxTexture =
  | {
      size: number[];
      file: string;
      wrap: number[];
      filter: number;
      mipCount: number;
      mipBias?: number;
      /** Unity calls this field `aniso` in material metadata. */
      aniso?: number;
      anisotropy?: number;
      colorSpace: number;
      st: number[];
    }
  | { default: string; file?: never; st: number[] };

export type FxMaterial = {
  version: number;
  profile: string;
  size: 'small' | 'medium' | 'large';
  keywords: Partial<Record<Enchantment, Record<'normal' | 'tiny', string[]>>>;
  values: Record<string, number | number[]>;
  textures: Record<string, FxTexture>;
};
export type CardFx = {
  material(): Promise<FxMaterial>;
  texture(filename: string): Promise<Blob>;
  tiny?: boolean;
  slots?: number;
};

export const vertex = `#version 300 es
out vec2 uv;
void main() {
  uv = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
  gl_Position = vec4(uv * 2.0 - 1.0, 0.0, 1.0);
}`;

export function hasProgram(enchant: Enchantment) {
  return programs[enchant] !== undefined;
}

function addTextureBiasUniforms(source: string) {
  const samplers = new Set<string>();
  let output = '';
  let cursor = 0;
  while (cursor < source.length) {
    const start = source.indexOf('texture(', cursor);
    if (start < 0) {
      output += source.slice(cursor);
      break;
    }
    output += source.slice(cursor, start);
    const samplerStart = start + 'texture('.length;
    const samplerMatch = /^[\s]*([A-Za-z_]\w*)[\s]*,/.exec(
      source.slice(samplerStart)
    );
    if (!samplerMatch) {
      output += source.slice(start, samplerStart);
      cursor = samplerStart;
      continue;
    }
    const sampler = samplerMatch[1];
    const coordinateStart = samplerStart + samplerMatch[0].length;
    let depth = 0;
    let close = -1;
    let hasThirdArgument = false;
    for (let index = coordinateStart; index < source.length; index++) {
      const character = source[index];
      if (character === '(') depth++;
      else if (character === ')') {
        if (depth === 0) {
          close = index;
          break;
        }
        depth--;
      } else if (character === ',' && depth === 0) {
        hasThirdArgument = true;
      }
    }
    if (close < 0 || hasThirdArgument) {
      output += source.slice(start, coordinateStart);
      cursor = coordinateStart;
      continue;
    }
    samplers.add(sampler);
    output += `texture(${sampler},${source.slice(coordinateStart, close)}, _MipBias_${sampler})`;
    cursor = close + 1;
  }
  if (samplers.size === 0) return source;
  const declarations = [...samplers]
    .map((sampler) => `uniform float _MipBias_${sampler};`)
    .join('\n');
  return `${declarations}\n${output}`;
}

export async function fragment(
  material: FxMaterial,
  enchant: Enchantment,
  tinyMode: boolean
) {
  if (
    material.version !== catalogVersions.material ||
    material.profile !== contract.materialProfile
  )
    return null;
  const program = programs[enchant];
  if (
    !program ||
    (tinyMode && enchant !== 'Tiny') ||
    (enchant === 'Tiny' && (material.size === 'small' || !tinyMode))
  )
    return null;

  const keywords = material.keywords[enchant]?.[tinyMode ? 'tiny' : 'normal'];
  const size = '_CRDSIZE_' + material.size.toUpperCase();
  const status = '_ENCHANTMENTSTATUS_' + contract.enchantmentKeywords[enchant];
  if (
    !keywords?.includes(size) ||
    !keywords.includes(status) ||
    keywords.includes('_ISTINY_ON') !== tinyMode
  )
    return null;
  const supported = new Set([
    size,
    status,
    '_DEBUG_OFF',
    '_MAINTEXASFLOWMAP_FLOAT243_ON',
    '_MAINTEXTUREFLOWMAP_FLOAT273_ON',
    '_ISTINY_ON'
  ]);
  if (enchant === 'Shiny') supported.add('_SHIMMERDEBUG_ON');
  if (keywords.some((keyword) => !supported.has(keyword))) return null;
  const math = addTextureBiasUniforms((await program()).default);
  return `#version 300 es
${keywords.includes('_SHIMMERDEBUG_ON') ? '#define SHIMMER_DEBUG' : ''}
precision highp float;

in vec2 uv;
out vec4 result;
uniform float seconds, aspect, _ItemCutoutBias;
uniform sampler2D _MainTex, _EnchantmentMask;
uniform float _AbsorptionMaskMin, _AbsorptionMaskMax, _GlowMaskMin, _GlowMaskMax;
uniform float _EnchantmentUCenter, _EnchantmentVCenter, _EnchantmentFlareScale;
vec2 center() {
  return vec2(_EnchantmentUCenter, _EnchantmentVCenter);
}
vec2 cardUV(vec2 p) {
  return (p - 0.5) * vec2(aspect, 1.0) + 0.5;
}
vec2 flarePosition() {
  return ((uv - 0.5) * _EnchantmentFlareScale + center()) * vec2(aspect, 1);
}
vec2 polar(vec2 p) {
  return vec2(length(p), atan(p.x, p.y) / 6.28318531);
}
vec2 rotateUV(vec2 p, float angle) {
  float c = cos(angle), s = sin(angle);
  return mat2(c, -s, s, c) * p;
}
float background(float mask) {
  float feather = max(0.018, 2.0 * fwidth(mask));
  return smoothstep(0.0, feather, _ItemCutoutBias + 0.01 - mask);
}
float absorption(float mask) {
  float denominator = mask - _AbsorptionMaskMin;
  float safeDenominator = abs(denominator) < 1e-4
                              ? (denominator < 0.0 ? -1e-4 : 1e-4)
                              : denominator;
  float normalized = (1.0 - background(mask)) *
                     (_AbsorptionMaskMax - _AbsorptionMaskMin) / safeDenominator;
  return smoothstep(0.15, 0.90, normalized);
}
float glow(float mask) {
  float range = _GlowMaskMax - _GlowMaskMin;
  float denominator = abs(range) < 1e-4 ? (range < 0.0 ? -1e-4 : 1e-4) : range;
  return clamp(background(mask) * (1.0 - (mask - _GlowMaskMin) / denominator), 0.0, 1.0);
}
vec3 shiftHue(vec3 rgb, float shift, float boost) {
  vec4 p = rgb.g >= rgb.b ? vec4(rgb.gb, 0, -1.0 / 3.0) : vec4(rgb.bg, -1, 2.0 / 3.0);
  vec4 q = rgb.r >= p.x ? vec4(rgb.r, p.yzx) : vec4(p.xyw, rgb.r);
  float range = q.x - min(q.w, q.y);
  float hue = abs(q.z + (q.w - q.y) / (6.0 * range + 1e-10)) + shift;
  vec3 ramp =
      clamp(abs(fract(hue + vec3(1, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0, 0.0, 1.0);
  return (q.x + boost) * mix(vec3(1), ramp, range / (q.x + 1e-10));
}
${math}
vec3 acesToneMap(vec3 color) {
  color = max(color, vec3(0.0));
  const float exposure = 1.0;
  color *= exposure;
  // Narkowicz's ACES approximation keeps bright FX detail while retaining deep art shadows.
  return clamp((color * (2.51 * color + 0.03)) /
                   (color * (2.43 * color + 0.59) + 0.14),
               0.0, 1.0);
}
vec3 linearToSrgb(vec3 color) {
  color = max(color, vec3(0.0));
  vec3 low = 12.92 * color;
  vec3 high = 1.055 * pow(color, vec3(1.0 / 2.4)) - 0.055;
  return mix(low, high, step(vec3(0.0031308), color));
}
void main() {
  result = vec4(linearToSrgb(acesToneMap(effect())), 1);
}`;
}

const programs: Record<Enchantment, () => Promise<{ default: string }>> = {
  Ethereal: () => import('./programs/ethereal'),
  Icy: () => import('./programs/icy'),
  Mystical: () => import('./programs/mystical'),
  Mossy: () => import('./programs/mossy'),
  Golden: () => import('./programs/golden'),
  Heavy: () => import('./programs/heavy'),
  Shielded: () => import('./programs/tempered'),
  Shiny: () => import('./programs/dazzling'),
  Tiny: () => import('./programs/tiny'),
  Deadly: () => import('./programs/dangerous'),
  Fiery: () => import('./programs/fiery'),
  Obsidian: () => import('./programs/obsidian'),
  Radiant: () => import('./programs/prismatic'),
  Restorative: () => import('./programs/restorative'),
  Toxic: () => import('./programs/toxic'),
  Turbo: () => import('./programs/turbo')
};

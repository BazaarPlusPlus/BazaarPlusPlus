import type { SocketFxDescriptor } from '../../catalog';
import type { CardSize } from '../types';

export type SocketFxSource = {
  material(): Promise<SocketFxDescriptor>;
  texture(filename: string): Promise<Blob>;
};

export function socketPass(fx: SocketFxDescriptor, size: CardSize) {
  const geometry = fx.sizes[({ 1: 'S', 2: 'M', 3: 'L' } as const)[size]];
  const { frame, glow, particles } = fx;
  return {
    shader,
    textures: {
      baseMap: frame.textures.base,
      overlayMap: frame.textures.overlay,
      frameMask: frame.textures.mask,
      glowMask: glow.textures.mask,
      glowMap: glow.textures.shape,
      spriteMap: particles.textures.sprite,
      flowMap: particles.textures.distortion
    },
    values: {
      aspect: size / 2,
      frameColor: frame.color,
      glowColor: glow.color,
      particleColor: particles.color,
      scroll: [frame.values.pan, frame.values.overlayPan],
      erosion: [frame.values.cutoff, frame.values.feather],
      sheet: [particles.values.columns, particles.values.rows],
      warp: particles.values.distortion,
      emission: [
        geometry.count,
        geometry.lifetime,
        geometry.width,
        geometry.rise
      ]
    }
  };
}

const samplerNames = [
  'baseMap',
  'overlayMap',
  'frameMask',
  'glowMask',
  'glowMap',
  'spriteMap',
  'flowMap'
];
const samplers = samplerNames
  .map(
    (name) => `
uniform sampler2D ${name};
uniform vec4 ${name}_ST;
uniform float ${name}_MipBias;
vec4 sample_${name}(vec2 p) {
  return texture(${name}, p * ${name}_ST.xy + ${name}_ST.zw, ${name}_MipBias);
}`
  )
  .join('\n');

// Original layered overlay. Coordinates and particle dimensions are in card heights.
// One full-screen triangle writes premultiplied pixels, with no previous-frame state.
const shader = `#version 300 es
precision highp float;
in vec2 uv;
out vec4 result;
uniform float aspect, seconds, warp;
uniform vec4 frameColor, glowColor, particleColor, emission;
uniform vec2 scroll, erosion, sheet;
${samplers}

vec4 tint(vec4 color, float coverage) {
  float alpha = clamp(coverage * color.a, 0., 1.);
  return vec4(clamp(color.rgb, 0., 1.) * alpha, alpha);
}
vec4 over(vec4 top, vec4 bottom) {
  return top + (1. - top.a) * bottom;
}

// Each edge has evenly spaced emitters. Only nearby sprite cells can cover p.
float edge(vec2 p, vec2 origin, vec2 direction, float lengthAlong, float seed, vec2 flow) {
  float count = max(1., round(emission.x * lengthAlong / (2. * (1. + aspect))));
  float spacing = lengthAlong / count;
  float cell = floor(dot(p-origin, direction) / spacing);
  float density = 0.;
  for(int i=-1; i<=1; ++i) {
    float id = cell + float(i);
    if(id < 0. || id >= count) continue;
    float phase = fract((id + seed) * .618034);
    float jitter = fract((id * id + seed) * .381966);
    float age = fract(seconds / emission.y + phase);
    vec2 emitter = origin + direction * ((id + .2 + .6 * jitter) * spacing);
    vec2 delta = p - emitter - vec2(0., emission.w * age);
    vec2 local = .5 + delta / (emission.z * (.72 + .42 * jitter)) + flow * warp * age;
    if(any(greaterThan(abs(local-.5), vec2(.5)))) continue;
    float index = floor(age * sheet.x * sheet.y);
    vec2 tile = vec2(mod(index,sheet.x), sheet.y-1.-floor(index/sheet.x));
    vec4 sprite = sample_spriteMap((tile + local) / sheet);
    density += sprite.a * sprite.r * sin(age * 3.141593);
  }
  return density;
}
void main() {
  vec2 card = (uv - .5) * 1.2 + .5;
  vec2 center = card - .5;
  vec2 p = card * vec2(aspect,1.);
  vec2 maskUV = clamp(card,0.,1.);
  float radius = max(abs(center.x),abs(center.y));
  vec2 outside = max(abs(center) - .5, 0.) * vec2(aspect,1.);
  float distanceOut = length(outside);
  // The 10% canvas margin on a Small card is only .05 card heights wide.
  // Finish fading within both the physical falloff and the available margin.
  float fade = 1. - smoothstep(.0,.085,max(distanceOut,radius - .5));
  float rimFade = 1. - smoothstep(.0,.03,distanceOut);
  vec2 polar = vec2(atan(center.y, center.x) / 6.283185 + .5, 2.*radius);
  vec4 a = sample_baseMap(polar + vec2(scroll.x * seconds,0.));
  vec4 b = sample_overlayMap(polar + vec2(scroll.y * seconds,0.));
  float mask = smoothstep(erosion.x,erosion.x + erosion.y,sample_frameMask(maskUV).r);
  float glow = sample_glowMap(maskUV).r * sample_glowMask(maskUV).r;
  vec4 rim = tint(frameColor,rimFade * mask * a.r * a.a * b.r * b.a);
  vec4 halo = tint(glowColor,glow * fade);
  vec2 flow = sample_flowMap(card - vec2(0., seconds * .1)).rg * 2. - 1.;
  vec2 x = vec2(1.,0.), y = x.yx;
  float sprites = edge(p,vec2(0.),x,aspect,1.,flow)
                + edge(p,y,x,aspect,9.,flow)
                + edge(p,vec2(0.),y,1.,17.,flow)
                + edge(p,x*aspect,y,1.,25.,flow);
  result = over(tint(particleColor,sprites),over(rim,halo)) * fade;
}`;

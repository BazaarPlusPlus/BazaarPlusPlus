import type { SocketFxDescriptor } from '../../catalog';
import type { CardSize } from '../types';

export type SocketFxSource = {
  material(): Promise<SocketFxDescriptor>;
  texture(filename: string): Promise<Blob>;
};

const sizeKeys = { 1: 'S', 2: 'M', 3: 'L' } as const;

function srgbToLinearChannel(c: number): number {
  const clamped = Math.max(0, c);
  return clamped <= 0.04045
    ? clamped / 12.92
    : Math.pow((clamped + 0.055) / 1.055, 2.4);
}

function glFloat(n: number): string {
  const s = Number.isFinite(n) ? n.toPrecision(7) : '0.0';
  return s.includes('.') || s.includes('e') || s.includes('E') ? s : `${s}.0`;
}

function blendExpr(blend: readonly [number, number], src: string) {
  if (blend[1] === 1) {
    return blend[0] === 5
      ? `overAddStraight(${src}, acc)`
      : `overAddPremul(${src}, acc)`;
  }
  return blend[0] === 5
    ? `overStraight(${src}, acc)`
    : `overPremul(${src}, acc)`;
}

function emitScalarCurve(name: string, keys: readonly number[][]): string {
  // oxlint-disable-next-line unicorn/no-array-sort -- Older WebView2 needs sort on a copy.
  const sorted = [...keys].sort((a, b) => a[0] - b[0]);
  if (sorted.length === 1) {
    return `float ${name}(float t) { return ${glFloat(sorted[0][1])}; }`;
  }
  const lines = [
    `float ${name}(float t) {`,
    `  if (t <= ${glFloat(sorted[0][0])}) return ${glFloat(sorted[0][1])};`
  ];
  for (let i = 0; i < sorted.length - 1; i++) {
    const [t0, v0] = sorted[i];
    const [t1, v1] = sorted[i + 1];
    const span = Math.max(t1 - t0, 1e-6);
    lines.push(
      `  if (t <= ${glFloat(t1)}) return mix(${glFloat(v0)}, ${glFloat(v1)}, (t - ${glFloat(t0)}) / ${glFloat(span)});`
    );
  }
  lines.push(`  return ${glFloat(sorted[sorted.length - 1][1])};`);
  lines.push('}');
  return lines.join('\n');
}

function emitColorGradient(
  colors: readonly number[][],
  alphas: readonly number[][],
  startColor: readonly number[]
): string {
  const sc = [
    srgbToLinearChannel(startColor[0]),
    srgbToLinearChannel(startColor[1]),
    srgbToLinearChannel(startColor[2]),
    startColor[3]
  ];
  // oxlint-disable-next-line unicorn/no-array-sort -- Older WebView2 needs sort on a copy.
  const cSorted = [...colors].sort((a, b) => a[0] - b[0]);
  const cLin = cSorted.map(([t, r, g, b]) => [
    t,
    srgbToLinearChannel(r),
    srgbToLinearChannel(g),
    srgbToLinearChannel(b)
  ]);
  const colorLines = [`vec3 evalParticleRGB(float t) {`];
  if (cLin.length === 1) {
    colorLines.push(
      `  return vec3(${glFloat(cLin[0][1])}, ${glFloat(cLin[0][2])}, ${glFloat(cLin[0][3])});`
    );
  } else {
    colorLines.push(
      `  if (t <= ${glFloat(cLin[0][0])}) return vec3(${glFloat(cLin[0][1])}, ${glFloat(cLin[0][2])}, ${glFloat(cLin[0][3])});`
    );
    for (let i = 0; i < cLin.length - 1; i++) {
      const a = cLin[i];
      const b = cLin[i + 1];
      const span = Math.max(b[0] - a[0], 1e-6);
      colorLines.push(
        `  if (t <= ${glFloat(b[0])}) return mix(vec3(${glFloat(a[1])}, ${glFloat(a[2])}, ${glFloat(a[3])}), vec3(${glFloat(b[1])}, ${glFloat(b[2])}, ${glFloat(b[3])}), (t - ${glFloat(a[0])}) / ${glFloat(span)});`
      );
    }
    const last = cLin[cLin.length - 1];
    colorLines.push(
      `  return vec3(${glFloat(last[1])}, ${glFloat(last[2])}, ${glFloat(last[3])});`
    );
  }
  colorLines.push('}');
  const alphaFn = emitScalarCurve('evalParticleAlpha', alphas);
  return `${colorLines.join('\n')}
${alphaFn}
vec4 evalParticleColor(float t) {
  return vec4(evalParticleRGB(t), evalParticleAlpha(t)) * vec4(${glFloat(sc[0])}, ${glFloat(sc[1])}, ${glFloat(sc[2])}, ${glFloat(sc[3])});
}`;
}

function buildShader(fx: SocketFxDescriptor, sizeKey: 'S' | 'M' | 'L'): string {
  const { frame, glow, particles } = fx;
  const geometry = fx.sizes[sizeKey];
  const fKw = new Set(frame.keywords);
  const pKw = new Set(particles.keywords);

  const frameBaseRadial = fKw.has('_UVMODE_RADIAL');
  const frameBaseAnimate = fKw.has('_ANIMATEUVS_ON');
  const frameOv1On = fKw.has('_OVERLAY1_ON');
  const frameOv1Radial = fKw.has('_OVERLAY1UVMODE_RADIAL');
  const frameOv1Animate = fKw.has('_OVERLAY1ANIMATEUVS_ON');
  const frameOv1Alpha = fKw.has('_OVERLAY1BLENDMODE_ALPHA');
  const frameOv2Erode =
    fKw.has('_OVERLAY2_ON') &&
    (fKw.has('_OVERLAY2BLENDMODE_ERODECHANNELONLY') ||
      fKw.has('_OVERLAY2BLENDMODE_ERODE'));

  const partBaseDistort = pKw.has('_BASEDISTORTION_ON');
  const partBaseRemap = pKw.has('_BASECHANNELREMAP_MAPTOSINGLECHANNEL');
  const partBaseEdgeMask = pKw.has('_BASEEDGEMASKING_ON');
  const partOv1On = pKw.has('_OVERLAY1_ON');
  const partOv1Distort = pKw.has('_OVERLAY1DISTORTION_ON');
  const partOv1Remap = pKw.has('_OVERLAY1CHANNELREMAP_MAPTOSINGLECHANNEL');
  const partOv1VertexColors = pKw.has('_OVERLAY1VERTEXCOLORS_ON');
  const partOv2Erode =
    pKw.has('_OVERLAY2_ON') &&
    (pKw.has('_OVERLAY2BLENDMODE_ERODECHANNELONLY') ||
      pKw.has('_OVERLAY2BLENDMODE_ERODE'));
  const partOv2Remap = pKw.has('_OVERLAY2CHANNELREMAP_MAPTOSINGLECHANNEL');
  const partOv2Custom1X = pKw.has('_OVERLAY2EROSIONCUTOFFCVS_CUSTOM1X');

  const avgLife =
    0.5 * (geometry.particles.lifetime[0] + geometry.particles.lifetime[1]);
  const particleCount = Math.max(
    10,
    Math.min(18, Math.round(geometry.particles.rate * avgLife))
  );

  const layerSpecs = [
    ['frame', frame.sortOrder, 0] as const,
    ['particles', particles.sortOrder, 1] as const,
    ['glow', glow.sortOrder, 2] as const
  ];
  // oxlint-disable-next-line unicorn/no-array-sort -- Older WebView2 needs sort on a copy.
  layerSpecs.sort((a, b) => a[1] - b[1] || a[2] - b[2]);
  const orderedLayers = layerSpecs.map(([kind]) => kind);

  const layerCalls = orderedLayers
    .map((kind) => {
      if (kind === 'frame')
        return `  acc = ${blendExpr(frame.blend, 'evalFrame(qUV)')};`;
      if (kind === 'glow')
        return `  acc = ${blendExpr(glow.blend, 'evalGlow(qUV)')};`;
      return `  acc = evalParticles(acc, p, dpdx, dpdy);`;
    })
    .join('\n');

  const samplerDecls = [
    'frame_MainTex',
    'frame_OverlayTexture1',
    'frame_OverlayTexture2',
    'glow_MainTex',
    'glow_OverlayTexture1',
    'particles_MainTex',
    'particles_DistortionTexture',
    ...(partOv1On ? ['particles_OverlayTexture1'] : []),
    ...(partOv2Erode ? ['particles_OverlayTexture2'] : [])
  ]
    .map(
      (name) => `uniform sampler2D ${name};
uniform vec4 ${name}_ST;
uniform float ${name}_MipBias;`
    )
    .join('\n');

  const custom1XFn = emitScalarCurve(
    'evalCustom1X',
    geometry.particles.custom1X ?? [
      [0, 0],
      [1, 0]
    ]
  );
  const sizeCurveFn = emitScalarCurve(
    'evalParticleSize',
    geometry.particles.sizeCurve
  );
  const colorGradFn = emitColorGradient(
    geometry.particles.colorGradient.colors,
    geometry.particles.colorGradient.alphas,
    geometry.particles.startColor
  );

  const partOriented =
    Math.abs(geometry.particles.pivot[0]) > 1e-4 ||
    Math.abs(geometry.particles.pivot[1]) > 1e-4;

  // Exact port of Unity's `The Bazaar/FX/Layered Master` compiled Metal fragment shaders.
  return `#version 300 es
precision highp float;
in vec2 uv;
out vec4 result;

uniform float aspect, seconds;
uniform vec2 frameSize;

uniform vec4 frame_Color, frame_OverlayColor1, frame_OverlayColor2, frame_Layer2ChannelMask;
uniform vec2 frame_Pan, frame_Ov1Pan, frame_Ov1Offset, frame_Erosion;
uniform float frame_LocalVFXAlpha;

uniform vec4 glow_Color, glow_OverlayColor1;
uniform float glow_LocalVFXAlpha;

uniform vec4 part_Color, part_OverlayColor1, part_OverlayColor2, part_EdgeColor;
uniform vec4 part_BaseRemap, part_Ov1Remap, part_Ov2Remap, part_Layer2ChannelMask;
uniform vec2 part_DistScale, part_Ov1DistScale, part_EdgeMaskSize, part_DistPan, part_DistRot;
uniform vec2 part_Erosion, part_Lifetime, part_SizeRange, part_Tiles, part_Pivot;
uniform float part_LocalVFXAlpha;

${samplerDecls}

vec4 overPremul(vec4 src, vec4 dst) {
  return src + dst * (1.0 - clamp(src.a, 0.0, 1.0));
}

vec4 overStraight(vec4 src, vec4 dst) {
  float a = clamp(src.a, 0.0, 1.0);
  return vec4(src.rgb * a, a) + dst * (1.0 - a);
}

vec4 overAddPremul(vec4 src, vec4 dst) {
  return vec4(src.rgb + dst.rgb, clamp(src.a + dst.a, 0.0, 1.0));
}

vec4 overAddStraight(vec4 src, vec4 dst) {
  float a = clamp(src.a, 0.0, 1.0);
  return vec4(src.rgb * a + dst.rgb, clamp(a + dst.a, 0.0, 1.0));
}

vec4 applyErode(vec4 maskVal, float cutoff, float feather, vec4 channelMask) {
  float span = feather * 2.0 + 1.0;
  float hi = span * cutoff;
  float lo = hi - feather * 2.0;
  vec4 t = clamp((maskVal - lo) / max(hi - lo, 1e-6), 0.0, 1.0);
  vec4 s = t * t * (3.0 - 2.0 * t);
  return mix(vec4(1.0), s, channelMask);
}

// Analytical polar sampling matching Unity_PolarCoordinates_float (atan2(d.x, d.y)):
// safe at exact origin d == 0 and continuous across the -pi/+pi wrap seam.
vec4 sampleRadial(sampler2D tex, vec2 qUV, vec4 st, vec2 offset, float mipBias) {
  vec2 d = qUV - (0.5 + st.zw);
  float r2 = dot(d, d);
  float r = sqrt(max(r2, 1e-12));
  float angle = r2 > 1e-12 ? atan(d.x, d.y) : 0.0;
  vec2 p = vec2(r * 2.0 * st.x, angle * st.y * 0.159154937 + 0.5) + offset;
  vec2 dx = dFdx(d);
  vec2 dy = dFdy(d);
  float invR = 1.0 / max(r, 1e-4);
  float invR2 = invR * invR;
  float angScale = st.y * 0.159154937;
  vec2 dpdx = vec2(dot(d, dx) * invR * 2.0 * st.x, (d.y * dx.x - d.x * dx.y) * invR2 * angScale);
  vec2 dpdy = vec2(dot(d, dy) * invR * 2.0 * st.x, (d.y * dy.x - d.x * dy.y) * invR2 * angScale);
  float biasScale = exp2(mipBias);
  return textureGrad(tex, p, dpdx * biasScale, dpdy * biasScale);
}

vec4 evalFrame(vec2 qUV) {
  vec2 baseOff = ${frameBaseAnimate ? 'seconds * frame_Pan' : 'vec2(0.0)'};
  vec4 base = ${
    frameBaseRadial
      ? 'sampleRadial(frame_MainTex, qUV, frame_MainTex_ST, baseOff, frame_MainTex_MipBias)'
      : 'texture(frame_MainTex, qUV * frame_MainTex_ST.xy + frame_MainTex_ST.zw + baseOff, frame_MainTex_MipBias)'
  } * frame_Color;
  vec4 combined = base;
${
  frameOv1On
    ? `  vec2 ov1Off = ${frameOv1Animate ? 'seconds * frame_Ov1Pan' : 'frame_Ov1Offset'};
  vec4 ov1 = ${
    frameOv1Radial
      ? 'sampleRadial(frame_OverlayTexture1, qUV, frame_OverlayTexture1_ST, ov1Off, frame_OverlayTexture1_MipBias)'
      : 'texture(frame_OverlayTexture1, qUV * frame_OverlayTexture1_ST.xy + frame_OverlayTexture1_ST.zw + ov1Off, frame_OverlayTexture1_MipBias)'
  };
${
  frameOv1Alpha
    ? `  float ovA = ov1.a * frame_OverlayColor1.a;
  combined = vec4(mix(base.rgb, ov1.rgb * frame_OverlayColor1.rgb, ovA), clamp(base.a + ovA, 0.0, 1.0));`
    : `  combined = base + ov1 * frame_OverlayColor1;
  combined.a = clamp(combined.a, 0.0, 1.0);`
}`
    : ''
}
${
  frameOv2Erode
    ? `  vec4 maskSample = texture(frame_OverlayTexture2, qUV * frame_OverlayTexture2_ST.xy + frame_OverlayTexture2_ST.zw, frame_OverlayTexture2_MipBias);
  vec4 erode = applyErode(maskSample * frame_OverlayColor2, frame_Erosion.x, frame_Erosion.y, frame_Layer2ChannelMask);
  combined *= erode;`
    : ''
}
  return combined * frame_LocalVFXAlpha;
}

vec4 evalGlow(vec2 qUV) {
  vec4 g0 = texture(glow_MainTex, qUV * glow_MainTex_ST.xy + glow_MainTex_ST.zw, glow_MainTex_MipBias) * glow_Color;
  vec4 g1 = texture(glow_OverlayTexture1, qUV * glow_OverlayTexture1_ST.xy + glow_OverlayTexture1_ST.zw, glow_OverlayTexture1_MipBias) * glow_OverlayColor1;
  vec4 combined = g0 + g1;
  combined.a = clamp(combined.a, 0.0, 1.0);
  return combined * glow_LocalVFXAlpha;
}

${colorGradFn}
${sizeCurveFn}
${custom1XFn}

float hash1(float n) {
  return fract(sin(n) * 43758.5453123);
}

vec4 evalParticles(vec4 acc, vec2 p, vec2 dpdx, vec2 dpdy) {
  float hx = 0.5 * aspect;
  float hy = 0.5;
  float perim = 2.0 * (aspect + 1.0);
  float distAng = seconds * part_DistRot.x + part_DistRot.y;
  float distS = sin(distAng), distC = cos(distAng);
  float distBias = exp2(particles_DistortionTexture_MipBias);
  float mainBias = exp2(particles_MainTex_MipBias);
${partOv1On ? '  float ov1Bias = exp2(particles_OverlayTexture1_MipBias);' : ''}
${partOv2Erode ? '  float ov2Bias = exp2(particles_OverlayTexture2_MipBias);' : ''}

  for (int i = 0; i < ${particleCount}; i++) {
    float fi = float(i);
    float hLife = hash1(fi * 127.1 + 311.7);
    float hPhase = hash1(fi * 269.5 + 183.3);
    float life = mix(part_Lifetime.x, part_Lifetime.y, hLife);
    float cycle = floor(seconds / life + hPhase);
    float age = fract(seconds / life + hPhase);

    vec4 vColor = evalParticleColor(age);
    float sizeFactor = evalParticleSize(age);
    if (sizeFactor <= 1e-4 || (vColor.a <= 1e-4 && max(vColor.r, max(vColor.g, vColor.b)) <= 1e-4)) continue;

    float sPos = hash1(fi * 19.7 + cycle * 97.3 + 11.1);
    float sSize = hash1(fi * 53.3 + cycle * 131.7 + 23.7);
    float sRot = hash1(fi * 89.1 + cycle * 173.9 + 41.3);
    float sTile = hash1(fi * 149.9 + cycle * 211.3 + 7.9);

    // Distribute emitters evenly around all four card edges proportional to edge length.
    float distAlong = fract((fi + 0.15 + 0.7 * sPos) / ${glFloat(particleCount)}) * perim;
    vec2 origin;
    vec2 normal;
    if (distAlong < aspect) {
      origin = vec2(-hx + distAlong, hy);
      normal = vec2(0.0, 1.0);
    } else if (distAlong < aspect + 1.0) {
      origin = vec2(hx, hy - (distAlong - aspect));
      normal = vec2(1.0, 0.0);
    } else if (distAlong < 2.0 * aspect + 1.0) {
      origin = vec2(hx - (distAlong - aspect - 1.0), -hy);
      normal = vec2(0.0, -1.0);
    } else {
      origin = vec2(-hx, -hy + (distAlong - 2.0 * aspect - 1.0));
      normal = vec2(-1.0, 0.0);
    }

    float maxMargin = min(0.095, 0.095 * aspect);
    float baseScale = mix(part_SizeRange.x, part_SizeRange.y, sSize) / max(frameSize.y, 1.0);
    float pSz = ${
      partOriented
        ? 'clamp(baseScale * sizeFactor * 0.34, 0.05, max(0.17, maxMargin * 1.9))'
        : 'clamp(baseScale * max(sizeFactor, 0.45) * 0.44, 0.12, max(0.26, maxMargin * 2.8))'
    };

    // Keep particle anchors within the 10% canvas bleed so flames and mist never clip at the edge.
    vec2 drift = normal * (${partOriented ? '0.006 + 0.014 * age' : '0.01 + 0.016 * age'}) + vec2(0.0, ${partOriented ? '0.012' : '0.01'} * age * (1.0 - max(normal.y, 0.0)));
    vec2 center = origin + drift;
    vec2 delta = p - center;
    float bound = pSz * 0.95;
    if (dot(delta, delta) > bound * bound) continue;

    float rot = ${
      partOriented
        ? 'atan(normal.x, normal.y) + (sRot - 0.5) * 0.45'
        : 'sRot * 6.2831853'
    };
    float cr = cos(rot), sr = sin(rot);
    mat2 invRot = mat2(cr, sr, -sr, cr);
    vec2 local = (invRot * delta) / pSz + 0.5 - part_Pivot * 0.16;
    if (any(lessThan(local, vec2(0.0))) || any(greaterThan(local, vec2(1.0)))) continue;

    float tileIdx = floor(sTile * part_Tiles.x * part_Tiles.y);
    vec2 tile = vec2(mod(tileIdx, part_Tiles.x), part_Tiles.y - 1.0 - floor(tileIdx / part_Tiles.x));
    vec2 tileMin = tile / part_Tiles;
    vec2 tileMax = (tile + 1.0) / part_Tiles;
    vec2 atlasUV = (tile + local) / part_Tiles;

    vec2 dLocalDx = (invRot * dpdx) / pSz;
    vec2 dLocalDy = (invRot * dpdy) / pSz;
    vec2 dAtlasDx = dLocalDx / part_Tiles;
    vec2 dAtlasDy = dLocalDy / part_Tiles;

    vec2 dist = vec2(0.0);
${
  partBaseDistort || partOv1Distort
    ? `    vec2 dBase = atlasUV * particles_DistortionTexture_ST.xy + particles_DistortionTexture_ST.zw - 0.5;
    vec2 dRotUV = vec2(distC * dBase.x + distS * dBase.y, -distS * dBase.x + distC * dBase.y) + 0.5 + seconds * part_DistPan;
    mat2 dRotMat = mat2(distC, -distS, distS, distC);
    vec2 dDistDx = (dRotMat * (dAtlasDx * particles_DistortionTexture_ST.xy)) * distBias;
    vec2 dDistDy = (dRotMat * (dAtlasDy * particles_DistortionTexture_ST.xy)) * distBias;
    dist = textureGrad(particles_DistortionTexture, dRotUV, dDistDx, dDistDy).xy - 0.5;`
    : ''
}
    vec2 uv0 = clamp(
      atlasUV * particles_MainTex_ST.xy + particles_MainTex_ST.zw${partBaseDistort ? ' + dist * part_DistScale' : ''},
      tileMin + vec2(0.002),
      tileMax - vec2(0.002)
    );
    vec4 s0 = textureGrad(particles_MainTex, uv0, dAtlasDx * particles_MainTex_ST.xy * mainBias, dAtlasDy * particles_MainTex_ST.xy * mainBias);
${partBaseRemap ? `    float baseVal = dot(s0, part_BaseRemap);` : ''}
${
  partBaseEdgeMask
    ? `    vec2 em = clamp((0.5 - abs(local - 0.5)) / max(part_EdgeMaskSize, vec2(1e-5)), 0.0, 1.0);
    em = em * em * (3.0 - 2.0 * em);
    vec4 baseTint = mix(part_EdgeColor, part_Color, em.x * em.y);`
    : `    vec4 baseTint = part_Color;`
}
    vec4 baseCol = ${partBaseRemap ? 'baseVal * baseTint' : 's0 * baseTint'};
${
  partOv1On
    ? `    vec2 uv1 = clamp(
      atlasUV * particles_OverlayTexture1_ST.xy + particles_OverlayTexture1_ST.zw${partOv1Distort ? ' + dist * part_Ov1DistScale' : ''},
      tileMin + vec2(0.002),
      tileMax - vec2(0.002)
    );
    vec4 s1 = textureGrad(particles_OverlayTexture1, uv1, dAtlasDx * particles_OverlayTexture1_ST.xy * ov1Bias, dAtlasDy * particles_OverlayTexture1_ST.xy * ov1Bias);
    vec4 ov1Col = ${partOv1Remap ? 'dot(s1, part_Ov1Remap) * part_OverlayColor1' : 's1 * part_OverlayColor1'};
    vec4 pCol = baseCol * vColor + ov1Col;
    pCol.a = clamp(pCol.a, 0.0, 1.0);
${partOv1VertexColors ? '    pCol *= vColor;' : ''}`
    : `    vec4 pCol = baseCol * vColor;`
}
${
  partOv2Erode
    ? `    vec2 uv2 = clamp(
      atlasUV * particles_OverlayTexture2_ST.xy + particles_OverlayTexture2_ST.zw,
      tileMin + vec2(0.002),
      tileMax - vec2(0.002)
    );
    vec4 s2 = textureGrad(particles_OverlayTexture2, uv2, dAtlasDx * particles_OverlayTexture2_ST.xy * ov2Bias, dAtlasDy * particles_OverlayTexture2_ST.xy * ov2Bias);
    vec4 mask2 = ${partOv2Remap ? 'dot(s2, part_Ov2Remap) * part_OverlayColor2' : 's2 * part_OverlayColor2'};
    float cutoff = part_Erosion.x${partOv2Custom1X ? ' + evalCustom1X(age)' : ''};
    pCol *= applyErode(mask2, cutoff, part_Erosion.y, part_Layer2ChannelMask);`
    : ''
}
    pCol *= part_LocalVFXAlpha;
    acc = ${blendExpr(particles.blend, 'pCol')};
  }
  return acc;
}

vec3 linearToSrgb(vec3 color) {
  color = max(color, vec3(0.0));
  vec3 low = 12.92 * color;
  vec3 high = 1.055 * pow(color, vec3(1.0 / 2.4)) - 0.055;
  return mix(low, high, step(vec3(0.0031308), color));
}

void main() {
  // Canvas covers 120% x 120% of the card box (card edges sit at uv in [0.0833, 0.9167]).
  // Map the frame/glow quad so FX_Mask_02_T and FX_Mask_GoldCardFrame_3_1 rings protrude
  // cleanly around all four Tier borders while reaching zero before the canvas edge.
  vec2 quadScale = vec2(0.91, clamp(0.99 * (3.5 / max(frameSize.y, 1e-4)), 0.94, 0.99));
  vec2 qUV = (uv - 0.5) * quadScale + 0.5;
  vec2 card = (uv - 0.5) * 1.2;
  vec2 p = card * vec2(aspect, 1.0);
  vec2 dpdx = dFdx(p);
  vec2 dpdy = dFdy(p);

  vec4 acc = vec4(0.0);
${layerCalls}

  // Guarantee the outermost pixel ring fades cleanly to 0 at any canvas resolution.
  vec2 px = max(fwidth(uv), vec2(1e-4));
  float edgePx = min(min(uv.x / px.x, (1.0 - uv.x) / px.x), min(uv.y / px.y, (1.0 - uv.y) / px.y));
  float edgeFade = smoothstep(0.75, 2.5, edgePx);
  acc *= edgeFade;

  result = vec4(linearToSrgb(clamp(acc.rgb, 0.0, 1.0)), clamp(acc.a, 0.0, 1.0));
}`;
}

export function socketPass(fx: SocketFxDescriptor, size: CardSize) {
  const sizeKey = sizeKeys[size];
  const geometry = fx.sizes[sizeKey];
  const { frame, glow, particles } = fx;
  const fTex = frame.textures;
  const gTex = glow.textures;
  const pTex = particles.textures;
  const fCol = frame.colors;
  const fVal = frame.values;
  const gCol = glow.colors;
  const gVal = glow.values;
  const pCol = particles.colors;
  const pVal = particles.values;
  const textures: Record<
    string,
    SocketFxDescriptor['frame']['textures']['_MainTex']
  > = {
    frame_MainTex: fTex['_MainTex'],
    frame_OverlayTexture1: fTex['_OverlayTexture1'],
    frame_OverlayTexture2: fTex['_OverlayTexture2'],
    glow_MainTex: gTex['_MainTex'],
    glow_OverlayTexture1: gTex['_OverlayTexture1'],
    particles_MainTex: pTex['_MainTex'],
    particles_DistortionTexture: pTex['_DistortionTexture']
  };
  if (pTex['_OverlayTexture1']) {
    textures.particles_OverlayTexture1 = pTex['_OverlayTexture1'];
  }
  if (pTex['_OverlayTexture2']) {
    textures.particles_OverlayTexture2 = pTex['_OverlayTexture2'];
  }
  return {
    shader: buildShader(fx, sizeKey),
    textures,
    values: {
      frameSize: geometry.frameSize,
      frame_Color: fCol['_Color'],
      frame_OverlayColor1: fCol['_OverlayColor1'],
      frame_OverlayColor2: fCol['_OverlayColor2'],
      frame_Layer2ChannelMask: fCol['_Layer2ChannelMask'],
      frame_Pan: [fVal['_UPan'], fVal['_VPan']],
      frame_Ov1Pan: [fVal['_Overlay1UPan'], fVal['_Overlay1VPan']],
      frame_Ov1Offset: [fVal['_Overlay1UOffset'], fVal['_Overlay1VOffset']],
      frame_Erosion: [fVal['_Layer2Cutoff'], fVal['_Layer2Feather']],
      frame_LocalVFXAlpha: fVal['_LocalVFXAlpha'],
      glow_Color: gCol['_Color'],
      glow_OverlayColor1: gCol['_OverlayColor1'],
      glow_LocalVFXAlpha: gVal['_LocalVFXAlpha'],
      part_Color: pCol['_Color'],
      part_OverlayColor1: pCol['_OverlayColor1'],
      part_OverlayColor2: pCol['_OverlayColor2'],
      part_EdgeColor: pCol['_EdgeColor'],
      part_BaseRemap: pCol['_BaseRemapRGBA'],
      part_Ov1Remap: pCol['_Overlay1RemapRGBA'],
      part_Ov2Remap: pCol['_Overlay2RemapRGBA'],
      part_Layer2ChannelMask: pCol['_Layer2ChannelMask'],
      part_DistScale: [pVal['_UScale'], pVal['_VScale']],
      part_Ov1DistScale: [pVal['_Overlay1UScale'], pVal['_Overlay1VScale']],
      part_EdgeMaskSize: [pVal['_EdgeMaskUSize'], pVal['_EdgeMaskVSize']],
      part_DistPan: [pVal['_DistortionUPan'], pVal['_DistortionVPan']],
      part_DistRot: [
        pVal['_DistortionRotatorSpeed'],
        pVal['_DistortionInitialRotation']
      ],
      part_Erosion: [pVal['_Layer2Cutoff'], pVal['_Layer2Feather']],
      part_Lifetime: geometry.particles.lifetime,
      part_SizeRange: geometry.particles.size,
      part_Tiles: geometry.particles.tiles,
      part_Pivot: geometry.particles.pivot,
      part_LocalVFXAlpha: pVal['_LocalVFXAlpha']
    }
  };
}

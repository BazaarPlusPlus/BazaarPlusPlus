import { cellular } from './cellular';

export default `${cellular}
uniform sampler2D _TemperedCrystal, _OffsetMask, _TriangleTex;
uniform vec4 _OffsetMask_ST;
uniform float _OutlineTempered;
vec3 effect() {
  float mask = texture(_EnchantmentMask, uv).g;
  float back = background(mask);
  vec3 art = texture(_MainTex, uv).rgb;
  // Keep the crystal scale in card space and let the material repeat the texture.
  vec2 crystalUV = uv * vec2(2.7 * aspect, 2.7)
                 + vec2(0.5 * (1.0 - aspect), 0.025 * seconds);
  float crystal = texture(_TemperedCrystal, crystalUV).r;
  float pulse = max(0.0, sin((0.5 * uv.x + crystal) * 3.0 + 1.4 * seconds));
  vec3 gold = vec3(1.0, 0.76, 0.18);
  art += (1.0 - back) * gold * (0.19 * pow(pulse * crystal, 1.6));
  float outline = glow(mask) * min(0.32 * _OutlineTempered, 1.0);
  art += gold * (outline * (0.25 + 0.52 * (outline > 0.0 ? cellularLight() : 0.0)) + 0.25 * absorption(mask));
  vec3 offset = texture(_OffsetMask, uv * _OffsetMask_ST.xy + _OffsetMask_ST.zw).rgb;
  vec2 p = rotateUV(12.5 * (uv - offset.rg) * vec2(aspect, 1.0),
                    3.0 * (offset.b - 0.5) * seconds);
  float flash = sin(dot(offset, vec3(10)) + 0.57 * seconds);
  float width = smoothstep(0.84, 1.0, flash);
  vec3 triangle = textureLod(_TriangleTex, vec2(p.x / max(width, 0.02), p.y) + 0.5, 0.0).rgb;
  vec3 facets = triangle.g * vec3(0.75, 0.53, 0.29) * width * width;
  facets += (triangle.r + triangle.b * width) * vec3(0.36, 0.23, 0.09) * width;
  return art + back * facets * 0.65;
}`;

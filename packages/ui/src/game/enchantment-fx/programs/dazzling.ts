export default `uniform sampler2D _DazzlingGlintMap, _DazzlingStar2;
uniform float _ShimmerScale, _ShimmerUOffset, _ShimmerVOffset;
vec3 effect() {
  vec2 mask = texture(_EnchantmentMask, uv).gb;
  float back = background(mask.x);
  float rim = absorption(mask.x) + glow(mask.x);
  float pulse = 0.30 + 0.70 * (0.5 * (sin(seconds * 1.3) + 1.0));
  float highlight = smoothstep(0.55, 1.0, rim);
  vec2 position = (uv + _AbsorptionMaskMax * vec2(65, 91) - 0.5) * vec2(aspect, 1);
  vec3 glint = texture(_DazzlingGlintMap,
                       position * _ShimmerScale + vec2(_ShimmerUOffset, _ShimmerVOffset) + 0.5)
                   .rgb;
  float flash = min(1.0, glint.b * 100.0);
#ifndef SHIMMER_DEBUG
  flash *= 0.25 + 0.75 * pow(0.5 + 0.5 * sin(seconds * 3.8 + glint.b * 12.0), 2.0);
#endif
  vec3 tint = vec3(1.0, 0.96, 0.82);
  vec3 art = texture(_MainTex, uv).rgb;
  vec3 stars = texture(_DazzlingStar2, glint.rg).rgb * flash * mix(0.90, 1.45, back);
  vec3 sheen = tint * (stars + mask.y * 0.25 * pulse);
  return art + sheen + highlight * vec3(0.12, 0.11, 0.08);
}`;

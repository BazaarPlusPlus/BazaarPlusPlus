export default `uniform float _RandomnessWiggle;
uniform sampler2D _Shared_Smoke;
uniform sampler2D _DazzlingGlintMap;
uniform sampler2D _HeartTexture;
uniform sampler2D _NewSmoke;
uniform sampler2D _Mossy_OuterFlare;
vec3 effect() {
  vec2 p = polar((uv - 0.5) * vec2(aspect, 1.0)) * vec2(1.4, 1);
  vec3 smoke = texture(_Shared_Smoke, p - seconds * 0.15).rgb *
               texture(_Shared_Smoke, p * vec2(2, 1) - seconds * 0.15).rgb;
  vec2 mask = texture(_EnchantmentMask, uv).rg;
  float outside = background(mask.g);
  float rim = absorption(mask.g) + glow(mask.g);
  vec3 base = mix(texture(_MainTex, uv).rgb, vec3(0.165, 0.86, 0.23),
                  clamp(smoke * 1.42 * rim, 0.0, 0.73));
  vec3 mist = texture(_NewSmoke, p - seconds * 0.075).rgb;
  vec3 pulse = texture(_Shared_Smoke, p - seconds * 0.075).rgb * mist * mask.r * outside *
               (0.30 + 0.55 * (sin(seconds * 2.6) + 1.0));
  base = mix(base, vec3(0.22, 0.86, 0.45), clamp(pulse, 0.0, 0.72));
  vec2 seed = uv * 0.9 + _AbsorptionMaskMax * vec2(39, 91) + _RandomnessWiggle;
  vec3 glint = textureLod(_DazzlingGlintMap, cardUV(seed), 0.0).rgb;
  float flash = max(0.0, (sin(seconds * 1.0 + glint.b * 10.0) - 0.25) / 0.75) *
                min(1.0, glint.b * 100.0) * texture(_HeartTexture, glint.rg).r;
  vec3 heart = vec3(0.22, 0.90, 0.41);
  base = mix(base, heart, 0.55 * flash) + heart * flash * 0.65;
  vec2 flareUV = polar(flarePosition()) * vec2(1, 2) - vec2(seconds * 0.2, 0);
  vec3 flare = smoothstep(vec3(0.18), vec3(1.75), texture(_Mossy_OuterFlare, flareUV).rgb);
  return base + flare * mist * outside * vec3(0.66, 1.25, 0.54);
}`;

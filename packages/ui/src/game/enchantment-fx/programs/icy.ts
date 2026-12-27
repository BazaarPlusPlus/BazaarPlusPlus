import { cellular } from './cellular';

export default `${cellular}
uniform sampler2D _IcyOverlayNoise, _IcyShards;
uniform float _IceCrystalsScale, _CrystalUOffset, _CrystalVOffset;
vec3 effect() {
  float mask = texture(_EnchantmentMask, uv).g;
  float backdrop = background(mask);
  float absorptionWeight = absorption(mask);
  vec3 art = texture(_MainTex, uv).rgb;
  // Unity rotates the overlay in card space at 0.004 radians per second. Its alpha
  // is multiplied by the absorption rim, so the card art stays sharp away from frost.
  float angle = seconds * 0.004;
  vec2 noiseUV = rotateUV(cardUV(uv) - 0.5, angle) + 0.5;
  vec4 frost = texture(_IcyOverlayNoise, noiseUV);
  vec3 frostTint = frost.rgb * vec3(1.16492605, 1.704059, 1.91445196);
  float frostMix = clamp(absorptionWeight * frost.a, 0.0, 1.0);
  art = mix(art, frostTint, frostMix);
  // Unity adds its cool tint only to the masked backdrop, then composites shards at
  // their authored alpha.
  art += mask * vec3(0.286556602, 0.650158703, 0.75) * backdrop;
  // Place the ice shards using the material's crystal scale and seed.
  float bob = (sin(seconds * 0.5) + 1.0) * 0.04875 - 0.04875;
  vec2 seed = vec2(_AbsorptionMaskMax * 65.0, _AbsorptionMaskMax * 91.0 + bob);
  vec2 shardUV = (cardUV(uv) + seed - 0.5) * (_IceCrystalsScale + 0.35)
               + vec2(_CrystalUOffset, _CrystalVOffset) + 0.5;
  vec4 shards = texture(_IcyShards, shardUV);
  float light = shards.a > 0.0 ? cellularLight() : 0.0;
  vec3 shardColor = shards.rgb + 0.90 * light * vec3(1.0);
  return mix(art, shardColor, shards.a);
}`;

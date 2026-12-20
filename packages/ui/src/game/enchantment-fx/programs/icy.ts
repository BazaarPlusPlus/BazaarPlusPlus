import { cellular } from './cellular';

export default `${cellular}
uniform sampler2D _IcyOverlayNoise, _IcyShards;
uniform float _IceCrystalsScale, _CrystalUOffset, _CrystalVOffset;
vec3 effect() {
  vec2 maskChannels = texture(_EnchantmentMask, uv).rg;
  float mask = maskChannels.g;
  float absorptionWeight = absorption(mask);
  float light = cellularLight();
  vec3 art = texture(_MainTex, uv).rgb;
  // Unity rotates the overlay in unscaled UV space at 0.004 radians per second. Its
  // alpha is multiplied by the packed mask channel, so the card art stays sharp away
  // from the actual frost layer.
  float angle = seconds * 0.004;
  float c = cos(angle), s = sin(angle);
  vec2 noiseUV = vec2(dot(uv, vec2(c, s)), dot(uv, vec2(-s, c)));
  vec4 frost = texture(_IcyOverlayNoise, noiseUV);
  vec3 frostTint = frost.rgb * vec3(1.16492605, 1.704059, 1.91445196);
  float frostMix = clamp(absorptionWeight * frost.a, 0.0, 1.0);
  art = mix(art, frostTint, frostMix);
  // Unity adds its cool tint across the mask, reduced by the same absorption
  // weight used by the overlay, then composites shards at their authored alpha.
  art += mask * vec3(0.286556602, 0.650158703, 0.75) * (1.0 - absorptionWeight);
  // Place the ice shards using the material's crystal scale and seed.
  float bob = (sin(seconds * 0.5) + 1.0) * 0.04875 - 0.04875;
  vec2 seed = vec2(_AbsorptionMaskMax * 65.0, _AbsorptionMaskMax * 91.0 + bob);
  vec2 shardUV = (uv + seed - 0.5) * (_IceCrystalsScale + 0.35)
               + vec2(_CrystalUOffset, _CrystalVOffset) + 0.5;
  vec4 shards = texture(_IcyShards, shardUV);
  vec3 shardColor = shards.rgb + 0.90 * light * vec3(1.0);
  return mix(art, shardColor, shards.a);
}`;

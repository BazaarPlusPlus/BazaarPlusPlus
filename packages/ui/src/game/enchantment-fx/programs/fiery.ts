import { flow } from './flow';

export default flow +
  `vec3 effect() {
  Flame f = flame();
  vec4 levels = clamp((f.heat - vec4(0.22, 0.56, 0.79, 0.91)) *
                          vec4(2.766047, 4.544523, 10.03652, 17.29769),
                      0.0, 1.0);
  // Warm the flame edge and rim, with amber reserved for the hottest core.
  vec3 ramp = mix(vec3(0.47, 0.025, 0.003), vec3(0.96, 0.08, 0.008), levels.x);
  ramp = mix(ramp, vec3(1.0, 0.21, 0.014), levels.y);
  ramp = mix(ramp, vec3(1.0, 0.40, 0.028), levels.z);
  ramp = mix(ramp, vec3(1.0, 0.67, 0.18), levels.w);
  vec3 base = tintFlame(f, ramp, vec3(1.0, 4.252336, 100000.0), vec3(0.84, 0.22, 0.025), 0.84);
  vec2 pos = center() * vec2(aspect, 1.0);
  float sparks = spark(uv * vec2(1, 2) + pos + vec2(-0.75, 2), vec2(0.3, 12), -0.14) +
                 spark(uv * vec2(4, 8) + pos + vec2(-3.75, 3), vec2(0.1, 12), -0.28);
  vec3 sparkColor = vec3(0.76, 0.065, 0.003) +
                    clamp(sparks * 4.58458, 0.0, 1.0) * vec3(0.22, 0.06, 0.009);
  vec3 steps = clamp((sparks - vec3(0.20, 0.56, 0.86)) *
                         vec3(2.625848, 3.404298, 9.316030),
                     0.0, 1.0);
  sparkColor = mix(sparkColor, vec3(0.98, 0.25, 0.018), steps.x);
  sparkColor = mix(sparkColor, vec3(1.0, 0.43, 0.035), steps.y);
  sparkColor = mix(sparkColor, vec3(1.0, 0.68, 0.11), steps.z);
  float sparkFade = mix(0.30, 1.0, smoothstep(_ShinyGlintHeight * 0.70, 1.0, uv.y));
  float sparkLayer = mix(0.32, 1.0, background(f.mask));
  return mix(base, sparkColor, clamp(sparks * 1.18 * sparkFade * sparkLayer, 0.0, 0.76));
}`;

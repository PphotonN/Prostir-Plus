// Aurora: curtains of light over a starry night; the sky shifts a little with the mouse.
void mainImage(out vec4 o, in vec2 fc){
  vec2 uv = fc / iResolution.xy;
  vec2 m = mouseN();
  vec2 p = (fc - 0.5 * iResolution.xy) / iResolution.y + m * vec2(0.25, 0.12);
  float t = iTime * 0.15;
  vec3 col = mix(uSky * 0.4, uSky, uv.y);
  // stars, two depths for parallax
  float threshold = 1.0 - 0.03 * uStars;
  for (int k = 0; k < 2; k++) {
    vec2 q = (p + m * 0.05 * float(k + 1)) * (60.0 + 50.0 * float(k));
    vec2 id = floor(q); float s = hash(id + float(k) * 7.0);
    float tw = 0.6 + 0.4 * sin(iTime * (1.0 + 3.0 * s) + s * 40.0);
    col += vec3(0.9, 0.95, 1.0) * smoothstep(0.9, 1.0, 1.0 - length(fract(q) - 0.5) * 2.0) * step(threshold, s) * tw;
  }
  // curtains: layers of bent, noisy ribbons rising from a wavy base line
  for (int i = 0; i < 10; i++) {
    if (i >= uLayers) break;
    float fi = float(i);
    float base = uHeight + 0.12 * fi + 0.12 * sin(p.x * 1.3 + t * 2.0 + fi) + 0.18 * fbm(vec2(p.x * 0.8 + fi * 3.1, t + fi));
    float y = p.y - base + 0.25;
    float rib = exp(-max(y, 0.0) * 4.0) * smoothstep(-0.02, 0.06, y);
    float streak = 0.55 + 0.45 * fbm(vec2(p.x * 9.0 + fi * 11.0, t * 3.0));
    vec3 tint = mix(uColorLow, uColorHigh, clamp(y * 2.0 + fi * 0.08, 0.0, 1.0));
    col += tint * rib * streak * max(0.55 - fi * 0.05, 0.1) * uIntensity;
  }
  col += uColorLow * 0.05 * (1.0 - uv.y);
  o = vec4(1.0 - exp(-col * 1.6), 1.0);
}

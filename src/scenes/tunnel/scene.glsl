// Tunnel: a flight down a ring tunnel of glowing lines; it steers towards the mouse.
void mainImage(out vec4 o, in vec2 fc){
  vec2 uv = (fc - 0.5 * iResolution.xy) / iResolution.y;
  vec2 m = mouseN();
  uv -= m * 0.3;
  float t = iTime;
  float r = max(length(uv), 0.001), a = atan(uv.y, uv.x);
  float depth = 0.4 / r + t * uFlight;
  vec2 cell = vec2(a / 6.2831 * float(uSegments) + t * 0.05, depth * 2.0);
  // Soft lines that never get thinner than a pixel; where rings crowd closer than that (deep in the
  // tunnel) they blend into an even glow instead of shimmering. The angle's pixel size is worked out
  // directly: fwidth() would jump at the seam where atan() wraps round.
  vec2 d = 0.5 - abs(fract(cell) - 0.5);
  vec2 fw = vec2(float(uSegments) / 6.2831 * 1.4 / (r * iResolution.y), max(fwidth(cell.y), 1e-4));
  vec2 l = 1.0 - smoothstep(vec2(0.0), uLineWidth + fw, d);
  l = mix(l, vec2(uLineWidth), smoothstep(0.2, 0.7, fw));
  float line = max(l.x, l.y);
  vec3 tint;
  if (uRainbow) {
    float hue = fract(floor(depth * 2.0) * 0.07 + t * 0.02 + uHue);
    tint = 0.6 + 0.4 * cos(6.2831 * (hue + vec3(0.0, 0.33, 0.67)));
  } else {
    tint = uColor;
  }
  float fog = smoothstep(0.02, 0.7, r); // the far end fades into the dark
  vec3 col = tint * (line * 1.5 + 0.05) * fog;
  col += uCore * 0.012 * uGlow / (r + 0.03);
  o = vec4(1.0 - exp(-col * 1.5), 1.0);
}

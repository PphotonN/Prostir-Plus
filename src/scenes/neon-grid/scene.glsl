// Neon grid: a retro sun over an endless glowing grid; the view tilts with the mouse.
void mainImage(out vec4 o, in vec2 fc){
  vec2 uv = (fc - 0.5 * iResolution.xy) / iResolution.y;
  vec2 m = mouseN();
  float t = iTime;
  float horizon = 0.02 - m.y * 0.15;
  vec3 col;
  if (uv.y > horizon) {
    float y = uv.y - horizon;
    col = mix(uSkyHorizon, uSkyTop, smoothstep(0.0, 0.45, y));
    vec2 sp = uv - vec2(m.x * 0.3, horizon + uSunSize * 0.8);
    float sun = smoothstep(uSunSize, uSunSize - 0.005, length(sp));
    float bandEdge = sin((sp.y + 0.2) * 90.0 - t * 2.0) + (sp.y + 0.05) * 14.0;
    float bands = uSunBands ? clamp(bandEdge / max(fwidth(bandEdge), 1e-4) + 0.5, 0.0, 1.0) : 1.0; // anti-aliased stripes
    col = mix(col, mix(uSunTop, uSunBottom, smoothstep(0.15, -0.15, sp.y)), sun * bands);
    col += uSunBottom * 0.003 / (abs(length(sp) - uSunSize) + 0.02);
  } else {
    float y = horizon - uv.y;
    vec2 g = vec2((uv.x - m.x * 0.6) / y * uDensity, 1.0 / y * uDensity + t * uGridSpeed);
    // Lines a pixel or two wide at any distance; where they crowd closer than a pixel apart
    // (towards the horizon) they blend into their average glow instead of shimmering.
    vec2 d = 0.5 - abs(fract(g) - 0.5);          // distance to the nearest line, in cells
    vec2 fw = max(fwidth(g), vec2(1e-4));
    vec2 l = 1.0 - smoothstep(0.05 - 0.5 * fw, 0.05 + fw, d);
    vec2 crowd = smoothstep(0.2, 0.7, fw);
    l = mix(l, vec2(0.1 + fw * 0.0), crowd);
    float line = max(l.x, l.y);
    col = uGround + uGridColor * line * smoothstep(0.0, 0.25, y) * 1.2;
    col += uGridColor * 0.6 * exp(-y * 12.0) * 0.5;
  }
  o = vec4(col, 1.0);
}

// Waves: an evening sea under a low sun. Raymarched height field; the camera drifts forward and
// turns with the mouse.
float sea(vec2 p, float t){
  float h = 0.0, a = 0.55; vec2 d = vec2(1.0, 0.3);
  for (int i = 0; i < 5; i++) { h += a * sin(dot(p, d) * 0.8 + t * (0.6 + 0.15 * float(i))); d = mat2(0.8, -0.6, 0.6, 0.8) * d * 1.7; a *= 0.48; }
  return (h * 0.35 + 0.25 * fbm(p * 0.25 + t * 0.05)) * uWaveHeight;
}
vec3 skyAt(vec3 rd, vec3 sun){
  vec3 sky = mix(uSkyHorizon, uSkyTop, smoothstep(-0.05, 0.45, rd.y));
  float s = max(dot(rd, sun), 0.0);
  return sky + uSunColor * (pow(s, 220.0) * 2.0 + pow(s, 8.0) * 0.3 * uGlow);
}
void mainImage(out vec4 o, in vec2 fc){
  vec2 uv = (fc - 0.5 * iResolution.xy) / iResolution.y;
  vec2 m = mouseN();
  float t = iTime;
  vec3 ro = vec3(t * 0.6, uCameraHeight + m.y * 0.6, 0.0);
  float yaw = m.x * 0.6;
  vec3 fw = normalize(vec3(sin(yaw), -0.12 - m.y * 0.1, cos(yaw)));
  vec3 rt = normalize(cross(vec3(0, 1, 0), fw)), up = cross(fw, rt);
  vec3 rd = normalize(fw + uv.x * rt + uv.y * up);
  vec3 sun = normalize(vec3(sin(yaw) * 0.3, uSunHeight, 1.0));
  vec3 col = skyAt(rd, sun);
  if (rd.y < 0.0) {
    float d = 0.0, h = 0.0; vec3 p = ro;
    for (int i = 0; i < 70; i++) { p = ro + rd * d; h = p.y - sea(p.xz, t); if (h < 0.002 * d) break; d += h * 0.7; if (d > 60.0) break; }
    vec2 e = vec2(0.02 * d + 0.01, 0.0);
    vec3 n = normalize(vec3(sea(p.xz - e.xy, t) - sea(p.xz + e.xy, t), 2.0 * e.x, sea(p.xz - e.yx, t) - sea(p.xz + e.yx, t)));
    vec3 r = reflect(rd, n);
    float fres = pow(1.0 - max(dot(n, -rd), 0.0), 4.0);
    vec3 water = mix(uWater, skyAt(r, sun), 0.25 + 0.75 * fres);
    col = mix(water, skyAt(rd, sun), smoothstep(10.0, 60.0, d));
  }
  col = 1.0 - exp(-col * 1.25); // soft highlights instead of clipped ones
  o = vec4(col * (1.0 - 0.25 * dot(uv, uv)), 1.0);
}

// Droplets: glossy blobs that melt into each other; the nearest one follows the mouse.
float smin(float a, float b, float k){ float h = clamp(0.5 + 0.5 * (b - a) / k, 0.0, 1.0); return mix(b, a, h) - k * h * (1.0 - h); }
vec3 blobPos(int i, float t){ float f = float(i);
  return vec3(sin(t * 0.37 + f * 1.7) * 1.4, cos(t * 0.29 + f * 2.3) * 0.9, sin(t * 0.21 + f * 0.9) * 0.8); }
float map(vec3 p, float t, vec3 pull){
  float d = length(p - pull) - 0.55 * uSize;
  for (int i = 0; i < 12; i++) {
    if (i >= uCount) break;
    d = smin(d, length(p - blobPos(i, t)) - (0.45 + 0.12 * sin(t + float(i))) * uSize, uMelt);
  }
  return d;
}
void mainImage(out vec4 o, in vec2 fc){
  vec2 uv = (fc - 0.5 * iResolution.xy) / iResolution.y;
  float t = iTime * 0.8;
  vec2 m = mouseN();
  vec3 pull = vec3(m.x * 4.0, m.y * 2.4, 0.3);
  vec3 ro = vec3(0, 0, 5.0), rd = normalize(vec3(uv, -1.6));
  // March, remembering how close the ray came to a blob for the smooth (anti-aliased) edge.
  float d = 0.0, closest = 1e9, closestD = 0.0; vec3 p = ro; bool hit = false;
  for (int i = 0; i < 80; i++) {
    p = ro + rd * d; float h = map(p, t, pull);
    if (h / d < closest) { closest = h / d; closestD = d; }
    if (h < 0.001) { hit = true; break; }
    d += h; if (d > 12.0) break;
  }
  vec3 col = uBackground * (0.8 + 0.4 * (uv.y + 0.5)) + 0.04 * fbm(uv * 3.0 + t * 0.1);
  // Coverage of this pixel: full on a hit, fading over about one pixel at the silhouette.
  float pixel = 1.0 / (1.6 * iResolution.y); // angle of one pixel for this camera
  float cover = hit ? 1.0 : 1.0 - smoothstep(0.0, 2.0 * pixel, closest);
  if (cover > 0.0) {
    if (!hit) p = ro + rd * closestD;
    vec2 e = vec2(0.002, 0);
    vec3 n = normalize(vec3(map(p + e.xyy, t, pull) - map(p - e.xyy, t, pull), map(p + e.yxy, t, pull) - map(p - e.yxy, t, pull), map(p + e.yyx, t, pull) - map(p - e.yyx, t, pull)));
    vec3 l = normalize(vec3(0.6, 0.8, 0.6));
    float diff = max(dot(n, l), 0.0), spec = pow(max(dot(reflect(-l, n), -rd), 0.0), 48.0);
    float fres = pow(1.0 - max(dot(n, -rd), 0.0), 3.0);
    vec3 base = mix(uColorA, uColorB, 0.5 + 0.5 * n.y);
    col = mix(col, base * (0.15 + 0.75 * diff) + spec * uShine + fres * uRim * 0.6, cover);
  }
  o = vec4(pow(col, vec3(0.95)), 1.0);
}

// Template scene for Prostir+. Copy this folder, rename it (letters, digits, '-', '_', '.'),
// then change scene.json and this file. Everything below is GLSL ES 3.00 (WebGL 2).
//
// Already declared for you — do not declare these again:
//   vec3  iResolution   canvas size in pixels (x, y, 1)
//   float iTime         seconds; slows to a stop when the desktop rests, scaled by the speed setting
//   float iTimeDelta    seconds since the last frame
//   int   iFrame        frame number
//   vec4  iMouse        xy = smoothed pointer in pixels (the centre when "follow the mouse" is off),
//                       zw = where the button went down (negative while it is up)
//   every setting from scene.json, under its id:
//     float → float, int → int, bool → bool, color → vec3 (0..1), choice → int (the option's value)
// Helpers you can use:
//   float hash(vec2), float noise(vec2), float fbm(vec2), vec2 mouseN() (-0.5..0.5, 0 = centre)

void mainImage(out vec4 fragColor, in vec2 fragCoord) {
  vec2 uv = (fragCoord - 0.5 * iResolution.xy) / iResolution.y; // y from -0.5 to 0.5, square pixels
  uv += mouseN() * 0.15;                                          // drift towards the pointer
  float t = iTime * 0.3;

  float v;
  if (uMode == 0) {
    v = fbm(uv * uScale + vec2(t, -t * 0.7));
  } else {
    v = 0.5 + 0.5 * sin(length(uv) * float(uRings) * 6.2831 - t * 4.0);
  }
  vec3 col = mix(uColorA, uColorB, v);
  if (uGrain) col += (hash(fragCoord + fract(iTime)) - 0.5) * 0.04;
  col *= 1.0 - 0.35 * dot(uv, uv); // soft vignette

  fragColor = vec4(col, 1.0);
}

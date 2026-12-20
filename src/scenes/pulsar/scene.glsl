// Pulsar: one head line in the distance moves with the music the PC plays (iAudio, see
// scenes/README.md); the lines flying towards the viewer are its past states, each one the shape
// the head had when it let that line go. Lines rise where the sound is loud and travel forward
// until they leave the bottom of the screen. Nearer lines hide the ones behind them, like a
// landscape seen from above. Atmosphere (fog, horizon glow, stars, fill) and effects (chromatic
// aberration, grain, scan lines, vignette) are all off at 0 and cost nothing then.

const int MAX_LINES = 28;

// Height (0..~1) of the ridge at u (-1..1 across it); 'rows' is how many spectrum rows old its sound is.
float ridge(float u, float rows, float rowId) {
    float a = abs(u);
    if (a >= 1.0) return 0.0;
    // Flat at the ends, rising towards the middle.
    float env = smoothstep(1.0, 0.45, a) * (0.55 + 0.45 * (1.0 - a));
    // Across the ridge from low (left) to high (right); never mirrored. With uLayout 1 each line
    // starts at its own place in the spectrum, so its peaks fall elsewhere than its neighbours'.
    float band = (u + 1.0) * 0.5;
    if (uLayout == 1) band = abs(fract(band * 0.5 + hash(vec2(rowId, 7.1))) * 2.0 - 1.0);
    // Neighbouring bands blended: single bands jump on their own and the ridge would bristle.
    // Three reads, each already a blend of two bands, give the same soft ridge as five.
    float bw = 2.0 / 64.0;
    float v = 0.5 * audioAt(band, rows) + 0.25 * (audioAt(band - bw, rows) + audioAt(band + bw, rows));
    // Jagged detail that moves with the line (each row has its own), strongest where it is loud.
    float detail = noise(vec2(u * 7.0, rowId * 1.37));
    float h = v * (0.8 + 0.4 * detail);
    if (uIdle) h += 0.16 * fbm(vec2(u * 2.6 + rowId * 0.11, rowId * 0.29)) * (0.6 + 0.4 * detail);
    return env * h;
}


// Stars above the horizon: one per cell at most, steady with a slow twinkle (no flicker).
float stars(vec2 fc) {
    vec2 cell = floor(fc / 3.0);
    float h = hash(cell);
    if (h < 0.985) return 0.0;
    vec2 at = (cell + 0.5 + (vec2(hash(cell + 3.1), hash(cell + 7.7)) - 0.5) * 2.0) * 3.0;
    float d = length(fc - at);
    float tw = 0.75 + 0.25 * sin(iTime * (0.3 + h * 0.6) + h * 40.0);
    return (1.0 - smoothstep(0.4, 1.4, d)) * tw * (h - 0.985) / 0.015;
}

// The whole picture at one pixel, before the screen effects. With chromatic aberration the red
// and blue channels see the lines from a little to each side (off, in pixels): only the lines are
// worked out three times, not the whole picture.
vec3 scene(vec2 fragCoord, vec2 off) {
    vec2 uv = fragCoord / iResolution.xy;
    float aspect = iResolution.x / iResolution.y;
    vec2 m = mouseN();
    float px = 1.0 / iResolution.y;
    float x = (uv.x - 0.5) * aspect - m.x * 0.08;
    float y = uv.y;
    bool chroma = off != vec2(0.0);
    vec3 cx = x + vec3(off.x, 0.0, -off.x) * px;   // per channel: red, green, blue
    vec3 cy = y + vec3(off.y, 0.0, -off.y) * px;

    int n = clamp(uLines, 4, MAX_LINES);
    float fn = float(n);
    // The head line stands at uFreeze of the depth from the viewer (1: at the horizon) and moves
    // with the music live. It lets go a copy of its shape uFlow times a second, which flies
    // towards the viewer unchanged: the lines in front are its still past states.
    float flow = iTime * uFlow;
    float phase = fract(flow);
    float sHead = 1.0 - uFreeze;               // 0 at the horizon, 1 at the bottom
    float stepS = (1.0 - sHead) / fn;
    float zFar = 1.0 + 6.0 * uDepth;
    float horizon = 0.80 + m.y * 0.04;

    // The sky and the ground behind the lines.
    vec3 back = uBackColor * (0.85 + 0.15 * uv.y);
    float above = y - horizon;
    back += uLineColor * uHorizonGlow * 0.35 * exp(-abs(above) * 9.0) * (0.85 + 0.3 * iAudioLevel);
    if (uStars > 0.0 && above > 0.0) back += uStars * stars(fragCoord) * smoothstep(0.0, 0.08, above) * vec3(0.9, 0.95, 1.0);

    vec3 color = vec3(0.0);
    vec3 remaining = vec3(1.0);
    vec3 glow = vec3(0.0);
    float reach = abs(off.y) * px;

    // Lines whose highest point stays below this pixel cannot touch it: find the first one that
    // can (lines further forward sit lower), so a pixel only works through the lines around it.
    float tallest = 0.30 * uHeight * (uIdle ? 1.45 : 1.25) + 0.03 + reach;
    float kY = (horizon - (y - tallest)) / (horizon + 0.06);
    int first = n - 1;
    if (kY < 1.0) {
        float sY = kY;
        if (uDepth >= 0.001) {
            float zY = 1.0 / (max(kY, 0.0) * (1.0 - 1.0 / zFar) + 1.0 / zFar);
            sY = (zFar - zY) / (zFar - 1.0);
        }
        first = min(n - 1, int(floor((sY - sHead) / stepS - phase)) + 1);
    }

    // Front (oldest) to back; i = -1 is the head line. A nearer line hides what is behind its ridge.
    for (int i = first; i >= -1; i--) {
        bool head = i < 0;
        float age = head ? 0.0 : float(i) + phase;  // let go so many lines ago
        float s = sHead + age * stepS;
        float z = mix(zFar, 1.0, s);
        float k = (1.0 / z - 1.0 / zFar) / (1.0 - 1.0 / zFar + 1e-4);
        if (uDepth < 0.001) k = s;
        float base = mix(horizon, -0.06, k);
        float scale = mix(1.0 / zFar, 1.0, k);
        float amp = 0.30 * uHeight * scale;
        // Never thinner than a pixel and softly edged: thin moving lines shimmer.
        float th = max(1.0, uThickness * mix(0.8, 1.4, k)) * px;
        if (uStyle == 3) th = max(1.0, th / px * 0.6) * px;   // neon: a thin core in a wide glow
        float spread = uStyle == 3 ? 3.0 : 1.0;
        float glowW = th * 5.0 * spread + px * 2.0;

        // Far above this line's highest point: it cannot touch this pixel.
        if (y - reach > base + amp * 1.6 + th * 2.0 + px * 12.0) continue;
        // Well below its baseline: the ground under this line hides everything further back, and
        // its glow does not reach so far down. No need to work out its shape.
        if (y + reach < base - th - glowW * 6.0) {
            color += remaining * back;
            remaining = vec3(0.0);
            break;
        }

        // Its sound: the moment it was let go, the same while it flies, so its shape stays put.
        float hw = 0.5 * uSpread * aspect * scale;
        float rowId = flow - age;
        float rows = age / max(uFlow, 0.01) * AUDIO_RATE;
        float hG = abs(x) < hw ? ridge(x / hw, rows, rowId) * amp : 0.0;
        // Above where this line actually is (most of a line is flat) by more than its glow reaches:
        // nothing to draw here, and it hides nothing.
        if (y - reach - (base + hG) > th + glowW * 5.0) continue;

        // Lines closer together than a few pixels fade out: a dense field of moving lines shimmers.
        float sNext = min(s + stepS, 1.0);
        float kNext = (1.0 / mix(zFar, 1.0, sNext) - 1.0 / zFar) / (1.0 - 1.0 / zFar + 1e-4);
        if (uDepth < 0.001) kNext = sNext;
        float gapPx = abs(mix(horizon, -0.06, kNext) - base) / px;
        float fade = (1.0 - smoothstep(0.93, 1.0, s)) * mix(0.45, 1.0, smoothstep(0.0, 0.6, k))
                   * (head ? 1.0 : smoothstep(2.5, 6.0, gapPx));
        vec3 h = vec3(hG);
        // Red and blue only differ near the line: elsewhere the green shape serves all three.
        if (chroma && abs(y - (base + hG)) < 0.03 + reach) {
            h.r = abs(cx.r) < hw ? ridge(cx.r / hw, rows, rowId) * amp : 0.0;
            h.b = abs(cx.b) < hw ? ridge(cx.b / hw, rows, rowId) * amp : 0.0;
        }
        vec3 d = cy - (base + h);                  // above the ridge: positive

        // Its colour: far colour to near colour, then into the fog with distance.
        vec3 lineCol = mix(uFarColor, uLineColor, smoothstep(0.0, 1.0, k));
        lineCol = mix(lineCol, back, uFog * (1.0 - k) * 0.9);

        vec3 ad = abs(d);
        vec3 stroke = 1.0 - smoothstep(vec3(th * 0.5 - px * 0.5), vec3(th * 0.5 + px * 1.2), ad);
        if (uStyle == 1) {                          // dashes, longer up close
            float len = 0.035 * scale * aspect;
            float f = abs(fract(x / len + rowId * 0.37) - 0.5);
            stroke *= smoothstep(0.17, 0.17 - px / len * 1.5, f - 0.08);
        } else if (uStyle == 2) {                   // dots strung along the line
            float gap = 0.016 * scale * aspect + 3.0 * px;
            float dx = (fract(x / gap + rowId * 0.37) - 0.5) * gap;
            float r = max(th * 0.9, 1.2 * px);
            stroke = 1.0 - smoothstep(vec3(r - px * 0.5), vec3(r + px), sqrt(dx * dx + d * d));
        }
        stroke *= fade;
        vec3 fill = smoothstep(vec3(-px * 0.5), vec3(px * 1.2), -(d + th * 0.5));
        if (uGlow || uStyle == 3) glow += remaining * fade * lineCol * exp(-ad / glowW) * 0.22 * spread * (0.4 + 0.6 * k);
        color += remaining * stroke * lineCol * (uStyle == 3 ? 1.25 : 1.0);
        // Under the ridge: the ground, lit a little from the line downwards when uFill is up.
        if (uFill > 0.0) {
            vec3 under = clamp(fill - stroke, 0.0, 1.0);
            vec3 lit = lineCol * 0.35 * exp(min(d.g, 0.0) / (amp * 0.6 + px * 4.0)) + back * 0.6;
            color += remaining * under * mix(back, lit, uFill);
        } else {
            color += remaining * clamp(fill - stroke, 0.0, 1.0) * back;
        }
        remaining *= 1.0 - clamp(stroke + fill, 0.0, 1.0);
        if (max(remaining.r, max(remaining.g, remaining.b)) < 0.01) break;
    }

    return color + remaining * back + glow * (0.7 + 0.4 * iAudioLevel);
}

void mainImage(out vec4 fragColor, in vec2 fragCoord) {
    vec2 uv = fragCoord / iResolution.xy;
    // Chromatic aberration: red and blue drawn a little apart, more towards the edges.
    vec2 off = uChroma > 0.0 ? (uv - 0.5) * uChroma * 0.012 * iResolution.y : vec2(0.0);
    vec3 c = scene(fragCoord, off);
    // Scan lines, film grain (fixed, so it never crawls) and a vignette.
    if (uScanlines > 0.0) c *= 1.0 - uScanlines * 0.35 * (0.5 + 0.5 * cos(fragCoord.y * 3.14159));
    if (uGrain > 0.0) c += (hash(floor(fragCoord)) - 0.5) * uGrain * 0.12;
    if (uVignette > 0.0) c *= 1.0 - uVignette * smoothstep(0.35, 0.95, length((uv - 0.5) * vec2(iResolution.x / iResolution.y, 1.0)) * 0.9);
    fragColor = vec4(max(c, 0.0), 1.0);
}

// Live 3D scenes for backgrounds: GLSL fragment shaders drawn with WebGL 2 on a full-screen
// canvas, in the common Shadertoy form — mainImage(out vec4 fragColor, in vec2 fragCoord) with
// iResolution, iTime, iTimeDelta, iFrame and iMouse. A scene package (docs/SCENES.md) also lists
// settings in scene.json; each one becomes a uniform of the same name (float, int, bool, vec3 for
// a colour, int for a choice), declared here unless the shader declares it itself. Scenes follow
// the mouse (smoothed) when interactive, render at a fraction of the screen resolution to stay
// light, and slow to a stop when the desktop rests.

const COMMON = `
float hash(vec2 p){ p = fract(p * vec2(123.34, 456.21)); p += dot(p, p + 45.32); return fract(p.x * p.y); }
float noise(vec2 p){ vec2 i = floor(p), f = fract(p); f = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y); }
float fbm(vec2 p){ float v = 0.0, a = 0.5; for (int i = 0; i < 5; i++) { v += a * noise(p); p = p * 2.03 + 17.1; a *= 0.5; } return v; }
vec2 mouseN(){ return iMouse.xy / iResolution.xy - 0.5; } // -0.5..0.5, centre when the mouse is away
`;

const VERTEX = `#version 300 es
in vec2 p; void main(){ gl_Position = vec4(p, 0.0, 1.0); }`;

const GLSL_TYPE = { float: 'float', int: 'int', bool: 'bool', color: 'vec3', choice: 'int' };

/** Lines before the scene's own code; the number is used to point compile errors at its lines. */
// Scenes with "audio": true in scene.json get the music's spectrum: iAudio is a 64 x 1024 texture,
// one row per moment (1024 rows, ~51 s, of 64 bands, low to high, 0..1 in .r), newest row at iAudioHead; a row is
// added AUDIO_ROWS times a second of scene time, so the history scrolls smoothly with iAudioHead.
const AUDIO_BANDS = 64, AUDIO_HISTORY = 1024, AUDIO_ROWS = 20;
const AUDIO_GLSL = `uniform sampler2D iAudio; uniform float iAudioHead; uniform float iAudioLevel;
const float AUDIO_RATE = ${AUDIO_ROWS}.0; // rows a second of scene time
const float AUDIO_KEEP = ${AUDIO_HISTORY - 2}.0; // the oldest age that still holds sound
// Band b (0..1, low to high) of the row 'age' rows before the newest (fractional ages blend rows).
float audioAt(float band, float age){
  // Measured from iAudioHead itself, so a fixed moment stays at a fixed place as rows arrive;
  // never past the newest row, which is the only live one.
  float row = min(iAudioHead - clamp(age, 0.0, AUDIO_KEEP), floor(iAudioHead));
  // One read: the texture blends neighbouring bands and rows itself and wraps the history around.
  float y = (mod(row, ${AUDIO_HISTORY}.0) + 0.5) / ${AUDIO_HISTORY}.0;
  float x = (clamp(band, 0.0, 1.0) * ${AUDIO_BANDS - 1}.0 + 0.5) / ${AUDIO_BANDS}.0;
  return texture(iAudio, vec2(x, y)).r;
}
`;

function prelude(code, params, audio = false) {
  const channels = /\b(texture|iChannel\d)\b/.test(code) && !/uniform\s+sampler2D\s+iChannel/.test(code)
    ? 'uniform sampler2D iChannel0; uniform sampler2D iChannel1; uniform sampler2D iChannel2; uniform sampler2D iChannel3;\n' : '';
  const declared = (id) => new RegExp(`uniform\\s+\\w+\\s+${id}\\b`).test(code);
  const settings = params.filter((p) => GLSL_TYPE[p.type] && !declared(p.id)).map((p) => `uniform ${GLSL_TYPE[p.type]} ${p.id};`).join('\n');
  return `#version 300 es
precision highp float;
precision highp int;
uniform vec3 iResolution; uniform float iTime; uniform float iTimeDelta; uniform int iFrame; uniform vec4 iMouse;
out vec4 prostirColor;
${settings}
${channels}${audio ? AUDIO_GLSL : ''}${COMMON}
`;
}

function fragmentSource(code, params, audio) {
  return `${prelude(code, params, audio)}${code}
void main(){ vec4 c = vec4(0.0, 0.0, 0.0, 1.0); mainImage(c, gl_FragCoord.xy); prostirColor = vec4(c.rgb, 1.0); }`;
}

/** "#rrggbb" → [r, g, b] in 0..1. */
function rgb(hex) {
  const m = /^#?([0-9a-f]{6})$/i.exec(String(hex ?? ''));
  const n = m ? parseInt(m[1], 16) : 0;
  return [((n >> 16) & 255) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255];
}

/** A setting's value: the space's own one, else the scene's default, kept inside its range. */
export function settingValue(param, values = {}) {
  const v = values[param.id] ?? param.default;
  switch (param.type) {
    case 'bool': return v === true || v === 1 || v === 'true';
    case 'color': return /^#[0-9a-f]{6}$/i.test(String(v)) ? String(v) : '#808080';
    case 'choice': {
      const options = param.options ?? [];
      return options.some((o) => o.value === v) ? v : (options[0]?.value ?? 0);
    }
    default: {
      let n = Number(v);
      if (!Number.isFinite(n)) n = Number(param.default) || 0;
      if (param.min !== undefined) n = Math.max(Number(param.min), n);
      if (param.max !== undefined) n = Math.min(Number(param.max), n);
      return param.type === 'int' ? Math.round(n) : n;
    }
  }
}

/**
 * Starts a scene in a container. Returns { update(options), setPaused(paused, smooth), stop() }.
 * options: { code, params, values, speed, interactive, scale, onError(message) }. Falls back to
 * nothing (the colour underneath shows) when WebGL or the shader is not available; a shader that
 * does not compile is reported through onError with the line numbers of the scene's own file.
 */
// Power saver (see ProstirApp.SaverActive): scenes draw at 30 frames a second and ~60% resolution.
let saverOn = false;
const running = new Set();
/** The music's spectrum from the host (64 values, 0..255): every scene that listens takes it. */
export function feedSpectrum(bands) {
  for (const scene of running) scene.spectrum?.(bands);
}

export function setSceneSaver(onOff) {
  if (saverOn === onOff) return;
  saverOn = onOff;
  for (const scene of running) scene.kick();
}

export function startScene(container, options) {
  const canvas = document.createElement('canvas');
  canvas.className = 'bg-media bg-scene';
  container.append(canvas);
  const gl = canvas.getContext('webgl2', { antialias: false, alpha: false, powerPreference: 'low-power', preserveDrawingBuffer: false });
  let opts = { speed: 1, interactive: true, scale: 0.75, params: [], values: {}, ...options };
  let program = null, uniforms = {}, settingSlots = {}, frame = 0, raf = 0, last = 0, time = 0;
  let timeScale = 1, target = 1, stopped = false;
  const mouse = { x: 0.5, y: 0.5, sx: 0.5, sy: 0.5, cx: 0, cy: 0, down: false, movedAt: 0 };

  const fail = (why) => { console.warn('Scene not shown:', why); canvas.remove(); stopped = true; opts.onError?.(why); };
  const none = { update() {}, setPaused() {}, stop() {}, snapshot: () => null, ready: Promise.resolve() };
  if (!gl) { fail('WebGL 2 is not available'); return none; }

  const quad = gl.createBuffer();
  gl.bindBuffer(gl.ARRAY_BUFFER, quad);
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);

  function compile(code) {
    const offset = prelude(code, opts.params, !!opts.audio).split('\n').length - 1;
    // "ERROR: 0:57: ..." → the line in the scene's own file.
    const ownLines = (log) => log.replace(/(ERROR|WARNING): 0:(\d+):/g, (_, kind, n) => `${kind}: line ${Math.max(1, Number(n) - offset)}:`);
    const make = (type, src) => {
      const s = gl.createShader(type);
      gl.shaderSource(s, src);
      gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(ownLines(gl.getShaderInfoLog(s) || 'compile error'));
      return s;
    };
    const p = gl.createProgram();
    gl.attachShader(p, make(gl.VERTEX_SHADER, VERTEX));
    gl.attachShader(p, make(gl.FRAGMENT_SHADER, fragmentSource(code, opts.params, !!opts.audio)));
    gl.bindAttribLocation(p, 0, 'p');
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(p) || 'link error');
    if (program) gl.deleteProgram(program);
    program = p;
    uniforms = Object.fromEntries(['iResolution', 'iTime', 'iTimeDelta', 'iFrame', 'iMouse'].map((n) => [n, gl.getUniformLocation(p, n)]));
    settingSlots = Object.fromEntries(opts.params.map((q) => [q.id, gl.getUniformLocation(p, q.id)]));
    for (const n of ['iAudio', 'iAudioHead', 'iAudioLevel']) uniforms[n] = gl.getUniformLocation(p, n);
  }

  // ---- sound (scenes with "audio": true) ----
  // target: the last levels from the host (~30 a second); shown: eased towards them every frame,
  // so lines glide instead of stepping at the host's pace (that stepping reads as flicker).
  const audio = { tex: null, head: 0, row: -1, target: new Float32Array(AUDIO_BANDS), shown: new Float32Array(AUDIO_BANDS), latest: new Uint8Array(AUDIO_BANDS), level: 0, levelTarget: 0, asking: null };
  function audioTexture() {
    if (audio.tex) return audio.tex;
    audio.tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, audio.tex);
    gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, AUDIO_BANDS, AUDIO_HISTORY, 0, gl.RED, gl.UNSIGNED_BYTE, new Uint8Array(AUDIO_BANDS * AUDIO_HISTORY));
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.REPEAT);
    return audio.tex;
  }
  /** Asks the host for the spectrum only while the scene listens and moves. */
  function askForSound() {
    const want = !!opts.audio && !stopped && target > 0;
    if (want === audio.asking) return;
    audio.asking = want;
    opts.onAudio?.(want);
  }

  function setSettings() {
    for (const param of opts.params) {
      const at = settingSlots[param.id];
      if (!at) continue; // declared but not used: the compiler dropped it
      const v = settingValue(param, opts.values);
      if (param.type === 'color') gl.uniform3fv(at, rgb(v));
      else if (param.type === 'float') gl.uniform1f(at, v);
      else gl.uniform1i(at, param.type === 'bool' ? (v ? 1 : 0) : Math.round(Number(v)));
    }
  }

  try { compile(opts.code); } catch (e) { fail(e.message); return none; }

  function resize() {
    // Scenes are soft, procedural pictures: drawn in CSS pixels (not the screen's 1.5x physical
    // ones) and scaled up they look the same, at less than half the GPU work on a high-DPI laptop.
    // A scene that moves with the sound is fine lines in steady motion: drawn smaller and scaled
    // up they jump between pixels and shimmer, so it is drawn at full size (still CSS pixels).
    const quality = opts.audio ? 1 : Math.min(1, Math.max(0.35, opts.scale));
    const scale = quality * Math.min(devicePixelRatio || 1, 1) * (saverOn ? (opts.audio ? 0.8 : 0.6) : 1);
    const w = Math.max(1, Math.round(container.clientWidth * scale)), h = Math.max(1, Math.round(container.clientHeight * scale));
    if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; }
  }

  const onMove = (e) => {
    mouse.movedAt = performance.now();
    const r = container.getBoundingClientRect();
    mouse.x = (e.clientX - r.left) / Math.max(1, r.width);
    mouse.y = 1 - (e.clientY - r.top) / Math.max(1, r.height);
  };
  const onLeave = () => { mouse.x = 0.5; mouse.y = 0.5; };
  const onDown = (e) => { onMove(e); mouse.down = true; mouse.cx = mouse.x; mouse.cy = mouse.y; };
  const onUp = () => { mouse.down = false; };
  addEventListener('pointermove', onMove, { passive: true });
  addEventListener('pointerdown', onDown, { passive: true });
  addEventListener('pointerup', onUp, { passive: true });
  document.documentElement.addEventListener('pointerleave', onLeave);

  function draw(now) {
    raf = 0;
    if (stopped) return;
    // At most 60 frames a second (30 in power saver), even on 120-144 Hz screens: a background
    // drawn faster costs the GPU twice as much and looks the same.
    const dt = last ? Math.min(0.1, (now - last) / 1000) : 0;
    last = now;
    timeScale += (target - timeScale) * Math.min(1, dt * 2.6); // eases in and out, like a breath
    if (target === 0 && timeScale < 0.004) timeScale = 0;
    time += dt * timeScale * opts.speed;
    const follow = Math.min(1, dt * 4);
    const mx = opts.interactive ? mouse.x : 0.5, my = opts.interactive ? mouse.y : 0.5;
    mouse.sx += (mx - mouse.sx) * follow;
    mouse.sy += (my - mouse.sy) * follow;

    resize();
    gl.viewport(0, 0, canvas.width, canvas.height);
    gl.useProgram(program);
    gl.uniform3f(uniforms.iResolution, canvas.width, canvas.height, 1);
    gl.uniform1f(uniforms.iTime, time);
    gl.uniform1f(uniforms.iTimeDelta, dt * timeScale);
    gl.uniform1i(uniforms.iFrame, frame++);
    const click = mouse.down && opts.interactive ? 1 : -1;
    gl.uniform4f(uniforms.iMouse, mouse.sx * canvas.width, mouse.sy * canvas.height, click * mouse.cx * canvas.width, click * mouse.cy * canvas.height);
    setSettings();
    if (opts.audio) {
      // New rows enter at the back at a steady pace and travel forward as iAudioHead grows.
      audio.head += dt * timeScale * opts.speed * AUDIO_ROWS;
      const ease = 1 - Math.exp(-dt * 16); // ~60 ms
      for (let i = 0; i < AUDIO_BANDS; i++) {
        audio.shown[i] += (audio.target[i] - audio.shown[i]) * ease;
        audio.latest[i] = Math.round(audio.shown[i]);
      }
      audio.level += (audio.levelTarget - audio.level) * (1 - Math.exp(-dt * 6));
      const tex = audioTexture();
      gl.activeTexture(gl.TEXTURE0);
      gl.bindTexture(gl.TEXTURE_2D, tex);
      // The newest row is rewritten every frame with the latest sound, so age 0 is live; rows
      // passed since the last frame keep what they last held.
      const whole = Math.floor(audio.head);
      const rows = Math.min(AUDIO_HISTORY, audio.row < 0 ? 1 : Math.max(1, whole - audio.row + 1));
      for (let i = rows - 1; i >= 0; i--) {
        gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, (((whole - i) % AUDIO_HISTORY) + AUDIO_HISTORY) % AUDIO_HISTORY, AUDIO_BANDS, 1, gl.RED, gl.UNSIGNED_BYTE, audio.latest);
      }
      audio.row = whole;
      gl.uniform1i(uniforms.iAudio, 0);
      gl.uniform1f(uniforms.iAudioHead, audio.head);
      gl.uniform1f(uniforms.iAudioLevel, audio.level);
    }
    gl.bindBuffer(gl.ARRAY_BUFFER, quad);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    gl.drawArrays(gl.TRIANGLES, 0, 3);

    if (timeScale > 0 || target > 0) {
      // The next frame after a timer, then the next refresh, never waking the page at every
      // refresh of a 144-165 Hz screen: 60 a second while the mouse moves over the desktop (the
      // scene follows it), 30 when it rests (a slow background looks the same), 24 in power saver.
      const lively = opts.interactive && now - mouse.movedAt < 1500;
      // Scenes that move with the sound keep 60 a second: lines in steady motion strobe at 30.
      // A scene that moves with the sound runs at 60 while something plays; in silence 30 is plenty.
      const gap = saverOn ? (opts.audio ? 33 : 41) : lively || (opts.audio && audio.level > 0.002) ? 16.6 : 33;
      raf = setTimeout(() => { raf = requestAnimationFrame(draw); }, Math.max(0, gap - 7));
    } else last = 0; // resting: the last picture stays
  }
  raf = requestAnimationFrame(draw);
  const handle = {
    kick() { if (!raf && !stopped) { last = 0; raf = requestAnimationFrame(draw); } },
    spectrum(bands) {
      if (!opts.audio || !Array.isArray(bands)) return;
      let sum = 0;
      for (let i = 0; i < AUDIO_BANDS; i++) { const v = Math.max(0, Math.min(255, bands[i] | 0)); audio.target[i] = v; sum += v; }
      audio.levelTarget = sum / (AUDIO_BANDS * 255);
    },
  };
  askForSound();
  running.add(handle);

  canvas.addEventListener('webglcontextlost', (e) => { e.preventDefault(); cancelAnimationFrame(raf); raf = 0; });
  canvas.addEventListener('webglcontextrestored', () => { try { compile(opts.code); } catch (err) { fail(err.message); return; } if (!raf) raf = requestAnimationFrame(draw); });

  return {
    /** The current picture as a plain canvas (a WebGL canvas cannot be copied by cloning). */
    snapshot() {
      if (stopped) return null;
      const keep = timeScale; timeScale = 0;
      cancelAnimationFrame(raf); raf = 0;
      draw(last || performance.now()); // draws now; the copy below happens before the buffer is cleared
      timeScale = keep;
      const copy = document.createElement('canvas');
      copy.width = canvas.width; copy.height = canvas.height;
      try { copy.getContext('2d').drawImage(canvas, 0, 0); } catch { return null; }
      if (!raf && (timeScale > 0 || target > 0)) raf = requestAnimationFrame(draw);
      return copy;
    },
    /** Resolves once the first picture has been drawn. */
    ready: new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))),
    update(next) {
      const rebuild = (next.code !== undefined && next.code !== opts.code)
        || (next.params !== undefined && JSON.stringify(next.params.map((p) => [p.id, p.type])) !== JSON.stringify(opts.params.map((p) => [p.id, p.type])));
      if (next.audio !== undefined && !!next.audio !== !!opts.audio) next = { ...next, rebuildAudio: true };
      opts = { ...opts, ...next };
      askForSound();
      if (rebuild || opts.rebuildAudio) { opts.rebuildAudio = false; try { compile(opts.code); time = 0; } catch (e) { console.warn('Scene not shown:', e.message); opts.onError?.(e.message); } }
      if (!raf && !stopped) raf = requestAnimationFrame(draw); // draw once with the new settings
    },
    setPaused(paused, smooth) {
      target = paused ? 0 : 1;
      askForSound();
      if (!smooth || matchMedia('(prefers-reduced-motion: reduce)').matches) timeScale = target;
      if (!raf && !stopped) { last = 0; raf = requestAnimationFrame(draw); }
    },
    stop() {
      stopped = true;
      askForSound();
      running.delete(handle);
      cancelAnimationFrame(raf);
      clearTimeout(raf);
      removeEventListener('pointermove', onMove);
      removeEventListener('pointerdown', onDown);
      removeEventListener('pointerup', onUp);
      document.documentElement.removeEventListener('pointerleave', onLeave);
      gl.getExtension('WEBGL_lose_context')?.loseContext();
      canvas.remove();
    },
  };
}

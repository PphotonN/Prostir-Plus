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
function prelude(code, params) {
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
${channels}${COMMON}
`;
}

function fragmentSource(code, params) {
  return `${prelude(code, params)}${code}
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
    const offset = prelude(code, opts.params).split('\n').length - 1;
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
    gl.attachShader(p, make(gl.FRAGMENT_SHADER, fragmentSource(code, opts.params)));
    gl.bindAttribLocation(p, 0, 'p');
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(p) || 'link error');
    if (program) gl.deleteProgram(program);
    program = p;
    uniforms = Object.fromEntries(['iResolution', 'iTime', 'iTimeDelta', 'iFrame', 'iMouse'].map((n) => [n, gl.getUniformLocation(p, n)]));
    settingSlots = Object.fromEntries(opts.params.map((q) => [q.id, gl.getUniformLocation(p, q.id)]));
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
    const scale = Math.min(1, Math.max(0.35, opts.scale)) * Math.min(devicePixelRatio || 1, 1) * (saverOn ? 0.6 : 1);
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
    gl.bindBuffer(gl.ARRAY_BUFFER, quad);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    gl.drawArrays(gl.TRIANGLES, 0, 3);

    if (timeScale > 0 || target > 0) {
      // The next frame after a timer, then the next refresh, never waking the page at every
      // refresh of a 144-165 Hz screen: 60 a second while the mouse moves over the desktop (the
      // scene follows it), 30 when it rests (a slow background looks the same), 24 in power saver.
      const lively = opts.interactive && now - mouse.movedAt < 1500;
      const gap = saverOn ? 41 : lively ? 16.6 : 33;
      raf = setTimeout(() => { raf = requestAnimationFrame(draw); }, Math.max(0, gap - 7));
    } else last = 0; // resting: the last picture stays
  }
  raf = requestAnimationFrame(draw);
  const handle = { kick() { if (!raf && !stopped) { last = 0; raf = requestAnimationFrame(draw); } } };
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
      opts = { ...opts, ...next };
      if (rebuild) { try { compile(opts.code); time = 0; } catch (e) { console.warn('Scene not shown:', e.message); opts.onError?.(e.message); } }
      if (!raf && !stopped) raf = requestAnimationFrame(draw); // draw once with the new settings
    },
    setPaused(paused, smooth) {
      target = paused ? 0 : 1;
      if (!smooth || matchMedia('(prefers-reduced-motion: reduce)').matches) timeScale = target;
      if (!raf && !stopped) { last = 0; raf = requestAnimationFrame(draw); }
    },
    stop() {
      stopped = true;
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

// Space background: colour, gradient, picture, slideshow, video or a live 3D scene.
// Media layers are only rebuilt when the media changes, so re-renders (icons moving, files
// arriving) never restart a video or a slideshow.

import { startScene } from './scene.js';
import { send } from './bridge.js';

const safeColor = (value, fallback) =>
  /^#[0-9a-f]{3,8}$/i.test(value ?? '') ? value : fallback;

const num = (value, fallback, min, max) => {
  const n = Number(value);
  return Number.isFinite(n) ? Math.min(max, Math.max(min, n)) : fallback;
};

export function backgroundCss(bg = {}) {
  const color = safeColor(bg.color, '#1b2a4a');
  if (bg.type !== 'gradient') return color;
  const stops = (bg.stops?.length ? bg.stops : [{ color, position: 0 }, { color: '#0d1428', position: 1 }])
    .map((s) => `${safeColor(s.color, color)} ${Math.round((Number(s.position) || 0) * 100)}%`)
    .join(', ');
  return bg.gradientType === 'radial'
    ? `radial-gradient(circle at ${num(bg.centerX, 50, 0, 100)}% ${num(bg.centerY, 50, 0, 100)}%, ${stops})`
    : `linear-gradient(${num(bg.angle, 135, -360, 360)}deg, ${stops})`;
}

// fill = cover the screen, fit = whole picture visible, stretch, center = actual size, tile
const OBJECT_FIT = { fill: 'cover', fit: 'contain', stretch: 'fill', center: 'none' };

let current = { key: '', layer: null, timer: 0, video: null, slides: null, scene: null, ready: null, rate: 1 };
let paused = false;
let ramp = 0;
const SLOWEST = 0.0625; // the lowest playback rate browsers accept
const stills = new Map(); // video URL → canvas with its last frame (a few, newest last)

/** The scene's current picture, for still copies of the desktop (null when no scene shows). */
export function sceneFrame() {
  return current.scene?.snapshot() ?? null;
}

/** Keeps the current frame of the video background, to show at once next time it is built. */
export function keepStill() {
  const video = current.video;
  if (!video || video.readyState < 2) return null;
  const canvas = document.createElement('canvas');
  canvas.width = video.videoWidth || 1;
  canvas.height = video.videoHeight || 1;
  try { canvas.getContext('2d').drawImage(video, 0, 0); } catch { return null; }
  const url = video.currentSrc || video.src;
  stills.delete(url);
  stills.set(url, canvas);
  while (stills.size > 6) stills.delete(stills.keys().next().value);
  return canvas;
}

function stillCopy(source) {
  const canvas = document.createElement('canvas');
  canvas.width = source.width;
  canvas.height = source.height;
  canvas.getContext('2d').drawImage(source, 0, 0);
  return canvas;
}

/**
 * Shows a background. media: URLs prepared by the host for this background (empty when the
 * files are missing — then the space colour shows). scene: for a scene background, what the host
 * found for it ({ key, shader, params }), null when it is missing. onSceneError(key, message):
 * a scene shader that does not compile. Returns false when the type can't be shown.
 */
export function applyBackground(element, bg = {}, media = [], scene = null, onSceneError = null) {
  element.style.background = backgroundCss(bg);
  element.style.setProperty('--dim', String(num(bg.dim, 0, 0, 0.9)));

  const type = bg.type ?? 'gradient';
  const visual = type === 'image' || type === 'video' || type === 'slideshow';
  if (type !== 'scene') scene = null;
  const key = scene ? `scene|${scene.key}|${scene.shader}` : visual && media.length ? `${type}|${media.join('|')}` : '';
  if (key !== current.key || (current.layer && current.layer.parentElement !== element)) {
    clear();
    current.key = key;
    if (scene) current.layer = buildScene(element, scene, bg, onSceneError);
    else if (key) current.layer = build(element, type, media, bg);
  }
  if (scene) current.scene?.update(sceneOptions(bg, scene));
  if (current.layer) style(current.layer, bg);
  current.rate = num(bg.speed, 1, 0.25, 4);
  if (current.video) {
    current.video.muted = bg.muted !== false;
    current.video.volume = num(bg.volume, 0.5, 0, 1);
    if (!ramp && !paused) current.video.playbackRate = current.rate; // never fight a slow-down in progress
  }
  if (current.slides) current.slides.bg = bg;
  return type === 'solid' || type === 'gradient' || (visual && media.length > 0) || !!scene;
}

const sceneOptions = (bg, scene) => ({
  speed: num(bg.speed, 1, 0.25, 4),
  interactive: bg.interactive === true,
  scale: num(bg.renderScale, 0.75, 0.35, 1),
  params: Array.isArray(scene.params) ? scene.params : [],
  values: bg.sceneParams?.[scene.key] ?? {},
  audio: !!scene.audio,
  // The host listens to the PC's sound only while a scene that moves with it is on screen and moving.
  onAudio: (on) => send('audioSpectrum', { on }),
});

/** The shader text of each scene file already read (by URL, which changes when the file does). */
const shaderCache = new Map();

function buildScene(element, scene, bg, onSceneError) {
  const layer = document.createElement('div');
  layer.className = 'bg-layer';
  element.append(layer);
  const start = (code) => {
    if (current.layer !== layer) return; // replaced meanwhile
    current.scene = startScene(layer, { ...sceneOptions(bg, scene), code, onError: (message) => onSceneError?.(scene.key, message) });
    if (paused) current.scene.setPaused(true, false);
    style(layer, bg);
    return current.scene.ready;
  };
  const text = shaderCache.has(scene.shader)
    ? Promise.resolve(shaderCache.get(scene.shader))
    : fetch(scene.shader).then((r) => (r.ok ? r.text() : Promise.reject(new Error(`HTTP ${r.status}`))))
        .then((code) => { shaderCache.set(scene.shader, code); return code; });
  current.ready = text.then(start, (e) => { console.warn('Scene file cannot be read:', e.message); onSceneError?.(scene.key, `cannot read the shader: ${e.message}`); });
  return layer;
}

/** Resolves when the background's first picture or video frame can be shown (at once for colours). */
export function backgroundReady() {
  return current.ready ?? Promise.resolve();
}

/**
 * Pauses or resumes video and slideshow (an app has the focus, a full-screen window covers the
 * display, battery). smooth: the video slows down to a stop and speeds up again instead of
 * freezing or jumping, like a breath.
 */
export function setPaused(value, smooth = false) {
  if (value === paused) return;
  paused = value;
  current.scene?.setPaused(paused, smooth);
  const video = current.video;
  if (!video) return;
  cancelAnimationFrame(ramp);
  ramp = 0;
  if (!smooth || matchMedia('(prefers-reduced-motion: reduce)').matches) {
    if (paused) video.pause();
    else { video.playbackRate = current.rate; video.play().catch(() => {}); }
    return;
  }
  if (paused) {
    rampRate(video, video.paused ? SLOWEST : video.playbackRate, SLOWEST, 1100, () => video.pause());
  } else {
    video.playbackRate = SLOWEST;
    video.play().catch(() => {});
    rampRate(video, SLOWEST, current.rate, 900);
  }
}

function rampRate(video, from, to, ms, done) {
  const start = performance.now();
  const step = (now) => {
    const k = Math.min(1, (now - start) / ms);
    const eased = 1 - (1 - k) ** 3; // fast at first, settling gently
    try { video.playbackRate = Math.max(SLOWEST, from + (to - from) * eased); } catch { /* out of range */ }
    if (k < 1 && video === current.video) ramp = requestAnimationFrame(step);
    else { ramp = 0; if (video === current.video) done?.(); }
  };
  ramp = requestAnimationFrame(step);
}

function clear() {
  clearTimeout(current.timer);
  cancelAnimationFrame(ramp);
  ramp = 0;
  if (current.video) { current.video.pause(); current.video.removeAttribute('src'); current.video.load(); }
  current.scene?.stop();
  current.layer?.remove();
  current = { key: '', layer: null, timer: 0, video: null, slides: null, scene: null, ready: null, rate: current.rate };
}

function build(element, type, media, bg) {
  const layer = document.createElement('div');
  layer.className = 'bg-layer';
  element.append(layer);

  if (type === 'video') {
    const video = document.createElement('video');
    Object.assign(video, { muted: true, loop: true, autoplay: !paused, playsInline: true, disablePictureInPicture: true });
    video.setAttribute('muted', '');
    video.className = 'bg-media';
    video.preload = 'auto';
    current.ready = new Promise((resolve) => {
      video.addEventListener('loadeddata', resolve, { once: true });
      video.addEventListener('error', resolve, { once: true });
    });
    video.src = media[0];
    video.addEventListener('error', () => console.warn('Background video cannot be played:', media[0]));
    // The frame it was left on shows at once (and counts as ready) until the video plays.
    const kept = [...stills.entries()].find(([url]) => url === video.src)?.[1];
    if (kept) {
      const still = stillCopy(kept);
      still.className = 'bg-media bg-still';
      layer.append(still);
      current.ready = Promise.resolve();
      const drop = () => still.remove();
      video.addEventListener('playing', drop, { once: true });
      video.addEventListener('loadeddata', () => { if (paused) drop(); }, { once: true });
    }
    layer.append(video);
    current.video = video;
    if (!paused) video.play().catch(() => {});
  } else if (type === 'image') {
    const img = picture(media[0]);
    current.ready = img.decode().catch(() => {});
    layer.append(img);
  } else {
    current.slides = { bg, order: order(media, bg.shuffle), index: 0 };
    const first = picture(current.slides.order[0]);
    current.ready = first.decode().catch(() => {});
    first.classList.add('shown');
    layer.append(first);
    schedule(layer);
  }
  return layer;
}

function picture(url) {
  const img = document.createElement('img');
  img.className = 'bg-media';
  img.alt = '';
  img.decoding = 'async';
  img.draggable = false;
  img.src = url;
  return img;
}

function order(media, shuffle) {
  const list = [...media];
  if (shuffle) for (let i = list.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [list[i], list[j]] = [list[j], list[i]]; }
  return list;
}

/** Next slide after the interval: the new picture loads first, then fades over the old one. */
function schedule(layer) {
  const s = current.slides;
  if (!s || s.order.length < 2) return;
  current.timer = setTimeout(() => {
    if (paused || document.hidden) { schedule(layer); return; }
    s.index = (s.index + 1) % s.order.length;
    if (s.index === 0 && s.bg.shuffle) s.order = order(s.order, true);
    const next = picture(s.order[s.index]);
    style(layer, s.bg, next);
    const show = () => {
      layer.append(next);
      requestAnimationFrame(() => next.classList.add('shown'));
      const fade = num(s.bg.crossfadeMs, 800, 0, 5000);
      setTimeout(() => { for (const old of [...layer.children]) if (old !== next) old.remove(); }, fade + 50);
      schedule(layer);
    };
    next.decode().then(show, show);
  }, num(current.slides.bg.intervalSeconds, 30, 3, 86400) * 1000);
}

function style(layer, bg, only) {
  const fit = bg.fit ?? 'fill';
  const position = `${num(bg.alignX, 50, 0, 100)}% ${num(bg.alignY, 50, 0, 100)}%`;
  const blur = num(bg.blur, 0, 0, 60);
  const filter = [blur ? `blur(${blur}px)` : '', `brightness(${num(bg.brightness, 1, 0.2, 2)})`].join(' ').trim();
  layer.style.setProperty('--fade', `${num(bg.crossfadeMs, 800, 0, 5000)}ms`);
  for (const media of only ? [only] : layer.querySelectorAll('.bg-media')) {
    media.style.filter = filter;
    // Blurred edges would show the colour underneath: scale up a little.
    media.style.transform = blur ? `scale(${1 + blur / 200})` : '';
    if (fit === 'tile' && media.tagName === 'IMG') {
      media.classList.add('tiled');
      media.style.backgroundImage = `url("${media.src}")`;
      media.style.backgroundPosition = position;
    } else {
      media.classList.remove('tiled');
      media.style.objectFit = OBJECT_FIT[fit] ?? 'cover';
      media.style.objectPosition = position;
    }
  }
}

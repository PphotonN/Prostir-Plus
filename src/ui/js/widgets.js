// Desktop widgets: clock, calendar, system, notes, timer, now playing.
//
// A widget is a container of kind "widget" (it moves, snaps, resizes and locks like a zone). Its
// element lives in a layer of its own that the desktop's re-renders never rebuild, so a note keeps
// its caret and a timer keeps running while files change around it.
//
// Saving work: nothing ticks while the desktop can't be seen (a maximized or full-screen window on
// this display, or the page hidden). One timer serves every widget and wakes only when the next
// visible change is due — the next second for a clock with seconds or a running timer, the next
// minute otherwise. System data and media are measured by the host only while a visible widget
// asks for them, at the interval set in the widget.

import { t } from './i18n.js';
import { MINI_KEYS } from './dock.js';

let ctx = null;                 // { send, applyStyle, placeAt, toast, language }
const instances = new Map();    // id → instance
const pending = new Map();      // id → options patch not yet saved by the host
const saveTimers = new Map();
let layer = null;
let hostHidden = false;
let tickTimer = 0;
let lastSubscription = '';
let lastSystem = null, lastMedia = null;

export function initWidgets(context) {
  ctx = context;
  document.addEventListener('visibilitychange', wake);
}

const isHidden = () => hostHidden || document.hidden;
const locale = () => (ctx?.language === 'en' ? 'en-GB' : 'uk-UA');

// ---- registry ------------------------------------------------------------------------------

const ZONES = ['', 'Europe/Kyiv', 'Europe/London', 'Europe/Berlin', 'Europe/Warsaw', 'America/New_York', 'America/Los_Angeles',
  'Asia/Dubai', 'Asia/Tokyo', 'Asia/Shanghai', 'Australia/Sydney', 'UTC'];
const zoneLabel = (zone) => (zone ? t('w_zone_' + zone.replace(/[^A-Za-z]/g, '')) : t('w_none'));

const VIZ = ['bars', 'mirror', 'wave', 'ring', 'led', 'mini', 'off'];
const SYSTEM_METRICS = ['cpu', 'cores', 'freq', 'gpu', 'vram', 'ram', 'commit', 'disks', 'net', 'battery', 'uptime', 'procs'];
const TINTS = ['accent', 'blue', 'green', 'purple', 'orange', 'pink', 'white'];
const TINT_COLORS = { blue: '#60a5fa', green: '#4ade80', purple: '#a78bfa', orange: '#fb923c', pink: '#f472b6', white: '#e5e7eb' };

export const WIDGETS = {
  clock: {
    min: { w: 110, h: 50 },
    defaults: { face: 'digital', size: 100, weight: 'regular', align: 'center', dateStyle: 'long', seconds: false, h24: true, blink: false, zone2: '' },
    fields: () => [
      { key: 'face', kind: 'select', label: t('w_face'), options: [['digital', t('w_digital')], ['analog', t('w_analog')]] },
      { key: 'size', kind: 'range', label: t('w_size'), min: 50, max: 200, step: 5, format: (v) => `${v}%` },
      { key: 'weight', kind: 'select', label: t('w_weight'), options: [['light', t('w_light')], ['regular', t('w_regular')], ['bold', t('w_bold')]] },
      { key: 'align', kind: 'select', label: t('w_align'), options: [['left', t('w_left')], ['center', t('w_center')], ['right', t('w_right')]] },
      { key: 'dateStyle', kind: 'select', label: t('w_dateStyle'), options: [['long', t('w_dateLong')], ['short', t('w_dateShort')], ['weekday', t('w_dateWeekday')], ['none', t('w_dateNone')]] },
      { key: 'seconds', kind: 'toggle', label: t('w_seconds') },
      { key: 'h24', kind: 'toggle', label: t('w_h24') },
      { key: 'blink', kind: 'toggle', label: t('w_blink') },
      { key: 'zone2', kind: 'select', label: t('w_zone2'), options: ZONES.map((z) => [z, zoneLabel(z)]) },
    ],
    create: createClock,
  },
  calendar: {
    min: { w: 220, h: 220 },
    defaults: { weekStart: 'mon', weekNumbers: false },
    fields: () => [
      { key: 'weekStart', kind: 'select', label: t('w_weekStart'), options: [['mon', t('w_monday')], ['sun', t('w_sunday')]] },
      { key: 'weekNumbers', kind: 'toggle', label: t('w_weekNumbers') },
    ],
    create: createCalendar,
  },
  system: {
    min: { w: 180, h: 80 },
    defaults: {
      cpu: true, cores: false, freq: false, gpu: false, vram: false, ram: true, commit: false,
      disks: true, net: true, battery: true, uptime: false, procs: false,
      look: 'bars', graph: true, alerts: true, tint: 'accent', interval: 2000,
    },
    fields: () => [
      { key: 'look', kind: 'select', label: t('w_look'), options: [['bars', t('w_lookBars')], ['rings', t('w_lookRings')], ['compact', t('w_lookCompact')]] },
      { key: 'tint', kind: 'select', label: t('w_tint'), options: TINTS.map((c) => [c, t('w_tint_' + c)]) },
      { key: 'graph', kind: 'toggle', label: t('w_graph') },
      { key: 'alerts', kind: 'toggle', label: t('w_alerts') },
      { key: 'interval', kind: 'select', label: t('w_interval'), options: [[1000, t('w_every', 1)], [2000, t('w_every', 2)], [5000, t('w_every', 5)], [10000, t('w_every', 10)]] },
      { kind: 'heading', label: t('w_readings') },
      ...SYSTEM_METRICS.map((key) => ({ key, kind: 'toggle', label: t('w_m_' + key) })),
    ],
    create: createSystem,
  },
  notes: {
    min: { w: 160, h: 100 },
    defaults: { text: '', size: 15, font: 'sans' },
    fields: () => [
      { key: 'size', kind: 'range', label: t('w_textSize'), min: 11, max: 32, step: 1, format: (v) => `${v}` },
      { key: 'font', kind: 'select', label: t('w_font'), options: [['sans', t('w_fontSans')], ['mono', t('w_fontMono')], ['serif', t('w_fontSerif')]] },
    ],
    create: createNotes,
  },
  timer: {
    min: { w: 190, h: 120 },
    defaults: { mode: 'timer', minutes: 25, sound: true },
    fields: () => [
      { key: 'mode', kind: 'select', label: t('w_mode'), options: [['timer', t('w_countdown')], ['stopwatch', t('w_stopwatch')]] },
      { key: 'minutes', kind: 'range', label: t('w_minutes'), min: 1, max: 180, step: 1, format: (v) => t('w_min', v) },
      { key: 'sound', kind: 'toggle', label: t('w_sound') },
    ],
    create: createTimer,
  },
  media: {
    min: { w: 240, h: 84 },
    defaults: { cover: true, source: true, viz: 'bars', glow: true, progress: true, volume: false },
    fields: () => [
      { key: 'viz', kind: 'select', label: t('w_viz'), options: VIZ.map((v) => [v, t('w_viz_' + v)]) },
      { key: 'glow', kind: 'toggle', label: t('w_glow') },
      { key: 'cover', kind: 'toggle', label: t('w_cover') },
      { key: 'progress', kind: 'toggle', label: t('w_progress') },
      { key: 'source', kind: 'toggle', label: t('w_source') },
      { key: 'volume', kind: 'toggle', label: t('w_volume') },
    ],
    create: createMedia,
  },
};

/**
 * The smallest a widget may be, from what it shows now: more readings, a date line or a progress
 * bar need more room. Below this its text would be cramped or cut, so resizing stops here.
 */
export function widgetMin(container) {
  const type = container.widget;
  const o = optionsOf(container);
  const dateLine = (o.dateStyle ?? (o.date === false ? 'none' : 'long')) !== 'none';
  switch (type) {
    case 'clock':
      return o.face === 'analog'
        ? { w: 90, h: 90 + (dateLine ? 18 : 0) + (o.zone2 ? 16 : 0) }
        : { w: Math.round((o.seconds ? 150 : 120) * Math.max(1, (o.size ?? 100) / 100)), h: Math.round((54 + (dateLine ? 18 : 0) + (o.zone2 ? 16 : 0)) * Math.max(1, (o.size ?? 100) / 100)) };
    case 'calendar': return { w: o.weekNumbers ? 220 : 200, h: 196 };
    case 'system': {
      const inst = instances.get(container.id);
      const shown = inst?.shownRows?.() ?? [];
      const look = o.look ?? 'bars';
      let hgt = 24;
      const rings = shown.filter((k) => k === 'pct').length;
      for (const kind of shown) {
        if (look === 'compact') hgt += 20;
        else if (kind === 'pct') hgt += look === 'rings' ? 0 : 30;
        else if (kind === 'rate') hgt += o.graph ? 54 : 22;
        else if (kind === 'cores') hgt += 48;
        else hgt += 24;
      }
      if (look === 'rings' && rings) hgt += Math.ceil(rings / 2) * 86;
      return { w: look === 'rings' ? 170 : 190, h: Math.max(70, hgt) };
    }
    case 'notes': return { w: 140, h: 80 };
    case 'timer': return { w: 170, h: o.mode === 'stopwatch' ? 104 : 132 };
    case 'media': return { w: (o.cover === false ? 190 : 250) + (o.volume ? 30 : 0), h: 92 + (o.progress ? 10 : 0) };
    default: return WIDGETS[type]?.min ?? { w: 160, h: 100 };
  }
}
export const widgetFields = (type) => WIDGETS[type]?.fields() ?? [];

function optionsOf(container) {
  const def = WIDGETS[container.widget]?.defaults ?? {};
  return { ...def, ...(container.options ?? {}), ...(pending.get(container.id) ?? {}) };
}

// ---- syncing with the desktop's render ------------------------------------------------------

/** Called on every desktop render with the visible widgets and their rectangles. */
export function syncWidgets(target, entries) {
  layer = target;
  const seen = new Set();
  for (const { container, rect } of entries) {
    if (!WIDGETS[container.widget]) continue;
    seen.add(container.id);
    // One widget that fails to draw is left as it is (and logged); the others still update.
    try { syncOne(container, rect); } catch (error) {
      console.error(`Widget ${container.widget} ${container.id} could not be drawn`, error);
      ctx.reportError?.(`widget ${container.widget} ${container.id}`, error);
    }
  }
  for (const inst of [...instances.values()]) if (!seen.has(inst.id)) { try { destroy(inst); } catch { inst.el.remove(); instances.delete(inst.id); } }
  afterChange();
}

function syncOne(container, rect) {
  {
    let inst = instances.get(container.id);
    if (inst && inst.type !== container.widget) { destroy(inst); inst = null; }
    if (!inst) {
      const el = document.createElement('section');
      el.className = `widget acrylic widget-${container.widget}`;
      el.dataset.id = container.id;
      el.setAttribute('aria-label', container.name);
      const body = document.createElement('div');
      body.className = 'widget-body';
      el.append(body);
      inst = { id: container.id, type: container.widget, el, body, container, key: '' };
      Object.assign(inst, WIDGETS[container.widget].create(inst));
      instances.set(container.id, inst);
      layer.append(el);
    }
    inst.container = container;
    ctx.applyStyle(inst.el, container);
    ctx.placeAt(inst.el, rect);
    inst.el.classList.toggle('locked', !!container.locked);
    syncHandles(inst.el, !container.locked);
    const options = optionsOf(container);
    const key = JSON.stringify(options) + ctx.language;
    if (key !== inst.key) {
      inst.key = key;
      inst.options = options;
      inst.render(options);
    }
  }
}

function syncHandles(el, on) {
  const has = el.querySelector('.resize');
  if (on && !has)
    for (const edge of ['e', 's', 'se']) {
      const handle = document.createElement('div');
      handle.className = `resize resize-${edge}`;
      handle.dataset.edge = edge;
      el.append(handle);
    }
  if (!on && has) for (const h of el.querySelectorAll('.resize')) h.remove();
}

function destroy(inst) {
  inst.destroy?.();
  inst.el.remove();
  instances.delete(inst.id);
}

/** A setting changed in the flyout (or a note was typed): shows at once, saved shortly after. */
export function setWidgetOptions(id, patch, delay = 250) {
  const inst = instances.get(id);
  pending.set(id, { ...(pending.get(id) ?? {}), ...patch });
  if (inst) {
    const before = widgetMin(inst.container);
    inst.container.options = { ...(inst.container.options ?? {}), ...patch };
    const options = optionsOf(inst.container);
    inst.key = JSON.stringify(options) + ctx.language;
    inst.options = options;
    inst.render(options);
    afterChange();
    // Some settings change how much room the widget needs: lay out again only then, once a frame.
    const after = widgetMin(inst.container);
    if (after.w !== before.w || after.h !== before.h) ctx.rerender?.();
  }
  clearTimeout(saveTimers.get(id));
  saveTimers.set(id, setTimeout(() => {
    const options = pending.get(id);
    pending.delete(id);
    saveTimers.delete(id);
    if (options) ctx.send('widgetOptions', { id, options });
  }, delay));
}

export function widgetOptions(container) {
  return optionsOf(container);
}

/** The readings a system monitor shows on its tab: those of CPU, RAM, GPU, battery it shows at all. */
export function miniKeys(container) {
  const o = optionsOf(container);
  const keys = MINI_KEYS.filter((k) => o[k]);
  return keys.length ? keys : ['cpu', 'ram'];
}

const MINI_LABELS = { cpu: 'CPU', ram: 'RAM', gpu: 'GPU', battery: 'BAT' };
/** Fills (or refreshes) a monitor's tab with its short readings, from the latest sample. */
export function fillMini(el, container) {
  const keys = miniKeys(container);
  if (el.dataset.keys !== keys.join()) {
    el.dataset.keys = keys.join();
    el.replaceChildren(...keys.map((k) => {
      const seg = h('span', `mini-seg mini-${k}`);
      seg.append(h('span', 'mini-label', MINI_LABELS[k]), h('span', 'mini-value', '—'));
      return seg;
    }));
  }
  const s = lastSystem;
  const gpu = (s?.gpus ?? []).find((g) => g.load != null);
  const values = {
    cpu: s?.cpu != null ? [`${Math.round(s.cpu)}%`, s.cpu >= 85] : null,
    ram: s?.ram?.total ? [`${(s.ram.used / 2 ** 30).toFixed(s.ram.used < 10 * 2 ** 30 ? 1 : 0)}G`, s.ram.used / s.ram.total >= 0.9] : null,
    gpu: gpu ? [`${Math.round(gpu.load)}%`, gpu.load >= 85] : null,
    battery: s?.battery ? [`${s.battery.percent}%`, !s.battery.plugged && s.battery.percent <= 15] : null,
  };
  for (const seg of el.children) {
    const key = keys.find((k) => seg.classList.contains(`mini-${k}`));
    const [text, hot] = values[key] ?? ['—', false];
    const value = seg.lastElementChild;
    if (value.textContent !== text) value.textContent = text;
    seg.classList.toggle('hot', hot);
  }
}

// ---- data, visibility, ticking --------------------------------------------------------------

let lastLevel = null, lastLevelAt = 0;
let saver = false;
/** Power saver: the equalizer draws 20 times a second instead of 30; decorative motion rests (CSS). */
export function setWidgetSaver(onOff) { saver = onOff; }

export function feedWidgets(data) {
  if ('level' in data) { lastLevel = data.level; lastLevelAt = performance.now(); return; }
  if ('system' in data) lastSystem = data.system;
  if ('media' in data) lastMedia = data.media;
  for (const inst of instances.values()) inst.feed?.(data);
  if ('system' in data)
    for (const el of document.querySelectorAll('.dock-tab-mini')) {
      const inst = instances.get(el.dataset.id);
      if (inst) fillMini(el, inst.container);
    }
}

export function setWidgetsHidden(hidden) {
  hostHidden = hidden;
  layer?.classList.toggle('asleep', hidden); // CSS animations (the playing glow) stop too
  wake();
}

function wake() {
  if (!isHidden()) {
    const now = new Date();
    for (const inst of instances.values()) { inst.tick?.(now); inst.resume?.(); }
  }
  afterChange();
}

function afterChange() {
  scheduleTick();
  subscribe();
}

function scheduleTick() {
  clearTimeout(tickTimer);
  if (isHidden()) return;
  let need = null;
  for (const inst of instances.values()) {
    const n = inst.needs?.();
    if (n === 'second') { need = n; break; }
    if (n === 'minute') need = n;
  }
  if (!need) return;
  const now = Date.now();
  const wait = need === 'second' ? 1000 - (now % 1000) + 8 : 60000 - (now % 60000) + 30;
  tickTimer = setTimeout(() => {
    const date = new Date();
    for (const inst of instances.values()) inst.tick?.(date);
    scheduleTick();
  }, wait);
}

function subscribe() {
  let system = 0, media = false, level = false;
  const metrics = new Set();
  if (!isHidden())
    for (const inst of instances.values()) {
      if (inst.type === 'system') {
        const interval = Number(inst.options?.interval) || 2000;
        system = system ? Math.min(system, interval) : interval;
        for (const m of inst.metrics?.() ?? []) metrics.add(m);
        // A monitor on a screen edge shows its readings on its tab, closed or not.
        if (inst.container?.dock) for (const m of miniKeys(inst.container)) metrics.add(m);
      }
      if (inst.type === 'media') { media = true; if (inst.options?.viz && inst.options.viz !== 'off') level = true; }
    }
  const list = [...metrics].sort();
  if (system && !list.length) system = 0; // nothing to measure
  const key = `${system}|${media}|${level}|${list.join(',')}`;
  if (key === lastSubscription) return;
  lastSubscription = key;
  ctx.send('widgetSubscribe', { system, media, metrics: list, level });
}

// ---- small helpers --------------------------------------------------------------------------

function h(tag, className, text) {
  const e = document.createElement(tag);
  if (className) e.className = className;
  if (text !== undefined) e.textContent = text;
  return e;
}

function button(className, label, glyph, onClick) {
  const b = h('button', `w-button ${className}`);
  b.type = 'button';
  b.title = label;
  b.setAttribute('aria-label', label);
  b.innerHTML = glyph;
  b.addEventListener('click', onClick);
  return b;
}

const SVG = {
  speaker: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 9.5h3.5L12 5.5v13l-4.5-4H4z" fill="currentColor"/><path class="waves" d="M15.5 9a4 4 0 0 1 0 6M18 6.5a7.5 7.5 0 0 1 0 11" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>',
  play: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M5 3.2v9.6L12.6 8z" fill="currentColor"/></svg>',
  pause: '<svg viewBox="0 0 16 16" aria-hidden="true"><rect x="4" y="3" width="2.8" height="10" rx="1" fill="currentColor"/><rect x="9.2" y="3" width="2.8" height="10" rx="1" fill="currentColor"/></svg>',
  next: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 3.5v9L10 8z" fill="currentColor"/><rect x="10.6" y="3.5" width="1.9" height="9" rx=".9" fill="currentColor"/></svg>',
  prev: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M12.5 3.5v9L6 8z" fill="currentColor"/><rect x="3.5" y="3.5" width="1.9" height="9" rx=".9" fill="currentColor"/></svg>',
  reset: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.2 8a4.8 4.8 0 1 0 1.5-3.5M3 2.5V5h2.5" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>',
  left: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M10 3.5 5.5 8l4.5 4.5" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>',
  right: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M6 3.5 10.5 8 6 12.5" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>',
  music: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 18V5l11-2v13" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linejoin="round"/><circle cx="6.5" cy="18" r="2.5" fill="none" stroke="currentColor" stroke-width="1.6"/><circle cx="17.5" cy="16" r="2.5" fill="none" stroke="currentColor" stroke-width="1.6"/></svg>',
};

function formatBytes(bytes, perSecond = false) {
  const units = ctx.language === 'en' ? ['B', 'KB', 'MB', 'GB', 'TB'] : ['Б', 'КБ', 'МБ', 'ГБ', 'ТБ'];
  let v = Math.max(0, Number(bytes) || 0), i = 0;
  while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
  const text = `${v >= 100 || i === 0 ? Math.round(v) : v.toFixed(1)} ${units[i]}`;
  return perSecond ? `${text}/${ctx.language === 'en' ? 's' : 'с'}` : text;
}

// ---- clock ----------------------------------------------------------------------------------

function createClock(inst) {
  let options = {};
  const dateStyle = () => (options.date === false && !options.dateStyle ? 'none' : options.dateStyle ?? 'long');
  const build = () => {
    inst.body.replaceChildren();
    const el = inst.el;
    el.style.setProperty('--clock-size', String(Math.min(200, Math.max(50, Number(options.size) || 100)) / 100));
    el.dataset.weight = options.weight ?? 'regular';
    el.dataset.align = options.align ?? 'center';
    if (options.face === 'analog') {
      const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
      svg.setAttribute('viewBox', '0 0 100 100');
      svg.classList.add('clock-face');
      let marks = '<circle cx="50" cy="50" r="47" class="dial"/>';
      for (let i = 0; i < 12; i++) {
        const a = (i * Math.PI) / 6, long = i % 3 === 0;
        const r1 = long ? 36 : 39, r2 = 43;
        marks += `<line x1="${50 + r1 * Math.sin(a)}" y1="${50 - r1 * Math.cos(a)}" x2="${50 + r2 * Math.sin(a)}" y2="${50 - r2 * Math.cos(a)}" class="${long ? 'mark long' : 'mark'}"/>`;
      }
      marks += '<line x1="50" y1="54" x2="50" y2="27" class="hand hour"/><line x1="50" y1="56" x2="50" y2="15" class="hand minute"/>';
      if (options.seconds) marks += '<line x1="50" y1="60" x2="50" y2="12" class="hand second"/>';
      marks += '<circle cx="50" cy="50" r="2.6" class="pin"/>';
      svg.innerHTML = marks;
      inst.body.append(svg);
    } else {
      inst.body.append(h('div', 'clock-time'));
    }
    if (dateStyle() !== 'none') inst.body.append(h('div', 'clock-date'));
    if (options.zone2) inst.body.append(h('div', 'clock-zone2'));
    inst.body.classList.toggle('analog', options.face === 'analog');
  };
  const parts = (date, zone) => new Intl.DateTimeFormat(locale(), {
    hour: '2-digit', minute: '2-digit', hour12: !options.h24, timeZone: zone || undefined,
  }).formatToParts(date);
  const timeText = (date, zone) => parts(date, zone).map((p) => p.value).join('');
  const tick = (date) => {
    if (options.face === 'analog') {
      const sec = date.getSeconds(), min = date.getMinutes() + sec / 60, hr = (date.getHours() % 12) + min / 60;
      const set = (cls, deg) => inst.body.querySelector(`.hand.${cls}`)?.setAttribute('transform', `rotate(${deg} 50 50)`);
      set('hour', hr * 30);
      set('minute', min * 6);
      set('second', sec * 6);
    } else {
      const time = inst.body.querySelector('.clock-time');
      time.replaceChildren();
      for (const p of parts(date)) {
        if (p.type === 'literal' && p.value.includes(':')) {
          const colon = h('span', 'clock-colon', p.value);
          if (options.blink && date.getSeconds() % 2) colon.classList.add('off');
          time.append(colon);
        } else if (p.type === 'dayPeriod') time.append(h('span', 'clock-period', p.value));
        else time.append(document.createTextNode(p.value));
      }
      if (options.seconds) time.append(h('span', 'clock-seconds', String(date.getSeconds()).padStart(2, '0')));
    }
    const dateEl = inst.body.querySelector('.clock-date');
    if (dateEl) {
      const style = dateStyle();
      const format = style === 'short' ? { day: '2-digit', month: '2-digit' }
        : style === 'weekday' ? { weekday: 'long' } : { weekday: 'long', day: 'numeric', month: 'long' };
      const text = new Intl.DateTimeFormat(locale(), format).format(date);
      dateEl.textContent = text.charAt(0).toUpperCase() + text.slice(1);
    }
    const zoneEl = inst.body.querySelector('.clock-zone2');
    if (zoneEl) zoneEl.textContent = `${zoneLabel(options.zone2)} · ${timeText(date, options.zone2)}`;
  };
  return {
    render(o) { options = o; build(); tick(new Date()); },
    tick,
    needs: () => (options.seconds || options.blink ? 'second' : 'minute'),
  };
}

// ---- calendar -------------------------------------------------------------------------------

function createCalendar(inst) {
  let options = {}, offset = 0, shownDay = '';
  const draw = () => {
    const today = new Date();
    shownDay = today.toDateString();
    const first = new Date(today.getFullYear(), today.getMonth() + offset, 1);
    const startDay = options.weekStart === 'sun' ? 0 : 1;
    const lead = (first.getDay() - startDay + 7) % 7;
    const start = new Date(first.getFullYear(), first.getMonth(), 1 - lead);

    const head = h('div', 'cal-head');
    const title = new Intl.DateTimeFormat(locale(), { month: 'long', year: 'numeric' }).format(first);
    const label = h('button', 'cal-title w-flat', title.charAt(0).toUpperCase() + title.slice(1));
    label.type = 'button';
    label.title = t('w_today');
    label.addEventListener('click', () => { offset = 0; draw(); });
    head.append(
      button('cal-nav', t('w_prevMonth'), SVG.left, () => { offset--; draw(); }),
      label,
      button('cal-nav', t('w_nextMonth'), SVG.right, () => { offset++; draw(); }),
    );

    const grid = h('div', 'cal-grid');
    grid.classList.toggle('weeks', !!options.weekNumbers);
    grid.setAttribute('role', 'grid');
    if (options.weekNumbers) grid.append(h('span', 'cal-dow wk', '#'));
    const dowFmt = new Intl.DateTimeFormat(locale(), { weekday: 'short' });
    for (let i = 0; i < 7; i++) grid.append(h('span', 'cal-dow', dowFmt.format(new Date(2024, 0, 7 + startDay + i)).replace('.', '')));
    for (let i = 0; i < 42; i++) {
      const d = new Date(start.getFullYear(), start.getMonth(), start.getDate() + i);
      if (options.weekNumbers && i % 7 === 0) grid.append(h('span', 'cal-wk', String(isoWeek(d))));
      const cell = h('span', 'cal-day', String(d.getDate()));
      if (d.getMonth() !== first.getMonth()) cell.classList.add('other');
      if (d.toDateString() === shownDay) { cell.classList.add('today'); cell.setAttribute('aria-current', 'date'); }
      const dow = d.getDay();
      if (dow === 0 || dow === 6) cell.classList.add('weekend');
      grid.append(cell);
    }
    inst.body.replaceChildren(head, grid);
  };
  return {
    render(o) { options = o; draw(); },
    tick(date) { if (date.toDateString() !== shownDay) draw(); },
    needs: () => 'minute',
  };
}

function isoWeek(date) {
  const d = new Date(Date.UTC(date.getFullYear(), date.getMonth(), date.getDate()));
  const day = d.getUTCDay() || 7;
  d.setUTCDate(d.getUTCDate() + 4 - day);
  const yearStart = new Date(Date.UTC(d.getUTCFullYear(), 0, 1));
  return Math.ceil(((d - yearStart) / 86400000 + 1) / 7);
}

// ---- system ---------------------------------------------------------------------------------

function createSystem(inst) {
  let options = {};
  const histories = new Map();    // id → last 60 values, for the graphs
  const rows = new Map();         // id → element, reused between samples
  const list = h('div', 'sys-list');
  inst.body.append(list);

  const pct = (v) => `${Math.round(v)}%`;
  const duration = (sec) => {
    const d = Math.floor(sec / 86400), hh = Math.floor((sec % 86400) / 3600), mm = Math.floor((sec % 3600) / 60);
    return d ? t('w_daysHours', d, hh) : hh ? t('w_hoursMinutes', hh, mm) : t('w_minutesOnly', mm);
  };
  const rememberHistory = (id, v) => {
    const hist = histories.get(id) ?? Array(59).fill(v);
    hist.push(v);
    if (hist.length > 60) hist.shift();
    histories.set(id, hist);
    return hist;
  };

  /** What to show, in order: percentages (bar or ring), rates with graphs, cores, plain facts. */
  const describe = (s, dry = false) => {
    const out = [];
    const remember = dry ? (id, v) => [v] : rememberHistory;
    const o = options;
    if (o.cpu && s.cpu != null) out.push({ id: 'cpu', kind: 'pct', label: t('w_m_cpu'), value: pct(s.cpu), fraction: s.cpu / 100, graph: remember('cpu', s.cpu / 100) });
    if (o.cores && s.cores?.length) out.push({ id: 'cores', kind: 'cores', label: t('w_coresN', s.cores.length), values: s.cores });
    if (o.freq && s.freq) out.push({ id: 'freq', kind: 'info', label: t('w_m_freq'), value: t('w_ghz', s.freq.toFixed(2)) });
    // Each graphics card on its own; its name only when there is more than one.
    const gpus = s.gpus ?? [];
    gpus.forEach((g, i) => {
      const name = gpus.length > 1 ? g.name : '';
      if (o.gpu && g.load != null)
        out.push({ id: 'gpu' + i, kind: 'pct', label: name || t('w_m_gpu'), value: pct(g.load), short: pct(g.load), fraction: g.load / 100, graph: remember('gpu' + i, g.load / 100) });
      if (o.vram && g.vram != null) out.push(g.vramTotal
        ? { id: 'vram' + i, kind: 'pct', label: name ? `${t('w_m_vram')} · ${name}` : t('w_m_vram'), value: `${formatBytes(g.vram)} / ${formatBytes(g.vramTotal)}`, short: pct(100 * g.vram / g.vramTotal), fraction: g.vram / g.vramTotal }
        : { id: 'vram' + i, kind: 'info', label: t('w_m_vram'), value: formatBytes(g.vram) });
    });
    if (o.ram && s.ram) out.push({ id: 'ram', kind: 'pct', label: t('w_m_ram'), value: `${formatBytes(s.ram.used)} / ${formatBytes(s.ram.total)}`, short: pct(100 * s.ram.used / s.ram.total), fraction: s.ram.used / s.ram.total });
    if (o.commit && s.commit) out.push({ id: 'commit', kind: 'pct', label: t('w_m_commit'), value: `${formatBytes(s.commit.used)} / ${formatBytes(s.commit.total)}`, short: pct(100 * s.commit.used / s.commit.total), fraction: s.commit.used / s.commit.total });
    if (o.disks && s.disks) for (const d of s.disks)
      out.push({ id: 'disk-' + d.name, kind: 'pct', label: d.label ? `${d.name} ${d.label}` : d.name, value: t('w_free', formatBytes(d.total - d.used)), short: d.name, fraction: d.used / d.total });
    if (o.net && s.net) {
      const peak = remember('net', s.net.down + s.net.up);
      out.push({ id: 'net', kind: 'rate', label: t('w_m_net'), value: `↓ ${formatBytes(s.net.down, true)}  ↑ ${formatBytes(s.net.up, true)}`, graph: scaled(peak) });
    }
    if (o.battery && s.battery) {
      const b = s.battery;
      const state = b.charging ? t('w_charging') : b.plugged ? t('w_plugged') : b.remaining ? t('w_left', duration(b.remaining)) : '';
      out.push({ id: 'battery', kind: 'pct', label: t('w_m_battery'), value: `${b.percent}%${state ? ' · ' + state : ''}`, short: `${b.percent}%`, fraction: b.percent / 100, low: !b.plugged && b.percent <= 15 });
    }
    if (o.uptime && s.uptime != null) out.push({ id: 'uptime', kind: 'info', label: t('w_m_uptime'), value: duration(s.uptime) });
    if (o.procs && s.procs != null) out.push({ id: 'procs', kind: 'info', label: t('w_m_procs'), value: String(s.procs) });
    return out;
  };
  const scaled = (hist) => { const max = Math.max(1, ...hist); return hist.map((v) => v / max); };

  const makeRow = (d) => {
    const look = options.look;
    const r = h('div', `sys-item sys-${d.kind}`);
    if (d.kind === 'pct' && look === 'rings') {
      r.classList.add('ring');
      r.innerHTML = '<svg viewBox="0 0 40 40" aria-hidden="true"><circle class="track" cx="20" cy="20" r="16"/><circle class="arc" cx="20" cy="20" r="16" pathLength="100"/></svg>';
      r.append(h('span', 'ring-value'), h('span', 'sys-label'));
      return r;
    }
    const top = h('div', 'sys-top');
    top.append(h('span', 'sys-label'), h('span', 'sys-value'));
    r.append(top);
    if (d.kind === 'pct' && look === 'bars') {
      const meter = h('div', 'sys-meter');
      meter.append(h('div', 'sys-fill'));
      r.append(meter);
    }
    if (d.kind === 'cores') r.append(h('div', 'sys-cores'));
    if (d.kind === 'rate' && look !== 'compact') r.append(h('div', 'sys-sub'));
    if (d.graph && options.graph && look !== 'compact') {
      const canvas = h('canvas', 'sys-graph');
      r.append(canvas);
    }
    return r;
  };

  const update = (r, d) => {
    const hot = options.alerts && ((d.fraction ?? 0) >= 0.9 || d.low);
    r.classList.toggle('hot', !!hot);
    if (r.classList.contains('ring')) {
      r.querySelector('.arc').style.strokeDasharray = `${Math.max(0, Math.min(100, (d.fraction ?? 0) * 100))} 100`;
      r.querySelector('.ring-value').textContent = d.short ?? d.value;
      r.querySelector('.sys-label').textContent = d.label;
      r.title = `${d.label}: ${d.value}`;
      return;
    }
    r.querySelector('.sys-label').textContent = d.label;
    r.querySelector('.sys-value').textContent = d.value;
    const fill = r.querySelector('.sys-fill');
    if (fill) fill.style.transform = `scaleX(${Math.max(0, Math.min(1, d.fraction ?? 0))})`;
    const sub = r.querySelector('.sys-sub');
    if (sub) { sub.textContent = d.sub ?? ''; sub.hidden = !d.sub; }
    const cores = r.querySelector('.sys-cores');
    if (cores) {
      while (cores.childElementCount < d.values.length) cores.append(h('i'));
      while (cores.childElementCount > d.values.length) cores.lastChild.remove();
      d.values.forEach((v, i) => {
        const bar = cores.children[i];
        bar.style.transform = `scaleY(${Math.max(0.04, v / 100)})`;
        bar.classList.toggle('hot', options.alerts && v >= 90);
      });
      cores.title = d.values.map((v, i) => `${i + 1}: ${Math.round(v)}%`).join('  ');
    }
    const canvas = r.querySelector('.sys-graph');
    if (canvas && d.graph) drawGraph(canvas, d.graph);
  };

  const drawGraph = (canvas, values) => {
    const dpr = devicePixelRatio || 1, w = canvas.clientWidth, hgt = canvas.clientHeight;
    if (!w || !hgt) return;
    if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(hgt * dpr)) { canvas.width = Math.round(w * dpr); canvas.height = Math.round(hgt * dpr); }
    const g = canvas.getContext('2d');
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.clearRect(0, 0, w, hgt);
    if (values.length < 2) return;
    const step = w / 59;
    const color = getComputedStyle(inst.el).getPropertyValue('--sys-tint').trim() || '#60a5fa';
    g.beginPath();
    values.forEach((v, i) => {
      const x = w - (values.length - 1 - i) * step, y = hgt - Math.max(0, Math.min(1, v)) * (hgt - 2) - 1;
      if (i === 0) g.moveTo(x, y); else g.lineTo(x, y);
    });
    g.strokeStyle = color;
    g.lineWidth = 1.5;
    g.lineJoin = 'round';
    g.stroke();
    g.lineTo(w, hgt);
    g.lineTo(w - (values.length - 1) * step, hgt);
    g.closePath();
    const fade = g.createLinearGradient(0, 0, 0, hgt);
    fade.addColorStop(0, color + '55');
    fade.addColorStop(1, color + '00');
    g.fillStyle = fade;
    g.fill();
  };

  const feed = (data) => {
    const s = data.system;
    if (!s) return;
    const items = describe(s);
    const seen = new Set();
    let ringRow = null;
    const order = [];
    for (const d of items) {
      seen.add(d.id);
      let r = rows.get(d.id);
      if (!r) { r = makeRow(d); rows.set(d.id, r); }
      update(r, d);
      // Rings sit side by side in one wrapping row; everything else is a line of its own.
      if (r.classList.contains('ring')) {
        if (!ringRow) { ringRow = list.querySelector(':scope > .sys-rings') ?? h('div', 'sys-rings'); order.push(ringRow); }
        ringRow.append(r);
      } else order.push(r);
    }
    for (const [id, r] of rows) if (!seen.has(id)) { r.remove(); rows.delete(id); }
    const stale = list.querySelector(':scope > .sys-rings');
    if (stale && stale !== ringRow) stale.remove();
    if (ringRow) {
      const n = ringRow.children.length;
      ringRow.style.setProperty('--ring-cols', String(n <= 3 ? n : n === 4 ? 2 : 3));
    }
    inst.el.classList.toggle('rings-only', !!ringRow && order.length === 1);
    order.forEach((e, i) => { if (list.children[i] !== e) list.insertBefore(e, list.children[i] ?? null); });
    while (list.children.length > order.length) list.lastChild.remove();
    empty.hidden = items.length > 0;
  };
  const empty = h('p', 'w-muted', t('w_nothingShown'));
  inst.body.append(empty);

  return {
    render(o) {
      const lookChanged = options.look !== o.look || options.graph !== o.graph;
      options = o;
      inst.el.dataset.look = o.look ?? 'bars';
      inst.el.style.setProperty('--sys-tint', TINT_COLORS[o.tint] ?? 'var(--accent)');
      empty.textContent = t('w_nothingShown');
      if (lookChanged) { rows.clear(); list.replaceChildren(); }
      if (lastSystem) feed({ system: lastSystem });
    },
    feed,
    needs: () => null,
    metrics: () => SYSTEM_METRICS.filter((k) => options[k]),
    shownRows: () => (lastSystem ? describe(lastSystem, true).map((d) => d.kind) : []),
  };
}

// ---- notes ----------------------------------------------------------------------------------

function createNotes(inst) {
  const area = h('textarea', 'note-text');
  area.spellcheck = true;
  area.maxLength = 20000;
  area.placeholder = t('w_notePlaceholder');
  area.setAttribute('aria-label', t('widget_notes'));
  area.addEventListener('input', () => setWidgetOptions(inst.id, { text: area.value }, 700));
  area.addEventListener('keydown', (event) => event.stopPropagation());
  inst.body.append(area);
  return {
    render(o) {
      area.placeholder = t('w_notePlaceholder');
      area.style.fontSize = `${Math.min(32, Math.max(11, Number(o.size) || 15))}px`;
      area.dataset.font = o.font ?? 'sans';
      // Never overwrite what is being typed with an older copy from the host.
      if (document.activeElement !== area && area.value !== (o.text ?? '')) area.value = o.text ?? '';
    },
    needs: () => null,
  };
}

// ---- timer / stopwatch ------------------------------------------------------------------------

function createTimer(inst) {
  let options = {};
  let running = false, startedAt = 0, before = 0, endTimer = 0, finished = false;
  const display = h('div', 'timer-display');
  const controls = h('div', 'timer-controls');
  const presets = h('div', 'timer-presets');
  const main = button('primary', t('w_start'), SVG.play, () => (running ? pause() : start()));
  const reset = button('', t('w_reset'), SVG.reset, () => { stop(); before = 0; finished = false; show(); });
  controls.append(reset, main);
  inst.body.append(display, controls, presets);

  const elapsed = () => before + (running ? Date.now() - startedAt : 0);
  const total = () => Math.max(1, Number(options.minutes) || 25) * 60000;
  const show = () => {
    const ms = options.mode === 'stopwatch' ? elapsed() : Math.max(0, total() - elapsed());
    const s = Math.ceil(ms / 1000 - (options.mode === 'stopwatch' ? 0.999 : 0));
    const hh = Math.floor(s / 3600), mm = Math.floor((s % 3600) / 60), ss = s % 60;
    display.textContent = (hh ? `${hh}:${String(mm).padStart(2, '0')}` : String(mm).padStart(2, '0')) + `:${String(ss).padStart(2, '0')}`;
    inst.el.classList.toggle('running', running);
    inst.el.classList.toggle('finished', finished);
    main.innerHTML = running ? SVG.pause : SVG.play;
    main.title = running ? t('w_pause') : t('w_start');
    main.setAttribute('aria-label', main.title);
  };
  const start = () => {
    if (options.mode !== 'stopwatch' && elapsed() >= total()) before = 0;
    finished = false;
    running = true;
    startedAt = Date.now();
    armEnd();
    show();
    afterChange();
  };
  const pause = () => { before = elapsed(); stop(); show(); };
  const stop = () => { running = false; clearTimeout(endTimer); afterChange(); };
  // The end is a timer of its own: it rings even while the desktop is covered and nothing else ticks.
  const armEnd = () => {
    clearTimeout(endTimer);
    if (options.mode === 'stopwatch' || !running) return;
    endTimer = setTimeout(() => {
      before = total();
      running = false;
      finished = true;
      show();
      afterChange();
      ctx.toast(t('w_timerDone', inst.container.name));
      if (options.sound) chime();
    }, Math.max(0, total() - elapsed()));
  };
  return {
    render(o) {
      const modeChanged = options.mode !== undefined && o.mode !== options.mode;
      options = o;
      if (modeChanged) { stop(); before = 0; finished = false; }
      presets.replaceChildren();
      presets.hidden = o.mode === 'stopwatch';
      for (const m of [5, 15, 25, 45]) {
        const b = h('button', `w-chip${Number(o.minutes) === m ? ' active' : ''}`, t('w_min', m));
        b.type = 'button';
        b.addEventListener('click', () => { stop(); before = 0; finished = false; setWidgetOptions(inst.id, { minutes: m }); });
        presets.append(b);
      }
      armEnd();
      show();
    },
    tick: show,
    needs: () => (running ? 'second' : null),
    destroy: () => clearTimeout(endTimer),
  };
}

function chime() {
  try {
    const audio = new AudioContext();
    [0, 0.28, 0.56].forEach((at) => {
      const osc = audio.createOscillator(), gain = audio.createGain();
      osc.frequency.value = 880;
      gain.gain.setValueAtTime(0.0001, audio.currentTime + at);
      gain.gain.exponentialRampToValueAtTime(0.18, audio.currentTime + at + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, audio.currentTime + at + 0.22);
      osc.connect(gain).connect(audio.destination);
      osc.start(audio.currentTime + at);
      osc.stop(audio.currentTime + at + 0.24);
    });
    setTimeout(() => audio.close(), 1200);
  } catch { /* no audio device */ }
}

// ---- now playing ------------------------------------------------------------------------------

function createMedia(inst) {
  let options = {}, current = null, shownCover = '';
  const ambient = h('div', 'media-ambient');           // the cover, blurred, glowing behind everything
  const cover = h('div', 'media-cover');
  const info = h('div', 'media-info');
  const title = h('div', 'media-title');
  const artist = h('div', 'media-artist');
  const source = h('div', 'media-source');
  const eq = h('span', 'media-eq');  // the small equalizer next to the player's name ("mini")
  for (let i = 0; i < 4; i++) eq.append(h('i'));
  const sourceRow = h('div', 'media-source-row');
  sourceRow.append(eq, source);
  const bar = h('div', 'media-progress');
  const fill = h('div', 'media-progress-fill');
  bar.append(fill);
  const times = h('div', 'media-times');
  const controls = h('div', 'media-controls');
  const prev = button('', t('w_previous'), SVG.prev, () => ctx.send('mediaControl', { action: 'previous' }));
  const play = button('primary', t('w_playPause'), SVG.play, () => ctx.send('mediaControl', { action: 'playPause' }));
  const next = button('', t('w_next'), SVG.next, () => ctx.send('mediaControl', { action: 'next' }));
  controls.append(prev, play, next, times);
  // Optional: the playing program's own volume (its slider in the Windows mixer), top right.
  const volumeRow = h('div', 'media-volume');
  const speaker = h('span', 'media-speaker');
  speaker.innerHTML = SVG.speaker;
  const volume = h('input', 'media-volume-range');
  Object.assign(volume, { type: 'range', min: 0, max: 100, step: 1 });
  volume.setAttribute('aria-label', t('w_volume'));
  let volumeSent = 0, volumeHeld = -Infinity, volumeTimer = 0;
  const sendVolume = () => { volumeSent = performance.now(); ctx.send('mediaVolume', { value: volume.value / 100 }); };
  volume.addEventListener('input', () => {
    volumeHeld = performance.now();
    if (lastMedia) lastMedia.volume = volume.value / 100; // until the host reports the new level
    paintVolume();
    // At most ~20 changes a second while dragging, and always the last one.
    clearTimeout(volumeTimer);
    if (performance.now() - volumeSent > 50) sendVolume();
    else volumeTimer = setTimeout(sendVolume, 50);
  });
  const paintVolume = () => {
    volume.style.setProperty('--fill', `${volume.value}%`);
    volume.title = `${t('w_volume')}: ${volume.value}%`;
    speaker.classList.toggle('muted', +volume.value === 0);
  };
  volumeRow.append(speaker, volume);
  // With the slider, the player reads like one: the time beside the progress line, the volume at
  // the end of the buttons' row; without it, the time stays at the end of the buttons' row.
  const progressRow = h('div', 'media-progress-row');
  progressRow.append(bar);
  controls.append(volumeRow);
  info.append(title, artist, sourceRow, progressRow, controls);
  const viz = h('canvas', 'media-viz');
  inst.el.prepend(ambient, viz);
  inst.body.append(cover, info);
  const visualizer = createVisualizer(inst, viz, cover, () => !!current?.playing);

  const placeholder = () => {
    const ph = h('div', 'media-placeholder');
    ph.innerHTML = SVG.music;
    return ph;
  };
  cover.append(placeholder());

  // A new picture is decoded first, then cross-faded over the old one: no blank frame, no broken image.
  const setCover = async (url) => {
    if (url === shownCover) return;
    shownCover = url;
    let layer;
    if (url) {
      const img = new Image();
      img.alt = '';
      img.decoding = 'async';
      img.src = url;
      try { await img.decode(); } catch { if (shownCover === url) { shownCover = ''; setCover(''); } return; }
      if (shownCover !== url) return;
      layer = img;
    } else layer = placeholder();
    layer.classList.add('media-layer', 'entering');
    cover.append(layer);
    requestAnimationFrame(() => layer.classList.remove('entering'));
    for (const old of [...cover.children].slice(0, -1)) {
      old.classList.add('leaving');
      setTimeout(() => old.remove(), 450);
    }
    ambient.style.backgroundImage = url ? `url("${url}")` : '';
  };

  const fmt = (sec) => {
    sec = Math.max(0, Math.floor(sec));
    const hh = Math.floor(sec / 3600), mm = Math.floor((sec % 3600) / 60), ss = sec % 60;
    return (hh ? `${hh}:${String(mm).padStart(2, '0')}` : String(mm)) + `:${String(ss).padStart(2, '0')}`;
  };
  const position = () => {
    const m = current;
    if (!m?.duration) return 0;
    let pos = m.position;
    if (m.playing && m.measured) pos += Math.max(0, (Date.now() - m.measured) / 1000) * (m.rate || 1);
    return Math.min(m.duration, pos);
  };
  const showProgress = () => {
    const visible = !!(options.progress && current?.duration);
    bar.hidden = times.hidden = progressRow.hidden = !visible;
    if (!visible) return;
    const pos = position();
    fill.style.transform = `scaleX(${pos / current.duration})`;
    times.textContent = `${fmt(pos)} / ${fmt(current.duration)}`;
  };

  const show = (m) => {
    current = m;
    const playing = !!m?.playing;
    inst.el.classList.toggle('idle', !m);
    inst.el.classList.toggle('playing', playing);
    inst.el.classList.toggle('effects', options.glow !== false);
    inst.el.dataset.viz = options.viz ?? 'bars';
    visualizer.update(options.viz ?? 'bars');
    inst.el.classList.toggle('no-cover', !options.cover);
    cover.hidden = !options.cover;
    sourceRow.hidden = !options.source || !m?.app;
    // The slider shows the program's level unless it was just moved (the host's answer may lag).
    volumeRow.hidden = !options.volume || m?.volume == null;
    inst.el.classList.toggle('with-volume', !volumeRow.hidden);
    if (!volumeRow.hidden && times.parentNode !== progressRow) progressRow.append(times);
    if (volumeRow.hidden && times.parentNode !== controls) controls.insertBefore(times, volumeRow);
    if (!volumeRow.hidden && performance.now() - volumeHeld > 1500) {
      volume.value = String(Math.round(m.volume * 100));
      paintVolume();
    }
    inst.el.style.setProperty('--media-color', m?.color ?? 'var(--accent)');
    if (!m) {
      title.textContent = t('w_nothingPlaying');
      title.title = '';
      artist.textContent = '';
      setCover('');
      for (const b of [prev, play, next]) b.disabled = true;
      play.innerHTML = SVG.play;
      showProgress();
      return;
    }
    title.textContent = m.title || t('w_unknownTitle');
    title.title = [m.title, m.artist].filter(Boolean).join(' — ');
    artist.textContent = m.artist || '';
    source.textContent = m.app || '';
    setCover(m.picture || '');
    prev.disabled = !m.canPrevious;
    next.disabled = !m.canNext;
    play.disabled = !m.canPlayPause;
    play.innerHTML = playing ? SVG.pause : SVG.play;
    play.title = playing ? t('w_pause') : t('w_play');
    showProgress();
  };
  return {
    render(o) { options = o; show(lastMedia); },
    feed(data) { if ('media' in data) { show(data.media); visualizer.recolor(); afterChange(); } },
    tick: showProgress,
    resume: () => visualizer.update(options.viz ?? 'bars'),
    destroy: () => visualizer.stop(),
    needs: () => (options.progress && current?.playing && current?.duration ? 'second' : null),
  };
}

/**
 * The equalizer: bands that move with the real sound level (the output device's meter, ~30 a
 * second from the host), each band with its own rhythm so they don't move as one. Drawn on a
 * canvas at up to 30 frames a second, only while music plays and the desktop can be seen.
 */
function createVisualizer(inst, canvas, cover, isPlaying) {
  const BANDS = 32;
  const levels = new Float32Array(BANDS);
  let style = 'bars', frame = 0, last = 0, energy = 0;
  const seeds = Array.from({ length: BANDS }, (_, i) => [1.3 + (i * 7) % 5 * 0.37, 2.1 + (i * 3) % 7 * 0.29, (i * 2.399) % 6.28]);

  const target = (i, time, side) => {
    const [a, b, phase] = seeds[i];
    const wobble = 0.55 + 0.25 * Math.sin(time * a + phase) + 0.2 * Math.sin(time * b * 1.7 + phase * 2);
    const tilt = 1 - 0.45 * (i / BANDS); // a little more in the low bands, as music has
    return Math.min(1, side * wobble * tilt * 1.35);
  };

  const draw = (now) => {
    frame = 0;
    if (style === 'off' || style === 'mini' || !isPlaying() || isHidden()) { clear(); return; }
    // Next frame in ~33 ms (50 in power saver): a timer, then the display's next refresh, so a
    // 144-165 Hz screen doesn't wake the page 165 times a second just to skip most of them.
    const gap = saver ? 50 : 33;
    frame = setTimeout(() => { frame = requestAnimationFrame(draw); }, Math.max(0, gap - 6));
    last = now;
    // Real level when the host sends it; a gentle stand-in if the meter is silent or unavailable.
    const fresh = lastLevel && now - lastLevelAt < 600;
    const peak = fresh ? lastLevel[0] : 0.42;
    energy += ((fresh ? Math.min(1, peak * 1.6) : 0.42) - energy) * 0.35;
    const time = now / 1000;
    for (let i = 0; i < BANDS; i++) {
      const side = fresh ? Math.min(1, (i % 2 ? lastLevel[2] : lastLevel[1]) * 1.6) : energy;
      const want = target(i, time, (side + energy) / 2);
      levels[i] += (want - levels[i]) * (want > levels[i] ? 0.55 : 0.18); // fast up, slow down
    }
    paint();
  };

  // Size and colour are looked up only when they change, not every frame (layout reads are costly).
  const g2d = canvas.getContext('2d');
  let box = { w: 0, h: 0, dpr: 1 }, tint = '', ringAt = null;
  new ResizeObserver(() => { ringAt = null; box = { w: canvas.clientWidth, h: canvas.clientHeight, dpr: Math.min(devicePixelRatio || 1, 1.5) }; }).observe(canvas);
  const size = () => {
    const { w, h: hgt, dpr } = box;
    if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(hgt * dpr)) { canvas.width = Math.round(w * dpr); canvas.height = Math.round(hgt * dpr); }
    g2d.setTransform(dpr, 0, 0, dpr, 0, 0);
    return { g: g2d, w, h: hgt };
  };
  const clear = () => { const { g, w, h } = size(); g.clearRect(0, 0, w, h); };
  const color = () => (tint ||= getComputedStyle(inst.el).getPropertyValue('--media-color').trim() || '#60a5fa');

  const paint = () => {
    const { g, w, h } = size();
    if (!w || !h) return;
    g.clearRect(0, 0, w, h);
    const c = color();
    g.fillStyle = c;
    g.strokeStyle = c;
    if (style === 'bars' || style === 'led') {
      const n = Math.max(8, Math.min(BANDS, Math.floor(w / 10))), gap = 2, bw = (w - gap * (n - 1)) / n;
      const maxH = h * 0.55;
      for (let i = 0; i < n; i++) {
        const v = levels[Math.floor(i * BANDS / n)], bh = Math.max(2, v * maxH), x = i * (bw + gap);
        if (style === 'led') {
          const cell = 4, cells = Math.round(bh / (cell + 2));
          for (let k = 0; k < cells; k++) {
            g.globalAlpha = 0.35 + 0.5 * (k / Math.max(1, maxH / (cell + 2)));
            g.fillRect(x, h - (k + 1) * (cell + 2), bw, cell);
          }
        } else {
          const grad = g.createLinearGradient(0, h - bh, 0, h);
          grad.addColorStop(0, c + 'cc');
          grad.addColorStop(1, c + '22');
          g.fillStyle = grad;
          g.globalAlpha = 1;
          roundTop(g, x, h - bh, bw, bh, Math.min(3, bw / 2));
        }
      }
      g.globalAlpha = 1;
    } else if (style === 'mirror') {
      const n = Math.max(8, Math.min(BANDS, Math.floor(w / 9))), gap = 2, bw = (w - gap * (n - 1)) / n, mid = h / 2;
      g.globalAlpha = 0.5;
      for (let i = 0; i < n; i++) {
        const v = levels[Math.floor(Math.abs(i - n / 2) * 2 * BANDS / n) % BANDS], bh = Math.max(1, v * h * 0.42);
        g.fillRect(i * (bw + gap), mid - bh, bw, bh * 2);
      }
      g.globalAlpha = 1;
    } else if (style === 'wave') {
      const time = performance.now() / 1000;
      for (let layer = 0; layer < 3; layer++) {
        g.beginPath();
        g.globalAlpha = 0.55 - layer * 0.15;
        g.lineWidth = 2 - layer * 0.5;
        for (let x = 0; x <= w; x += 3) {
          const band = levels[Math.floor((x / w) * (BANDS - 1))];
          const y = h * 0.62 + Math.sin(x / (22 + layer * 9) + time * (2 + layer) + layer) * band * h * (0.22 - layer * 0.05);
          if (x === 0) g.moveTo(x, y); else g.lineTo(x, y);
        }
        g.stroke();
      }
      g.globalAlpha = 1;
    } else if (style === 'ring') {
      ringAt ||= (() => { const wr = inst.el.getBoundingClientRect(), c = cover.getBoundingClientRect(); return { left: c.left - wr.left, top: c.top - wr.top, width: c.width, height: c.height }; })();
      const cr = ringAt, wr = { left: 0, top: 0 };
      if (!cr.width) return;
      const cx = cr.left - wr.left + cr.width / 2, cy = cr.top - wr.top + cr.height / 2, r = cr.width / 2 + 3;
      const n = 48;
      g.lineCap = 'round';
      g.lineWidth = 2;
      g.globalAlpha = 0.85;
      for (let i = 0; i < n; i++) {
        const a = (i / n) * Math.PI * 2 - Math.PI / 2;
        const v = levels[Math.floor(Math.abs(Math.sin(a / 2)) * (BANDS - 1))];
        const len = 2 + v * Math.min(18, cr.width * 0.22);
        g.beginPath();
        g.moveTo(cx + Math.cos(a) * r, cy + Math.sin(a) * r);
        g.lineTo(cx + Math.cos(a) * (r + len), cy + Math.sin(a) * (r + len));
        g.stroke();
      }
      g.globalAlpha = 1;
    }
  };

  const roundTop = (g, x, y, w, hgt, r) => {
    g.beginPath();
    g.moveTo(x, y + hgt);
    g.lineTo(x, y + r);
    g.quadraticCurveTo(x, y, x + r, y);
    g.lineTo(x + w - r, y);
    g.quadraticCurveTo(x + w, y, x + w, y + r);
    g.lineTo(x + w, y + hgt);
    g.closePath();
    g.fill();
  };

  return {
    recolor() { tint = ''; ringAt = null; },
    update(next) {
      style = next;
      if (!frame && style !== 'off' && style !== 'mini' && isPlaying() && !isHidden()) frame = requestAnimationFrame(draw);
      if (style === 'off' || style === 'mini') clear();
    },
    stop() { cancelAnimationFrame(frame); clearTimeout(frame); frame = 0; },
  };
}

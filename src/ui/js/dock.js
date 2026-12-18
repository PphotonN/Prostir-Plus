// Zones docked to a screen edge as tabs, like the tabs of folder dividers. A docked zone shows only
// its tab; clicking the tab (or holding a dragged file over it) slides the zone out next to it.
// Tabs on one edge keep the order of their saved positions; one that is placed right after
// another joins it, so a row of tabs reads as one block, one after another.

/** Thickness of a tab across the edge at normal size, px. */
export const TAB_THICK = 30;
/** Sizes a tab can be set to (1 = normal). */
export const TAB_SCALE_MIN = 0.7, TAB_SCALE_MAX = 2;
/** The size a zone's look asks for its tab, within the limits. */
export const tabScale = (style) => Math.min(TAB_SCALE_MAX, Math.max(TAB_SCALE_MIN, Number(style?.tabScale) || 1));
/** Thickness of a tab of that size. */
export const tabThick = (scale = 1) => Math.round(TAB_THICK * scale);
/** A tab that starts this close after the end of the previous one joins its block. */
export const STACK_SNAP = 16;
/** Gap between joined tabs, px. */
export const TAB_GAP = 2;

export const EDGES = ['left', 'right', 'top', 'bottom'];
export const isEdge = (e) => EDGES.includes(e);
/** What can live on a screen edge as a tab: a zone, or the system monitor (readings on its tab). */
export const canDock = (c) => c?.kind === 'zone' || (c?.kind === 'widget' && c.widget === 'system');
/** The readings a system monitor's tab can show, in this order. */
export const MINI_KEYS = ['cpu', 'ram', 'gpu', 'battery'];
/**
 * A monitor's tab: a fixed cell per reading (a label over its value, upright), so it does not jump
 * as the numbers change. On a side edge the cells are stacked, on the top or bottom in a row.
 */
export const miniThick = (scale = 1, side = false) => Math.round((side ? 46 : 40) * scale);
export const miniLength = (count, scale = 1, side = false) => Math.round((Math.max(1, count) * (side ? 38 : 46) + (side ? 12 : 14)) * scale);
const vertical = (edge) => edge === 'left' || edge === 'right';

let measure = null;
/** Length of a tab along its edge: its title and some room, grown with the tab's size. */
export function tabLength(title, scale = 1) {
  if (!measure) {
    try { measure = new OffscreenCanvas(1, 1).getContext('2d'); } catch { measure = null; }
  }
  let text;
  if (measure) {
    measure.font = `600 ${12 * scale}px "Segoe UI Variable Text", "Segoe UI", sans-serif`;
    text = measure.measureText(title).width;
  } else {
    text = title.length * 7 * scale;
  }
  return Math.round(Math.min(260 * scale, Math.max(64 * scale, text + 30 * scale)));
}

/** The screen edge nearest to a point, how far it is, and where along the edge (0..1). */
export function edgeAt(x, y, width, height) {
  const d = { left: x, right: width - x, top: y, bottom: height - y };
  const edge = EDGES.reduce((best, e) => (d[e] < d[best] ? e : best), 'left');
  const along = vertical(edge) ? y / Math.max(1, height) : x / Math.max(1, width);
  return { edge, distance: Math.max(0, d[edge]), along: Math.min(1, Math.max(0, along)) };
}

/**
 * Places the tabs of docked zones. `docked` is [{ id, dock, at, length, thick? }] where `at` is
 * where the tab starts along its edge (0..1) and `thick` its thickness (TAB_THICK if not given).
 * Tabs joined into one block all stand as thick as the thickest of them, so a block reads as one
 * even row; `ownThick` keeps each tab's own thickness.
 * Returns a Map id -> { edge, x, y, width, height, thick, ownThick, start, length, joinPrev, joinNext }.
 */
export function layoutDocks(docked, width, height) {
  const result = new Map();
  for (const edge of EDGES) {
    const size = vertical(edge) ? height : width;
    const tabs = docked
      .filter((d) => d.dock === edge)
      .map((d) => ({ ...d, length: Math.min(d.length, size) }))
      .sort((a, b) => a.at - b.at || String(a.id).localeCompare(String(b.id)));
    // Forward: in saved order, never overlapping; close enough after the previous one = joined to it.
    let prevEnd = null;
    for (const tab of tabs) {
      let start = Math.min(Math.max(0, tab.at * size), size - tab.length);
      if (prevEnd !== null && start < prevEnd + STACK_SNAP) start = prevEnd + TAB_GAP;
      tab.start = start;
      prevEnd = start + tab.length;
    }
    // Backward: a block pushed past the end of the edge moves back as a whole.
    let limit = size;
    for (let i = tabs.length - 1; i >= 0; i--) {
      const tab = tabs[i];
      if (tab.start + tab.length > limit) tab.start = Math.max(0, limit - tab.length);
      limit = tab.start - TAB_GAP;
    }
    const joined = (a, b) => b.start - (a.start + a.length) <= TAB_GAP + 0.5;
    const blockThick = new Map();
    for (let i = 0; i < tabs.length;) {
      let j = i;
      while (j + 1 < tabs.length && joined(tabs[j], tabs[j + 1])) j++;
      const block = tabs.slice(i, j + 1);
      const thick = Math.max(...block.map((x) => x.thick ?? TAB_THICK));
      for (const x of block) blockThick.set(x, thick);
      i = j + 1;
    }
    tabs.forEach((tab, i) => {
      const prev = tabs[i - 1], next = tabs[i + 1];
      const joinPrev = !!prev && joined(prev, tab);
      const joinNext = !!next && joined(tab, next);
      const t = blockThick.get(tab) ?? tab.thick ?? TAB_THICK;
      const rect = edge === 'left' ? { x: 0, y: tab.start, width: t, height: tab.length }
        : edge === 'right' ? { x: width - t, y: tab.start, width: t, height: tab.length }
        : edge === 'top' ? { x: tab.start, y: 0, width: tab.length, height: t }
        : { x: tab.start, y: height - t, width: tab.length, height: t };
      result.set(tab.id, { edge, ...rect, thick: t, ownThick: tab.thick ?? TAB_THICK, start: tab.start, length: tab.length, joinPrev, joinNext });
    });
  }
  return result;
}

/**
 * Where a docked zone opens: like a drawer, flush against its screen edge, as large as the zone,
 * starting where its tab starts. While it is open the tab rides on its outer side (see tabShift),
 * level with the zone's top (or left) edge, so the zone and its tab read as one sheet with a tab,
 * like a folder divider, with no step between them.
 */
export function panelRect(tab, size, width, height) {
  const t = tab.thick ?? TAB_THICK;
  const w = Math.min(size.width, width - t - 8);
  const h = Math.min(size.height, height - t - 8);
  const clamp = (v, lo, hi) => Math.min(Math.max(v, lo), Math.max(lo, hi));
  switch (tab.edge) {
    case 'left': return { x: 0, y: clamp(tab.y, 0, height - h), width: w, height: h };
    case 'right': return { x: width - w, y: clamp(tab.y, 0, height - h), width: w, height: h };
    case 'top': return { x: clamp(tab.x, 0, width - w), y: 0, width: w, height: h };
    default: return { x: clamp(tab.x, 0, width - w), y: height - h, width: w, height: h };
  }
}

/**
 * How far a tab moves with its opened zone: out to the zone's outer side (overlapping it by 1 px,
 * so there is no seam) and, given the tab's place, along the edge to the nearer end of the zone,
 * so the tab is always level with one of the zone's corners, never a step away from it.
 * `flush` says which end ('start': top or left, 'end': bottom or right).
 */
export function tabShift(edge, panel, tab) {
  const across = edge === 'left' ? panel.width - 1 : edge === 'right' ? -(panel.width - 1)
    : edge === 'top' ? panel.height - 1 : -(panel.height - 1);
  let along = 0, flush = 'start';
  if (tab) {
    const v = vertical(edge);
    const start = v ? tab.y : tab.x;
    const length = tab.length ?? (v ? tab.height : tab.width);
    const p0 = v ? panel.y : panel.x, p1 = p0 + (v ? panel.height : panel.width);
    const toStart = p0 - start, toEnd = p1 - length - start;
    if (length < p1 - p0 && Math.abs(toEnd) < Math.abs(toStart)) { along = toEnd; flush = 'end'; } else along = toStart;
  }
  return vertical(edge) ? { dx: across, dy: along, along, flush } : { dx: along, dy: across, along, flush };
}

/**
 * Where the open drawers go when several are open on one edge: in the order they were opened, each
 * where it would open by itself if that is free; otherwise on the side of the open ones in its way
 * that matches the order of their tabs (after them if its tab comes later, before them if earlier),
 * else on the other side. If they still meet but all of them fit along the edge together, they
 * shift along it to stand side by side, in the order of their tabs; if not, they stay where they
 * are and meet (the caller closes the older ones).
 * `order` is the open ids, `base` a Map id -> { tab: { edge, start? }, rect }. Returns a Map id -> rect.
 */
export function stackDrawers(order, base, width, height) {
  const out = new Map();
  for (const id of order) {
    const b = base.get(id);
    if (!b) continue;
    const edge = b.tab.edge, side = vertical(edge);
    const size = side ? height : width;
    const startOf = (r) => (side ? r.y : r.x);
    const lenOf = (r) => (side ? r.height : r.width);
    const len = lenOf(b.rect);
    const others = [...out.entries()].filter(([o]) => base.get(o).tab.edge === edge).map(([, r]) => [startOf(r), startOf(r) + lenOf(r)]);
    const free = (s) => s >= -0.5 && s + len <= size + 0.5 && others.every(([a, z]) => s + len <= a + 0.5 || s >= z - 0.5);
    const start = startOf(b.rect);
    const tabAt = (x) => x.tab.start ?? startOf(x.rect);
    let at = start;
    if (!free(start)) {
      const after = others.map(([, z]) => z).filter((s) => s >= start && free(s)).sort((p, q) => p - q);
      const before = others.map(([a]) => a - len).filter((s) => s <= start && free(s)).sort((p, q) => q - p);
      const any = [...others.map(([, z]) => z), ...others.map(([a]) => a - len)].filter(free).sort((p, q) => Math.abs(p - start) - Math.abs(q - start));
      // The open ones in the way, and whether this tab comes before all of them on the edge.
      const inWay = [...out.keys()].filter((o) => base.get(o).tab.edge === edge && (() => { const r = out.get(o); return startOf(r) < start + len - 0.5 && start < startOf(r) + lenOf(r) - 0.5; })());
      const earlier = inWay.length > 0 && inWay.every((o) => tabAt(b) < tabAt(base.get(o)));
      at = (earlier ? before[0] ?? after[0] : after[0] ?? before[0]) ?? any[0] ?? start;
    }
    out.set(id, side ? { ...b.rect, y: at } : { ...b.rect, x: at });
  }
  for (const edge of EDGES) {
    const side = vertical(edge), size = side ? height : width;
    const ids = [...out.keys()].filter((id) => base.get(id).tab.edge === edge);
    const startOf = (r) => (side ? r.y : r.x), lenOf = (r) => (side ? r.height : r.width);
    const tabAt = (id) => base.get(id).tab.start ?? startOf(base.get(id).rect);
    const spans = ids.map((id) => ({ id, s: startOf(out.get(id)), l: lenOf(out.get(id)) }));
    const byPlace = [...spans].sort((a, b) => a.s - b.s);
    const meet = byPlace.some((x, i) => i && x.s < byPlace[i - 1].s + byPlace[i - 1].l - 0.5);
    const outOfOrder = byPlace.some((x, i) => i && tabAt(x.id) < tabAt(byPlace[i - 1].id));
    spans.sort((a, b) => tabAt(a.id) - tabAt(b.id)); // packed in the order of their tabs
    if ((!meet && !outOfOrder) || spans.reduce((n, x) => n + x.l, 0) > size + 0.5) continue;
    let end = 0;
    for (const x of spans) { x.s = Math.max(x.s, end); end = x.s + x.l; }      // push the later ones on
    let limit = size;
    for (let i = spans.length - 1; i >= 0; i--) { spans[i].s = Math.min(spans[i].s, limit - spans[i].l); limit = spans[i].s; } // and back inside
    for (const x of spans) out.set(x.id, side ? { ...out.get(x.id), y: x.s } : { ...out.get(x.id), x: x.s });
  }
  return out;
}

/** The saved start (0..1) for a tab whose middle is at `along` (0..1) of its edge. */
export function dockAtFor(edge, along, length, width, height) {
  const size = vertical(edge) ? height : width;
  return Math.min(1, Math.max(0, (along * size - length / 2) / Math.max(1, size)));
}

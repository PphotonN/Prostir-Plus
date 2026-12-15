// Icon layout: pure functions, no DOM. Tested by tests/layout.test.mjs.
//
// Coordinates: the area is the display work area in CSS pixels. Saved positions are fractions
// (0..1) of the free range (area − one cell − padding), the same convention as Prostir+ 0.8,
// so a layout scales with resolution changes instead of drifting off-screen.

export const PADDING = 8;

const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' });

/** Size of one icon cell (icon + label) for the given icon settings. */
export function cellSize(icons, appearance = {}) {
  const size = icons?.size ?? 48;
  const spacing = icons?.spacing ?? 8;
  const fontSize = appearance.fontSize ?? 12;
  const lines = appearance.lines ?? 2;
  const width = Math.round(size + 36 + spacing);
  const height = Math.round(size + 10 + Math.ceil(fontSize * 1.34) * lines + 8 + spacing);
  return { width, height };
}

/** Items in display order: folders first (optional), then by the chosen key, natural number order. */
export function sortItems(items, icons = {}) {
  const key = icons.sort ?? 'name';
  const direction = icons.descending ? -1 : 1;
  const byKey = {
    name: (a, b) => collator.compare(a.label, b.label),
    size: (a, b) => a.size - b.size,
    type: (a, b) => collator.compare(a.typeName ?? '', b.typeName ?? ''),
    modified: (a, b) => a.modified - b.modified,
  }[key] ?? ((a, b) => collator.compare(a.label, b.label));

  return [...items].sort((a, b) => {
    if (icons.foldersFirst !== false && (a.kind === 'folder') !== (b.kind === 'folder'))
      return a.kind === 'folder' ? -1 : 1;
    return direction * byKey(a, b) || collator.compare(a.label, b.label) || collator.compare(a.name, b.name);
  });
}

/** Grid geometry for an area. Cells are filled top to bottom, then left to right, like Windows. */
export function gridOf(width, height, cell) {
  const cols = Math.max(1, Math.floor((width - PADDING * 2) / cell.width));
  const rows = Math.max(1, Math.floor((height - PADDING * 2) / cell.height));
  return { cols, rows, cell };
}

export const cellPoint = (grid, col, row) => ({
  x: PADDING + col * grid.cell.width,
  y: PADDING + row * grid.cell.height,
});

export function nearestCell(grid, x, y) {
  const col = Math.round((x - PADDING) / grid.cell.width);
  const row = Math.round((y - PADDING) / grid.cell.height);
  return {
    col: Math.min(grid.cols - 1, Math.max(0, col)),
    row: Math.min(grid.rows - 1, Math.max(0, row)),
  };
}

/** Closest unoccupied cell to (col,row), searching outwards ring by ring. */
export function nearestFreeCell(grid, col, row, occupied) {
  const key = (c, r) => c * 10000 + r;
  if (!occupied.has(key(col, row))) return { col, row };
  const maxRing = Math.max(grid.cols, grid.rows);
  for (let ring = 1; ring <= maxRing; ring++) {
    let best = null;
    let bestDistance = Infinity;
    for (let c = col - ring; c <= col + ring; c++) {
      for (let r = row - ring; r <= row + ring; r++) {
        if (Math.max(Math.abs(c - col), Math.abs(r - row)) !== ring) continue;
        if (c < 0 || r < 0 || c >= grid.cols || r >= grid.rows || occupied.has(key(c, r))) continue;
        const d = (c - col) ** 2 + (r - row) ** 2;
        if (d < bestDistance) { bestDistance = d; best = { col: c, row: r }; }
      }
    }
    if (best) return best;
  }
  return null;
}

export function firstFreeCell(grid, occupied) {
  for (let col = 0; col < grid.cols; col++)
    for (let row = 0; row < grid.rows; row++)
      if (!occupied.has(col * 10000 + row)) return { col, row };
  return null;
}

/**
 * On-screen rectangle of a zone or bar (pixels). Zones use their saved bounds; a collapsed zone
 * is just its header. Bars size themselves to their buttons.
 */
export function containerRect(container, memberCount, width, height, minHeight = 80, separators = 0, minWidth = 160) {
  const ZONE_HEADER = 34, BAR_BUTTON = 44, BAR_GAP = 4, BAR_PAD = 8, BAR_SEP = 9;
  if (container.kind === 'bar') {
    const slots = Math.max(1, memberCount) + separators;
    const length = BAR_PAD * 2 + Math.max(1, memberCount) * BAR_BUTTON + separators * BAR_SEP + (slots - 1) * BAR_GAP + 2;
    const thickness = BAR_PAD * 2 + BAR_BUTTON + 2;
    const vertical = container.orientation === 'vertical';
    const w = Math.min(width, vertical ? thickness : length), h = Math.min(height, vertical ? length : thickness);
    return place(container, w, h, width, height);
  }
  const fullW = container.pw ?? container.width * width;
  const fullH = container.ph ?? container.height * height;
  const w = Math.min(width, Math.max(minWidth, fullW));
  const openH = Math.min(height, Math.max(minHeight, fullH));
  const collapsed = container.kind === 'zone' && container.collapsed && container.showHeader !== false; // no header, nothing to collapse to
  const h = collapsed ? ZONE_HEADER : openH;
  // A collapsed zone keeps the position it has when open (it only loses height below its header).
  const rect = place(container, w, openH, width, height);
  return { ...rect, height: h };
}

function place(container, w, h, width, height) {
  const x = container.ax ? resolveAnchor(container.ax, container.dx ?? 0, w, width) : container.x * width;
  const y = container.ay ? resolveAnchor(container.ay, container.dy ?? 0, h, height) : container.y * height;
  return { x: clamp(x, 0, width - w), y: clamp(y, 0, height - h), width: w, height: h };
}

/** Grid cells covered by rectangles (zones, bars): loose icons never go under them. */
export function blockedCells(grid, rects) {
  const blocked = new Set();
  for (let col = 0; col < grid.cols; col++) {
    for (let row = 0; row < grid.rows; row++) {
      const { x, y } = cellPoint(grid, col, row);
      const hit = rects.some((r) => x < r.x + r.width && x + grid.cell.width > r.x && y < r.y + r.height && y + grid.cell.height > r.y);
      if (hit) blocked.add(col * 10000 + row);
    }
  }
  return blocked;
}

/** Fraction ↔ pixel conversion for saved positions. */
// ---- anchors ---------------------------------------------------------------------------------
// When the screen size changes (resolution, scaling, taskbar, window resize), things keep their
// distance from the edge they are nearest to — or from the middle when they are centred — so
// groups of icons and zones neither drift apart nor stretch. Sizes stay in pixels.

const CENTRE_BAND = 0.1; // within 10% of the middle counts as centred

/** Anchor of a span [pos, pos+size] inside [0, total]: { a: 'l'|'c'|'r', d: px }. */
export function anchorOf(pos, size, total) {
  const centre = pos + size / 2;
  if (Math.abs(centre - total / 2) <= total * CENTRE_BAND) return { a: 'c', d: centre - total / 2 };
  if (centre < total / 2) return { a: 'l', d: pos };
  return { a: 'r', d: total - pos - size };
}

export function resolveAnchor(a, d, size, total) {
  if (a === 'r') return total - size - d;
  if (a === 'c') return total / 2 + d - size / 2;
  return d;
}

const clamp = (v, lo, hi) => Math.min(Math.max(v, lo), Math.max(lo, hi));

/** Saved icon position → pixels. Anchored positions win; older fraction-only positions still work. */
export function toPixels(position, width, height, cell) {
  if (position.ax) {
    return {
      x: clamp(resolveAnchor(position.ax, position.dx ?? 0, cell.width, width), PADDING, width - cell.width - PADDING),
      y: clamp(resolveAnchor(position.ay, position.dy ?? 0, cell.height, height), PADDING, height - cell.height - PADDING),
    };
  }
  return {
    x: PADDING + position.x * Math.max(0, width - cell.width - PADDING * 2),
    y: PADDING + position.y * Math.max(0, height - cell.height - PADDING * 2),
  };
}

/** Pixels → saved position: fractions (for older versions) plus edge anchors. */
export function toFraction(x, y, width, height, cell) {
  const rangeX = Math.max(1, width - cell.width - PADDING * 2);
  const rangeY = Math.max(1, height - cell.height - PADDING * 2);
  const h = anchorOf(x, cell.width, width), v = anchorOf(y, cell.height, height);
  return {
    x: Math.min(1, Math.max(0, (x - PADDING) / rangeX)),
    y: Math.min(1, Math.max(0, (y - PADDING) / rangeY)),
    ax: h.a, dx: Math.round(h.d * 10) / 10,
    ay: v.a, dy: Math.round(v.d * 10) / 10,
  };
}

/** Saved bounds of a zone or bar from its pixel rectangle on a screen of this size. */
export function containerBounds(rect, width, height, kind) {
  const h = anchorOf(rect.x, rect.width, width), v = anchorOf(rect.y, rect.height, height);
  const bounds = {
    x: rect.x / width, y: rect.y / height,
    ax: h.a, dx: Math.round(h.d), ay: v.a, dy: Math.round(v.d),
  };
  if (kind !== 'bar') {
    bounds.w = rect.width / width;
    bounds.h = rect.height / height;
    bounds.pw = Math.round(rect.width);
    bounds.ph = Math.round(rect.height);
  }
  return bounds;
}

/**
 * Places the loose desktop items (those not in a container).
 * Returns { placed: [{item, x, y}], overflow: [item], grid }.
 *  - auto: sorted order, ignoring saved positions (they are kept for when auto is turned off).
 *  - grid: saved positions snap to the nearest free cell; new items take the first free cell.
 *  - free: saved positions are used as they are; new items take the first free cell.
 */
export function layoutDesktop({ items, icons, appearance, width, height, blocked = [] }) {
  const cell = cellSize(icons, appearance);
  const grid = gridOf(width, height, cell);
  const occupied = blockedCells(grid, blocked);
  const placed = [];
  const overflow = [];
  const sorted = sortItems(items, icons);
  const mode = icons?.mode ?? 'grid';
  const positions = icons?.positions ?? {};

  const occupy = ({ col, row }) => occupied.add(col * 10000 + row);
  const placeInCell = (item, c) => {
    occupy(c);
    placed.push({ item, ...cellPoint(grid, c.col, c.row), col: c.col, row: c.row });
  };

  const pending = [];
  if (mode === 'auto') {
    pending.push(...sorted);
  } else {
    for (const item of sorted) {
      const saved = positions[item.name.toLowerCase()];
      if (!saved) { pending.push(item); continue; }
      const p = toPixels(saved, width, height, cell);
      if (mode === 'free') {
        const x = Math.min(p.x, Math.max(PADDING, width - cell.width - PADDING));
        const y = Math.min(p.y, Math.max(PADDING, height - cell.height - PADDING));
        occupy(nearestCell(grid, x, y));
        placed.push({ item, x, y });
      } else {
        const want = nearestCell(grid, p.x, p.y);
        const c = nearestFreeCell(grid, want.col, want.row, occupied);
        if (c) placeInCell(item, c); else overflow.push(item);
      }
    }
  }
  for (const item of pending) {
    const c = firstFreeCell(grid, occupied);
    if (c) placeInCell(item, c); else overflow.push(item);
  }
  return { placed, overflow, grid };
}

/**
 * Where dragged icons land. `drops` are [{name, x, y}] in pixels (top-left of each icon).
 * In grid mode each snaps to the nearest cell not taken by an icon that stays put.
 * Returns [{name, x, y}] in pixels.
 */
export function resolveDrop({ drops, staying, mode, grid, width, height, blocked = [] }) {
  const cell = grid.cell;
  const clampX = (x) => Math.min(Math.max(PADDING, x), Math.max(PADDING, width - cell.width - PADDING));
  const clampY = (y) => Math.min(Math.max(PADDING, y), Math.max(PADDING, height - cell.height - PADDING));
  if (mode === 'free') return drops.map((d) => ({ name: d.name, x: clampX(d.x), y: clampY(d.y) }));

  const occupied = blockedCells(grid, blocked);
  for (const p of staying) {
    const c = nearestCell(grid, p.x, p.y);
    occupied.add(c.col * 10000 + c.row);
  }
  const result = [];
  for (const d of drops) {
    const want = nearestCell(grid, clampX(d.x), clampY(d.y));
    const c = nearestFreeCell(grid, want.col, want.row, occupied);
    if (!c) continue;
    occupied.add(c.col * 10000 + c.row);
    result.push({ name: d.name, ...cellPoint(grid, c.col, c.row) });
  }
  return result;
}

// ---- smart guides ------------------------------------------------------------------------------
// While a zone or bar is moved or resized it snaps to the screen's edges and centre lines and to
// the edges and centres of other zones and bars, like alignment guides in design tools.

const GRID = 8;

/**
 * rect: the proposed rectangle; others: rectangles of other zones/bars; edge: null (move) or
 * 'e' | 's' | 'se' (resize). Returns { rect, guides: [{ axis: 'x'|'y', at, from, to }] }.
 */
export function snapRect(rect, others, width, height, edge = null, threshold = 6) {
  const result = { ...rect };
  const guides = [];
  const lines = (axis) => {
    const size = axis === 'x' ? width : height;
    const list = [0, size / 2, size].map((at) => ({ at, span: null }));
    for (const o of others) {
      const [start, length] = axis === 'x' ? [o.x, o.width] : [o.y, o.height];
      for (const at of [start, start + length / 2, start + length]) list.push({ at, span: o });
    }
    return list;
  };

  for (const axis of ['x', 'y']) {
    const pos = axis === 'x' ? 'x' : 'y', len = axis === 'x' ? 'width' : 'height';
    const resizing = edge && edge.includes(axis === 'x' ? 'e' : 's');
    if (edge && !resizing) continue; // resizing only moves the dragged edge
    const points = () => (resizing ? [result[pos] + result[len]] : [result[pos], result[pos] + result[len] / 2, result[pos] + result[len]]);

    let best = null;
    for (const line of lines(axis))
      for (const p of points()) {
        const d = line.at - p;
        if (Math.abs(d) <= threshold && (!best || Math.abs(d) < Math.abs(best))) best = d;
      }
    if (best !== null) {
      if (resizing) result[len] += best; else result[pos] += best;
    } else if (resizing) {
      result[len] = Math.round((result[pos] + result[len]) / GRID) * GRID - result[pos];
    } else {
      result[pos] = Math.round(result[pos] / GRID) * GRID;
    }
    if (best === null) continue;

    // Every line the snapped rectangle now touches gets drawn.
    for (const line of lines(axis))
      if (points().some((p) => Math.abs(line.at - p) < 0.5)) {
        const cross = axis === 'x' ? ['y', 'height'] : ['x', 'width'];
        const extent = axis === 'x' ? height : width;
        const from = line.span ? Math.min(result[cross[0]], line.span[cross[0]]) : 0;
        const to = line.span ? Math.max(result[cross[0]] + result[cross[1]], line.span[cross[0]] + line.span[cross[1]]) : extent;
        guides.push({ axis, at: line.at, from, to });
      }
  }
  return { rect: result, guides };
}

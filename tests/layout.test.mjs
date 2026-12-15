// Unit tests for the pure layout engine. Run: node --test tests/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  cellSize, sortItems, gridOf, layoutDesktop, resolveDrop, toFraction, toPixels, nearestFreeCell, PADDING,
} from '../src/ui/js/layout.js';

const item = (name, extra = {}) => ({ name, label: name.replace(/\.[^.]+$/, ''), kind: 'file', typeName: '', size: 0, modified: 0, ...extra });
const icons = (extra = {}) => ({ mode: 'grid', size: 48, spacing: 8, sort: 'name', foldersFirst: true, ...extra });

test('natural sort with folders first', () => {
  const sorted = sortItems([item('file10.txt'), item('file2.txt'), item('Zeta', { kind: 'folder' }), item('alpha.txt')], icons());
  assert.deepEqual(sorted.map((i) => i.name), ['Zeta', 'alpha.txt', 'file2.txt', 'file10.txt']);
});

test('descending sort keeps folders first', () => {
  const sorted = sortItems([item('a.txt'), item('b.txt'), item('Dir', { kind: 'folder' })], icons({ descending: true }));
  assert.deepEqual(sorted.map((i) => i.name), ['Dir', 'b.txt', 'a.txt']);
});

test('auto mode fills columns top to bottom and ignores saved positions', () => {
  const W = 1000, H = 400;
  const cell = cellSize(icons());
  const { placed, grid } = layoutDesktop({
    items: ['a', 'b', 'c', 'd', 'e'].map((n) => item(n + '.txt')),
    icons: icons({ mode: 'auto', positions: { 'a.txt': { x: 1, y: 1 } } }),
    width: W, height: H,
  });
  assert.equal(grid.rows, Math.floor((H - PADDING * 2) / cell.height));
  assert.deepEqual(placed.map((p) => [p.col, p.row]), [[0, 0], [0, 1], [0, 2], [1, 0], [1, 1]].slice(0, 5));
});

test('grid mode snaps saved positions and never overlaps', () => {
  const W = 1200, H = 800;
  const { placed } = layoutDesktop({
    items: [item('a.txt'), item('b.txt'), item('c.txt')],
    icons: icons({ positions: { 'a.txt': { x: 0.5, y: 0.5 }, 'b.txt': { x: 0.5, y: 0.5 } } }),
    width: W, height: H,
  });
  const cells = placed.map((p) => `${p.col},${p.row}`);
  assert.equal(new Set(cells).size, 3, 'each item has its own cell');
  const c = placed.find((p) => p.item.name === 'c.txt');
  assert.deepEqual([c.col, c.row], [0, 0], 'new item takes the first free cell');
});

test('free mode keeps exact positions', () => {
  const W = 1200, H = 800;
  const cell = cellSize(icons());
  const { placed } = layoutDesktop({
    items: [item('a.txt')], icons: icons({ mode: 'free', positions: { 'a.txt': { x: 0.25, y: 0.75 } } }), width: W, height: H,
  });
  const expected = toPixels({ x: 0.25, y: 0.75 }, W, H, cell);
  assert.deepEqual({ x: placed[0].x, y: placed[0].y }, expected);
});

test('items that do not fit go to overflow instead of overlapping', () => {
  const { placed, overflow, grid } = layoutDesktop({
    items: Array.from({ length: 30 }, (_, i) => item(`f${i}.txt`)), icons: icons(), width: 300, height: 300,
  });
  assert.equal(placed.length, grid.cols * grid.rows);
  assert.equal(overflow.length, 30 - placed.length);
});

test('fraction round-trip is stable', () => {
  const cell = cellSize(icons());
  const p = toPixels({ x: 0.3, y: 0.6 }, 1920, 1040, cell);
  const f = toFraction(p.x, p.y, 1920, 1040, cell);
  assert.ok(Math.abs(f.x - 0.3) < 1e-9 && Math.abs(f.y - 0.6) < 1e-9);
});

test('grid drop avoids cells of icons that stay', () => {
  const grid = gridOf(1000, 600, cellSize(icons()));
  const staying = [{ x: PADDING, y: PADDING }];
  const [moved] = resolveDrop({ drops: [{ name: 'x', x: PADDING + 3, y: PADDING + 2 }], staying, mode: 'grid', grid, width: 1000, height: 600 });
  assert.notDeepEqual([moved.x, moved.y], [PADDING, PADDING]);
});

test('nearest free cell searches outwards', () => {
  const grid = gridOf(1000, 1000, { width: 100, height: 100 });
  const occupied = new Set([0, 1, 10000]); // (0,0) (0,1) (1,0)
  assert.deepEqual(nearestFreeCell(grid, 0, 0, occupied), { col: 1, row: 1 });
});

test('loose icons never go under zones or bars', async () => {
  const { containerRect } = await import('../src/ui/js/layout.js');
  const W = 1200, H = 800;
  const zone = containerRect({ kind: 'zone', x: 0, y: 0, width: 0.3, height: 0.4 }, 3, W, H);
  const { placed } = layoutDesktop({
    items: Array.from({ length: 12 }, (_, i) => item(`f${i}.txt`)), icons: icons(), width: W, height: H, blocked: [zone],
  });
  const cell = cellSize(icons());
  for (const p of placed) {
    const overlaps = p.x < zone.x + zone.width && p.x + cell.width > zone.x && p.y < zone.y + zone.height && p.y + cell.height > zone.y;
    assert.ok(!overlaps, `${p.item.name} overlaps the zone`);
  }
});

test('icons keep their distance to the nearest edge when the screen grows or shrinks', async () => {
  const W = 1200, H = 800, cell = cellSize(icons());
  const right = toFraction(W - cell.width - 20, 300, W, H, cell);   // near the right edge
  const right2 = toFraction(W - 2 * cell.width - 20, 300, W, H, cell);
  const left = toFraction(40, 600, W, H, cell);                      // near the left/bottom
  assert.equal(right.ax, 'r');
  assert.equal(left.ax, 'l');
  for (const W2 of [900, 1600, 2560]) {
    const a = toPixels(right, W2, H, cell), b = toPixels(right2, W2, H, cell), c = toPixels(left, W2, H, cell);
    assert.equal(Math.round(W2 - a.x - cell.width), 20, 'right icon stays 20px from the right edge');
    assert.equal(Math.round(a.x - b.x), Math.round(cell.width), 'neighbours keep their spacing');
    assert.equal(Math.round(c.x), 40, 'left icon stays put');
  }
});

test('zones keep their size and edge distance; centred bars stay centred', async () => {
  const { containerRect, containerBounds } = await import('../src/ui/js/layout.js');
  const W = 1600, H = 900;
  const zone = { kind: 'zone', ...containerBoundsToModel(containerBounds({ x: 1200, y: 40, width: 360, height: 300 }, W, H, 'zone')) };
  for (const [W2, H2] of [[1280, 720], [2560, 1440]]) {
    const r = containerRect(zone, 3, W2, H2);
    assert.equal(Math.round(r.width), 360);
    assert.equal(Math.round(r.height), 300);
    assert.equal(Math.round(W2 - r.x - r.width), 40, 'still 40px from the right');
    assert.equal(Math.round(r.y), 40);
  }
  const barRect = containerRect({ kind: 'bar', x: 0, y: 0 }, 3, W, H);
  const bar = { kind: 'bar', ...containerBoundsToModel(containerBounds({ ...barRect, x: (W - barRect.width) / 2, y: H - barRect.height - 12 }, W, H, 'bar')) };
  const r2 = containerRect(bar, 3, 2560, 1440);
  assert.equal(Math.round(r2.x + r2.width / 2), 1280, 'centred bar stays centred');
  assert.equal(Math.round(1440 - r2.y - r2.height), 12, 'and 12px above the bottom');
  // A screen smaller than the zone: it shrinks to fit instead of going off screen.
  const small = containerRect(zone, 3, 300, 200);
  assert.ok(small.x >= 0 && small.x + small.width <= 300 && small.y + small.height <= 200);
});

function containerBoundsToModel(b) {
  return { x: b.x, y: b.y, width: b.w, height: b.h, ax: b.ax, dx: b.dx, ay: b.ay, dy: b.dy, pw: b.pw, ph: b.ph };
}

test('zones snap to screen centre and to other zones, with guides', async () => {
  const { snapRect } = await import('../src/ui/js/layout.js');
  const W = 1600, H = 900;
  // Centre of a 300px zone dragged to 3px left of the screen centre: snaps to it.
  const a = snapRect({ x: 647, y: 103, width: 300, height: 200 }, [], W, H);
  assert.equal(a.rect.x, 650);
  assert.ok(a.guides.some((g) => g.axis === 'x' && g.at === 800));
  // Top edge 4px below another zone's top: snaps to it; the guide spans both zones.
  const other = { x: 100, y: 200, width: 200, height: 100 };
  const b = snapRect({ x: 500, y: 204, width: 300, height: 150 }, [other], W, H);
  assert.equal(b.rect.y, 200);
  const g = b.guides.find((g) => g.axis === 'y' && g.at === 200);
  assert.ok(g && g.from === 100 && g.to === 800);
  // Nothing near: falls back to the 8px grid.
  const c = snapRect({ x: 413, y: 517, width: 300, height: 150 }, [other], W, H);
  assert.deepEqual([c.rect.x, c.rect.y], [416, 520]);
  // Resizing snaps only the dragged edge.
  const d = snapRect({ x: 100, y: 400, width: 197, height: 150 }, [other], W, H, 'e');
  assert.deepEqual([d.rect.x, d.rect.width], [100, 200]);
});

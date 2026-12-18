// Unit tests for edge tabs (docked zones). Run: node --test tests/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { layoutDocks, panelRect, tabShift, stackDrawers, edgeAt, dockAtFor, tabScale, tabThick, TAB_THICK, TAB_GAP } from '../src/ui/js/dock.js';

const W = 1600, H = 900;

test('a tab sits on its edge at its saved place', () => {
  const tabs = layoutDocks([{ id: 'a', dock: 'left', at: 0.5, length: 100 }], W, H);
  assert.deepEqual({ ...tabs.get('a') }, { edge: 'left', x: 0, y: 450, width: TAB_THICK, height: 100, thick: TAB_THICK, ownThick: TAB_THICK, start: 450, length: 100, joinPrev: false, joinNext: false });
  const right = layoutDocks([{ id: 'b', dock: 'right', at: 0, length: 80 }], W, H).get('b');
  assert.equal(right.x, W - TAB_THICK);
  const bottom = layoutDocks([{ id: 'c', dock: 'bottom', at: 0.25, length: 120 }], W, H).get('c');
  assert.deepEqual([bottom.x, bottom.y, bottom.width, bottom.height], [400, H - TAB_THICK, 120, TAB_THICK]);
});

test('tabs placed close together join into one block, in order', () => {
  const tabs = layoutDocks([
    { id: 'b', dock: 'left', at: 210 / H, length: 100 },
    { id: 'a', dock: 'left', at: 100 / H, length: 100 },
    { id: 'c', dock: 'left', at: 600 / H, length: 100 },
  ], W, H);
  const a = tabs.get('a'), b = tabs.get('b'), c = tabs.get('c');
  assert.equal(a.y, 100);
  assert.equal(b.y, 200 + TAB_GAP, 'b joins right after a');
  assert.ok(a.joinNext && b.joinPrev && !b.joinNext && !c.joinPrev, 'a and b form a block, c stands alone');
  assert.equal(c.y, 600);
});

test('overlapping tabs never overlap', () => {
  const tabs = layoutDocks([
    { id: 'a', dock: 'top', at: 0.5, length: 150 },
    { id: 'b', dock: 'top', at: 0.5, length: 150 },
    { id: 'c', dock: 'top', at: 0.52, length: 150 },
  ], W, H);
  const xs = ['a', 'b', 'c'].map((id) => tabs.get(id)).sort((p, q) => p.x - q.x);
  for (let i = 1; i < xs.length; i++) assert.ok(xs[i].x >= xs[i - 1].x + xs[i - 1].width, 'no overlap');
});

test('a block pushed past the end of an edge moves back inside', () => {
  const tabs = layoutDocks([
    { id: 'a', dock: 'right', at: 0.9, length: 100 },
    { id: 'b', dock: 'right', at: 0.95, length: 100 },
  ], W, H);
  const a = tabs.get('a'), b = tabs.get('b');
  assert.ok(b.y + b.height <= H, 'last tab inside');
  assert.ok(a.y + a.height <= b.y, 'still in order without overlap');
  assert.ok(a.joinNext && b.joinPrev);
});

test('the zone opens on screen, alongside its tab', () => {
  const left = layoutDocks([{ id: 'a', dock: 'left', at: 0.95, length: 100 }], W, H).get('a');
  const p = panelRect(left, { width: 400, height: 300 }, W, H);
  assert.ok(p.x === 0 && p.y + p.height <= H && p.y >= 0 && p.y <= left.y);
  const right = layoutDocks([{ id: 'b', dock: 'right', at: 0.1, length: 100 }], W, H).get('b');
  const q = panelRect(right, { width: 400, height: 300 }, W, H);
  assert.ok(q.x + q.width === W && q.y <= right.y);
  const huge = panelRect(left, { width: 5000, height: 5000 }, W, H);
  assert.ok(huge.width < W && huge.height < H, 'never larger than the screen');
});

test('nearest edge and the tab start for a pointer', () => {
  assert.equal(edgeAt(5, 400, W, H).edge, 'left');
  assert.equal(edgeAt(W - 3, 400, W, H).edge, 'right');
  assert.equal(edgeAt(800, 2, W, H).edge, 'top');
  assert.equal(edgeAt(800, H - 1, W, H).edge, 'bottom');
  assert.equal(edgeAt(10, 450, W, H).along, 0.5);
  assert.equal(dockAtFor('left', 0.5, 100, W, H), 400 / H, 'centred on the pointer');
  assert.equal(dockAtFor('left', 0, 100, W, H), 0, 'never before the edge start');
});

test('a larger tab is thicker, and its zone leaves room for it', () => {
  assert.equal(tabScale({ tabScale: 1.5 }), 1.5);
  assert.equal(tabScale({ tabScale: 9 }), 2);
  assert.equal(tabScale({}), 1);
  const thick = tabThick(1.5);
  const tabs = layoutDocks([{ id: 'a', dock: 'right', at: 0.2, length: 150, thick }], W, H);
  const a = tabs.get('a');
  assert.deepEqual([a.x, a.width, a.thick], [W - thick, thick, thick]);
  const p = panelRect(a, { width: W, height: 200 }, W, H);
  assert.ok(p.x >= thick + 8, 'a zone as wide as the screen still leaves room for its tab');
});

test('an opened zone is a drawer: flush with its edge, its tab on its outer side', () => {
  for (const edge of ['left', 'right', 'top', 'bottom']) {
    const tab = layoutDocks([{ id: 'a', dock: edge, at: 0.3, length: 120 }], W, H).get('a');
    const p = panelRect(tab, { width: 300, height: 200 }, W, H);
    const flush = { left: p.x === 0, right: p.x + p.width === W, top: p.y === 0, bottom: p.y + p.height === H }[edge];
    assert.ok(flush, `${edge}: flush with the edge`);
    const { dx, dy } = tabShift(edge, p);
    const moved = { x: tab.x + dx, y: tab.y + dy, width: tab.width, height: tab.height };
    // The moved tab touches the zone's outer side and lies along it.
    if (edge === 'left') assert.equal(moved.x, p.x + p.width - 1);
    if (edge === 'right') assert.equal(moved.x + moved.width, p.x + 1);
    if (edge === 'top') assert.equal(moved.y, p.y + p.height - 1);
    if (edge === 'bottom') assert.equal(moved.y + moved.height, p.y + 1);
    if (edge === 'left' || edge === 'right') assert.ok(moved.y >= p.y && moved.y + moved.height <= p.y + p.height);
    else assert.ok(moved.x >= p.x && moved.x + moved.width <= p.x + p.width);
  }
});

test('an open tab sits level with the nearer end of its zone', () => {
  const W = 1600, H = 900;
  const panel = { x: 0, y: 300, width: 400, height: 300 };
  const nearTop = tabShift('left', panel, { x: 0, y: 320, width: 30, height: 80, length: 80 });
  assert.equal(nearTop.flush, 'start');
  assert.equal(320 + nearTop.dy, 300);
  const nearBottom = tabShift('left', panel, { x: 0, y: 500, width: 30, height: 80, length: 80 });
  assert.equal(nearBottom.flush, 'end');
  assert.equal(500 + nearBottom.dy + 80, 600);
  const top = tabShift('top', { x: 900, y: 0, width: 500, height: 200 }, { x: 1300, y: 0, width: 90, height: 30, length: 90 });
  assert.equal(top.flush, 'end');
  assert.equal(1300 + top.dx + 90, 1400);
  assert.equal(top.dy, 199);
  void W; void H;
});

test('tabs joined in a block stand as thick as the thickest', () => {
  const W = 1600, H = 900;
  const r = layoutDocks([
    { id: 'a', dock: 'left', at: 0.2, length: 90, thick: 44 },
    { id: 'b', dock: 'left', at: 0.21, length: 60, thick: 30 },
    { id: 'c', dock: 'left', at: 0.22, length: 160, thick: 46 },
    { id: 'd', dock: 'left', at: 0.9, length: 60, thick: 30 },
  ], W, H);
  for (const id of ['a', 'b', 'c']) assert.equal(r.get(id).width, 46);
  assert.equal(r.get('b').ownThick, 30);
  assert.equal(r.get('d').width, 30);
});

test('drawers opened on one edge stand one after another while there is room', () => {
  const W = 1600, H = 850; // a, b and c together (900) do not fit
  const base = new Map([
    ['a', { tab: { edge: 'left' }, rect: { x: 0, y: 100, width: 400, height: 300 } }],
    ['b', { tab: { edge: 'left' }, rect: { x: 0, y: 200, width: 380, height: 300 } }],
    ['c', { tab: { edge: 'left' }, rect: { x: 0, y: 150, width: 380, height: 300 } }],
    ['d', { tab: { edge: 'top' }, rect: { x: 100, y: 0, width: 300, height: 200 } }],
  ]);
  const p = stackDrawers(['a', 'b', 'c', 'd'], base, W, H);
  assert.equal(p.get('a').y, 100);
  assert.equal(p.get('b').y, 400);   // below the first
  assert.equal(p.get('c').y, 150);   // the three do not fit along the edge: it stays (and the caller closes older ones)
  assert.equal(p.get('d').x, 100);   // another edge is not in the way
  const q = stackDrawers(['b', 'a'], base, W, H);
  assert.ok(q.get('a').y + 300 <= q.get('b').y);   // a's tab comes first: a stands before b
});

test('open drawers shift along the edge when together they fit', () => {
  const base = new Map([
    ['a', { tab: { edge: 'left' }, rect: { x: 0, y: 250, width: 400, height: 300 } }],
    ['b', { tab: { edge: 'left' }, rect: { x: 0, y: 300, width: 400, height: 300 } }],
  ]);
  const p = stackDrawers(['a', 'b'], base, 1600, 700);   // no room right below or above a, but 600 <= 700
  const a = p.get('a'), b = p.get('b');
  assert.ok(a.y + a.height <= b.y || b.y + b.height <= a.y);
  assert.ok(a.y >= 0 && b.y + b.height <= 700 && a.y + a.height <= 700);
});

test('open drawers stand in the order of their tabs', () => {
  const base = new Map([
    ['first', { tab: { edge: 'right', start: 100 }, rect: { x: 1200, y: 100, width: 400, height: 300 } }],
    ['second', { tab: { edge: 'right', start: 210 }, rect: { x: 1200, y: 210, width: 400, height: 300 } }],
  ]);
  // the second one opened first: the first one, whose tab is above, goes above it
  const p = stackDrawers(['second', 'first'], base, 1600, 900);
  assert.ok(p.get('first').y + 300 <= p.get('second').y);
});

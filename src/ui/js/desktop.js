// The desktop surface of one display: icons, zones, bars, selection, keyboard and drag.
// The page never touches files itself: every file action is a message to the native host,
// which uses the Windows Shell. Layout changes are sent as positions/membership updates.

import { send, on, receive } from './bridge.js';
import { t, setLanguage } from './i18n.js';
import { cellSize, layoutDesktop, resolveDrop, toFraction, nearestCell, nearestFreeCell, cellPoint, containerRect, blockedCells, containerBounds, snapRect } from './layout.js';
import { applyBackground, setPaused, backgroundReady, keepStill, sceneFrame } from './background.js';
import { setSceneSaver } from './scene.js';
import { initWidgets, syncWidgets, feedWidgets, setWidgetsHidden, setWidgetSaver, widgetMin, widgetFields, widgetOptions, setWidgetOptions } from './widgets.js';

const root = document.getElementById('desktop');
const background = document.getElementById('background');
const toastElement = document.getElementById('toast');

const state = { space: null, items: [], display: null, language: 'uk' };
const selection = new Set();
let anchorName = null;      // start of a Shift range
let focusName = null;       // keyboard focus
let lastLayout = null;      // result of layoutDesktop for the current render
let lastBlocked = [];       // rectangles of visible zones and bars
let lastContainers = [];    // { container, members, rect } of the current render
let gesture = null;         // pointer gesture in progress (drag or marquee)
let renaming = null;        // inline rename in progress
let renderQueued = false;
let pendingRename = null;   // new folder waiting to appear
let typeAhead = { text: '', timer: 0 };
let warnedBackground = false;
let itemsLoaded = false;    // the first listing of the space folder has arrived
let pendingDrops = [];      // drops from other apps waiting for their files to appear
let dropHighlight = null;   // element highlighted under an external drag

// Widgets live in a layer of their own that re-renders never rebuild (see widgets.js).
const widgetLayer = document.createElement('div');
widgetLayer.className = 'widget-layer';
initWidgets({
  send, applyStyle: (element, container) => applyContainerStyle(element, container), placeAt: (element, rect) => placeAt(element, rect),
  toast: (message) => toast(message), get language() { return state.language; }, rerender: () => scheduleRender(),
});
on('widgetData', (message) => feedWidgets(message));
on('widgetsHidden', ({ hidden }) => setWidgetsHidden(hidden));

// Power saver: the same picture, drawn more economically (see ProstirApp.SaverActive).
function applySaver(onOff) {
  document.documentElement.classList.toggle('saver', !!onOff);
  setSceneSaver(!!onOff);
  setWidgetSaver(!!onOff);
}
on('saver', ({ on: onOff }) => applySaver(onOff));

// ---- drags from other programs ----------------------------------------------------------------
// The page only notices them; the host then lays its own invisible window over the page, which
// takes the drop natively (Explorer, archivers, mail). If a drop is quicker than that, the files
// come here and are handed over with their paths.

let externalDragSent = 0;
function noticeExternalDrag(event) {
  event.preventDefault();
  if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy';
  const now = Date.now();
  if (now - externalDragSent > 250) {
    externalDragSent = now;
    send('externalDrag');
  }
}
document.addEventListener('dragenter', noticeExternalDrag, true);
document.addEventListener('dragover', noticeExternalDrag, true);
document.addEventListener('drop', (event) => {
  event.preventDefault();
  const files = event.dataTransfer?.files;
  if (files?.length && window.chrome?.webview?.postMessageWithAdditionalObjects) {
    window.chrome.webview.postMessageWithAdditionalObjects({ type: 'droppedFiles', x: event.clientX, y: event.clientY }, files);
  }
}, true);

// ---- host messages ---------------------------------------------------------------------------

on('state', (message) => {
  const spaceChanged = state.space?.id !== message.space.id;
  if (spaceChanged && state.space) {
    if (message.transition === 'handoff' && message.handoff) beginHandoff(message.handoff);
    else if (message.transition !== 'cut') beginSpaceTransition(state.space.id, message.space.id, message.spaces ?? state.spaces);
  }
  state.space = message.space;
  state.display = message.display;
  state.media = message.media ?? [];
  state.scene = message.scene ?? null;
  state.language = message.language;
  state.spaces = message.spaces ?? [];
  state.defaultStyles = message.defaultStyles ?? {};
  applySaver(message.saver);
  setLanguage(message.language);
  root.setAttribute('aria-label', t('desktop'));
  if (spaceChanged) {
    state.items = [];
    itemsLoaded = false;
    selection.clear();
    focusName = anchorName = null;
    warnedBackground = false;
  }
  render();
  if (spaceChanged) awaitArrival(message.space.id);
});

// After a switch: wait (briefly) until the new space's files and background picture are there,
// then let the still copy of the old space go and tell the host (the overview closes then).
let itemsArrived = null;
function awaitArrival(id) {
  const items = new Promise((resolve) => { itemsArrived = resolve; });
  if (itemsLoaded) itemsArrived();
  const ready = Promise.all([items, backgroundReady()]);
  Promise.race([ready, new Promise((r) => setTimeout(r, 350))]).then(() => {
    if (state.space?.id !== id) return;
    requestAnimationFrame(() => requestAnimationFrame(() => {
      finishSpaceTransition();
      send('spaceShown', { id });
    }));
  });
}

// ---- switching spaces: a still picture of the leaving space slides and fades away over the new one ----

let transition = null;

function beginSpaceTransition(fromId, toId, spaces) {
  if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
  transition?.overlay.remove();
  clearTimeout(transition?.timer);
  const order = spaces.map((s) => s.id);
  const dir = order.indexOf(toId) >= order.indexOf(fromId) ? 1 : -1;
  const overlay = document.createElement('div');
  overlay.className = 'space-transition';
  overlay.setAttribute('aria-hidden', 'true');
  const bg = background.cloneNode(true);
  bg.removeAttribute('id');
  bg.classList.add('background-still');
  // A cloned <video> shows nothing: its current frame instead (also kept for coming back here).
  const frame = keepStill();
  bg.querySelectorAll('video').forEach((copy) => {
    if (!frame) { copy.remove(); return; }
    const canvas = document.createElement('canvas');
    canvas.width = frame.width;
    canvas.height = frame.height;
    canvas.getContext('2d').drawImage(frame, 0, 0);
    canvas.className = copy.className;
    canvas.style.cssText = copy.style.cssText;
    copy.replaceWith(canvas);
  });
  // A cloned WebGL canvas is blank too: the scene's current picture instead.
  const scenePicture = sceneFrame();
  bg.querySelectorAll('canvas.bg-scene').forEach((copy) => {
    if (!scenePicture) { copy.remove(); return; }
    scenePicture.className = copy.className;
    scenePicture.style.cssText = copy.style.cssText;
    copy.replaceWith(scenePicture);
  });
  const icons = root.cloneNode(true);
  icons.removeAttribute('id');
  icons.removeAttribute('tabindex');
  icons.classList.add('desktop-still');
  icons.querySelectorAll('.selected, .focused').forEach((e) => e.classList.remove('selected', 'focused'));
  overlay.append(bg, icons);
  document.body.append(overlay);
  root.style.setProperty('--dir', String(dir));
  // The leaving space starts to move at once, while the new one gets ready underneath: the
  // switch answers the click in the same frame instead of after the files have been read.
  const lead = `translateX(${-dir * 1.5}%) scale(0.99)`;
  overlay.animate([{ transform: 'none' }, { transform: lead }], { duration: 180, easing: 'cubic-bezier(0.2, 0.8, 0.2, 1)', fill: 'forwards' });
  transition = { overlay, dir, lead };
}

/**
 * Coming from the overview: it zoomed the chosen card to fill the desktop. The desktop shows the
 * same picture over itself, the overview closes (nothing visible changes), and the picture then
 * fades into the live space.
 */
function beginHandoff(url) {
  transition?.overlay.remove();
  const overlay = document.createElement('div');
  overlay.className = 'space-handoff';
  overlay.setAttribute('aria-hidden', 'true');
  const img = new Image();
  img.src = url;
  overlay.append(img);
  const t = { overlay, handoff: true };
  transition = t;
  img.decode().catch(() => {}).then(() => {
    if (!t.done) document.body.append(overlay); // already there? the live space is shown as it is
    requestAnimationFrame(() => requestAnimationFrame(() => send('handoffReady')));
  });
}

function finishSpaceTransition() {
  const t = transition;
  if (!t || t.done) return;
  t.done = true;
  const end = () => {
    t.overlay.remove();
    root.classList.remove('space-in');
    if (transition === t) transition = null;
  };
  if (t.handoff) {
    if (!t.overlay.isConnected || matchMedia('(prefers-reduced-motion: reduce)').matches) { end(); return; }
    t.overlay.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 260, easing: 'cubic-bezier(0.3, 0, 0.3, 1)', fill: 'forwards' })
      .finished.then(end, end);
    return;
  }
  t.overlay.animate(
    [
      { transform: t.lead, opacity: 1 },
      { transform: `translateX(${-t.dir * 8}%) scale(0.97)`, opacity: 0 },
    ],
    { duration: 340, easing: 'cubic-bezier(0.4, 0, 0.2, 1)', fill: 'forwards' },
  ).finished.then(end, end);
  root.classList.remove('space-in');
  void root.offsetWidth; // restart the animation
  root.classList.add('space-in');
}

on('crossTarget', (message) => {
  if (!gesture?.dragging) return;
  gesture.cross = message.spaceId ? message : null;
  root.classList.toggle('dragging-away', !!gesture.cross);
  if (gesture.cross) toast(t('releaseToMove', message.name));
});

on('items', (message) => {
  if (message.spaceId !== state.space?.id) return;
  state.items = message.items;
  itemsLoaded = true;
  itemsArrived?.();
  placeArrivals();
  const names = new Set(state.items.map((i) => i.name.toLowerCase()));
  for (const name of [...selection]) if (!names.has(name.toLowerCase())) selection.delete(name);
  render();
  if (pendingRename && names.has(pendingRename.toLowerCase())) {
    const name = pendingRename;
    pendingRename = null;
    selectOnly(name);
    beginRename(name);
  }
});

on('created', (message) => {
  pendingRename = message.rename ? message.name : null;
  // Put the new item where the menu was opened, like Explorer does.
  if (message.x != null) placeNamesAt([message.name], message.x, message.y);
});

// ---- drops from other apps -------------------------------------------------------------------

on('dropHover', (message) => {
  dropHighlight?.classList.remove('drop-target');
  dropHighlight = null;
  if (message.x === -1 || !message.effect) return;
  if (message.kind === 'item') dropHighlight = elementOf(message.name);
  else if (message.kind === 'container') dropHighlight = root.querySelector(`[data-id="${CSS.escape(message.containerId)}"]`);
  dropHighlight?.classList.add('drop-target');
});

on('dropPending', (message) => {
  if (message.names) {
    // Our own icons came back: place them right away.
    arrive(message.names, message);
    return;
  }
  pendingDrops.push({
    x: message.x, y: message.y, containerId: message.containerId,
    known: new Set(state.items.map((i) => i.name.toLowerCase())),
    until: Date.now() + 120000, // copying a large file can take a while
  });
});

/** New files of a pending drop appear where they were dropped (or in the zone they were dropped on). */
function placeArrivals() {
  const now = Date.now();
  pendingDrops = pendingDrops.filter((d) => d.until > now);
  for (const drop of pendingDrops) {
    const fresh = state.items.filter((i) => !drop.known.has(i.name.toLowerCase())).map((i) => i.name);
    if (!fresh.length) continue;
    for (const n of fresh) drop.known.add(n.toLowerCase());
    drop.until = Math.min(drop.until, now + 30000);
    arrive(fresh, drop);
  }
}

function arrive(names, { x, y, containerId }) {
  if (containerId && state.space.containers.some((c) => c.id === containerId)) {
    moveToContainerLocally(names, containerId, -1);
    send('container', { names, containerId, index: -1 });
  } else {
    placeNamesAt(names, x, y);
  }
  selection.clear();
  for (const n of names) selection.add(n);
  focusName = anchorName = names[0];
  scheduleRender();
}

/** Puts items in the free cells nearest to a point (CSS px), the first one under the point. */
function placeNamesAt(names, x, y) {
  if (!lastLayout || state.space.icons.mode === 'auto') return;
  const grid = lastLayout.grid;
  const moving = new Set(names.map((n) => n.toLowerCase()));
  const taken = blockedCells(grid, lastBlocked);
  for (const p of lastLayout.placed) {
    if (moving.has(p.item.name.toLowerCase())) continue;
    const c = nearestCell(grid, p.x, p.y);
    taken.add(c.col * 10000 + c.row);
  }
  const want = nearestCell(grid, x - grid.cell.width / 2, y - grid.cell.height / 2);
  const placed = [];
  for (const name of names) {
    const cell = nearestFreeCell(grid, want.col, want.row, taken);
    if (!cell) break; // the rest goes to overflow
    taken.add(cell.col * 10000 + cell.row);
    const p = cellPoint(grid, cell.col, cell.row);
    placed.push({ name, x: p.x, y: p.y });
  }
  if (placed.length) savePositions(placed);
}

on('cancelDrag', () => cancelGesture());
on('playback', ({ paused, smooth }) => setPaused(paused, smooth));

/** Hit-test map for the native drop target (it cannot ask the page synchronously). */
let regionsTimer = 0;
function sendRegions() {
  clearTimeout(regionsTimer);
  regionsTimer = setTimeout(() => {
    const box = (e) => { const r = e.getBoundingClientRect(); return { x: r.left, y: r.top, w: r.width, h: r.height }; };
    const visible = (e) => e.offsetParent !== null && !e.closest('[hidden]');
    send('regions', {
      items: iconElements().filter(visible).map((e) => ({ name: e.dataset.name, kind: e.dataset.kind, ...box(e) })),
      containers: [...root.querySelectorAll('.zone, .bar')].map((e) => ({ id: e.dataset.id, ...box(e) })),
    });
  }, 50);
}

on('beginRename', (message) => beginRename(message.name));
on('toast', (message) => toast(message.message));

// ---- rendering -------------------------------------------------------------------------------

function scheduleRender() {
  if (renderQueued) return;
  renderQueued = true;
  requestAnimationFrame(() => { renderQueued = false; render(); });
}

function render() {
  const space = state.space;
  if (!space) return;
  // Never rebuild the DOM under a drag or an open rename box; catch up when they end.
  if (gesture?.dragging || gesture?.moved || renaming) {
    if (gesture) gesture.renderAfter = true;
    if (renaming) renaming.renderAfter = true;
    return;
  }

  const icons = space.icons;
  const appearance = space.appearance ?? {};
  const fullySupported = applyBackground(background, space.background, state.media, state.scene, (key, message) => send('sceneError', { key, message }));
  if (!fullySupported && !warnedBackground) {
    warnedBackground = true;
    console.info('Background type not supported yet in this build:', space.background?.type);
  }

  root.style.setProperty('--icon-size', `${icons.size}px`);
  root.style.setProperty('--accent', appearance.accent || '#60a5fa');
  root.style.setProperty('--label-color', appearance.textColor || '#ffffff');
  root.style.setProperty('--label-size', `${appearance.fontSize || 12}px`);
  root.style.setProperty('--label-lines', String(appearance.lines || 2));
  root.classList.toggle('no-shadow', appearance.textShadow === false);
  root.classList.toggle('labels-hover', appearance.labels === 'hover');
  root.classList.toggle('labels-never', appearance.labels === 'never');
  root.classList.toggle('icons-hidden', icons.show === false);

  const byName = new Map(state.items.map((i) => [i.name.toLowerCase(), i]));
  const showContainers = icons.showContainers !== false;
  const inContainer = new Set();
  if (showContainers)
    for (const c of space.containers) for (const n of c.items) if (byName.has(n.toLowerCase())) inContainer.add(n.toLowerCase());

  const positions = {};
  for (const [name, p] of Object.entries(space.positions ?? {})) positions[name.toLowerCase()] = p;
  const loose = state.items.filter((i) => !inContainer.has(i.name.toLowerCase()));
  // A zone is never lower than one row of icons (header + one cell + padding).
  const minZone = (c) => (c.showHeader === false ? 10 : 34) + cellSize(icons, appearance).height + 14;
  const containers = showContainers
    ? space.containers.map((c) => {
        if (c.kind === 'widget') {
          const min = widgetMin(c);
          return { container: c, members: [], rect: containerRect(c, 0, innerWidth, innerHeight, min.h, 0, min.w) };
        }
        const members = c.items.map((n) => byName.get(n.toLowerCase())).filter(Boolean);
        const separators = c.kind === 'bar' ? c.items.filter(isSeparator).length : 0;
        return { container: c, members, rect: containerRect(c, members.length, innerWidth, innerHeight, minZone(c), separators, Math.max(160, cellSize(icons, appearance).width + 16)) };
      })
    : [];
  lastBlocked = containers.map((c) => c.rect);
  lastContainers = containers;
  lastLayout = layoutDesktop({
    items: loose, icons: { ...icons, positions }, appearance, width: innerWidth, height: innerHeight, blocked: lastBlocked,
  });
  root.style.setProperty('--cell-w', `${lastLayout.grid.cell.width}px`);
  root.style.setProperty('--cell-h', `${lastLayout.grid.cell.height}px`);

  const fragment = document.createDocumentFragment();
  let index = 0;
  const nextId = () => `item-${index++}`;

  for (const { container, members, rect } of containers)
    if (container.kind !== 'widget') fragment.append(container.kind === 'bar' ? makeBar(container, members, rect, nextId) : makeZone(container, members, rect, nextId));
  for (const { item, x, y } of lastLayout.placed) {
    const element = makeIcon(item, nextId());
    element.style.transform = `translate(${x}px, ${y}px)`;
    fragment.append(element);
  }
  if (lastLayout.overflow.length) fragment.append(makeOverflow(lastLayout.overflow, nextId));
  if (!state.items.length && !space.containers.length) {
    const hint = document.createElement('p');
    hint.className = 'empty-hint';
    hint.textContent = t('empty');
    fragment.append(hint);
  }

  // Everything but the widget layer and an open flyout is rebuilt; those keep their state.
  for (const child of [...root.children]) if (child !== widgetLayer && child !== flyout) child.remove();
  if (!widgetLayer.isConnected) root.append(widgetLayer);
  root.insertBefore(fragment, widgetLayer);
  // The open settings flyout stays where it is: moving it in the page (even to the same place)
  // would drop a slider being dragged and make the panel flicker.
  if (flyout && root.lastElementChild !== flyout) root.append(flyout);
  syncWidgets(widgetLayer, containers.filter((c) => c.container.kind === 'widget'));
  updateSelectionClasses();
  settlePositions(positions);
  sendRegions();
}

/**
 * Gives every loose icon a saved position the first time it is placed, as Windows does, so
 * icons stay where they are when other icons move. Auto-arrange keeps no positions.
 */
function settlePositions(saved) {
  if (!itemsLoaded) return;
  // Zones and bars from older versions are stored as fractions of the screen; anchor them once.
  for (const { container, rect } of lastContainers)
    if (!container.ax) saveContainerRect(container, rect);
  if (state.space.icons.mode === 'auto') return;
  const missing = lastLayout.placed.filter((p) => !saved[p.item.name.toLowerCase()]?.ax);
  if (missing.length) savePositions(missing.map((p) => ({ name: p.item.name, x: p.x, y: p.y })));
}

function iconUrl(item, cssSize) {
  const wanted = cssSize * (devicePixelRatio || 1);
  const px = [32, 48, 64, 96, 128, 192, 256].find((s) => s >= wanted) ?? 256;
  return `https://icons.prostir.local/${state.space.id}/${encodeURIComponent(item.name)}?s=${px}&v=${item.stamp}`;
}

function makeIcon(item, id, variant = 'desktop') {
  const element = document.createElement('div');
  element.className = `icon icon-${variant}`;
  element.id = id;
  element.dataset.name = item.name;
  element.dataset.kind = item.kind;
  element.setAttribute('role', 'option');
  element.title = variant === 'bar' ? item.label : `${item.label}\n${item.typeName}`;

  const img = document.createElement('img');
  img.className = 'glyph';
  img.alt = '';
  img.draggable = false;
  img.decoding = 'async';
  img.src = iconUrl(item, variant === 'bar' ? Math.min(40, state.space.icons.size) : state.space.icons.size);
  element.append(img);

  if (variant !== 'bar') {
    const label = document.createElement('span');
    label.className = 'label';
    // A long name wraps before its extension ("Moodboard" / ".png"), not in the middle of a word.
    const dot = item.label.lastIndexOf('.');
    if (dot > 0 && item.label.length - dot <= 6) label.append(item.label.slice(0, dot), document.createElement('wbr'), item.label.slice(dot));
    else label.textContent = item.label;
    element.append(label);
  }
  return element;
}

function placeAt(element, rect) {
  Object.assign(element.style, { left: `${rect.x}px`, top: `${rect.y}px`, width: `${rect.width}px`, height: `${rect.height}px` });
}

function makeZone(container, members, rect, nextId) {
  const zone = document.createElement('section');
  zone.className = 'zone acrylic';
  zone.dataset.id = container.id;
  const headless = container.showHeader === false;
  zone.classList.toggle('collapsed', !!container.collapsed && !headless);
  zone.classList.toggle('locked', !!container.locked);
  zone.classList.toggle('headless', headless);
  applyContainerStyle(zone, container);
  placeAt(zone, rect);

  if (headless) {
    // Without a header the zone is just its icons; a thin strip on top (on hover) moves it.
    const grip = document.createElement('div');
    grip.className = 'zone-grip';
    grip.title = container.locked ? t('locked') : t('moveZone');
    zone.append(grip);
  }
  const header = document.createElement('header');
  header.className = 'zone-header';
  const toggle = document.createElement('button');
  toggle.className = 'zone-toggle';
  toggle.type = 'button';
  toggle.tabIndex = -1;
  toggle.setAttribute('aria-expanded', String(!container.collapsed));
  toggle.setAttribute('aria-label', container.collapsed ? t('expand') : t('collapse'));
  toggle.innerHTML = '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M4 6l4 4 4-4" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  const title = document.createElement('span');
  title.className = 'zone-title';
  title.textContent = container.showTitle === false ? '' : container.name;
  const count = document.createElement('span');
  count.className = 'zone-count';
  count.textContent = container.collapsed ? t('collapsed', members.length) : t('items', members.length);
  header.append(toggle, title);
  if (container.locked) header.append(lockGlyph());
  header.append(count);
  if (!headless) zone.append(header);

  const body = document.createElement('div');
  body.className = 'zone-body';
  body.dataset.container = container.id;
  body.setAttribute('role', 'group');
  body.setAttribute('aria-label', container.name);
  const open = !container.collapsed || headless;
  const arrange = container.arrange ?? 'grid';
  body.classList.add(`arrange-${arrange}`);
  if (open) fillZone(body, container, members, rect, nextId, arrange);
  if (open && !members.length && arrange !== 'shelves') {
    const hint = document.createElement('p');
    hint.className = 'zone-empty';
    hint.textContent = t('emptyZone');
    body.append(hint);
  }
  zone.append(body);
  if (!container.locked && open)
    for (const edge of ['e', 's', 'se']) {
      const handle = document.createElement('div');
      handle.className = `resize resize-${edge}`;
      handle.dataset.edge = edge;
      zone.append(handle);
    }
  return zone;
}

/** Lays out a zone's files: a grid, shelves split by lines, a list, or free cells of a grid. */
function fillZone(body, container, members, rect, nextId, arrange) {
  const byName = new Map(members.map((m) => [m.name.toLowerCase(), m]));
  if (arrange === 'shelves') {
    let shelf = document.createElement('div');
    shelf.className = 'shelf';
    body.append(shelf);
    for (const name of container.items) {
      if (isSeparator(name)) {
        const line = document.createElement('div');
        line.className = 'shelf-line';
        line.dataset.sep = name;
        line.setAttribute('role', 'separator');
        body.append(line);
        shelf = document.createElement('div');
        shelf.className = 'shelf';
        body.append(shelf);
      } else if (byName.has(name.toLowerCase())) {
        shelf.append(makeIcon(byName.get(name.toLowerCase()), nextId(), 'zone'));
      }
    }
    return;
  }
  if (arrange === 'free') {
    const { cols, cells } = freeCells(container, members, rect);
    let rows = 1;
    for (const item of members) {
      const [c, r] = cells.get(item.name.toLowerCase());
      const element = makeIcon(item, nextId(), 'zone');
      element.style.transform = `translate(${c * cellW()}px, ${r * cellH()}px)`;
      body.append(element);
      rows = Math.max(rows, r + 1);
    }
    const sizer = document.createElement('div'); // makes the body scroll as far as the lowest icon
    sizer.className = 'free-sizer';
    sizer.style.height = `${rows * cellH()}px`;
    body.append(sizer);
    return;
  }
  for (const item of members) body.append(makeIcon(item, nextId(), 'zone'));
}

const cellW = () => lastLayout.grid.cell.width;
const cellH = () => lastLayout.grid.cell.height;

/** Free zone cells: saved ones where free, the rest fill the first empty cells in reading order. */
function freeCells(container, members, rect) {
  const cols = Math.max(1, Math.floor((rect.width - 14) / cellW()));
  const saved = new Map(Object.entries(container.cells ?? {}).map(([n, c]) => [n.toLowerCase(), c]));
  const taken = new Set();
  const cells = new Map();
  for (const item of members) {
    const c = saved.get(item.name.toLowerCase());
    if (c && c[0] < cols && !taken.has(`${c[0]},${c[1]}`)) { cells.set(item.name.toLowerCase(), c); taken.add(`${c[0]},${c[1]}`); }
  }
  let next = 0;
  for (const item of members) {
    if (cells.has(item.name.toLowerCase())) continue;
    while (taken.has(`${next % cols},${Math.floor(next / cols)}`)) next++;
    const c = [next % cols, Math.floor(next / cols)];
    cells.set(item.name.toLowerCase(), c);
    taken.add(`${c[0]},${c[1]}`);
  }
  return { cols, cells };
}

/** The cell of a free zone under a point, clamped to its columns. */
function cellAt(body, x, y) {
  const r = body.getBoundingClientRect();
  const cols = Math.max(1, Math.floor((r.width - 14) / cellW()));
  const col = Math.min(cols - 1, Math.max(0, Math.floor((x - r.left - 6) / cellW())));
  const row = Math.max(0, Math.floor((y - r.top - 6 + body.scrollTop) / cellH()));
  return [col, row];
}

const DEFAULT_STYLE = { color: '#22242c', opacity: 0.62, blur: 30, border: true, titleColor: '#ffffff' };
const isHex = (v) => /^#[0-9a-f]{6}$/i.test(v ?? '');

function applyContainerStyle(element, container) {
  const s = { ...DEFAULT_STYLE, ...(container.style ?? {}) };
  const hex = isHex(s.color) ? s.color : DEFAULT_STYLE.color;
  const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
  const opacity = Math.min(1, Math.max(0, Number(s.opacity)));
  element.style.setProperty('--zone-bg', `rgba(${r}, ${g}, ${b}, ${opacity})`);
  element.style.setProperty('--zone-blur', `${Math.min(60, Math.max(0, Number(s.blur) || 0))}px`);
  element.style.setProperty('--zone-title', isHex(s.titleColor) ? s.titleColor : '#ffffff');
  element.classList.toggle('borderless', s.border === false);
  element.classList.toggle('clear', opacity === 0);
}

function lockGlyph() {
  const lock = document.createElement('span');
  lock.className = 'lock-glyph';
  lock.title = t('locked');
  lock.innerHTML = '<svg viewBox="0 0 16 16" aria-hidden="true"><rect x="3.5" y="7" width="9" height="6.5" rx="1.5" fill="none" stroke="currentColor" stroke-width="1.3"/><path d="M5.5 7V5.2a2.5 2.5 0 0 1 5 0V7" fill="none" stroke="currentColor" stroke-width="1.3"/></svg>';
  return lock;
}

function makeBar(container, members, rect, nextId) {
  const bar = document.createElement('nav');
  const vertical = container.orientation === 'vertical';
  bar.className = `bar acrylic ${vertical ? 'vertical' : 'horizontal'}`;
  bar.dataset.id = container.id;
  bar.dataset.container = container.id;
  bar.setAttribute('aria-label', container.name);
  placeAt(bar, rect);
  bar.classList.toggle('locked', !!container.locked);
  applyContainerStyle(bar, container);
  bar.title = container.locked ? '' : t('moveBar');
  const byName = new Map(members.map((m) => [m.name.toLowerCase(), m]));
  for (const name of container.items) {
    if (isSeparator(name)) {
      const sep = document.createElement('div');
      sep.className = 'bar-sep';
      sep.dataset.sep = name;
      sep.setAttribute('role', 'separator');
      bar.append(sep);
    } else if (byName.has(name.toLowerCase())) {
      bar.append(makeIcon(byName.get(name.toLowerCase()), nextId(), 'bar'));
    }
  }
  return bar;
}

/** Bar separators are stored among the items as "|id" ("|" cannot be in a file name). */
const isSeparator = (name) => name.startsWith('|');

function makeOverflow(items, nextId) {
  const wrap = document.createElement('div');
  wrap.className = 'overflow';
  const chip = document.createElement('button');
  chip.className = 'overflow-chip acrylic';
  chip.type = 'button';
  chip.textContent = t('overflow', items.length);
  chip.setAttribute('aria-haspopup', 'listbox');
  const panel = document.createElement('div');
  panel.className = 'overflow-panel acrylic';
  panel.hidden = true;
  panel.setAttribute('role', 'group');
  panel.setAttribute('aria-label', t('overflowTitle'));
  const heading = document.createElement('div');
  heading.className = 'overflow-title';
  heading.textContent = t('overflowTitle');
  panel.append(heading);
  for (const item of items) panel.append(makeIcon(item, nextId(), 'zone'));
  chip.addEventListener('click', () => { panel.hidden = !panel.hidden; chip.setAttribute('aria-expanded', String(!panel.hidden)); sendRegions(); });
  wrap.append(panel, chip);
  return wrap;
}

// ---- selection -------------------------------------------------------------------------------

const iconElements = () => [...root.querySelectorAll('.icon')];
const elementOf = (name) => iconElements().find((e) => e.dataset.name.toLowerCase() === name?.toLowerCase());

/** Visible icons in reading order for this desktop: column by column, then top to bottom. */
function visualOrder() {
  return iconElements()
    .map((element) => ({ element, rect: element.getBoundingClientRect() }))
    .sort((a, b) => Math.round(a.rect.left / 24) - Math.round(b.rect.left / 24) || a.rect.top - b.rect.top)
    .map((x) => x.element.dataset.name);
}

function updateSelectionClasses() {
  for (const element of iconElements()) {
    const name = element.dataset.name;
    const selected = [...selection].some((s) => s.toLowerCase() === name.toLowerCase());
    element.classList.toggle('selected', selected);
    element.setAttribute('aria-selected', String(selected));
    element.classList.toggle('focused', name.toLowerCase() === focusName?.toLowerCase());
  }
  const focused = elementOf(focusName);
  if (focused) root.setAttribute('aria-activedescendant', focused.id);
  else root.removeAttribute('aria-activedescendant');
}

function selectOnly(name) {
  selection.clear();
  if (name) selection.add(name);
  focusName = anchorName = name;
  updateSelectionClasses();
}

function selectRange(toName) {
  const order = visualOrder();
  const a = order.indexOf(anchorName ?? toName), b = order.indexOf(toName);
  if (a < 0 || b < 0) return selectOnly(toName);
  selection.clear();
  for (let i = Math.min(a, b); i <= Math.max(a, b); i++) selection.add(order[i]);
  focusName = toName;
  updateSelectionClasses();
}

const selectedNames = () => [...selection];

// ---- pointer: click, double-click, drag, marquee ---------------------------------------------

root.addEventListener('pointerdown', (event) => {
  if (renaming && !event.target.closest('.rename-box')) commitRename();
  // A widget's own controls (buttons, a note's text) work as they are; the widget moves from anywhere else.
  if (event.target.closest('.widget') && event.target.closest('button, input, textarea, select, a')) {
    if (event.button === 0) closeFlyout();
    return;
  }
  const icon = event.target.closest('.icon');
  if (event.target.closest('.zone-toggle, .overflow-chip')) return;
  root.focus({ preventScroll: true });

  if (event.button === 2) {
    if (icon && !selection.has(icon.dataset.name)) selectOnly(icon.dataset.name);
    if (!icon && !event.ctrlKey) selectOnly(null);
    return;
  }
  if (event.button !== 0) return;

  if (event.target.closest('.flyout')) return;
  closeFlyout();
  const sep = event.target.closest('.bar-sep, .shelf-line');
  if (sep) {
    const owner = sep.closest('[data-container]');
    const container = state.space.containers.find((c) => c.id === owner.dataset.container);
    if (!container || container.locked) return;
    gesture = { kind: 'separator', element: sep, name: sep.dataset.sep, startX: event.clientX, startY: event.clientY, dragging: false };
    root.setPointerCapture(event.pointerId);
    return;
  }
  const handle = !icon && (event.target.closest('.zone-header, .zone-grip, .resize') ?? event.target.closest('.bar') ?? event.target.closest('.widget'));
  if (handle) {
    const element = handle.closest('.zone, .bar, .widget');
    const container = state.space.containers.find((c) => c.id === element.dataset.id);
    if (!container || container.locked) return;
    const r = element.getBoundingClientRect();
    const others = [...root.querySelectorAll('.zone, .bar, .widget')].filter((e) => e !== element).map((e) => {
      const o = e.getBoundingClientRect();
      return { x: o.left, y: o.top, width: o.width, height: o.height };
    });
    gesture = {
      kind: 'container', element, container, edge: handle.dataset.edge ?? null, others,
      header: handle.classList.contains('zone-header'),
      startX: event.clientX, startY: event.clientY, rect: { x: r.left, y: r.top, width: r.width, height: r.height }, moved: false,
    };
    root.setPointerCapture(event.pointerId);
    return;
  }

  if (icon) {
    const name = icon.dataset.name;
    let deferredSingle = false;
    if (event.ctrlKey) {
      if (selection.has(name)) selection.delete(name); else selection.add(name);
      focusName = anchorName = name;
    } else if (event.shiftKey) {
      selectRange(name);
    } else if (!selection.has(name)) {
      selectOnly(name);
    } else {
      deferredSingle = true; // clicking one of several selected icons selects only it — on release, so groups can be dragged
      focusName = name;
    }
    updateSelectionClasses();
    gesture = {
      kind: 'icon', name, startX: event.clientX, startY: event.clientY, dragging: false, deferredSingle,
      launch: icon.classList.contains('icon-bar') && !event.ctrlKey && !event.shiftKey,
    };
  } else {
    if (!event.ctrlKey && !event.shiftKey) selectOnly(null);
    gesture = {
      kind: 'marquee', startX: event.clientX, startY: event.clientY, base: new Set(selection),
      rects: iconElements().map((e) => ({ name: e.dataset.name, rect: e.getBoundingClientRect() })),
    };
  }
  root.setPointerCapture(event.pointerId);
});

root.addEventListener('pointermove', (event) => {
  if (!gesture) return;
  const dx = event.clientX - gesture.startX, dy = event.clientY - gesture.startY;
  if (gesture.kind === 'container') {
    moveContainer(dx, dy, event.altKey);
    return;
  }
  if (gesture.kind === 'separator') {
    moveSeparator(event, dx, dy);
    return;
  }
  if (gesture.kind === 'icon') {
    if (!gesture.dragging && Math.hypot(dx, dy) > 4) startDrag();
    if (gesture.dragging) moveDrag(event, dx, dy);
  } else {
    updateMarquee(event);
  }
});

root.addEventListener('pointerup', (event) => {
  if (!gesture) return;
  const g = gesture;
  if (g.kind === 'container') {
    finishContainer(g);
    if (!g.moved && g.header && isDoubleClick('zone:' + g.container.id, event)) toggleZone(g.container.id);
  } else if (g.kind === 'separator') {
    finishSeparator(g, event);
  } else if (g.kind === 'icon') {
    if (g.dragging) finishDrag(event);
    else if (g.launch) send('open', { names: [g.name] });
    else {
      if (g.deferredSingle) selectOnly(g.name);
      if (isDoubleClick('icon:' + g.name, event)) send('open', { names: selectedNames().length ? selectedNames() : [g.name] });
    }
  } else {
    g.box?.remove();
  }
  gesture = null;
  if (g.renderAfter) render();
});

root.addEventListener('pointercancel', () => cancelGesture());

// Pointer capture sends the browser's own dblclick to the desktop root, not to the icon under the
// pointer, so double-clicks are recognised here from two quick releases on the same thing.
let lastClick = null;
function isDoubleClick(key, event) {
  const now = performance.now();
  const ms = state.doubleClickTime || 500;
  const hit = lastClick && lastClick.key === key && now - lastClick.time <= ms
    && Math.abs(event.clientX - lastClick.x) <= 4 && Math.abs(event.clientY - lastClick.y) <= 4;
  lastClick = hit ? null : { key, time: now, x: event.clientX, y: event.clientY };
  return hit;
}

root.addEventListener('click', (event) => {
  const toggle = event.target.closest('.zone-toggle');
  if (toggle) toggleZone(toggle.closest('.zone').dataset.id);
});

root.addEventListener('contextmenu', (event) => {
  event.preventDefault();
  const icon = event.target.closest('.icon');
  const container = !icon && event.target.closest('.zone, .bar, .widget');
  if (container) {
    send('containerMenu', { id: container.dataset.id, x: event.clientX, y: event.clientY });
    return;
  }
  send('menu', { names: icon ? selectedNames() : [], x: event.clientX, y: event.clientY, extended: event.shiftKey });
});

root.addEventListener('wheel', (event) => {
  if (!event.ctrlKey) return;
  event.preventDefault();
  const size = Math.min(128, Math.max(24, state.space.icons.size + (event.deltaY < 0 ? 8 : -8)));
  if (size === state.space.icons.size) return;
  state.space.icons.size = size;
  send('icons', { size });
  scheduleRender();
}, { passive: false });

// ---- moving and resizing zones and bars ------------------------------------------------------


function moveContainer(dx, dy, free) {
  const g = gesture;
  if (!g.moved && Math.hypot(dx, dy) < 3) return;
  g.moved = true;
  g.element.classList.add('editing');
  let r = { ...g.rect };
  if (!g.edge) { r.x += dx; r.y += dy; }
  else {
    if (g.edge.includes('e')) r.width += dx;
    if (g.edge.includes('s')) r.height += dy;
  }
  // Alt moves freely; otherwise snap to screen/zone guides, or to an 8px grid.
  let guides = [];
  if (!free) ({ rect: r, guides } = snapRect(r, g.others, innerWidth, innerHeight, g.edge));
  if (!g.edge) {
    r.x = Math.min(Math.max(0, r.x), innerWidth - r.width);
    r.y = Math.min(Math.max(0, r.y), innerHeight - r.height);
  } else {
    const widget = g.container.kind === 'widget' ? widgetMin(g.container) : null;
    // A zone is never narrower than one icon cell; a widget never smaller than its content needs.
    const cell = cellSize(state.space.icons, state.space.appearance);
    r.width = Math.min(Math.max(widget?.w ?? Math.max(160, cell.width + 16), r.width), innerWidth - r.x);
    const minH = widget?.h ?? (g.container.showHeader === false ? 10 : 34) + cellSize(state.space.icons, state.space.appearance).height + 14;
    r.height = Math.min(Math.max(minH, r.height), innerHeight - r.y);
  }
  g.next = r;
  placeAt(g.element, r);
  drawGuides(guides);
}

function drawGuides(guides) {
  for (const old of root.querySelectorAll('.guide')) old.remove();
  for (const guide of guides) {
    const line = document.createElement('div');
    line.className = `guide guide-${guide.axis}`;
    if (guide.axis === 'x') Object.assign(line.style, { left: `${guide.at - 0.5}px`, top: `${guide.from}px`, height: `${guide.to - guide.from}px` });
    else Object.assign(line.style, { top: `${guide.at - 0.5}px`, left: `${guide.from}px`, width: `${guide.to - guide.from}px` });
    root.append(line);
  }
}

function finishContainer(g) {
  g.element.classList.remove('editing');
  drawGuides([]);
  if (!g.moved || !g.next) return;
  saveContainerRect(g.container, g.next);
  g.renderAfter = true;
}

/** Stores a zone's or bar's on-screen rectangle (anchored to the nearest edge, size in px). */
function saveContainerRect(c, rect) {
  // A collapsed zone is anchored by its full (open) size, so expanding it doesn't move it.
  const full = c.collapsed ? { ...rect, height: c.ph ?? c.height * innerHeight } : rect;
  const b = containerBounds(full, innerWidth, innerHeight, c.kind);
  Object.assign(c, { x: b.x, y: b.y, ax: b.ax, dx: b.dx, ay: b.ay, dy: b.dy });
  if (c.kind !== 'bar') Object.assign(c, { width: b.w, height: b.h, pw: b.pw, ph: b.ph });
  send('containerBounds', { id: c.id, ...b });
}

on('renameContainer', ({ id }) => {
  const element = root.querySelector(`[data-id="${CSS.escape(id)}"]`);
  const container = state.space.containers.find((c) => c.id === id);
  if (!element || !container) return;
  const r = (element.querySelector('.zone-title') ?? element).getBoundingClientRect();
  const box = document.createElement('input');
  box.className = 'rename-box container-rename';
  box.value = container.name;
  box.maxLength = 80;
  box.spellcheck = false;
  Object.assign(box.style, { left: `${r.left}px`, top: `${element.classList.contains('bar') ? r.top - 34 : r.top - 4}px`, width: `${Math.max(160, r.width)}px` });
  root.append(box);
  box.focus();
  box.select();
  let done = false;
  const finish = (save) => {
    if (done) return;
    done = true;
    const name = box.value.trim();
    box.remove();
    root.focus({ preventScroll: true });
    if (save && name && name !== container.name) {
      container.name = name;
      send('containerName', { id, name });
      render();
    }
  };
  box.addEventListener('keydown', (event) => {
    event.stopPropagation();
    if (event.key === 'Enter') finish(true);
    else if (event.key === 'Escape') finish(false);
  });
  box.addEventListener('blur', () => finish(true));
});

// ---- zone look flyout ------------------------------------------------------------------------

let flyout = null;
const SWATCHES = ['#22242c', '#1f2937', '#1e3a5f', '#14532d', '#4c1d95', '#7f1d1d', '#78350f', '#f5f5f4'];

function closeFlyout() {
  flyout?.remove();
  flyout = null;
}

on('editContainerStyle', ({ id }) => openFlyout(id));
on('editWidget', ({ id }) => openFlyout(id));

/** The flyout next to a zone, bar or widget: a widget's own settings first, then the look. */
function openFlyout(id) {
  const container = state.space.containers.find((c) => c.id === id);
  const element = root.querySelector(`[data-id="${CSS.escape(id)}"]`);
  if (!container || !element) return;
  closeFlyout();
  container.style = { ...DEFAULT_STYLE, ...(container.style ?? {}) };
  const style = container.style;
  const isZone = container.kind === 'zone';
  const isWidget = container.kind === 'widget';
  const kindDefault = { ...DEFAULT_STYLE, ...(state.defaultStyles?.[container.kind] ?? {}) };

  // Changes show at once and are saved shortly after; quick successive changes are merged.
  // The space object is replaced whenever the host sends new state, so always edit the live one.
  let timer = 0, pending = {};
  const changed = (patch, persist) => {
    const { showHeader, showTitle, ...look } = patch;
    Object.assign(style, look);
    const current = state.space.containers.find((c) => c.id === id);
    if (current) {
      current.style = { ...DEFAULT_STYLE, ...(current.style ?? {}), ...look };
      if (showHeader !== undefined) current.showHeader = showHeader;
      if (showTitle !== undefined) current.showTitle = showTitle;
      const live = root.querySelector(`[data-id="${CSS.escape(id)}"]`);
      if (live) applyContainerStyle(live, current);
    }
    if (showHeader !== undefined || showTitle !== undefined) render();
    pending = { ...pending, ...patch };
    clearTimeout(timer);
    timer = setTimeout(() => { send('containerStyle', { id, ...pending }); pending = {}; }, persist ? 0 : 250);
  };

  const panel = document.createElement('div');
  panel.className = 'flyout';
  panel.setAttribute('role', 'dialog');
  const titleText = isWidget ? t('widgetSettingsTitle', container.name) : t('styleTitle', container.name);
  panel.setAttribute('aria-label', titleText);
  const heading = document.createElement('div');
  heading.className = 'flyout-title';
  heading.textContent = titleText;
  panel.append(heading);

  const row = (label, control) => {
    const r = document.createElement('label');
    r.className = 'flyout-row';
    const text = document.createElement('span');
    text.textContent = label;
    r.append(text, control);
    panel.append(r);
    return r;
  };
  const swatches = (value, onPick) => {
    const wrap = document.createElement('div');
    wrap.className = 'swatches';
    const list = [...SWATCHES];
    const paint = () => {
      wrap.replaceChildren();
      for (const color of list) {
        const b = document.createElement('button');
        b.type = 'button';
        b.className = 'swatch';
        b.style.background = color;
        b.setAttribute('aria-label', color);
        b.classList.toggle('active', color.toLowerCase() === value().toLowerCase());
        b.addEventListener('click', () => { onPick(color); paint(); });
        wrap.append(b);
      }
      const custom = document.createElement('input');
      custom.type = 'color';
      custom.className = 'swatch custom';
      custom.title = t('customColor');
      custom.value = value();
      custom.addEventListener('input', () => onPick(custom.value));
      wrap.append(custom);
    };
    paint();
    return wrap;
  };
  const slider = (min, max, step, value, format, onInput) => {
    const wrap = document.createElement('div');
    wrap.className = 'slider';
    const input = document.createElement('input');
    input.type = 'range';
    Object.assign(input, { min, max, step, value });
    const out = document.createElement('output');
    out.textContent = format(value);
    input.addEventListener('input', () => { out.textContent = format(+input.value); onInput(+input.value); });
    wrap.append(input, out);
    return wrap;
  };
  const toggle = (checked, onChange) => {
    const input = document.createElement('input');
    input.type = 'checkbox';
    input.className = 'toggle';
    input.checked = checked;
    input.addEventListener('change', () => onChange(input.checked));
    return input;
  };

  if (isWidget) {
    const values = widgetOptions(container);
    for (const field of widgetFields(container.widget)) {
      const set = (value) => setWidgetOptions(id, { [field.key]: value });
      if (field.kind === 'heading') panel.append(Object.assign(document.createElement('div'), { className: 'flyout-section', textContent: field.label }));
      else if (field.kind === 'toggle') row(field.label, toggle(!!values[field.key], set));
      else if (field.kind === 'range') row(field.label, slider(field.min, field.max, field.step, Number(values[field.key]), field.format, set));
      else if (field.kind === 'select') {
        const select = document.createElement('select');
        select.className = 'flyout-select';
        for (const [value, label] of field.options) {
          const option = document.createElement('option');
          option.value = String(value);
          option.textContent = label;
          option.selected = String(value) === String(values[field.key]);
          select.append(option);
        }
        select.addEventListener('change', () => set(field.options.find(([v]) => String(v) === select.value)?.[0]));
        row(field.label, select);
      }
    }
    panel.append(Object.assign(document.createElement('div'), { className: 'flyout-section', textContent: t('widgetLook') }));
  }
  // "Background" off leaves only the content: no fill, no border, no shadow, no blur behind.
  const reopenSoon = () => { closeFlyout(); setTimeout(() => openFlyout(id), 0); };
  const hasBackground = style.opacity > 0 || style.border !== false;
  row(t('styleBackground'), toggle(hasBackground, (v) => {
    changed(v ? { opacity: kindDefault.opacity > 0 ? kindDefault.opacity : 0.62, border: kindDefault.border !== false } : { opacity: 0, border: false }, true);
    reopenSoon();
  }));
  if (hasBackground) {
    panel.append(Object.assign(document.createElement('div'), { className: 'flyout-label', textContent: t('styleColor') }));
    panel.append(swatches(() => style.color, (color) => changed({ color })));
    row(t('styleOpacity'), slider(0, 100, 1, Math.round(style.opacity * 100), (v) => `${v}%`, (v) => changed({ opacity: v / 100 })));
    row(t('styleBlur'), slider(0, 60, 1, style.blur, (v) => `${v}`, (v) => changed({ blur: v })));
    row(t('styleBorder'), toggle(style.border !== false, (v) => changed({ border: v }, true)));
  }
  if (isZone) {
    row(t('styleHeader'), toggle(container.showHeader !== false, (v) => changed({ showHeader: v }, true)));
    if (container.showHeader !== false) row(t('styleShowTitle'), toggle(container.showTitle !== false, (v) => changed({ showTitle: v }, true)));
  }
  if (isZone || isWidget) {
    panel.append(Object.assign(document.createElement('div'), { className: 'flyout-label', textContent: t(isWidget ? 'styleTextColor' : 'styleTitleColor') }));
    const titleColors = document.createElement('div');
    titleColors.className = 'swatches';
    for (const color of ['#ffffff', '#d4d4d8', '#93c5fd', '#fde68a', '#111111']) {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'swatch';
      b.style.background = color;
      b.setAttribute('aria-label', color);
      b.addEventListener('click', () => changed({ titleColor: color }, true));
      titleColors.append(b);
    }
    panel.append(titleColors);
  }

  // One look for everything: make this one the default for new ones, or put it on all of them.
  const share = document.createElement('div');
  share.className = 'flyout-share';
  const shareButton = (label, title, scope, message) => {
    const b = Object.assign(document.createElement('button'), { type: 'button', className: 'button subtle', textContent: label, title });
    b.addEventListener('click', () => {
      clearTimeout(timer);
      if (Object.keys(pending).length) { send('containerStyle', { id, ...pending }); pending = {}; }
      send('shareStyle', { id, scope });
      toast(message);
    });
    share.append(b);
  };
  shareButton(t('styleMakeDefault'), t('styleMakeDefaultTip', t('kind_' + container.kind)), 'default', t('styleMadeDefault', t('kind_' + container.kind)));
  shareButton(t('styleApplyAll'), t('styleApplyAllTip'), 'all', t('styleAppliedAll'));
  panel.append(share);

  const actions = document.createElement('div');
  actions.className = 'flyout-actions';
  const reset = Object.assign(document.createElement('button'), { type: 'button', className: 'button', textContent: t('reset'), title: t('resetTip') });
  reset.addEventListener('click', () => {
    changed({ ...kindDefault, ...(isZone ? { showHeader: true } : {}) }, true);
    reopenSoon();
  });
  const done = Object.assign(document.createElement('button'), { type: 'button', className: 'button accent', textContent: t('done') });
  done.addEventListener('click', closeFlyout);
  actions.append(reset, done);
  panel.append(actions);

  root.append(panel);
  flyout = panel;
  // Next to the zone, inside the screen.
  const r = element.getBoundingClientRect(), w = panel.offsetWidth, h = panel.offsetHeight;
  let x = r.right + 12;
  if (x + w > innerWidth - 8) x = Math.max(8, r.left - w - 12);
  const y = Math.min(Math.max(8, r.top), innerHeight - h - 8);
  Object.assign(panel.style, { left: `${x}px`, top: `${y}px` });
  panel.querySelector('button, input')?.focus();
}

on('placeNear', ({ names, fx, fy }) => {
  placeNamesAt(names, fx * innerWidth + 40, fy * innerHeight + 40);
  scheduleRender();
});

function toggleZone(id) {
  const container = state.space.containers.find((c) => c.id === id);
  if (!container) return;
  container.collapsed = !container.collapsed;
  send('collapse', { containerId: id, collapsed: container.collapsed });
  render();
}

function updateMarquee(event) {
  const g = gesture;
  if (!g.box) {
    if (Math.hypot(event.clientX - g.startX, event.clientY - g.startY) < 4) return;
    g.box = document.createElement('div');
    g.box.className = 'marquee';
    root.append(g.box);
  }
  const left = Math.min(g.startX, event.clientX), top = Math.min(g.startY, event.clientY);
  const right = Math.max(g.startX, event.clientX), bottom = Math.max(g.startY, event.clientY);
  Object.assign(g.box.style, { left: `${left}px`, top: `${top}px`, width: `${right - left}px`, height: `${bottom - top}px` });
  selection.clear();
  for (const n of g.base) selection.add(n);
  for (const { name, rect } of g.rects)
    if (rect.right > left && rect.left < right && rect.bottom > top && rect.top < bottom) selection.add(name);
  updateSelectionClasses();
}

function startDrag() {
  const g = gesture;
  g.dragging = true;
  g.names = selectedNames();
  g.layer = document.createElement('div');
  g.layer.className = 'drag-layer';
  g.origins = [];
  for (const name of g.names) {
    const element = elementOf(name);
    if (!element) continue;
    const rect = element.getBoundingClientRect();
    const clone = element.cloneNode(true);
    clone.removeAttribute('id');
    clone.classList.add('drag-clone');
    clone.style.transform = `translate(${rect.left}px, ${rect.top}px)`;
    clone.style.width = `${rect.width}px`;
    g.layer.append(clone);
    element.classList.add('drag-source');
    g.origins.push({ name, clone, x: rect.left, y: rect.top, fromContainer: !!element.closest('[data-container]') });
  }
  root.append(g.layer);
  showSpaceDock();
  send('dragState', { active: true, names: g.names });
}

/** While icons are dragged: the other spaces along the top edge; dropping on one moves the files there. */
function showSpaceDock() {
  const others = (state.spaces ?? []).filter((s) => s.id !== state.space.id);
  if (!others.length) return;
  const dock = document.createElement('div');
  dock.className = 'space-dock acrylic';
  const title = document.createElement('span');
  title.className = 'space-dock-title';
  title.textContent = t('moveToSpace');
  dock.append(title);
  for (const s of others) {
    const chip = document.createElement('div');
    chip.className = 'space-chip';
    chip.dataset.space = s.id;
    chip.textContent = s.name;
    dock.append(chip);
  }
  root.append(dock);
}

function moveSeparator(event, dx, dy) {
  const g = gesture;
  if (!g.dragging && Math.hypot(dx, dy) < 4) return;
  if (!g.dragging) {
    g.dragging = true;
    const r = g.element.getBoundingClientRect();
    g.origin = { x: r.left, y: r.top };
    // In a drag layer, which the pointer passes through, so the bar under it is still found.
    g.layer = document.createElement('div');
    g.layer.className = 'drag-layer';
    g.clone = g.element.cloneNode(true);
    g.clone.classList.add('drag-clone');
    Object.assign(g.clone.style, { width: `${r.width}px`, height: `${r.height}px` });
    g.layer.append(g.clone);
    root.append(g.layer);
    g.element.classList.add('drag-source');
  }
  g.clone.style.transform = `translate(${g.origin.x + dx}px, ${g.origin.y + dy}px)`;
  // Separators go into bars and shelf zones; anywhere else they are removed on release.
  const owner = document.elementFromPoint(event.clientX, event.clientY)?.closest('.bar, .zone-body.arrange-shelves');
  g.target = owner ?? null;
  showInsertMark(owner, event.clientX, event.clientY, [g.name]);
}

function finishSeparator(g, event) {
  root.querySelector('.insert-mark')?.remove();
  g.layer?.remove();
  g.element.classList.remove('drag-source');
  if (!g.dragging) return;
  // Into a bar at the pointer, or off the bars: removed.
  const id = g.target?.dataset.container ?? null;
  const index = g.target ? itemsIndex(g.target, insertionIndex(g.target, event.clientX, event.clientY, [g.name]), [g.name]) : -1;
  moveToContainerLocally([g.name], id, index);
  send('container', { names: [g.name], containerId: id, index });
  if (!id) toast(t('separatorRemoved'));
  g.renderAfter = true;
}

function moveDrag(event, dx, dy) {
  const g = gesture;
  for (const o of g.origins) o.clone.style.transform = `translate(${o.x + dx}px, ${o.y + dy}px)`;
  const target = dropTargetAt(event.clientX, event.clientY);
  if (target !== g.target) {
    g.highlight?.classList.remove('drop-target');
    g.highlight = target?.closest('.zone') ?? target; // outline the whole zone, not just its body
    g.highlight?.classList.add('drop-target');
    g.target = target;
  }
  const free = target?.classList.contains('arrange-free');
  showInsertMark(target && !free && !target.classList.contains('icon') && !target.dataset.space ? target : null, event.clientX, event.clientY, g.names);
  showCellMark(free ? target : null, event.clientX, event.clientY);
}

/** Outline of the cell a file will take in a free zone. */
function showCellMark(body, x, y) {
  let mark = root.querySelector('.cell-mark');
  if (!body) { mark?.remove(); return; }
  if (!mark) {
    mark = document.createElement('div');
    mark.className = 'cell-mark';
    root.append(mark);
  }
  const [col, row] = cellAt(body, x, y);
  const r = body.getBoundingClientRect();
  Object.assign(mark.style, {
    left: `${r.left + 6 + col * cellW()}px`, top: `${r.top + 6 + row * cellH() - body.scrollTop}px`,
    width: `${cellW()}px`, height: `${cellH()}px`,
  });
}

/** A thin accent line where dragged icons will land inside a zone or bar. */
function showInsertMark(container, x, y, dragged) {
  let mark = root.querySelector('.insert-mark');
  const icons = container && container.offsetParent !== null
    ? slotsOf(container).filter((e) => !dragged.includes(e.dataset.name ?? e.dataset.sep)) : [];
  if (!container || !icons.length) { mark?.remove(); return; }
  if (!mark) {
    mark = document.createElement('div');
    mark.className = 'insert-mark';
    root.append(mark);
  }
  const index = insertionIndex(container, x, y, dragged);
  const vertical = !!container.closest('.bar.vertical');
  const ref = icons[Math.min(index, icons.length - 1)].getBoundingClientRect();
  const after = index >= icons.length;
  if (vertical) {
    Object.assign(mark.style, { left: `${ref.left}px`, top: `${(after ? ref.bottom : ref.top) - 1}px`, width: `${ref.width}px`, height: '2px' });
  } else {
    Object.assign(mark.style, { left: `${(after ? ref.right : ref.left) - 1}px`, top: `${ref.top}px`, width: '2px', height: `${ref.height}px` });
  }
}

function dropTargetAt(x, y) {
  const element = document.elementFromPoint(x, y); // the drag layer ignores the pointer
  const chip = element?.closest('.space-chip');
  if (chip) return chip;
  const icon = element?.closest('.icon');
  // Into a folder only when the pointer is on its picture; around it (label, gaps) the icons are
  // just reordered or placed, so rearranging a zone never moves files into a folder by accident.
  if (icon && icon.dataset.kind === 'folder' && !gesture.names.includes(icon.dataset.name)) {
    const glyph = icon.querySelector('.glyph').getBoundingClientRect();
    const inset = Math.min(glyph.width, glyph.height) * 0.12;
    if (x > glyph.left + inset && x < glyph.right - inset && y > glyph.top + inset && y < glyph.bottom - inset) return icon;
  }
  // Anywhere on a zone counts, its header too (a collapsed zone is only its header).
  return element?.closest('[data-container]') ?? element?.closest('.zone')?.querySelector('.zone-body') ?? null;
}

function finishDrag(event) {
  const g = gesture;
  const dx = event.clientX - g.startX, dy = event.clientY - g.startY;
  g.highlight?.classList.remove('drop-target');
  root.querySelector('.insert-mark')?.remove();
  g.layer.remove();
  for (const element of root.querySelectorAll('.drag-source')) element.classList.remove('drag-source');

  send('dragState', { active: false });
  root.querySelector('.space-dock')?.remove();
  root.querySelector('.cell-mark')?.remove();
  root.classList.remove('dragging-away');
  if (g.cross) {
    // Released over the desktop of another display: the files go to that space, at the pointer.
    send('moveToSpace', { names: g.names, spaceId: g.cross.spaceId, copy: event.ctrlKey, atPointer: true });
    g.renderAfter = true;
    return;
  }
  if (g.target?.dataset.space) {
    // Dropped on another space in the dock: the files move to that space's folder (Ctrl copies).
    send('moveToSpace', { names: g.names, spaceId: g.target.dataset.space, copy: event.ctrlKey });
    g.renderAfter = true;
    return;
  }
  if (g.target?.classList.contains('icon')) {
    // Dropped on a folder: move the files into it (Ctrl copies), like Explorer.
    send('moveInto', { names: g.names, target: g.target.dataset.name, copy: event.ctrlKey });
    g.renderAfter = true;
    return;
  }
  const containerId = g.target?.dataset.container;
  if (containerId) {
    const container = state.space.containers.find((c) => c.id === containerId);
    if (container?.arrange === 'free' && g.target.classList.contains('zone-body')) {
      dropIntoFreeZone(g, container, event);
      return;
    }
    const index = itemsIndex(g.target, insertionIndex(g.target, event.clientX, event.clientY, g.names), g.names);
    moveToContainerLocally(g.names, containerId, index);
    send('container', { names: g.names, containerId, index });
    g.renderAfter = true;
    return;
  }

  const fromContainers = g.origins.filter((o) => o.fromContainer).map((o) => o.name);
  if (state.space.icons.mode === 'auto') {
    if (fromContainers.length) {
      moveToContainerLocally(fromContainers, null, -1);
      send('container', { names: fromContainers, containerId: null });
    } else {
      toast(t('autoArrangeOn'));
    }
    g.renderAfter = true;
    return;
  }

  const moving = new Set(g.names.map((n) => n.toLowerCase()));
  const staying = lastLayout.placed.filter((p) => !moving.has(p.item.name.toLowerCase()));
  const resolved = resolveDrop({
    drops: g.origins.map((o) => ({ name: o.name, x: o.x + dx, y: o.y + dy })),
    staying, mode: state.space.icons.mode, grid: lastLayout.grid, width: innerWidth, height: innerHeight, blocked: lastBlocked,
  });
  savePositions(resolved);
  g.renderAfter = true;
}

/** Files dropped into a free zone take the cell under the pointer (the next free ones for a group). */
function dropIntoFreeZone(g, container, event) {
  const zoneRect = lastContainers.find((c) => c.container.id === container.id)?.rect;
  const members = state.items.filter((i) => container.items.some((n) => n.toLowerCase() === i.name.toLowerCase()));
  const { cols, cells } = freeCells(container, members, zoneRect ?? { width: 400 });
  const lower = new Set(g.names.map((n) => n.toLowerCase()));
  const taken = new Set([...cells].filter(([n]) => !lower.has(n)).map(([, c]) => `${c[0]},${c[1]}`));
  let [col, row] = cellAt(g.target, event.clientX, event.clientY);
  const placed = {};
  for (const [n, c] of cells) if (!lower.has(n)) placed[n] = c;
  for (const name of g.names) {
    let k = row * cols + col;
    while (taken.has(`${k % cols},${Math.floor(k / cols)}`)) k++;
    const cell = [k % cols, Math.floor(k / cols)];
    taken.add(`${cell[0]},${cell[1]}`);
    placed[name] = cell;
    [col, row] = [(k + 1) % cols, Math.floor((k + 1) / cols)];
  }
  // Keep every file of the zone where it is shown now, so nothing else shifts.
  const original = Object.fromEntries(Object.entries(placed).map(([n, c]) => [state.items.find((i) => i.name.toLowerCase() === n.toLowerCase())?.name ?? n, c]));
  moveToContainerLocally(g.names, container.id, -1);
  container.cells = { ...(container.cells ?? {}), ...original };
  send('container', { names: g.names, containerId: container.id, index: -1 });
  send('cells', { id: container.id, cells: original });
  g.renderAfter = true;
}

function savePositions(pixels) {
  const cell = lastLayout.grid.cell;
  const positions = pixels.map((p) => ({ name: p.name, ...toFraction(p.x, p.y, innerWidth, innerHeight, cell) }));
  for (const { name, ...p } of positions) state.space.positions[name] = p;
  moveToContainerLocally(positions.map((p) => p.name), null, -1);
  send('positions', { positions });
}

/** Position among a container's icons where dropped items go. */
function insertionIndex(container, x, y, dragged) {
  if (container.offsetParent === null) return -1; // collapsed: add at the end
  const vertical = container.closest('.bar.vertical');
  const icons = slotsOf(container).filter((e) => !dragged.includes(e.dataset.name ?? e.dataset.sep));
  const index = icons.findIndex((e) => {
    const r = e.getBoundingClientRect();
    if (container.classList.contains('bar')) return vertical ? y < r.top + r.height / 2 : x < r.left + r.width / 2;
    return y < r.top || (y < r.bottom && x < r.left + r.width / 2);
  });
  return index < 0 ? icons.length : index;
}

/** The things icons are inserted between: icons, and in bars the separators too (same order as items). */
const slotsOf = (container) => [...container.querySelectorAll(container.classList.contains('bar') ? '.icon, .bar-sep' : '.icon, .shelf-line')];

/** A rendered slot index as an index into the container's stored items (which may hold files not shown). */
function itemsIndex(element, slotIndex, dragged) {
  const lower = new Set(dragged.map((n) => n.toLowerCase()));
  const slots = slotsOf(element).filter((e) => !lower.has((e.dataset.name ?? e.dataset.sep).toLowerCase()));
  if (slotIndex < 0 || slotIndex >= slots.length) return -1;
  const name = (slots[slotIndex].dataset.name ?? slots[slotIndex].dataset.sep).toLowerCase();
  const container = state.space.containers.find((c) => c.id === element.dataset.container);
  const items = (container?.items ?? []).filter((n) => !lower.has(n.toLowerCase()));
  const index = items.findIndex((n) => n.toLowerCase() === name);
  return index;
}

function moveToContainerLocally(names, containerId, index) {
  const lower = new Set(names.map((n) => n.toLowerCase()));
  for (const c of state.space.containers) c.items = c.items.filter((n) => !lower.has(n.toLowerCase()));
  const target = state.space.containers.find((c) => c.id === containerId);
  if (target) target.items.splice(index < 0 ? target.items.length : index, 0, ...names);
}

function cancelGesture() {
  if (!gesture) return;
  if (gesture.dragging) send('dragState', { active: false });
  gesture.box?.remove();
  gesture.layer?.remove();
  gesture.clone?.remove();
  root.querySelector('.space-dock')?.remove();
  root.querySelector('.cell-mark')?.remove();
  root.classList.remove('dragging-away');
  root.querySelector('.insert-mark')?.remove();
  gesture.highlight?.classList.remove('drop-target');
  for (const element of root.querySelectorAll('.drag-source')) element.classList.remove('drag-source');
  const after = gesture.renderAfter;
  gesture = null;
  if (after) render();
}

// ---- keyboard --------------------------------------------------------------------------------

window.addEventListener('keydown', (event) => {
  if (renaming) return; // the rename box handles its own keys
  if (event.target.closest?.('.widget textarea, .widget input, .widget select')) return; // typing in a widget
  if (event.target.closest?.('.flyout')) {
    if (event.key === 'Escape') closeFlyout();
    return;
  }
  const key = event.key;
  const ctrl = event.ctrlKey, shift = event.shiftKey, alt = event.altKey;
  const names = selectedNames();
  const handled = () => { event.preventDefault(); event.stopPropagation(); };

  if (key === 'Escape') { handled(); if (gesture) cancelGesture(); else selectOnly(null); return; }
  if (ctrl && !alt && key.toLowerCase() === 'a') { handled(); selection.clear(); for (const n of visualOrder()) selection.add(n); updateSelectionClasses(); return; }
  if (ctrl && !alt && (key.toLowerCase() === 'c' || key.toLowerCase() === 'x')) { handled(); if (names.length) send('copy', { names, cut: key.toLowerCase() === 'x' }); return; }
  if (ctrl && !alt && key.toLowerCase() === 'v') { handled(); send('paste'); return; }
  if (ctrl && shift && key.toLowerCase() === 'n') { handled(); send('newFolder'); return; }
  if (key === 'Delete') { handled(); if (names.length) send('delete', { names, permanent: shift }); return; }
  if (key === 'F2') { handled(); const n = focusName ?? names[0]; if (n) beginRename(n); return; }
  if (key === 'F5') { handled(); send('refresh'); return; }
  if (key === 'Enter') {
    handled();
    if (names.length) send(alt ? 'properties' : 'open', { names });
    return;
  }
  if (key === 'ContextMenu' || (shift && key === 'F10')) {
    handled();
    const element = elementOf(focusName ?? names[0]);
    const r = element?.getBoundingClientRect();
    send('menu', { names: element ? names : [], x: r ? r.left + r.width / 2 : innerWidth / 2, y: r ? r.top + r.height / 2 : innerHeight / 2 });
    return;
  }
  const arrows = { ArrowUp: [0, -1], ArrowDown: [0, 1], ArrowLeft: [-1, 0], ArrowRight: [1, 0] };
  if (arrows[key] || key === 'Home' || key === 'End') {
    handled();
    const order = visualOrder();
    if (!order.length) return;
    let next;
    if (key === 'Home') next = order[0];
    else if (key === 'End') next = order[order.length - 1];
    else next = focusName ? neighbour(focusName, ...arrows[key]) ?? focusName : order[0];
    if (shift) selectRange(next);
    else if (ctrl) { focusName = next; updateSelectionClasses(); }
    else selectOnly(next);
    elementOf(next)?.scrollIntoView({ block: 'nearest' });
    return;
  }
  if (!ctrl && !alt && key.length === 1 && key.trim()) {
    typeToSelect(key);
    handled();
  }
});

/** The closest icon in a direction, preferring ones in line with the current one. */
function neighbour(name, dx, dy) {
  const from = elementOf(name)?.getBoundingClientRect();
  if (!from) return null;
  const cx = from.left + from.width / 2, cy = from.top + from.height / 2;
  let best = null, bestScore = Infinity;
  for (const element of iconElements()) {
    if (element.dataset.name === name) continue;
    const r = element.getBoundingClientRect();
    const x = r.left + r.width / 2 - cx, y = r.top + r.height / 2 - cy;
    const along = x * dx + y * dy;
    if (along <= 1) continue;
    const across = Math.abs(x * dy - y * dx);
    const score = along + across * 3;
    if (score < bestScore) { bestScore = score; best = element.dataset.name; }
  }
  return best;
}

function typeToSelect(char) {
  clearTimeout(typeAhead.timer);
  typeAhead.text += char.toLowerCase();
  typeAhead.timer = setTimeout(() => { typeAhead.text = ''; }, 900);
  const order = visualOrder();
  const labels = new Map(state.items.map((i) => [i.name, i.label.toLowerCase()]));
  const start = typeAhead.text.length === 1 && focusName ? order.indexOf(focusName) + 1 : 0;
  for (let i = 0; i < order.length; i++) {
    const name = order[(start + i) % order.length];
    if (labels.get(name)?.startsWith(typeAhead.text)) { selectOnly(name); elementOf(name)?.scrollIntoView({ block: 'nearest' }); return; }
  }
}

// ---- inline rename ---------------------------------------------------------------------------

function beginRename(name) {
  const item = state.items.find((i) => i.name.toLowerCase() === name.toLowerCase());
  const element = elementOf(name);
  if (!item || !element) return;
  if (renaming) commitRename();

  // Edit what the user sees. If Explorer hides the extension, keep it unchanged.
  const hiddenExtension = item.label !== item.name && item.name.toLowerCase().startsWith(item.label.toLowerCase())
    ? item.name.slice(item.label.length) : '';
  const editable = hiddenExtension ? item.label : item.name;

  const label = element.querySelector('.label') ?? element;
  const rect = label.getBoundingClientRect();
  const box = document.createElement('textarea');
  box.className = 'rename-box';
  box.value = editable;
  box.spellcheck = false;
  box.setAttribute('aria-label', item.label);
  const width = Math.max(rect.width + 16, 120);
  Object.assign(box.style, {
    left: `${Math.max(4, rect.left + rect.width / 2 - width / 2)}px`, top: `${rect.top - 2}px`, width: `${width}px`,
  });
  root.append(box);
  element.classList.add('renaming');
  renaming = { item, box, element, hiddenExtension, renderAfter: false };

  const dot = item.kind === 'folder' || hiddenExtension ? -1 : editable.lastIndexOf('.');
  box.focus();
  box.setSelectionRange(0, dot > 0 ? dot : editable.length);
  autoSize(box);

  box.addEventListener('input', () => autoSize(box));
  box.addEventListener('keydown', (event) => {
    event.stopPropagation();
    if (event.key === 'Enter') { event.preventDefault(); commitRename(); }
    else if (event.key === 'Escape') { event.preventDefault(); endRename(); }
  });
  box.addEventListener('blur', () => commitRename());
}

function autoSize(box) {
  box.style.height = 'auto';
  box.style.height = `${box.scrollHeight}px`;
}

function commitRename() {
  if (!renaming) return;
  const { item, box, hiddenExtension } = renaming;
  const text = box.value.replace(/[\r\n]+/g, ' ').trim();
  if (/[\\/:*?"<>|]/.test(text)) { toast(t('renameInvalid')); box.focus(); return; }
  const newName = text + hiddenExtension;
  endRename();
  if (text && newName !== item.name) {
    selection.clear();
    selection.add(newName);
    focusName = anchorName = newName;
    send('rename', { name: item.name, newName });
  }
}

function endRename() {
  if (!renaming) return;
  const r = renaming;
  renaming = null;
  r.box.remove();
  r.element.classList.remove('renaming');
  root.focus({ preventScroll: true });
  if (r.renderAfter) render();
}

// ---- misc ------------------------------------------------------------------------------------

let toastTimer = 0;
function toast(message) {
  toastElement.textContent = message;
  toastElement.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { toastElement.hidden = true; }, 4500);
}

window.addEventListener('resize', scheduleRender);
root.addEventListener('lostpointercapture', () => { if (gesture?.dragging) cancelGesture(); });
send('ready');

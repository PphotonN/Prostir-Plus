// Prostir+ overview: every space as a card over a blurred picture of this display.
// Win held + Tab (Shift+Tab back) moves the choice and releasing Win switches, like Alt+Tab;
// click / Enter / 1–9 switch at once; arrows move; Escape closes; dragging a card reorders.
// Switching zooms the chosen card to full screen, so the change reads as one movement.

import { send, on } from './bridge.js';
import { backgroundCss } from './background.js';

const STRINGS = {
  uk: {
    title: 'Простори',
    subtitle: (n, many, name) => (many ? `Дисплей ${n} · зараз «${name}»` : `Зараз «${name}»`),
    add: 'Новий простір',
    now: 'Зараз',
    display: (n) => `Дисплей ${n}`,
    keys: [['Tab', 'далі'], ['Shift+Tab', 'назад'], ['відпустіть Win', 'перейти'], ['Esc', 'закрити']],
    keysNoWin: [['←→', 'вибір'], ['Enter', 'перейти'], ['1–9', 'одразу'], ['Esc', 'закрити']],
    taskView: 'Вікна програм',
  },
  en: {
    title: 'Prostir+',
    subtitle: (n, many, name) => (many ? `Display ${n} · now “${name}”` : `Now “${name}”`),
    add: 'New space',
    now: 'Now',
    display: (n) => `Display ${n}`,
    keys: [['Tab', 'next'], ['Shift+Tab', 'back'], ['release Win', 'switch'], ['Esc', 'close']],
    keysNoWin: [['←→', 'choose'], ['Enter', 'switch'], ['1–9', 'at once'], ['Esc', 'close']],
    taskView: 'App windows',
  },
};

const grid = document.getElementById('grid');
let data = null;
let L = STRINGS.uk;
let drag = null;
let leaving = false;
let first = true;
// The chosen card, kept here: the browser moves the focus on its own when the window is shown.
let chosen = null;
let focusing = false;

function cardFor(id) {
  return id === 'create' ? grid.querySelector('.card.add') : grid.querySelector(`.card[data-id="${CSS.escape(id ?? '')}"]`);
}

function choose(element) {
  if (!element) return;
  chosen = element.dataset.id ?? 'create';
  focusing = true;
  element.focus({ preventScroll: true });
  focusing = false;
  scrollToFocus();
}

grid.addEventListener('focusin', (event) => {
  if (focusing || !chosen) return;
  const want = cardFor(chosen);
  if (want && event.target !== want) queueMicrotask(() => choose(want));
});

function render() {
  L = STRINGS[data.language] ?? STRINGS.uk;
  const current = data.spaces.find((s) => s.id === data.current);
  document.getElementById('title').textContent = L.title;
  document.getElementById('subtitle').textContent = L.subtitle(data.display, data.displays > 1, current?.name ?? '');

  const keys = document.getElementById('keys');
  keys.replaceChildren(...(data.winTab ? L.keys : L.keysNoWin).map(([key, what]) => {
    const item = document.createElement('span');
    const k = document.createElement('kbd');
    k.textContent = key;
    item.append(k, ` ${what}`);
    return item;
  }));
  const taskView = document.getElementById('taskview');
  taskView.hidden = !data.winTab; // Win+Tab opens Prostir+ now, so Task View is one click away here
  taskView.textContent = L.taskView;

  const backdrop = document.getElementById('backdrop');
  if (current?.preview) backdrop.style.backgroundImage = `url("${current.preview}")`;
  else backdrop.style.background = backgroundCss(current?.background);

  grid.replaceChildren(...data.spaces.map((space, index) => card(space, index)), addCard());
  fit();
  if (first) {
    first = false;
    grid.classList.add('entering');
    setTimeout(() => grid.classList.remove('entering'), 700);
  }
  choose(cardFor(chosen) ?? cardFor(data.current) ?? grid.firstElementChild);
}

/** The largest cards (up to 380 px) for which all of them fit on the stage without scrolling. */
function fit() {
  const stage = document.getElementById('stage');
  const count = grid.children.length;
  const gapX = 36, gapY = 28, label = 44, pad = 48;
  const w = stage.clientWidth - pad, h = stage.clientHeight - pad;
  let best = 160;
  for (let cols = 1; cols <= count; cols++) {
    const rows = Math.ceil(count / cols);
    const byWidth = (w - (cols - 1) * gapX) / cols;
    const byHeight = ((h - (rows - 1) * gapY) / rows - label) * ratio();
    best = Math.max(best, Math.min(byWidth, byHeight, 380));
  }
  grid.style.setProperty('--card', `${Math.floor(best)}px`);
}
addEventListener('resize', () => { if (data) fit(); });

function card(space, index) {
  const isCurrent = space.id === data.current;
  const thumb = document.createElement('div');
  thumb.className = 'thumb';
  if (space.preview) thumb.style.backgroundImage = `url("${space.preview}")`;
  else thumb.style.background = backgroundCss(space.background);

  const badges = document.createElement('div');
  badges.className = 'badges';
  if (isCurrent) badges.append(badge(L.now, 'now'));
  if (data.displays > 1) {
    for (const n of space.shownOn) if (!(isCurrent && n === data.display)) badges.append(badge(L.display(n), 'elsewhere'));
  }
  thumb.append(badges);

  const name = document.createElement('div');
  name.className = 'name';
  const text = document.createElement('span');
  text.className = 'text';
  text.textContent = space.name;
  name.append(text);
  if (index < 9) {
    const key = document.createElement('kbd');
    key.textContent = String(index + 1);
    name.append(key);
  }

  const element = document.createElement('button');
  element.className = `card${isCurrent ? ' current' : ''}`;
  element.dataset.id = space.id;
  element.style.setProperty('--i', String(index));
  element.setAttribute('role', 'option');
  element.setAttribute('aria-selected', String(isCurrent));
  element.setAttribute('aria-label', space.name);
  element.append(thumb, name);
  return element;
}

function badge(text, kind) {
  const b = document.createElement('span');
  b.className = `badge ${kind}`;
  b.textContent = text;
  return b;
}

function addCard() {
  const element = document.createElement('button');
  element.className = 'card add';
  element.dataset.action = 'create';
  element.style.setProperty('--i', String(data.spaces.length));
  const thumb = document.createElement('div');
  thumb.className = 'thumb';
  const plus = document.createElement('span');
  plus.className = 'plus';
  plus.textContent = '+';
  thumb.append(plus);
  const name = document.createElement('div');
  name.className = 'name';
  const text = document.createElement('span');
  text.className = 'text';
  text.textContent = L.add;
  name.append(text);
  element.append(thumb, name);
  element.setAttribute('aria-label', L.add);
  return element;
}

function scrollToFocus() {
  document.activeElement?.closest?.('.card')?.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'smooth' });
}

/** The chosen card grows to fill the screen, the rest fade; then the display switches. */
function activate(element) {
  if (!element || leaving) return;
  if (element.dataset.action === 'create') { send('create'); return; }
  const id = element.dataset.id;
  if (id === data.current) { leave(element, () => send('close')); return; }
  // The desktop underneath switches while the card grows; the host closes once both are done.
  send('switch', { id });
  leave(element, () => send('zoomed'));
}

function leave(element, then) {
  leaving = true;
  const thumb = element.querySelector('.thumb');
  const r = thumb.getBoundingClientRect();
  const reduced = matchMedia('(prefers-reduced-motion: reduce)').matches;
  const zoom = thumb.cloneNode(true);
  zoom.className = 'thumb zoom';
  zoom.querySelector('.badges')?.remove();
  Object.assign(zoom.style, { left: `${r.left}px`, top: `${r.top}px`, width: `${r.width}px`, height: `${r.height}px` });
  document.body.append(zoom);
  document.body.classList.add('leaving');
  if (reduced) { then(); return; }
  // Ends exactly over the desktop (the screen without the taskbar), where the desktop shows the
  // same picture and takes over.
  const a = data?.area ?? { x: 0, y: 0, w: 1, h: 1 };
  const target = { left: a.x * innerWidth, top: a.y * innerHeight, width: a.w * innerWidth, height: a.h * innerHeight };
  const sx = target.width / r.width, sy = target.height / r.height;
  const dx = target.left - r.left, dy = target.top - r.top;
  zoom.animate(
    [
      { transform: 'none', borderRadius: '12px', boxShadow: '0 24px 60px rgba(0, 0, 0, 0.5)' },
      { transform: `translate(${dx}px, ${dy}px) scale(${sx}, ${sy})`, borderRadius: '0px', boxShadow: '0 0 0 rgba(0, 0, 0, 0)' },
    ],
    { duration: 240, easing: 'cubic-bezier(0.25, 0.9, 0.25, 1)', fill: 'forwards' },
  ).finished.then(then, then);
}

function cycle(delta) {
  const cards = [...grid.querySelectorAll('.card[data-id]')];
  if (!cards.length) return;
  let index = cards.indexOf(cardFor(chosen));
  if (index < 0) index = Math.max(0, cards.findIndex((c) => c.dataset.id === data?.current));
  choose(cards[((index + delta) % cards.length + cards.length) % cards.length]);
}

// ---- keyboard -----------------------------------------------------------------------------------

addEventListener('keydown', (event) => {
  if (leaving) return;
  const cards = [...grid.querySelectorAll('.card')];
  const index = cards.indexOf(cardFor(chosen));
  const width = cards[0]?.getBoundingClientRect().width || 1;
  const columns = Math.max(1, Math.round(grid.clientWidth / (width + 32)));
  const move = (delta) => {
    event.preventDefault();
    choose(cards[Math.min(cards.length - 1, Math.max(0, (index < 0 ? 0 : index) + delta))]);
  };
  switch (event.key) {
    case 'Escape': send('close'); break;
    case 'Enter': case ' ': event.preventDefault(); activate(cardFor(chosen)); break;
    case 'Tab': event.preventDefault(); cycle(event.shiftKey ? -1 : 1); break;
    case 'ArrowRight': move(1); break;
    case 'ArrowLeft': move(-1); break;
    case 'ArrowDown': move(columns); break;
    case 'ArrowUp': move(-columns); break;
    case 'Home': move(-cards.length); break;
    case 'End': move(cards.length); break;
    default:
      if (/^[1-9]$/.test(event.key)) {
        const target = cards[Number(event.key) - 1];
        if (target?.dataset.id) activate(target);
      }
  }
});

// ---- pointer: click to switch, drag to reorder ------------------------------------------------------

grid.addEventListener('pointerdown', (event) => {
  const element = event.target.closest('.card');
  if (!element || event.button !== 0 || leaving) return;
  drag = { card: element, id: element.dataset.id, x: event.clientX, y: event.clientY, moved: false, ghost: null, target: null };
  grid.setPointerCapture(event.pointerId);
});

grid.addEventListener('pointermove', (event) => {
  if (!drag || !drag.id) return;
  if (!drag.moved && Math.hypot(event.clientX - drag.x, event.clientY - drag.y) < 6) return;
  if (!drag.moved) {
    drag.moved = true;
    const r = drag.card.getBoundingClientRect();
    drag.ghost = drag.card.cloneNode(true);
    drag.ghost.classList.add('ghost');
    drag.ghost.style.width = `${r.width}px`;
    drag.offset = { x: event.clientX - r.left, y: event.clientY - r.top };
    document.body.append(drag.ghost);
    drag.card.classList.add('dragging');
  }
  drag.ghost.style.left = `${event.clientX - drag.offset.x}px`;
  drag.ghost.style.top = `${event.clientY - drag.offset.y}px`;

  for (const c of grid.querySelectorAll('.drop-before, .drop-after')) c.classList.remove('drop-before', 'drop-after');
  const over = document.elementFromPoint(event.clientX, event.clientY)?.closest('.card[data-id]');
  drag.target = null;
  if (over && over !== drag.card) {
    const r = over.getBoundingClientRect();
    const after = event.clientX > r.left + r.width / 2;
    over.classList.add(after ? 'drop-after' : 'drop-before');
    const ids = data.spaces.map((s) => s.id).filter((id) => id !== drag.id);
    drag.target = ids.indexOf(over.dataset.id) + (after ? 1 : 0);
  }
});

function endDrag(commit) {
  if (!drag) return;
  const d = drag;
  drag = null;
  d.ghost?.remove();
  d.card.classList.remove('dragging');
  for (const c of grid.querySelectorAll('.drop-before, .drop-after')) c.classList.remove('drop-before', 'drop-after');
  if (!commit) return;
  if (!d.moved) activate(d.card);
  else if (d.target !== null) {
    // Show the new order at once; the host confirms with a new state.
    const space = data.spaces.find((s) => s.id === d.id);
    data.spaces = data.spaces.filter((s) => s.id !== d.id);
    data.spaces.splice(d.target, 0, space);
    render();
    send('moveTo', { id: d.id, index: d.target });
  }
}

grid.addEventListener('pointerup', () => endDrag(true));
grid.addEventListener('pointercancel', () => endDrag(false));
grid.addEventListener('contextmenu', (event) => {
  event.preventDefault();
  const element = event.target.closest('.card[data-id]');
  send('settings', { id: element?.dataset.id ?? '' });
});

// Moving the mouse over a card makes it the choice, so Win-release and Enter agree with the
// pointer. A card that just happens to be under a still mouse when the overview opens does not.
let pointerAt = null;
addEventListener('pointermove', (event) => {
  if (drag || leaving) return;
  if (!pointerAt) { pointerAt = { x: event.clientX, y: event.clientY }; return; }
  if (Math.abs(event.clientX - pointerAt.x) + Math.abs(event.clientY - pointerAt.y) < 4) return;
  pointerAt = { x: -1e6, y: -1e6 }; // moved: from now on every move counts
  const element = event.target.closest?.('.card');
  if (element && element !== cardFor(chosen)) choose(element);
});

document.getElementById('taskview').addEventListener('click', (event) => {
  event.stopPropagation();
  send('taskView');
});

// A click on the empty area closes, like Task View.
document.getElementById('overview').addEventListener('click', (event) => {
  if (!event.target.closest('.card, .taskview')) send('close');
});

/** Width : height of the desktop (the cards have its shape, so the zoom is not stretched). */
function ratio() { return data?.area?.ratio > 0.5 && data.area.ratio < 5 ? data.area.ratio : 16 / 9; }

on('state', (message) => {
  data = message;
  document.documentElement.style.setProperty('--ratio', String(ratio()));
  if (!leaving) render();
});
on('cycle', ({ delta }) => { if (data && !leaving) cycle(delta); });
on('commit', () => { if (data) activate(cardFor(chosen)?.dataset.id ? cardFor(chosen) : null); });

send('ready');

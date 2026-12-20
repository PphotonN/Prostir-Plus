// Prostir+ settings window: spaces, their background, icons and layout, displays and app options.
// Every change is sent to the host at once (merged over a short delay while a slider moves) and
// shows on the desktop immediately; there is no separate Apply step.

import { send, on } from './bridge.js';
import { applyBackground, backgroundCss } from './background.js';
import { settingValue } from './scene.js';

const STRINGS = {
  uk: {
    spaces: 'Простори', newSpace: 'Новий простір', displays: 'Дисплеї', settings: 'Параметри',
    background: 'Фон', icons: 'Значки й підписи', layout: 'Розміщення',
    shownOn: (list) => (list.length ? `Показано на дисплеї ${list.join(', ')}` : 'Зараз не показано'),
    winFiles: 'Файли робочого столу Windows',
    winFilesDesc: (onWindows, inSpace) => `На робочому столі Windows: ${onWindows} · у цьому просторі: ${inSpace}. Файли переміщуються, а не копіюються`,
    winIn: 'Забрати сюди', winOut: 'Повернути на стіл Windows',
    folderOf: 'Папка робочого столу', openFolder: 'Відкрити папку', archive: 'Прибрати простір',
    archiveConfirm: (name) => `Прибрати «${name}» зі списку? Файли лишаться в його папці, простір можна повернути в «Параметри».`,
    moveUp: 'Вище', moveDown: 'Нижче', showOn: 'Показати на дисплеї', display: (n) => `Дисплей ${n}`,
    zonesBars: (z, b) => `${z} ${plural(z, 'зона', 'зони', 'зон')} · ${b} ${plural(b, 'бар', 'бари', 'барів')}`,
    bgType: 'Тип фону', bgTypeDesc: 'Що показувати під значками цього простору. Кожен тип пам\'ятає, як ви його налаштували',
    kinds: { color: 'Колір', image: 'Зображення', video: 'Відео', scene: 'Сцена' },
    solid: 'Суцільний', gradient: 'Градієнт', fill2: 'Заливка',
    recent: 'Нещодавні', recentDesc: 'Останні фони цього типу — один клік, щоб повернути', recentItem: (n) => `Нещодавній ${n}`, removeRecent: 'Прибрати з нещодавніх',
    slideshowOf: (n) => `Слайдшоу`, picturesHint: 'Одне зображення — фон; кілька — слайдшоу',
    scenes: 'Сцени', scenesDesc: 'Живі 3D-сцени. Додайте свою: пакет сцени (.zip або папка з scene.json) чи файл шейдера .glsl',
    addScene: 'Додати сцену…', sceneFolder: 'Папка сцен', removeScene: 'Прибрати сцену', sceneBroken: 'Сцена з помилкою',
    sceneSettings: 'Налаштування сцени', sceneSettingsDesc: (name) => `Параметри сцени «${name}» у цьому просторі`, resetScene: 'Скинути', sceneBy: (a) => `Автор: ${a}`, sceneHeavy: 'Важка для відеокарти', sceneHeavyDesc: 'Ця сцена помітно навантажує відеокарту. Нижча якість або вимкнення на батареї її полегшують',
    interactive: 'Реагувати на мишу', interactiveDesc: 'Сцена плавно стежить за курсором',
    quality: 'Якість', qualityDesc: 'Нижча якість — менше навантаження на відеокарту', qLow: 'Економна', qMedium: 'Збалансована', qHigh: 'Висока',
    image: 'Зображення', slideshow: 'Слайдшоу', video: 'Відео',
    color: 'Колір', customColor: 'Свій колір', gradientKind: 'Вид градієнта', linear: 'Лінійний', radial: 'Радіальний',
    angle: 'Кут', from: 'Перший колір', to: 'Другий колір',
    picture: 'Зображення', pictures: 'Зображення для слайдшоу', videoFile: 'Відеофайл', browse: 'Огляд…',
    choosePictures: 'Вибрати зображення…', chooseFolder: 'Вибрати папку…', nothingChosen: 'Нічого не вибрано',
    missing: 'файл не знайдено', fit: 'Як заповнювати екран',
    fill: 'Заповнення', fitWhole: 'За розміром', stretch: 'Розтягнути', center: 'По центру', tile: 'Плитка',
    position: 'Положення', horizontal: 'По горизонталі', vertical: 'По вертикалі',
    blur: 'Розмиття', brightness: 'Яскравість', dim: 'Затемнення', dimDesc: 'Робить підписи значків читабельнішими на світлих фонах',
    interval: 'Змінювати кожні', shuffle: 'У випадковому порядку', crossfade: 'Плавний перехід',
    sound: 'Звук', volume: 'Гучність', speed: 'Швидкість', pauseOnBattery: 'Пауза від батареї',
    pauseOnBatteryDesc: 'Зупиняти відео й слайдшоу, коли ноутбук не заряджається',
    seconds: (n) => (n < 60 ? `${n} с` : n < 3600 ? `${Math.round(n / 60)} хв` : `${Math.round(n / 3600)} год`),
    iconSize: 'Розмір значків', labels: 'Підписи', always: 'Завжди', hover: 'При наведенні', never: 'Ніколи',
    fontSize: 'Розмір шрифту', lines: 'Рядків у підписі', textColor: 'Колір підписів', shadow: 'Тінь під підписами',
    shadowDesc: 'Підписи читаються на будь-якому фоні', accent: 'Колір виділення',
    mode: 'Розміщення значків', free: 'Вільне', grid: 'За сіткою', auto: 'Автоматичне',
    freeDesc: 'Значки лишаються там, де ви їх поставили', gridDesc: 'Значки прилипають до сітки', autoDesc: 'Значки шикуються самі, у порядку сортування',
    spacing: 'Відстань між значками', sort: 'Сортування', byName: 'Ім\'я', bySize: 'Розмір', byType: 'Тип', byModified: 'Дата змінення',
    descending: 'За спаданням', foldersFirst: 'Спочатку папки', showIcons: 'Показувати значки', showZones: 'Показувати зони й бари',
    displaysDesc: 'Кожен дисплей показує свій простір. Один простір можна показати на кількох дисплеях одразу.',
    primary: 'основний', on: 'Увімк.', off: 'Вимк.',
    startup: 'Запускати разом з Windows', startupDesc: 'Prostir+ з\'являтиметься на робочому столі після входу в систему',
    gpu: 'Відеокарта', gpuDesc: 'Фони, сцени й віджети малюються на вбудованій графіці: дискретна відеокарта лишається для ігор і програм, а ноутбук довше працює від батареї. Зміна діє після перезапуску Prostir+', gpuNow: 'Зараз', gpuIntegrated: 'Вбудована', gpuAuto: 'Як вирішить Windows',
    saver: 'Економія енергії', saverDesc: 'Сцени малюються з нижчою роздільністю й до 30 кадрів, еквалайзер і показники оновлюються рідше, декоративний рух зупиняється. Вигляд лишається тим самим', saverOn: 'Зараз увімкнено', saverBattery: 'Від батареї', saverAlways: 'Завжди', saverOff: 'Вимкнено',
    pauseWhenUnfocused: 'Оптимізація динамічних фонів', pauseWhenUnfocusedDesc: 'Відео плавно засинає, коли ви працюєте в програмі на цьому дисплеї, і плавно оживає, щойно повертаєтесь на робочий стіл',
    pauseOnCover: 'Пауза під вікнами на весь екран', pauseOnCoverDesc: 'Відео й слайдшоу зупиняються, коли їх не видно — менше навантаження в іграх і на дзвінках',
    language: 'Мова', storage: 'Зберігання',
    winTab: 'Win+Tab відкриває огляд Prostir+', winTabDesc: 'Замість перегляду завдань Windows. Вікна програм — кнопкою «Вікна програм» в огляді або Alt+Tab',
    winTabFailed: 'Не вдалося перехопити Win+Tab — працює звичайний перегляд завдань Windows',
    desktopsFolder: 'Папка робочих столів', desktopsFolderDesc: 'Тут лежать файли всіх просторів. Можна перенести на інший диск, щоб не займати місце на C:',
    change: 'Змінити…', useDefault: 'Повернути стандартну', open: 'Відкрити',
    dataFolder: 'Налаштування й журнал', moved: 'Робочі столи перенесено.',
    archived: 'Прибрані простори', archivedDesc: 'Їхні файли лишилися на диску', restore: 'Повернути',
    updates: 'Оновлення', autoUpdates: 'Перевіряти оновлення', autoUpdatesDesc: 'Раз на день Prostir+ дивиться, чи вийшла нова версія на GitHub, і повідомляє в треї. Встановлюється лише після вашого натискання; налаштування й простори не змінюються',
    upCheck: 'Перевірити зараз', upChecking: 'Перевіряю…', upCurrent: (v) => `У вас остання версія (${v})`, upNone: 'Опублікованих версій ще немає',
    upAvailable: (v) => `Доступна версія ${v}`, upDownload: (mb) => `Завантажити (${mb} МБ)`, upDownloading: (p) => `Завантаження… ${p}%`, upCancel: 'Скасувати',
    upReady: (v) => `Версію ${v} завантажено й перевірено`, upInstall: 'Оновити й перезапустити', upNotes: 'Що нового', upChecked: (t) => `Перевірено ${t}`,
    upFailedNetwork: 'Не вдалося зв\'язатися з GitHub. Перевірте інтернет і спробуйте ще раз', upFailedTimeout: 'GitHub не відповів вчасно', upFailedChecksum: 'Завантажений файл не збігся з контрольною сумою і видалений', upFailed: 'Не вдалося перевірити оновлення',
    about: 'Про програму', version: (v) => `Prostir+ ${v}`, safe: 'Безпечний режим: медіафони вимкнено',
    namePlaceholder: 'Назва простору',
  },
  en: {
    spaces: 'Spaces', newSpace: 'New space', displays: 'Displays', settings: 'Settings',
    background: 'Background', icons: 'Icons and labels', layout: 'Layout',
    shownOn: (list) => (list.length ? `Shown on display ${list.join(', ')}` : 'Not shown right now'),
    winFiles: 'Windows desktop files',
    winFilesDesc: (onWindows, inSpace) => `On the Windows desktop: ${onWindows} · in this space: ${inSpace}. Files are moved, not copied`,
    winIn: 'Take them here', winOut: 'Return to Windows desktop',
    folderOf: 'Desktop folder', openFolder: 'Open folder', archive: 'Remove space',
    archiveConfirm: (name) => `Remove “${name}” from the list? Its files stay in its folder; you can bring the space back in Settings.`,
    moveUp: 'Up', moveDown: 'Down', showOn: 'Show on display', display: (n) => `Display ${n}`,
    zonesBars: (z, b) => `${z} zone${z === 1 ? '' : 's'} · ${b} bar${b === 1 ? '' : 's'}`,
    bgType: 'Background type', bgTypeDesc: 'What shows under this space’s icons. Each type remembers how you set it',
    kinds: { color: 'Colour', image: 'Picture', video: 'Video', scene: 'Scene' },
    solid: 'Solid', gradient: 'Gradient', fill2: 'Fill',
    recent: 'Recent', recentDesc: 'The last backgrounds of this type — one click to use again', recentItem: (n) => `Recent ${n}`, removeRecent: 'Remove from recent',
    slideshowOf: (n) => `Slideshow`, picturesHint: 'One picture — a background; several — a slideshow',
    scenes: 'Scenes', scenesDesc: 'Live 3D scenes. Add your own: a scene package (.zip or a folder with scene.json) or a .glsl shader file',
    addScene: 'Add a scene…', sceneFolder: 'Scenes folder', removeScene: 'Remove the scene', sceneBroken: 'The scene has an error',
    sceneSettings: 'Scene settings', sceneSettingsDesc: (name) => `Settings of “${name}” in this space`, resetScene: 'Reset', sceneBy: (a) => `By ${a}`, sceneHeavy: 'Heavy on the graphics card', sceneHeavyDesc: 'This scene asks a lot of the graphics card. Lower quality, or pausing on battery, makes it lighter',
    interactive: 'Follow the mouse', interactiveDesc: 'The scene gently follows the pointer',
    quality: 'Quality', qualityDesc: 'Lower quality — less load on the graphics card', qLow: 'Light', qMedium: 'Balanced', qHigh: 'High',
    color: 'Colour', customColor: 'Custom colour', gradientKind: 'Gradient type', linear: 'Linear', radial: 'Radial',
    angle: 'Angle', from: 'First colour', to: 'Second colour',
    picture: 'Picture', pictures: 'Slideshow pictures', videoFile: 'Video file', browse: 'Browse…',
    choosePictures: 'Choose pictures…', chooseFolder: 'Choose a folder…', nothingChosen: 'Nothing chosen',
    missing: 'file not found', fit: 'Choose a fit',
    fill: 'Fill', fitWhole: 'Fit', stretch: 'Stretch', center: 'Center', tile: 'Tile',
    position: 'Position', horizontal: 'Horizontal', vertical: 'Vertical',
    blur: 'Blur', brightness: 'Brightness', dim: 'Dim', dimDesc: 'Makes icon labels easier to read on light backgrounds',
    interval: 'Change every', shuffle: 'Shuffle', crossfade: 'Crossfade',
    sound: 'Sound', volume: 'Volume', speed: 'Speed', pauseOnBattery: 'Pause on battery',
    pauseOnBatteryDesc: 'Stop video and slideshows while the laptop is not charging',
    seconds: (n) => (n < 60 ? `${n} s` : n < 3600 ? `${Math.round(n / 60)} min` : `${Math.round(n / 3600)} h`),
    iconSize: 'Icon size', labels: 'Labels', always: 'Always', hover: 'On hover', never: 'Never',
    fontSize: 'Font size', lines: 'Label lines', textColor: 'Label colour', shadow: 'Label shadow',
    shadowDesc: 'Labels stay readable on any background', accent: 'Selection colour',
    mode: 'Icon placement', free: 'Free', grid: 'Grid', auto: 'Auto arrange',
    freeDesc: 'Icons stay where you put them', gridDesc: 'Icons snap to a grid', autoDesc: 'Icons line up by themselves, in sort order',
    spacing: 'Spacing between icons', sort: 'Sort by', byName: 'Name', bySize: 'Size', byType: 'Type', byModified: 'Date modified',
    descending: 'Descending', foldersFirst: 'Folders first', showIcons: 'Show icons', showZones: 'Show zones and bars',
    displaysDesc: 'Each display shows its own space. One space can be shown on several displays at once.',
    primary: 'main', on: 'On', off: 'Off',
    startup: 'Start with Windows', startupDesc: 'Prostir+ appears on the desktop after you sign in',
    gpu: 'Graphics card', gpuDesc: 'Backgrounds, scenes and widgets draw on the integrated graphics: the discrete card stays free for games and apps, and a laptop lasts longer on battery. Takes effect after Prostir+ restarts', gpuNow: 'Now', gpuIntegrated: 'Integrated', gpuAuto: 'Let Windows decide',
    saver: 'Power saver', saverDesc: 'Scenes draw at a lower resolution and up to 30 frames a second, the equalizer and readings update less often, decorative motion rests. Everything looks the same', saverOn: 'On now', saverBattery: 'On battery', saverAlways: 'Always', saverOff: 'Off',
    pauseWhenUnfocused: 'Optimise live backgrounds', pauseWhenUnfocusedDesc: 'Video slows to a stop while you work in an app on that display and comes back to life as soon as you return to the desktop',
    pauseOnCover: 'Pause under full-screen windows', pauseOnCoverDesc: 'Video and slideshows stop while nobody can see them — less load in games and calls',
    language: 'Language', storage: 'Storage',
    winTab: 'Win+Tab opens the Prostir+ overview', winTabDesc: 'Instead of Windows Task View. App windows: the button in the overview or Alt+Tab',
    winTabFailed: 'Win+Tab could not be taken — Windows Task View works as usual',
    desktopsFolder: 'Desktops folder', desktopsFolderDesc: 'Every space’s files live here. Move it to another drive to save space on C:',
    change: 'Change…', useDefault: 'Use default', open: 'Open',
    dataFolder: 'Settings and log', moved: 'Desktops moved.',
    archived: 'Removed spaces', archivedDesc: 'Their files are still on disk', restore: 'Restore',
    updates: 'Updates', autoUpdates: 'Check for updates', autoUpdatesDesc: 'Once a day Prostir+ looks for a new version on GitHub and tells you in the tray. It installs only when you press the button; settings and spaces stay as they are',
    upCheck: 'Check now', upChecking: 'Checking…', upCurrent: (v) => `You have the latest version (${v})`, upNone: 'No versions published yet',
    upAvailable: (v) => `Version ${v} is available`, upDownload: (mb) => `Download (${mb} MB)`, upDownloading: (p) => `Downloading… ${p}%`, upCancel: 'Cancel',
    upReady: (v) => `Version ${v} is downloaded and verified`, upInstall: 'Update and restart', upNotes: 'What\'s new', upChecked: (t) => `Checked ${t}`,
    upFailedNetwork: 'Could not reach GitHub. Check the connection and try again', upFailedTimeout: 'GitHub did not answer in time', upFailedChecksum: 'The download did not match its checksum and was deleted', upFailed: 'Could not check for updates',
    about: 'About', version: (v) => `Prostir+ ${v}`, safe: 'Safe mode: media backgrounds are off',
    namePlaceholder: 'Space name',
  },
};

function plural(n, one, few, many) {
  const m10 = n % 10, m100 = n % 100;
  if (m10 === 1 && m100 !== 11) return one;
  if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return few;
  return many;
}

let L = STRINGS.uk;
const nav = document.getElementById('nav');
const page = document.getElementById('page');

const view = { space: null, page: 'background', tab: 'background' };
// The window opens where it was left: the same space, page and tab.
try {
  const saved = JSON.parse(localStorage.getItem('spaces.view') ?? '{}');
  if (['space', 'displays', 'settings'].includes(saved.page)) view.page = saved.page;
  if (['background', 'icons', 'layout'].includes(saved.tab)) view.tab = saved.tab;
  if (typeof saved.space === 'string') view.space = saved.space;
} catch { /* nothing saved */ }
const saveView = () => { try { localStorage.setItem('spaces.view', JSON.stringify(view)); } catch { /* storage off */ } };
let data = null;
let interacting = false;
let renderPending = false;

// ---- tiny DOM helpers -------------------------------------------------------------------------

function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props)) {
    if (value === undefined || value === null || value === false) continue;
    if (key === 'class') node.className = value;
    else if (key === 'text') node.textContent = value;
    else if (key.startsWith('on')) node.addEventListener(key.slice(2), value);
    else if (key === 'style') Object.assign(node.style, value);
    else if (key in node && typeof value !== 'string') node[key] = value;
    else node.setAttribute(key, value === true ? '' : value);
  }
  node.append(...children.flat().filter((c) => c !== null && c !== undefined && c !== false));
  return node;
}

const glyph = (code) => el('span', { class: 'icon fi', 'aria-hidden': 'true', text: String.fromCodePoint(code) });

function card({ icon, title, desc, control, cls = '' }) {
  return el('div', { class: `card ${cls}` },
    icon ? glyph(icon) : null,
    el('div', { class: 'text' }, el('span', { class: 'title', text: title }), desc ? el('span', { class: 'desc', text: desc }) : null),
    control ? el('div', { class: 'control' }, control) : null);
}

function select(options, value, onChange, label) {
  const s = el('select', { 'aria-label': label, onchange: () => onChange(s.value) },
    options.map(([v, text]) => el('option', { value: String(v), text, selected: String(v) === String(value) })));
  return s;
}

function toggle(checked, onChange, label) {
  const input = el('input', { type: 'checkbox', role: 'switch', checked, 'aria-label': label });
  const state = el('span', { class: 'state', text: checked ? L.on : L.off });
  input.addEventListener('change', () => { state.textContent = input.checked ? L.on : L.off; onChange(input.checked); });
  return el('label', { class: 'toggle' }, state, input);
}

function slider({ min, max, step = 1, value, format = (v) => String(v), onInput, label }) {
  const input = el('input', { type: 'range', min, max, step, value, 'aria-label': label });
  const out = el('span', { class: 'value', text: format(value) });
  const fill = () => input.style.setProperty('--fill', `${((input.value - min) / (max - min)) * 100}%`);
  fill();
  input.addEventListener('input', () => { fill(); out.textContent = format(Number(input.value)); onInput(Number(input.value)); });
  return el('span', { class: 'slider' }, input, out);
}

const COLORS = ['#1b2a4a', '#203a6b', '#0f3d3e', '#1f3b2c', '#3b2a4f', '#4a1f2b', '#3a2f22', '#2b2b2b', '#5b6b7a', '#d6d3cd'];

function colorPicker(value, onChange, colors = COLORS) {
  const wrap = el('div', { class: 'swatches' });
  const mark = (v) => wrap.querySelectorAll('[data-color]').forEach((b) => b.setAttribute('aria-pressed', String(b.dataset.color === v)));
  for (const c of colors) {
    wrap.append(el('button', {
      class: 'swatch-button', 'data-color': c, 'aria-label': c, 'aria-pressed': String(c === value?.toLowerCase()),
      style: { background: c }, onclick: () => { mark(c); onChange(c); },
    }));
  }
  const custom = el('input', { type: 'color', value: /^#[0-9a-f]{6}$/i.test(value ?? '') ? value : '#000000', 'aria-label': L.customColor });
  custom.addEventListener('input', () => { mark(''); onChange(custom.value); });
  wrap.append(el('label', { class: 'swatch-button custom', title: L.customColor }, custom));
  return wrap;
}

// ---- sending changes --------------------------------------------------------------------------

const pending = new Map();
function patchSpace(section, patch, delay = 120) {
  const space = currentSpace();
  if (!space) return;
  Object.assign(space[section], patch); // shows at once in the preview; host state follows
  if (section === 'background') updatePreview();
  const key = `${space.id}|${section}`;
  const entry = pending.get(key) ?? { patch: {}, timer: 0 };
  Object.assign(entry.patch, patch);
  clearTimeout(entry.timer);
  entry.timer = setTimeout(() => {
    pending.delete(key);
    send('space', { id: space.id, section, patch: entry.patch });
  }, delay);
  pending.set(key, entry);
}

const currentSpace = () => data?.spaces.find((s) => s.id === view.space) ?? null;

// ---- rendering --------------------------------------------------------------------------------

function render() {
  if (!data) return;
  // Typing a name or dragging a slider must not be interrupted by a re-render.
  if (interacting || document.activeElement?.matches?.('#page input[type="text"]')) { renderPending = true; return; }
  renderPending = false;
  if (view.page !== 'displays' && view.page !== 'settings' && !currentSpace()) view.space = data.spaces[0]?.id ?? null;
  renderNav();
  saveView();
  const scroll = page.scrollTop;
  const focusKey = document.activeElement?.dataset?.key;
  page.replaceChildren(el('div', { class: 'page-inner' },
    view.page === 'displays' ? displaysPage() : view.page === 'settings' ? settingsPage() : spacePage()));
  page.scrollTop = scroll;
  if (focusKey) page.querySelector(`[data-key="${focusKey}"]`)?.focus();
  updatePreview();
}

function renderNav() {
  const item = ({ label, current, onclick, lead, badge }) =>
    el('button', { class: 'nav-item', 'aria-current': current ? 'page' : undefined, onclick }, lead, el('span', { class: 'label', text: label }), badge ? el('span', { class: 'badge', text: badge }) : null);

  nav.replaceChildren(...[
    el('div', { class: 'app-title' }, logo(), el('span', { text: 'Prostir+' })),
    el('div', { class: 'nav-group', text: L.spaces }),
    data.spaces.map((s) => item({
      label: s.name,
      current: view.space === s.id && view.page === 'space',
      onclick: () => { view.space = s.id; view.page = 'space'; render(); },
      lead: el('span', { class: 'swatch', style: swatchStyle(s) }),
      badge: s.shownOn.join(' '),
    })),
    item({ label: L.newSpace, lead: el('span', { class: 'glyph fi', text: '' }), onclick: () => send('createSpace', {}) }),
    el('div', { class: 'nav-spacer' }),
    item({ label: L.displays, current: view.page === 'displays', lead: el('span', { class: 'glyph fi', text: '' }), onclick: () => { view.page = 'displays'; render(); } }),
    item({ label: L.settings, current: view.page === 'settings', lead: el('span', { class: 'glyph fi', text: '' }), onclick: () => { view.page = 'settings'; render(); } }),
  ].flat());
}

function logo() {
  return el('img', { class: 'logo', src: 'img/icon.png', alt: '', draggable: false });
}

function swatchStyle(space) {
  const bg = space.background;
  if (bg.type === 'image' && space.media[0]) return { backgroundImage: `url("${space.media[0]}")` };
  if (bg.type === 'slideshow' && space.media[0]) return { backgroundImage: `url("${space.media[0]}")` };
  if (bg.type === 'scene') return sceneFace(sceneByKey(bg.scene));
  return { background: backgroundCss(bg) };
}

// ---- space page -------------------------------------------------------------------------------

function spacePage() {
  const space = currentSpace();
  if (!space) return [];
  const index = data.spaces.indexOf(space);

  const name = el('input', {
    type: 'text', class: 'name-input', value: space.name, maxLength: 60, 'aria-label': L.namePlaceholder, 'data-key': 'name',
    placeholder: L.namePlaceholder,
    onchange: () => send('spaceName', { id: space.id, name: name.value }),
    onkeydown: (e) => { if (e.key === 'Enter') name.blur(); if (e.key === 'Escape') { name.value = space.name; name.blur(); } },
  });

  const hero = el('div', { class: 'hero' },
    el('div', { class: 'preview', 'aria-hidden': 'true' },
      el('div', { id: 'background' }),
      el('div', { class: 'mock-icons' }, el('i'), el('i'), el('i')),
      el('div', { class: 'mock-zone' })),
    el('div', { class: 'hero-side' },
      el('div', { class: 'hero-meta', text: `${L.shownOn(space.shownOn)} · ${L.zonesBars(space.zones, space.bars)}` }),
      el('div', { class: 'hero-actions' },
        data.displays.length > 0 ? select(
          [['', L.showOn + '…'], ...data.displays.map((d) => [d.id, `${L.display(d.number)}${d.primary ? ` (${L.primary})` : ''}`])],
          '', (v) => { if (v) send('assign', { id: space.id, display: v }); }, L.showOn) : null,
        el('button', { class: 'button', onclick: () => send('openFolder', { target: space.id }) }, el('span', { class: 'fi', text: ' ' }), L.openFolder),
        el('button', { class: 'button icon-only', title: L.moveUp, 'aria-label': L.moveUp, disabled: index === 0, onclick: () => send('moveSpace', { id: space.id, delta: -1 }) }, el('span', { class: 'fi', text: '' })),
        el('button', { class: 'button icon-only', title: L.moveDown, 'aria-label': L.moveDown, disabled: index === data.spaces.length - 1, onclick: () => send('moveSpace', { id: space.id, delta: 1 }) }, el('span', { class: 'fi', text: '' })),
        el('button', {
          class: 'button danger', disabled: data.spaces.length < 2,
          onclick: () => { if (confirm(L.archiveConfirm(space.name))) send('archiveSpace', { id: space.id }); },
        }, L.archive))));

  const tabs = [['background', L.background], ['icons', L.icons], ['layout', L.layout]];
  const pivot = el('div', { class: 'pivot', role: 'tablist' }, tabs.map(([key, label]) =>
    el('button', { role: 'tab', 'aria-selected': String(view.tab === key), onclick: () => { view.tab = key; render(); }, text: label })));

  // Whole-desktop moves between the Windows desktop and this space (moves, not copies; the host asks first).
  const files = card({
    icon: 0xE8DE, title: L.winFiles,
    desc: L.winFilesDesc(data.settings.windowsDesktopItems, space.items),
    control: el('div', { class: 'button-row' },
      el('button', { class: 'button', disabled: !data.settings.windowsDesktopItems, onclick: () => send('windowsDesktop', { id: space.id, direction: 'in' }) }, L.winIn),
      el('button', { class: 'button', disabled: !space.items, onclick: () => send('windowsDesktop', { id: space.id, direction: 'out' }) }, L.winOut)),
  });

  const body = view.tab === 'icons' ? iconsTab(space) : view.tab === 'layout' ? layoutTab(space) : backgroundTab(space);
  return [el('h1', { class: 'title-edit' }, name), hero, el('div', { class: 'cards files-card' }, files), pivot, el('div', { class: 'cards' }, body)];
}

function updatePreview() {
  const space = currentSpace();
  const target = page.querySelector('.preview #background');
  if (space && target) applyBackground(target, space.background, space.media, space.scene);
}

const KINDS = [['color', 0xE790], ['image', 0xE91B], ['video', 0xE714], ['scene', 0xF158]];
const kindOf = (type) => (type === 'solid' || type === 'gradient' ? 'color' : type === 'slideshow' ? 'image' : ['image', 'video', 'scene'].includes(type) ? type : 'color');

function backgroundTab(space) {
  const bg = space.background;
  const set = (patch, delay) => patchSpace('background', patch, delay);
  const rerender = (patch) => { set(patch, 0); render(); };
  const kind = kindOf(bg.type);
  const type = bg.type;

  const cards = [
    el('div', { class: 'card column' },
      el('div', { class: 'text' }, el('span', { class: 'title', text: L.bgType }), el('span', { class: 'desc', text: L.bgTypeDesc })),
      el('div', { class: 'choices kinds' }, KINDS.map(([k, code]) => el('button', {
        class: 'choice', 'aria-pressed': String(k === kind),
        // The host remembers this kind's settings and brings the other kind back as it was left.
        onclick: () => { if (k !== kind) send('bgGroup', { id: space.id, group: k }); },
      }, el('span', { class: 'glyph fi', text: String.fromCodePoint(code) }), el('span', { text: L.kinds[k] }))))),
  ];
  const recent = kind === 'scene' ? null : recentCard(space, kind); // scenes: the library below shows them all
  if (recent) cards.push(recent);

  if (kind === 'color') {
    cards.push(card({ icon: 0xE771, title: L.fill2, control: segmented([['solid', L.solid], ['gradient', L.gradient]], type, (v) => rerender({ type: v })) }));
    if (type === 'solid') {
      cards.push(el('div', { class: 'card column' }, el('span', { class: 'title', text: L.color }), colorPicker(bg.color, (c) => set({ color: c }))));
    } else {
      const stops = bg.stops?.length >= 2 ? bg.stops : [{ color: bg.color, position: 0 }, { color: '#0d1428', position: 1 }];
      const setStop = (i, color) => { const next = stops.map((s) => ({ ...s })); next[i].color = color; set({ stops: next, color: next[0].color }); };
      cards.push(
        card({ title: L.gradientKind, cls: 'sub', control: select([['linear', L.linear], ['radial', L.radial]], bg.gradientType, (v) => rerender({ gradientType: v }), L.gradientKind) }),
        bg.gradientType === 'radial'
          ? card({ title: L.position, cls: 'sub', control: el('span', { class: 'slider' },
              slider({ min: 0, max: 100, value: bg.centerX ?? 50, format: (v) => `${v}%`, onInput: (v) => set({ centerX: v }), label: L.horizontal }),
              slider({ min: 0, max: 100, value: bg.centerY ?? 50, format: (v) => `${v}%`, onInput: (v) => set({ centerY: v }), label: L.vertical })) })
          : card({ title: L.angle, cls: 'sub', control: slider({ min: 0, max: 360, step: 5, value: bg.angle ?? 135, format: (v) => `${v}°`, onInput: (v) => set({ angle: v }), label: L.angle }) }),
        el('div', { class: 'card column' }, el('span', { class: 'title', text: L.from }), colorPicker(stops[0].color, (c) => setStop(0, c))),
        el('div', { class: 'card column' }, el('span', { class: 'title', text: L.to }), colorPicker(stops[stops.length - 1].color, (c) => setStop(stops.length - 1, c))),
      );
    }
  } else if (kind === 'scene') {
    cards.push(sceneLibrary(space));
    const settings = sceneSettings(space);
    if (settings) cards.push(...settings);
    cards.push(
      card({ icon: 0xE8B0, title: L.interactive, desc: L.interactiveDesc, control: toggle(bg.interactive === true, (v) => set({ interactive: v }, 0), L.interactive) }),
      card({ icon: 0xEC4A, title: L.speed, control: select([[0.25, '0.25×'], [0.5, '0.5×'], [0.75, '0.75×'], [1, '1×'], [1.5, '1.5×'], [2, '2×']], bg.speed ?? 1, (v) => set({ speed: Number(v) }, 0), L.speed) }),
      card({ icon: 0xE7F4, title: L.quality, desc: L.qualityDesc, control: select([[0.5, L.qLow], [0.75, L.qMedium], [1, L.qHigh]], [0.5, 0.75, 1].includes(bg.renderScale) ? bg.renderScale : 0.75, (v) => set({ renderScale: Number(v) }, 0), L.quality) }),
      card({ icon: 0xE706, title: L.brightness, control: slider({ min: 20, max: 160, step: 5, value: Math.round((bg.brightness ?? 1) * 100), format: (v) => `${v}%`, onInput: (v) => set({ brightness: v / 100 }), label: L.brightness }) }),
      card({ icon: 0xE9CA, title: L.blur, control: slider({ min: 0, max: 40, value: bg.blur ?? 0, format: (v) => `${v} px`, onInput: (v) => set({ blur: v }), label: L.blur }) }),
    );
  } else {
    cards.push(mediaCard(space, kind));
    if (type === 'slideshow') {
      const intervals = [5, 10, 30, 60, 300, 600, 1800, 3600];
      if (!intervals.includes(bg.intervalSeconds)) intervals.push(bg.intervalSeconds);
      cards.push(
        card({ icon: 0xE916, title: L.interval, control: select(intervals.sort((a, b) => a - b).map((n) => [n, L.seconds(n)]), bg.intervalSeconds, (v) => set({ intervalSeconds: Number(v) }, 0), L.interval) }),
        card({ icon: 0xE8B1, title: L.shuffle, control: toggle(!!bg.shuffle, (v) => set({ shuffle: v }, 0), L.shuffle) }),
        card({ icon: 0xE7B3, title: L.crossfade, control: slider({ min: 0, max: 3000, step: 100, value: bg.crossfadeMs ?? 800, format: (v) => `${(v / 1000).toFixed(1)} с`, onInput: (v) => set({ crossfadeMs: v }), label: L.crossfade }) }),
      );
    }
    if (kind === 'video') {
      cards.push(
        card({ icon: 0xE767, title: L.sound, control: toggle(bg.muted === false, (v) => rerender({ muted: !v }), L.sound) }),
        bg.muted === false ? card({ title: L.volume, cls: 'sub', control: slider({ min: 0, max: 100, value: Math.round((bg.volume ?? 0.5) * 100), format: (v) => `${v}%`, onInput: (v) => set({ volume: v / 100 }), label: L.volume }) }) : null,
        card({ icon: 0xEC4A, title: L.speed, control: select([[0.5, '0.5×'], [0.75, '0.75×'], [1, '1×'], [1.25, '1.25×'], [1.5, '1.5×'], [2, '2×']], bg.speed ?? 1, (v) => set({ speed: Number(v) }, 0), L.speed) }),
      );
    }
    if (kind === 'video' || type === 'slideshow') {
      cards.push(card({ icon: 0xE83F, title: L.pauseOnBattery, desc: L.pauseOnBatteryDesc, control: toggle(!!bg.pauseOnBattery, (v) => set({ pauseOnBattery: v }, 0), L.pauseOnBattery) }));
    }
    cards.push(
      card({ icon: 0xE740, title: L.fit, control: select([['fill', L.fill], ['fit', L.fitWhole], ['stretch', L.stretch], ['center', L.center], ...(kind === 'video' ? [] : [['tile', L.tile]])], bg.fit ?? 'fill', (v) => set({ fit: v }, 0), L.fit) }),
      card({ title: L.position, cls: 'sub', control: el('span', { class: 'slider' },
        slider({ min: 0, max: 100, value: bg.alignX ?? 50, format: (v) => `${v}%`, onInput: (v) => set({ alignX: v }), label: L.horizontal }),
        slider({ min: 0, max: 100, value: bg.alignY ?? 50, format: (v) => `${v}%`, onInput: (v) => set({ alignY: v }), label: L.vertical })) }),
      card({ icon: 0xE706, title: L.brightness, control: slider({ min: 20, max: 160, step: 5, value: Math.round((bg.brightness ?? 1) * 100), format: (v) => `${v}%`, onInput: (v) => set({ brightness: v / 100 }), label: L.brightness }) }),
      card({ icon: 0xE9CA, title: L.blur, control: slider({ min: 0, max: 40, value: bg.blur ?? 0, format: (v) => `${v} px`, onInput: (v) => set({ blur: v }), label: L.blur }) }),
    );
  }

  cards.push(card({ icon: 0xE793, title: L.dim, desc: L.dimDesc, control: slider({ min: 0, max: 80, step: 5, value: Math.round((bg.dim ?? 0) * 100), format: (v) => `${v}%`, onInput: (v) => set({ dim: v / 100 }), label: L.dim }) }));
  if (data.safe) cards.push(el('p', { class: 'note', text: L.safe }));
  return cards;
}

function segmented(options, value, onChange) {
  return el('div', { class: 'segmented', role: 'radiogroup' }, options.map(([v, label]) =>
    el('button', { role: 'radio', 'aria-checked': String(v === value), onclick: () => { if (v !== value) onChange(v); } }, label)));
}

/** The last few backgrounds of this kind (from any space), one click to use again. */
function recentCard(space, kind) {
  const list = data.recents?.[kind] ?? [];
  if (!list.length) return null;
  const current = JSON.stringify(sameKey(space.background));
  const tiles = list.map((r, index) => {
    const b = r.background;
    const isCurrent = JSON.stringify(sameKey(b)) === current;
    const face = el('span', { class: 'recent-face' });
    if (kind === 'color') face.style.background = backgroundCss(b);
    else if (r.thumb) face.style.backgroundImage = `url("${r.thumb}")`;
    else if (kind === 'scene' && sceneByKey(b.scene)) Object.assign(face.style, sceneFace(sceneByKey(b.scene)));
    else face.append(el('span', { class: 'fi', text: String.fromCodePoint(kind === 'video' ? 0xE714 : kind === 'scene' ? 0xF158 : 0xE91B) }));
    if (b.type === 'slideshow') face.append(el('span', { class: 'recent-badge fi', text: String.fromCodePoint(0xE786) }));
    const name = kind === 'color' ? '' : kind === 'scene' && sceneByKey(b.scene) ? sceneLabel(sceneByKey(b.scene)) : r.name;
    return el('div', { class: 'recent-wrap' },
      el('button', {
        class: `recent${isCurrent ? ' current' : ''}${r.missing ? ' missing' : ''}`, disabled: r.missing,
        title: r.missing ? `${name} — ${L.missing}` : name || '', 'aria-label': name || L.recentItem(index + 1),
        onclick: () => { if (!isCurrent) send('applyRecent', { id: space.id, group: kind, index }); },
      }, face, name ? el('span', { class: 'recent-name', text: name }) : null),
      el('button', { class: 'recent-remove fi', title: L.removeRecent, 'aria-label': `${L.removeRecent}: ${name || L.recentItem(index + 1)}`,
        text: String.fromCodePoint(0xE711), onclick: () => send('removeRecent', { group: kind, index }) }));
  });
  return el('div', { class: 'card column' },
    el('div', { class: 'text' }, el('span', { class: 'title', text: L.recent }), el('span', { class: 'desc', text: L.recentDesc })),
    el('div', { class: `recents ${kind}` }, tiles));
}

// What makes two backgrounds "the same" for marking the current one among the recents.
function sameKey(b) {
  return { type: b.type, color: b.type === 'solid' ? b.color : undefined, stops: b.type === 'gradient' ? b.stops : undefined,
    gradientType: b.type === 'gradient' ? b.gradientType : undefined, angle: b.type === 'gradient' ? b.angle : undefined,
    assets: ['image', 'slideshow', 'video'].includes(b.type) ? b.assets : undefined, scene: b.type === 'scene' ? b.scene : undefined };
}

// Earlier names of built-in scenes (saved backgrounds and recents may still use them).
const SCENE_ALIASES = { 'builtin:blobs': 'builtin:droplets', 'builtin:grid': 'builtin:neon-grid' };
const sceneByKey = (key) => (data.scenes ?? []).find((s) => s.key === (SCENE_ALIASES[key] ?? key)) ?? null;
const localized = (v) => (v && typeof v === 'object' ? v[data.settings.language] ?? v.en ?? Object.values(v)[0] : v) ?? '';
const sceneLabel = (scene) => String(localized(scene.name) || scene.key);
const sceneFace = (scene) => scene?.preview ? { backgroundImage: `url("${scene.preview}")`, backgroundSize: 'cover', backgroundPosition: 'center' }
  : { background: scene?.thumb || 'linear-gradient(135deg, #312e81, #0f172a)' };

/** Built-in scenes, the ones added by the user and bare shader files, plus tiles to add one and open the folder. */
function sceneLibrary(space) {
  const chosen = space.background.type === 'scene' ? (SCENE_ALIASES[space.background.scene] ?? String(space.background.scene)) : '';
  const pick = (scene) => { if (scene !== chosen) patchSpace('background', { type: 'scene', scene }, 0); };
  const tiles = (data.scenes ?? []).map((s) => {
    const title = [localized(s.description), s.heavy ? L.sceneHeavyDesc : '', s.author ? L.sceneBy(localized(s.author)) : '', s.error ? `${L.sceneBroken}: ${s.error}` : ''].filter(Boolean).join('\n');
    const tile = el('div', { class: `scene-tile-wrap${s.error ? ' broken' : ''}` },
      el('button', { class: 'scene-tile', 'aria-pressed': String(chosen === s.key), title, onclick: () => pick(s.key) },
        el('span', { class: 'scene-face', style: sceneFace(s) }, s.error ? el('span', { class: 'scene-warn fi', text: String.fromCodePoint(0xE7BA) }) : null,
          s.heavy && !s.error ? el('span', { class: 'scene-heavy', text: L.sceneHeavy }) : null),
        el('span', { class: 'scene-name', text: sceneLabel(s) })));
    if (!s.builtin) {
      tile.append(el('button', { class: 'scene-remove fi', title: L.removeScene, 'aria-label': `${L.removeScene}: ${sceneLabel(s)}`,
        text: String.fromCodePoint(0xE711), onclick: () => send('removeScene', { key: s.key }) }));
    }
    return tile;
  });
  for (const [id, a] of Object.entries(data.assets)) {
    if (a.kind !== 'scene') continue;
    tiles.push(el('div', { class: 'scene-tile-wrap' }, el('button', {
      class: `scene-tile${a.missing ? ' missing' : ''}`, 'aria-pressed': String(chosen === `asset:${id}`), disabled: a.missing,
      title: a.missing ? `${a.path} — ${L.missing}` : a.path, onclick: () => pick(`asset:${id}`),
    }, el('span', { class: 'scene-face file' }, el('span', { class: 'fi', text: String.fromCodePoint(0xE943) })), el('span', { class: 'scene-name', text: a.name.replace(/\.[^.]+$/, '') }))));
  }
  tiles.push(el('div', { class: 'scene-tile-wrap' }, el('button', { class: 'scene-tile add', onclick: () => send('pickMedia', { id: space.id, kind: 'scene' }) },
    el('span', { class: 'scene-face file' }, el('span', { class: 'fi', text: String.fromCodePoint(0xE710) })), el('span', { class: 'scene-name', text: L.addScene }))));
  tiles.push(el('div', { class: 'scene-tile-wrap' }, el('button', { class: 'scene-tile add', title: data.sceneFolder, onclick: () => send('openSceneFolder') },
    el('span', { class: 'scene-face file' }, el('span', { class: 'fi', text: String.fromCodePoint(0xE838) })), el('span', { class: 'scene-name', text: L.sceneFolder }))));
  return el('div', { class: 'card column' },
    el('div', { class: 'text' }, el('span', { class: 'title', text: L.scenes }), el('span', { class: 'desc', text: L.scenesDesc })),
    el('div', { class: 'scene-grid' }, tiles));
}

/** The chosen scene's own settings (from its scene.json), kept per scene in this space. */
function sceneSettings(space) {
  const bg = space.background;
  const scene = sceneByKey(bg.scene);
  const params = scene?.params ?? [];
  if (!params.length) return null;
  const values = () => bg.sceneParams?.[scene.key] ?? {};
  const setValue = (id, v, delay) => {
    const all = { ...(bg.sceneParams ?? {}) };
    all[scene.key] = { ...(all[scene.key] ?? {}), [id]: v };
    patchSpace('background', { sceneParams: all }, delay);
  };
  const reset = () => {
    const all = { ...(bg.sceneParams ?? {}) };
    delete all[scene.key];
    patchSpace('background', { sceneParams: all }, 0);
    render();
  };
  const head = el('div', { class: 'card' }, glyph(0xE713),
    el('div', { class: 'text' }, el('span', { class: 'title', text: L.sceneSettings }), el('span', { class: 'desc', text: L.sceneSettingsDesc(sceneLabel(scene)) })),
    el('div', { class: 'control' }, el('button', { class: 'button', onclick: reset, disabled: !Object.keys(values()).length }, L.resetScene)));
  const rows = params.map((p) => {
    const label = String(localized(p.label) || p.id);
    const v = settingValue(p, values());
    let control;
    if (p.type === 'bool') control = toggle(v, (x) => setValue(p.id, x, 0), label);
    else if (p.type === 'color') {
      const input = el('input', { type: 'color', class: 'color-input', value: v, 'aria-label': label });
      input.addEventListener('input', () => setValue(p.id, input.value, 120));
      control = input;
    } else if (p.type === 'choice') {
      control = select((p.options ?? []).map((o) => [o.value, String(localized(o.label) || o.value)]), v, (x) => {
        const option = (p.options ?? []).find((o) => String(o.value) === x);
        setValue(p.id, option ? option.value : x, 0);
      }, label);
    } else {
      const min = Number(p.min ?? 0), max = Number(p.max ?? (p.type === 'int' ? 10 : 1));
      const step = p.type === 'int' ? Math.max(1, Math.round(Number(p.step ?? 1))) : Number(p.step ?? (max - min) / 100);
      const digits = p.type === 'int' ? 0 : Math.min(3, Math.max(0, -Math.floor(Math.log10(step || 0.01))));
      control = slider({ min, max, step, value: v, format: (x) => Number(x).toFixed(digits), onInput: (x) => setValue(p.id, x, 60), label });
    }
    return card({ title: label, desc: localized(p.description) || undefined, control, cls: 'sub' });
  });
  return [head, ...rows];
}

function mediaCard(space, kind) {
  const bg = space.background;
  const chips = bg.assets.map((id) => data.assets[id]).filter(Boolean).map((a) =>
    el('span', { class: `media-chip${a.missing ? ' missing' : ''}`, title: a.path },
      el('span', { class: 'fi', text: a.kind === 'folder' ? '' : a.kind === 'video' ? '' : '' }),
      el('span', { text: a.missing ? `${a.name} — ${L.missing}` : a.name })));
  const pick = (k, label, accent) => el('button', { class: `button${accent ? ' accent' : ''}`, onclick: () => send('pickMedia', { id: space.id, kind: k }) }, label);
  const buttons = kind === 'video'
    ? [pick('video', L.browse, true)]
    : [pick('images', L.choosePictures, true)];
  const title = kind === 'video' ? L.videoFile : bg.type === 'slideshow' ? L.slideshowOf(bg.assets.length) : L.picture;
  return el('div', { class: 'card' },
    glyph(kind === 'video' ? 0xE714 : bg.type === 'slideshow' ? 0xE786 : 0xE91B),
    el('div', { class: 'text' },
      el('span', { class: 'title', text: title }),
      chips.length ? el('div', { class: 'media-list' }, chips) : el('span', { class: 'desc', text: kind === 'video' ? L.nothingChosen : L.picturesHint })),
    el('div', { class: 'control' }, buttons));
}

function iconsTab(space) {
  const a = space.appearance, i = space.icons;
  const setA = (patch, delay) => patchSpace('appearance', patch, delay);
  const setI = (patch, delay) => patchSpace('icons', patch, delay);
  return [
    card({ icon: 0xE8A9, title: L.iconSize, control: slider({ min: 24, max: 128, step: 4, value: i.size, format: (v) => `${v} px`, onInput: (v) => setI({ size: v }, 200), label: L.iconSize }) }),
    card({ icon: 0xE8D2, title: L.labels, control: select([['always', L.always], ['hover', L.hover], ['never', L.never]], a.labels, (v) => setA({ labels: v }, 0), L.labels) }),
    card({ icon: 0xE8E9, title: L.fontSize, cls: 'sub', control: slider({ min: 9, max: 20, value: a.fontSize, format: (v) => `${v} pt`, onInput: (v) => setA({ fontSize: v }, 200), label: L.fontSize }) }),
    card({ title: L.lines, cls: 'sub', control: select([[1, '1'], [2, '2'], [3, '3']], a.lines, (v) => setA({ lines: Number(v) }, 0), L.lines) }),
    el('div', { class: 'card column' }, el('span', { class: 'title', text: L.textColor }),
      colorPicker(a.textColor, (c) => setA({ textColor: c }), ['#ffffff', '#f1f5f9', '#e5e7eb', '#fde68a', '#bfdbfe', '#1f2937', '#000000'])),
    card({ icon: 0xE7F7, title: L.shadow, desc: L.shadowDesc, control: toggle(a.textShadow, (v) => setA({ textShadow: v }, 0), L.shadow) }),
    el('div', { class: 'card column' }, el('span', { class: 'title', text: L.accent }),
      colorPicker(a.accent, (c) => setA({ accent: c }), ['#60a5fa', '#38bdf8', '#34d399', '#a3e635', '#fbbf24', '#fb923c', '#f87171', '#f472b6', '#c084fc', '#e5e7eb'])),
  ];
}

function layoutTab(space) {
  const i = space.icons;
  const setI = (patch, delay = 0) => patchSpace('icons', patch, delay);
  const modes = [['free', L.free, L.freeDesc, 0xE7C9], ['grid', L.grid, L.gridDesc, 0xE80A], ['auto', L.auto, L.autoDesc, 0xE8FD]];
  return [
    el('div', { class: 'card column' },
      el('div', { class: 'text' }, el('span', { class: 'title', text: L.mode }), el('span', { class: 'desc', text: modes.find((m) => m[0] === i.mode)?.[2] ?? '' })),
      el('div', { class: 'choices' }, modes.map(([m, label, , code]) => el('button', {
        class: 'choice', 'aria-pressed': String(m === i.mode), onclick: () => { setI({ mode: m }); render(); },
      }, el('span', { class: 'glyph fi', text: String.fromCodePoint(code) }), el('span', { text: label }))))),
    card({ icon: 0xE9A6, title: L.spacing, control: slider({ min: 0, max: 40, step: 2, value: i.spacing, format: (v) => `${v} px`, onInput: (v) => setI({ spacing: v }, 200), label: L.spacing }) }),
    card({ icon: 0xE8CB, title: L.sort, control: select([['name', L.byName], ['size', L.bySize], ['type', L.byType], ['modified', L.byModified]], i.sort, (v) => setI({ sort: v }), L.sort) }),
    card({ title: L.descending, cls: 'sub', control: toggle(i.descending, (v) => setI({ descending: v }), L.descending) }),
    card({ title: L.foldersFirst, cls: 'sub', control: toggle(i.foldersFirst, (v) => setI({ foldersFirst: v }), L.foldersFirst) }),
    card({ icon: 0xE7B3, title: L.showIcons, control: toggle(i.show, (v) => setI({ show: v }), L.showIcons) }),
    card({ icon: 0xF0E2, title: L.showZones, control: toggle(i.showContainers, (v) => setI({ showContainers: v }), L.showZones) }),
  ];
}

// ---- displays ---------------------------------------------------------------------------------

function displaysPage() {
  return [
    el('h1', { text: L.displays }),
    el('p', { class: 'note', style: { marginBottom: '16px', fontSize: '14px' }, text: L.displaysDesc }),
    el('div', { class: 'displays' }, data.displays.map((d) => {
      const space = data.spaces.find((s) => s.id === d.spaceId);
      return el('div', { class: 'display-card' },
        el('div', { class: 'screen', style: space ? swatchStyle(space) : {}, text: String(d.number) }),
        el('div', {}, el('span', { class: 'title', text: `${L.display(d.number)}${d.primary ? ` (${L.primary})` : ''}` }),
          el('span', { class: 'desc', style: { display: 'block', color: 'var(--text-secondary)', fontSize: '12px' }, text: `${d.width} × ${d.height}` })),
        select(data.spaces.map((s) => [s.id, s.name]), d.spaceId, (v) => send('assign', { id: v, display: d.id }), L.display(d.number)));
    })),
  ];
}

// ---- app settings -----------------------------------------------------------------------------

function settingsPage() {
  const s = data.settings;
  const setting = (key, value) => send('setting', { key, value });
  const archived = data.archived.map((a) => card({ icon: 0xE81C, title: a.name, cls: 'compact', control: el('button', { class: 'button', onclick: () => send('restoreSpace', { id: a.id }), text: L.restore }) }));
  return [
    el('h1', { text: L.settings }),
    el('div', { class: 'cards' },
      card({ icon: 0xE7E8, title: L.startup, desc: L.startupDesc, control: toggle(s.startWithWindows, (v) => setting('startWithWindows', v), L.startup) }),
      ...(s.gpuChoice ? [card({ icon: 0xE7F4, title: L.gpu, desc: L.gpuDesc + (s.gpuInUse ? ` · ${L.gpuNow}: ${s.gpuInUse}` : ''), control: select([['integrated', L.gpuIntegrated], ['auto', L.gpuAuto]], s.gpu, (v) => setting('gpu', v), L.gpu) })] : []),
      card({ icon: 0xEBA6, title: L.saver, desc: L.saverDesc + (s.saverActive ? ' · ' + L.saverOn : ''), control: select([['battery', L.saverBattery], ['always', L.saverAlways], ['off', L.saverOff]], s.saver, (v) => setting('saver', v), L.saver) }),
      card({ icon: 0xEC4A, title: L.pauseWhenUnfocused, desc: L.pauseWhenUnfocusedDesc, control: toggle(s.pauseWhenUnfocused, (v) => setting('pauseWhenUnfocused', v), L.pauseWhenUnfocused) }),
      card({ icon: 0xE769, title: L.pauseOnCover, desc: L.pauseOnCoverDesc, control: toggle(s.pauseOnCover, (v) => setting('pauseOnCover', v), L.pauseOnCover) }),
      card({ icon: 0xE7C4, title: L.winTab, desc: s.winTabOverview && !s.winTabActive ? L.winTabFailed : L.winTabDesc, control: toggle(s.winTabOverview, (v) => setting('winTabOverview', v), L.winTab) }),
      card({ icon: 0xE774, title: L.language, control: select([['uk', 'Українська'], ['en', 'English']], s.language, (v) => setting('language', v), L.language) })),
    el('h2', { text: L.storage }),
    el('div', { class: 'cards' },
      el('div', { class: 'card' }, glyph(0xEDA2),
        el('div', { class: 'text' }, el('span', { class: 'title', text: L.desktopsFolder }), el('span', { class: 'desc', text: L.desktopsFolderDesc }),
          el('span', { class: 'desc path', text: s.desktopsFolder })),
        el('div', { class: 'control' },
          el('button', { class: 'button', onclick: () => send('openFolder', { target: 'desktops' }), text: L.open }),
          s.isDefaultDesktops ? null : el('button', { class: 'button', onclick: () => send('resetDesktopsFolder'), text: L.useDefault }),
          el('button', { class: 'button accent', onclick: () => send('chooseDesktopsFolder'), text: L.change }))),
      el('div', { class: 'card' }, glyph(0xE8B7),
        el('div', { class: 'text' }, el('span', { class: 'title', text: L.dataFolder }), el('span', { class: 'desc path', text: s.dataFolder })),
        el('div', { class: 'control' }, el('button', { class: 'button', onclick: () => send('openFolder', { target: 'data' }), text: L.open })))),
    archived.length ? [el('h2', { text: L.archived }), el('p', { class: 'note', style: { margin: '-4px 2px 8px' }, text: L.archivedDesc }), el('div', { class: 'cards' }, archived)] : null,
    el('h2', { text: L.updates }),
    el('div', { class: 'cards' },
      card({ icon: 0xE895, title: L.autoUpdates, desc: L.autoUpdatesDesc, control: toggle(s.checkUpdates, (v) => setting('checkUpdates', v), L.autoUpdates) }),
      updateCard()),
    el('h2', { text: L.about }),
    el('div', { class: 'cards' }, card({ icon: 0xE946, title: L.version(data.version), cls: 'compact' })),
  ];
}

function updateCard() {
  const u = data.update ?? {};
  const button = (text, type, accent = false) => el('button', { class: accent ? 'button accent' : 'button', onclick: () => send(type), text });
  const mb = u.size ? (u.size / 1048576).toFixed(1) : '?';
  const failed = { network: L.upFailedNetwork, timeout: L.upFailedTimeout, checksum: L.upFailedChecksum }[u.message] ?? L.upFailed;
  const [title, controls] = {
    checking: [L.upChecking, []],
    current: [L.upCurrent(u.current), [button(L.upCheck, 'checkUpdate')]],
    none: [L.upNone, [button(L.upCheck, 'checkUpdate')]],
    available: [L.upAvailable(u.latest), [button(L.upNotes, 'openReleases'), button(L.upDownload(mb), 'downloadUpdate', true)]],
    downloading: [L.upDownloading(u.progress ?? 0), [button(L.upCancel, 'cancelUpdate')]],
    ready: [L.upReady(u.latest), [button(L.upNotes, 'openReleases'), button(L.upInstall, 'installUpdate', true)]],
    failed: [failed, [button(L.upCheck, 'checkUpdate')]],
  }[u.state] ?? [L.version(u.current ?? data.version), [button(L.upCheck, 'checkUpdate')]];
  const desc = u.checkedAt && u.state !== 'checking' ? L.upChecked(u.checkedAt) : '';
  return card({ icon: u.state === 'available' || u.state === 'ready' ? 0xE896 : 0xE72C, title, desc, control: el('div', { class: 'row-buttons' }, controls) });
}

// ---- toast ------------------------------------------------------------------------------------

let toastTimer = 0;
function toast(message, error = false) {
  const box = document.getElementById('toast');
  box.textContent = message;
  box.classList.toggle('error', error);
  box.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { box.hidden = true; }, error ? 8000 : 3500);
}

// ---- host messages ----------------------------------------------------------------------------

on('state', (message) => {
  data = message;
  L = STRINGS[data.settings.language] ?? STRINGS.uk;
  document.documentElement.lang = data.settings.language;
  // Keep changes that are still waiting to be sent, so the page never jumps back.
  for (const [key, entry] of pending) {
    const [id, section] = key.split('|');
    const space = data.spaces.find((s) => s.id === id);
    if (space) Object.assign(space[section], entry.patch);
  }
  render();
});

on('select', ({ space, page: target }) => {
  if (space) { view.space = space; view.page = 'space'; }
  if (target === 'spaces' || target === 'space') view.page = 'space';
  else if (target === 'background' || target === 'icons' || target === 'layout') { view.page = 'space'; view.tab = target; }
  else if (target === 'displays' || target === 'settings') view.page = target;
  if (!view.page || view.page === 'background') view.page = 'space';
  render();
});

on('toast', ({ message, error }) => toast(message, error));
on('busy', ({ busy }) => { document.getElementById('busy').hidden = !busy; });
on('moved', () => toast(L.moved));

// Re-rendering while a slider or text field is in use would drop the gesture: wait for it.
addEventListener('pointerdown', () => { interacting = true; }, true);
addEventListener('pointerup', () => { interacting = false; if (renderPending) render(); }, true);
addEventListener('focusout', () => setTimeout(() => { if (renderPending) render(); }), true);
addEventListener('pointercancel', () => { interacting = false; if (renderPending) render(); }, true);

view.page = 'space';
send('ready');

# Feature status — Prostir+ 1.0

The app was called "Spaces" (Spaces by BakAI) until the rename to Prostir+; older entries below keep the old name.

Source: PROJECT_SPECIFICATION.md. The 0.8.2 status is kept in legacy/docs/FEATURE_STATUS.md. Released as 1.0.0 at the owner's decision; items marked "not tested" below are still open.

Verification method: isolated instance (`--windowed --data <scratch copy>`), driven through the WebView2 DevTools Protocol (Input/Runtime/Page domains) and native window messages; no PC input automation. The real desktop and the live profile were not used.

| ID | Status | Evidence / remaining gates |
|---|---|---|
| R01 | TESTED (local) | `dotnet build` and `Build.cmd` (publish to dist/app): 0 warnings (TreatWarningsAsErrors), 0 errors. Clean machine / CI NOT RUN. |
| R02 | IMPLEMENTED | WS_CHILD attach to the SHELLDLL_DefView host, 2 s watchdog reattach, pause/exit, Alt+F4 ignored on the desktop. Unclean exit → next start offers safe mode (marker file); `--safe` shows colours only. Real desktop (release build, 2 displays, test copy of the live state): both windows WS_CHILD of Progman at the work areas, migrated colours shown, video background playing, forced kill leaves the normal Windows desktop. Explorer restart and Win+D NOT RUN. |
| R03 | PARTLY TESTED | Native OLE drop target forwarding to the Shell's own IDropTarget (folder background, folder items) with drag images. Through the dev drop hook: move/copy onto background, into a zone, onto a folder icon, folders, virtual items from a ZIP — all TESTED. On the real desktop the same native path moved a file to the drop point. Drag-out via SHDoDragDrop implemented; physical mouse drag from/to Explorer NOT RUN. |
| R04 | PARTLY TESTED | Shell item and background menus (24 item entries incl. extensions; separators from extensions deduplicated). F2 rename, Ctrl+Shift+N TESTED; paste/delete implemented, NOT RUN. Undo NOT STARTED. |
| R05 | TESTED (emulated sizes) | 13 layout unit tests pass. Icons, zones and bars are anchored to the nearest edge or centre in CSS px; zones keep their pixel size. Viewport emulation 1000×600 → 1400×800 → 800×500 → back: no drift, same layout on return. Migration 3→4 on a copy of the live state: exact backup, old fields under `legacy`. Physical multi-monitor hotplug / DPI change NOT RUN. |
| R06 | TESTED | Colour, gradient (linear/radial), picture, slideshow (pictures or a folder; interval, shuffle, crossfade), video (loop, mute/volume/speed) with fit, position, blur, brightness, dim. Media served with byte ranges; video loops over the end; pause/resume message TESTED; slideshow cycled. Pause under maximized/full-screen windows and on battery implemented; real full-screen app NOT RUN. Scenes (3D/HTML) not ported — the legacy scene editor is out of scope for 0.9. |
| R07 | TESTED | Create (menu, from selection), move, resize, rename, lock, vertical bars (collapsing zones removed in 1.1.0), delete (files stay). Smart guides to screen edges/centre and other zones/bars (Alt = free, else 8 px grid), unit test + screenshot. Headless zones, per-zone colour/opacity/blur/border/title colour flyout TESTED. Moving files zone→zone, into a collapsed zone, reorder within a zone, bar→zone, zone→desktop TESTED; dropping on a folder moves into it only over its picture. |
| R08 | TESTED | Personalization window in the Windows 11 Settings style: spaces (rename, reorder, show on display, open folder, remove/restore), background, icons and labels, layout, displays, app settings; changes apply live (verified on the desktop page and in state.json). Desktops folder relocation (all-or-nothing, space check, Windows progress) TESTED both ways on one volume; cross-volume NOT RUN. Overview: full display on the real desktop, closes cleanly; previews are saved per space before switching (a race that saved the leaving picture under the new space was fixed); saved previews, switch by keyboard (display swap TESTED), drag reorder TESTED, Escape. |
| R09–R12 | PARTLY TESTED | Scene packages (`scene.json` + GLSL, format 1) with typed settings (float, int, bool, color, choice), 5 built-in packages, user folder `<data>\Scenes` with hot reload, install from .zip / folder / scene.json, remove to the Recycle Bin, template and author/agent guide (`src/scenes/README.md`). Runtime compile errors reported with the line in the scene's own file. All TESTED in an isolated windowed instance (see "Scenes" below). Scene editor NOT STARTED (deferred by the user). |
| R13 | PARTLY | No global Ctrl+Alt hotkeys any more (they clash with work software; removed at the user's request) — the overview is on Win+Tab and in the menus; uk/en strings; keyboard navigation and ARIA roles on the desktop, settings and overview. Hotkeys not editable yet. Win+Tab → Spaces overview through a low-level keyboard hook (plain Win+Tab only; Start menu masked; Spaces' own injected keys pass, so the overview's "App windows" button opens Task View); on by default at the user's request, a Settings toggle gives Win+Tab back. Hook install and toggle off/on TESTED (log); a physical Win+Tab press NOT RUN (no input automation). Start with Windows (HKCU Run) implemented, NOT RUN (it would change the real registry). |
| R14 | PARTLY TESTED | One-file self-contained installer and an uninstaller (see "Installer" below): staged install, `--exit`, quiet uninstall TESTED on scratch folders. Real per-user install (HKCU) NOT RUN; soak and security review NOT STARTED. |
| R15 | NOT STARTED | P2. |

## App icon

Drawn by `tools/make-icon.ps1` into `src/Prostir.ico` (16–256 px, PNG frames, simplified two-layer form at ≤24 px) and `src/ui/img/icon.png`. Used as the exe icon (Explorer, Start, taskbar, Alt+Tab), the tray icon (grey while paused), every window's title-bar/taskbar icon, the page favicons and the Personalize window logo. Exe icon and window icons TESTED (extracted from the exe; WM_GETICON on all windows); file version info set (Prostir+, PphotonN, 1.0.0).

## Windows desktop files ⇄ space

Personalize → space page → "Файли робочого столу Windows": "Забрати сюди" moves every file and folder from the user's Windows desktop folder (DesktopDirectory, follows OneDrive redirection) into the space; "Повернути на стіл Windows" moves the space's files back. Also in the desktop menu → Spaces. Always a move (SHFileOperation FO_MOVE with undo, system progress and conflict dialogs), asked first with item count and size; free space checked across drives; desktop.ini / hidden system files and any folder holding Spaces data are left alone; the Public desktop is not touched. Both directions TESTED on a scratch folder standing in for the Windows desktop (PROSTIR_TEST_WINDOWS_DESKTOP, dev only): files and nested folders moved intact, desktop.ini stayed, counts and buttons updated, the desktop page showed the files. The confirmation dialog and the menu entries NOT clicked (no input automation); the real Windows desktop was not used.

## Dragging on the real desktop, bars, moving between spaces

- Root cause of "nothing can be dragged" on the real desktop: the drag-out check compared the
  root window under the cursor with the desktop window, but on the desktop that root is Progman,
  so every drag was handed to OLE after 30 ms. Now the cursor counts as inside when it is over the
  window or any of its children. Free placement, zones and bars work again.
- Bars: no grip; the bar is moved by dragging its background; icons centred; separators stored
  as "|id" items (bar menu: add / remove all), dragged to reorder, dragged off a bar to remove.
- While icons are dragged, a dock of the other spaces appears at the top; dropping on one moves
  the files to that space's folder (Ctrl copies). Dragging onto another display goes through OLE
  to that display's desktop.
- TESTED with CDP mouse input in the window test mode: icon into a bar at an index, free move,
  separator reorder and removal, bar moved by its background, drop on another space (file moved,
  shown there). The real-desktop drag NOT run (no input automation).

## Zone arrangements, emptied bars, moving to another display

- Zone menu → Впорядкування: Сітка, Полички (rows split by full-width lines; "Додати поличку";
  lines dragged to move, dragged off to remove), Список (one file per row with its full name),
  Вільно за сіткою (any cell, empty cells allowed; cells saved per zone).
- A bar whose last file is taken out (dragged away, moved to another space) is removed; the
  "remove all separators" item is gone.
- Cause of "cannot drag to another space": a drag onto the other display became a Shell (OLE)
  drag that nothing accepted (log: effect=0). Now Spaces sees the other display's desktop under
  the pointer, keeps the drag and moves the files to that space itself, placing them where released.
- TESTED (window test mode, CDP mouse input): drops into shelves (lower shelf), list (between
  rows), free zone (cell under the pointer, cells saved), bar removed after its last file left,
  release over the other display (file moved, shown at the pointer there; crossTarget simulated
  because the host reads the real cursor). Real mouse on the real desktop NOT run.

## Double-click, Delete in the file menu

- Double-click opens files and folders again (and toggles a zone from its header). Pointer
  capture made the browser send dblclick to the desktop root; Spaces now recognises two quick
  releases on the same item, using the Windows double-click time.
- The file menu always has one "Видалити" from Spaces (Recycle Bin, Shift = permanent). The
  shell's "Uninstall" of program shortcuts, which Ukrainian Windows also calls "Видалити", is
  removed. Recycle-Bin deletes no longer ask (like the Windows desktop), so the legacy
  "delete shortcut / uninstall the program" prompt never shows.
- TESTED (window test mode): double-click on a file and a folder sends open, two slow clicks
  don't; the menu for a program shortcut and a folder has exactly one "Видалити"; Delete on a
  program shortcut put only the .lnk into the Recycle Bin, with no dialog.

## Shared (all users) desktop in the Windows desktop move

- "Забрати сюди" / the menu entry now also takes the shortcuts on C:\Users\Public\Desktop, where
  installers put them (Windows shows both desktops together). The question says how many are
  shared; Windows asks for administrator permission while moving them. Returning sends everything
  to the user's own desktop.
- TESTED (window test mode, scratch folders for both desktops): the count includes both, and both
  moved into the space. The real administrator prompt was NOT seen (scratch folders need none).

## Switching spaces: Win+Tab like Alt+Tab, no swapping, transitions, new overview

- Win+Tab opens the overview with the current space chosen. With Win still held, each Tab moves
  the choice (Shift+Tab back, held Tab repeats); releasing Win switches to it. After a single
  Win+Tab the overview stays open for the mouse/keyboard. Hovering a card also makes it the choice.
- Choosing a space that another display shows no longer swaps the displays: both show it.
  Saved assignments may repeat a space; only displays without one get an unused space. Dragging
  files onto the other display that shows the same space does nothing.
- Switching (menu, Ctrl+Alt+arrows, settings) animates: a still copy of the old space (a video
  background as its current frame) slides away and fades while the new one slides in, in the
  order of the spaces. From the overview the chosen card zooms to full screen, then the desktop
  shows the new space at once under it. Reduced-motion settings turn the animations off.
- Overview redesigned: blurred picture of the display under a vignette, cards sized to fit the
  screen without scrolling, "Зараз" / "Дисплей N" badges, key hints, staggered entrance.
- TESTED (window test mode; Win+Tab steps simulated with a devtools-only message, since the hook
  needs real keys): opened, Tab ×2 wrapped to the first space, Shift+Tab went back, releasing Win
  switched that display only; the other display kept the same space; slide overlay appears and
  goes; screenshots of the overview. Real keyboard on the real desktop NOT tried.

## Seamless switching, resting live backgrounds

- Switching no longer waits: the overview picture of the leaving space is taken without blocking
  (the page covers the switch with a still copy anyway); each display caches the last file list of
  every space it showed, so returning shows the files at once. The still copy goes away once the
  new files and the background's first picture/frame are on screen (max 600 ms), with a composited
  slide/fade (no blur filter). The overview closes when the desktop reports the new space shown.
  Measured in the window test mode: movement starts 20–120 ms after the switch, done in ~450–550 ms.
- Setting "Оптимізація динамічних фонів" (on by default): while an app (not Spaces, not the shell)
  has the focus on a display, the video background there slows to a stop over ~1 s; back on the
  desktop it speeds up again over ~0.9 s. Reacts at once through a foreground/minimise WinEvent
  hook; the 1 s timer still covers windows moved between displays. Full-screen and battery pauses
  use the same smooth stop.
- TESTED (window test mode): rate samples while resting 1.00→0.06→paused, frame frozen; waking
  0.06→1.00; switch timings above; overview closes after the switch. The focus rule itself on the
  real desktop with real apps NOT watched.

## Overview without waiting; switch during the zoom

- The overview window and its page are made ahead of time, hidden (3 s after start, and again
  after each use); Win+Tab only shows it with the cards already drawn. Fresh previews are taken
  after the entrance animation instead of during it. The page keeps its own choice, so the focus
  that the browser moves on showing the window (and a mouse that merely rests over a card) no
  longer changes it.
- Choosing a space starts the desktop switch at the same moment the card starts to grow (210 ms);
  the overview closes when both are done.
- Video backgrounds: the frame a video was left on is kept and shown at once when that space comes
  back, until the video plays; the switch waits at most 400 ms for files and picture.
- Measured in the window test mode: overview visible with cards ~70 ms after Win+Tab; from
  releasing Win to the overview gone 260–570 ms (zoom included).

## Background kinds, recents, scenes; no Ctrl+Alt hotkeys

- Settings offers four kinds: Colour (solid | gradient, one segmented control), Picture (one file =
  picture, several or a folder = slideshow), Video, Scene. Switching kinds remembers the current
  settings per kind in the space (`background.remembered`) and brings the other kind back as it was
  left; a kind used for the first time starts from its defaults (blur and brightness do not carry over).
- "Recent": the last 8 backgrounds of each kind across spaces (`recentBackgrounds` in state.json);
  colours tried within 8 s in one edit collapse into one entry. Not shown for scenes (the library
  shows them all).
- Pickers start in the folder last used for that kind (`settings.lastFolders`).
- Scenes: WebGL 2 fragment shaders (scene.js). 5 built-ins (waves, droplets, aurora, tunnel, neon
  grid) and user files (.glsl/.frag/.fs/.shader, Shadertoy `mainImage`, iTime/iResolution/iMouse/
  iFrame/iTimeDelta) added as media assets and read through media.spaces.local with CORS for the app
  origin. Options: follow the mouse (smoothed), speed, quality (render scale), brightness, blur.
  Scenes ease to a stop and back with the live-background rest mode; space-switch stills copy the
  scene's picture.
- The settings window reopens on the space, page and tab it was left on.
- Removed the global hotkeys Ctrl+Alt+←/→ and the overview key (Ctrl+Alt+Space/↑/O) at the user's
  request; only Win+Tab remains.
- TESTED (isolated window, scratch profile): every built-in scene compiles and renders (screenshots);
  a custom .glsl loads through the media host; resting freezes the scene picture and waking animates
  it again; kind memory (colour → scene → picture → colour restores each); recents add, apply,
  collapse and do not duplicate entries read back from disk. NOT RUN: the file and folder pickers
  (dialogs need a mouse), the scenes on the real desktop and their GPU load there.

## Monitor reconnect, seamless overview handoff, drops the Shell refuses

- Displays: a reconnecting monitor is first reported without its interface path (only
  `\\.\DISPLAYn`), and Explorer resizes the desktop (Progman) after Spaces has placed its windows,
  which moved the laptop's desktop onto a monitor added above it. Now display changes are settled
  (reconcile once the topology is unchanged for 600 ms and every id is resolved, at most ~6 s), ids
  that are not resolved are never saved, stale `\\.\DISPLAYn` keys are dropped, and for ~5 s after
  a change (and every 2 s from the watchdog) a desktop that no longer covers its monitor is put back.
- A desktop whose WebView2 fails to start (E_ABORT while windows are replaced) is recreated up to 3
  times instead of showing an error and pausing Spaces.
- Overview → desktop: cards have the desktop's shape; the chosen card grows onto the desktop area
  (taskbar left out); the desktop shows the same preview picture over itself, the overview closes,
  and the picture fades (260 ms) into the live space. File lists of other spaces are read when the
  overview opens. Previews are captured up to 1600 px wide.
- Direct switches (menus): the leaving space starts moving in the same frame; the rest of the
  animation runs once the new space is ready.
- Drops: when the Shell's target refuses data that has paths or FileGroupDescriptorW, Spaces accepts
  it and copies the paths at drop time (IFileOperation) or writes the FileContents itself. Refused
  drags are logged with the formats offered.
- TESTED (isolated window): overview handoff timeline (picture up 510 ms after Win released, fade
  done 810 ms); menu switch starts moving after 40 ms; dropping items from a .zip (Windows
  compressed folder) extracts a file and a folder with contents; a drop whose paths appear only at
  release (like 7-Zip) arrives. NOT RUN: a real 7-Zip drag (needs a mouse), monitor unplugging
  (needs hardware), the reconnect handling on the real desktop.

## Drops from other programs reach Spaces (drop catcher)

- Found with the user's 7-Zip drag: no drop-target method of Spaces was called at all (every path
  logs). OLE did not find the desktop window's registered target through the WebView2 browser
  process's windows. Physical drags from Explorer were affected the same way; earlier drop tests
  called the target directly (devDrop) and did not cover this link.
- Now `AllowExternalDrop = true`; the page reports `dragenter`/`dragover` (`externalDrag`), and the
  host shows `DropCatcher`: a child window of the desktop window, layered at 1/255 alpha, above the
  WebView. OLE finds it and walks up to `DesktopDropTarget` (Shell drop, fallback, logging). It hides
  on DragLeave/Drop, or when no drag is over it and no mouse button is down. A drop that reaches the
  page first comes with WebView2 file objects (paths) and is copied.
- Each drag is logged: enter (allowed effects, paths, formats), drop, or leave/cancel with the last
  effect.
- TESTED (isolated window): WindowFromPoint at the desktop's middle returns the catcher, whose parent
  is the registered desktop window; screenshots before/while shown are identical (invisible). NOT
  RUN: a physical drag (from Explorer or 7-Zip) — needs a mouse; an OLE drag driven by a script does
  not start target search without real mouse movement.

## Rename to Prostir+

- Program `Prostir.exe`, namespaces `Prostir.*`, icon `src/Prostir.ico`, page hosts `*.prostir.local`, log `prostir.log`,
  mutex/events `Prostir.<key>`, autostart value "Prostir+", default data folder `%LOCALAPPDATA%\Prostir`.
- `Core/NameMigration.cs`: on the first start with an empty default folder, copies `state.json` from
  `%LOCALAPPDATA%\BakAI\Spaces-preview` (0.9) or else `BakAI\Spaces` (0.8.2) plus a `state.json.pre-prostir` copy and the
  previews; if no desktops folder was set and `<old>\Spaces` exists, the spaces keep living there. The old folder is
  only read. The old "Spaces by BakAI" Run value is removed only when it points at the preview. Built; NOT RUN against the
  real data (it runs on the first start of the real install).

## Scenes

- Packages: `src/scenes/<id>/scene.json` + `scene.glsl` (built-in, key `builtin:<id>`) and `<data>\Scenes\<id>` (user,
  key `pkg:<id>`); folders starting with `_` or `.` are skipped. Old keys `builtin:blobs`/`builtin:grid` map to droplets/neon-grid.
- Each setting becomes a uniform; values per space and scene in `background.sceneParams[<key>]`. Personalize shows a
  card per setting (slider, colour, toggle, select) and "Скинути".
- TESTED (isolated windowed instance, CDP): all 5 built-ins compile (no error in the log), canvas on both test displays;
  colour and count settings change the picture and are saved; a package copied into the folder appears without restart;
  editing its scene.json is picked up live; a .zip with an `id` installs as `pkg:<id>`; a shader with an undeclared
  identifier is marked broken in Personalize and logged as `ERROR: line 31` — the same line in the scene's own file.
  Removing a user scene (Recycle Bin dialog) NOT clicked.

## Personalize, background page

- "Вибрати папку…" removed from the picture background (several pictures still make a slideshow).
- Every recent background has a × (on hover / keyboard focus) that removes it from the list (`removeRecent`). Built, page
  syntax checked; NOT clicked.

## Installer

- `installer/build-installer.ps1` (also `Build.cmd installer`): publishes self-contained win-x64, zips it and compiles
  `installer/Setup.cs` with the Windows C# compiler (.NET Framework 4, no extra tools) into
  `dist/installer/Prostir-Setup-<version>.exe` (73 MB).
- Per user, no elevation: `%LOCALAPPDATA%\Programs\Prostir`, Start menu shortcut, HKCU Uninstall entry
  (`Prostir.exe --uninstall`, quiet variant), optional HKCU Run. Updates: the new program's `--exit` closes the running
  instance, the folder is swapped (old folder removed or cleaned on the next run). WebView2 Runtime checked, download
  link shown if missing. `/S /D= /NOLAUNCH /NOAUTOSTART /STAGEONLY`.
- Uninstall: closes Prostir+, removes Run value, shortcuts, Uninstall key and the program folder; asks whether to remove
  the settings (state, previews, WebView cache, user scenes); never deletes the spaces' files and says where they are.
- TESTED: `/STAGEONLY` into a scratch folder (264 files, install.json, scenes); the staged exe started with a scratch data
  folder and `--exit` closed it in about 1 s (log: Exit, Process exit); `--uninstall --quiet` removed the program folder
  and kept the data. The Setup window checked at 150 % scale (screenshot). Real install/uninstall with dialogs NOT RUN.

## Desktop widgets

PARTLY TESTED. Containers of kind `widget` (`Container.Widget`, `Container.Options`): clock, calendar, system, notes, timer, now playing.
Page: `ui/js/widgets.js` (registry, settings schema, one shared ticker), `ui/css/widgets.css`; widgets live in a layer
that re-renders don't rebuild. Host: `LayoutService.CreateWidget/SetWidgetOptions` (validated keys and values),
`WidgetFeeds` (CPU/RAM/disks/network/battery at the smallest requested interval, Windows media session) — both run
only while a visible widget asks; `widgetsHidden` stops all ticking while a maximized/full-screen window covers the display.
Tested (isolated instance, CDP): six widgets render; system and media data arrive (cover type sniffed, readable player
name); note text saved; timer runs and freezes while hidden, catches up after; clock face switched from the settings flyout;
drag moves a widget and saves anchored bounds; pressing a widget's button doesn't drag it.
Not tested: adding from the real menu, resize by mouse, timer chime, media buttons.

## Widget settings, shared styles, equalizer, system readings

TESTED (isolated instance, CDP). Clock size/weight/align/date style; "Background" off for any container; `AppSettings.DefaultStyles`
(seeded from the first zone/bar/widget) with "Default for new" / "Apply to all" (`shareStyle`). Media: WinRT-decoded cover
(letterbox trim, ≤384 px JPEG, retries), cover colour, progress, `viz` select (bars, mirror, wave, ring, led, mini, off)
driven by the default device's peak meter (`AudioLevel`, pushed only while a visible equalizer plays). System: per-adapter
GPU load and VRAM (`GpuAdapters`, DXGI LUIDs), cores, frequency, commit, uptime, processes (GetPerformanceInfo). Disk
activity was removed: the PhysicalDisk counters are missing on many PCs (this one included). Content scales with container units; minimum size follows
the content (`widgetMin`); checked at five sizes per widget for distortion.

## Power saver and graphics adapter

TESTED on the real desktop with a copy of the user's data. `AppSettings.Saver` battery/always/off → `saver` message: scenes
at 0.6 resolution and ≤24 fps, equalizer ≤20 fps, level 10/s, system ≥5 s, no decorative animation. `AppSettings.Gpu`
integrated/auto → `--use-adapter-luid=<high>,<low>` (decimal) of DXGI's minimum-power adapter; takes effect at restart.
Frames are timer-paced (no rAF spinning on 165 Hz), scenes in CSS pixels, 60 fps while the mouse moves else 30.
Measured: GPU process ~95% → ~33% of a core (saver ~21%); iGPU 3D ~88% → ~54% (~33%).
Not tested: saver switching on a real unplug.

## Updates from GitHub Releases

TESTED against a local fake release (PROSTIR_DEVTOOLS=1, PROSTIR_UPDATE_URL, PROSTIR_UPDATE_DRYRUN). `Updater`: GET
`api.github.com/repos/PphotonN/Prostir-Plus/releases/latest` (generic User-Agent, no personal data), newest non-draft,
non-prerelease `Prostir-Setup*.exe` asset; daily (`AppSettings.CheckUpdates`, `LastUpdateCheck`), tray balloon once per
version (`NotifiedVersion`). Download to `<data>\Updates`, SHA-256 checked against the asset `digest`, size checked; Setup
runs `/S` only on "Update and restart"; Setup keeps the existing autostart choice on update. Verified: available, download
with progress, checksum match and mismatch (file deleted), no releases (404), install dry run.
Not tested: the real repository (not created yet), a real Setup run from the updater.

## Context menus without duplicates

TESTED (order, by the menu log). Desktop: View, Sort, Refresh · shell extensions · Windows New + Add to desktop (zone, bar,
widgets) · Spaces (list, New space, Overview, Open space folder, Windows desktop files ▸), Personalize…, Display settings.
Removed: Previous/Next space, Manage spaces, Windows personalization. Selected files: one "Group ▸" submenu.
Zone: Rename, Arrange ▸ · Colour and background…, Lock · Delete. Widget: Widget settings…, Lock · Remove.

## Release 1.0.0 (2026-12-16)

- README (English and Ukrainian), CHANGELOG, banner and screenshots in `docs/images`. All pictures were taken from demo spaces built for the purpose (no owner files), with a made-up track in Now playing.
- Visual fixes found on those screenshots, each checked on a fresh capture of the isolated instance: clock date clipped (time and date now sized by the box), CPU graph starting as a short stroke (history pre-filled), other-month weekend days bright, names wrapping inside the extension (break before `.ext`), jagged droplet edges (coverage from the closest approach), aliased sun stripes and shimmering neon grid / tunnel lines (fwidth-based lines that fade to their average where they crowd under a pixel), system rings in a 3+1 layout (grid of 1–3 columns), equalizer bars over the track time (faded and masked), analog clock drawn as a black disc (face styles were missing), widget settings title squeezed away in a long panel (rows no longer shrink), timer presets wrapping.
- Not tested: an update from the real GitHub release (needs the published release).

## 1.0.1 (2026-12-18)

- Job escape (`Core/JobEscape.cs`): a normal start that finds itself in a Windows job restarts through the desktop's Explorer (IShellWindows → desktop shell view → IShellDispatch2.ShellExecute), else with CREATE_BREAKAWAY_FROM_JOB, else keeps running; `--relaunched` prevents a loop; skipped for DevTools test runs. Cause found on 2026-12-18: Prostir+ installed from inside the packaged Claude app was in that app's job; the app's restart ended Prostir+ and Blender opened from it, with no crash record. TESTED: a test copy started from inside the job restarted with Explorer as its parent and out of the launcher's job (log "Restarted outside the launcher's job").
- Also found: processes started from inside a packaged app see that app's private copy of `%LOCALAPPDATA%` (MSIX file virtualization) and its private registry, so settings written by such a copy did not reach the real data folder, and the installer's uninstall entry did not reach the real registry. Install and start Prostir+ from outside such apps.

## 1.0.2 (2026-12-18)

- Explorer restart: a desktop whose window or WebView2 died with Explorer counts as lost (`DesktopWindow.Lost`: browser view disposed, window destroyed, browser process exited, or a message that cannot be posted any more); the watchdog and a 0.5 s recovery timer build a new desktop once Explorer's desktop window exists; disposing a lost desktop never throws (a throw used to stop the rebuild). Found on 2026-12-18 after an installer ran `Stop-Process explorer -Force`: both desktops were back on Progman but held no browser view, and the log got an error every 2 s. TESTED: a test desktop put inside a throwaway parent window whose process was then killed was rebuilt with a live browser view within a second, no errors. Not tested against a real Explorer restart (it would end the owner's running desktop).

## 1.1.0 (in progress)

- Edge tabs (`ui/js/dock.js`, docked zones in `ui/js/desktop.js`, `Container.Dock` / `DockAt`, message `containerDock`, zone menu "Tab on a screen edge"). Tab layout per edge in saved order; a tab that starts within 16 px after another joins its block; a block past the end of the edge moves back; the zone opens beside its tab, as large as the zone, inside the screen. Only the tab blocks loose icons. Closed docked zones are hidden from marquee, keyboard and drop regions. TESTED in an isolated window with real mouse events (CDP): click opens and closes, a click elsewhere closes, a file held over a tab opens it and drops inside, a zone dragged to the bottom edge becomes a tab, a tab dragged to the middle becomes a zone, a tab dragged next to another joins its block, all saved to state.json; 6 unit tests for the layout. Drags from Explorer: TESTED only by simulating the host's drop-hover messages (opens after 450 ms, stays while over the zone or its files, closes after leaving). NOT TESTED: the zone menu entries (native menu), a real drag from Explorer onto a tab.
- Tab look (`ContainerStyle.TabColor` / `TabScale`, "Tab" section of the Look panel of a docked zone: name, size 70-200 %, tint or "same as the zone"; the tab shows no file count; never see-through; dark title on a light tint). TESTED in an isolated window with real input: size slider to 150 % (tab 45 px thick, 18 px text, its zone opens clear of it, the next tab moves down), tint swatch, rename with Enter; all saved to state.json.
- Drawer look (`panelRect` flush with the edge and level with the tab, `tabShift`, `.riding` tabs, `.tab-flush`). An open zone sits flush against its screen edge with no border or rounding on that side and starts level with its tab (square corner there, no step); its tab moves onto the zone's outer side (1 px overlap, no seam); the other tabs of that edge move out with it. Nothing closes on its own: only a click on the open tab or Esc (a click elsewhere, a spring-open and a drag that leaves keep it open). TESTED in an isolated window with real clicks on the left, right and top edges, a click elsewhere, a spring-open over a riding tab and a drag away; 8 unit tests for dock layout.
- Tabs behind the open one and fillets (`.dock-tab-body`, `.dock-fillet`). Tabs of the same edge that the open zone would cover stand just behind it (5 px under it, darker, under its shadow); tabs it does not cover stay on the edge. Where a tab meets its zone's edge, inward curves (masked squares with the tab's own tint and blur) join them; none at a corner where the tab is level with the zone. TESTED in an isolated window: left (open tab plus one behind), right (own tint), top; close-ups at 2x and 6x.
- Open drawer follows edits: while an open docked zone (or monitor) is resized, its tab stays on its outer side; dragged by its header, it slides along its edge with its tab, and comes off the edge only when pulled more than 110 px away. TESTED in an isolated window (sizing from the far side, sliding along the edge).
- System monitor as an edge tab (`canDock`, `.dock-tab-mini`): tab shows CPU %, RAM GB, GPU %, battery %, refreshed with each sample (also while closed); menu "Tab on a screen edge" on the monitor. TESTED in an isolated window: readings shown, opens flush on the right edge with the tab outside, z above tabs. Menu entry not clicked.
- Now playing volume slider (option `volume`, off by default; `AppVolume.cs`): reads and sets the playing app's own sessions in the Windows mixer (matched by app id / process name). TESTED: slider shows the real app's level (100 %) and the layout; NOT TESTED: moving it (it would change the real app's volume).
- Fault-tolerant desktop drawing (`render()` in `desktop.js`, `syncWidgets` in `widgets.js`): each container, icon and widget is placed and drawn on its own; a failing one is left out and reported once to prostir.log (`pageError`), the space-switch picture is removed after 2.5 s at most. TESTED in an isolated test copy: broken zone/bar/widget data fed to the page, the rest stayed (14 → 18 → 14 elements), the error reached the log. The original blank-desktop fault was not reproduced; its cause is still unknown.
- Blank desktop after adding a zone (cause found in prostir.log: the container name box, removed by the rebuild, blurred, closed itself and threw in `render`): render keeps `.container-rename` and does not nest (`rendering` guard). TESTED in an isolated test copy: name box open, two rebuilds forced, desktop intact, name applied.
- Own hover notes on the desktop page (`hoverNote` in desktop.js moves each `title` to `data-tip`; `itemTip` adds type, size and modified date): TESTED in an isolated test copy (note beside the pointer, 2.4 MB shown, gone on leave). The other-display placement itself was not reproduced here (single test window).
- Edge tab look (`applyTabStyle`, `.dock-tab.fade`): a tab takes its zone's or monitor's colour, opacity and blur; own tint stays at least 60 % opaque; background off (opacity < 4 %) gives a gradient from the tab's outer side, no blur, shadow or fillets. Monitor readings upright, stacked on side edges (`miniLength`/`miniThick` with `side`). TESTED in an isolated test copy by screenshots, closed and open, clear and solid.
- Several open edge tabs (`openDocks` set in `desktop.js`, `arrangeTabs` rides each closed tab with the frontmost open zone of its edge covering it): TESTED in an isolated test copy with real clicks: several open at once, a click toggles each, Esc closes all.
- Open tab placement (`arrangeTabs`: each edge's tabs in their set order, open tabs level with the nearer end of their zone, closed tabs moved along only to keep order and apart, riding behind a zone only where it covers them, otherwise on the screen edge; `stackDrawers` keeps drawers in tab order): TESTED in an isolated test copy with three right-edge tabs opened in different orders (order kept every time); unit tests.
- Drawers stacked on an edge, shifting when they fit together and never overlapping (older ones in the way close; `stackDrawers` in dock.js, applied in `showOpenDocks`) and headless drawers (docked zones use the grip strip): TESTED in an isolated test copy (two left drawers side by side, no header, drag by the strip) and by unit test.
- Start with Windows through a per-user sign-in task (`Autostart.cs`, `--autostart`; JobEscape waits for Explorer, then restarts through it; Run key as fallback; installer and uninstaller handle the task): task creation without admin rights, the move from the Run key at first start, a cold start through `schtasks /Run` (restarted through Explorer, parent explorer.exe) and a second task run while Prostir+ runs (ends quietly) TESTED on the installed copy; a real sign-out and sign-in NOT TESTED.
- No question box at start; safe mode only after a crash within two minutes of the previous start; `EndSession` saves and drops the crash marker first: CODE CHANGE, built; a real shutdown and a crash at start NOT TESTED.
- Scenes with sound (`AudioSpectrum.cs` WASAPI loopback + FFT, `SpectrumFeed.cs`, `iAudio`/`audioAt` in scene.js) and the Pulsar scene: TESTED in an isolated test copy (real spectrum reaches the page, scene compiles and draws, listening stops when the scene stops); not tested with headphones switched while playing.

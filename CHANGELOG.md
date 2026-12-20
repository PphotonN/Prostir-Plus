# Changelog

## 1.2.0 (2026-12-20)

### Added
- Pulsar starts as neon lines with a glow over the horizon, light chromatic aberration, grain and a vignette.
- Scenes that ask a lot of the graphics card (Aurora, Droplets, Waves) say so on their tiles; scene packages can mark themselves with `"heavy": true`.
- Pulsar, a live scene that moves with the music: a head line in the distance moves with the sound the PC is playing, live, and lets go copies of its shape that fly towards you unchanged, so the lines in front are its past states. Settings: line and background colours, number of lines, ridge height and width, depth, line thickness, flight speed, head line distance, line type (solid, dashed, dotted, neon) and a far colour; atmosphere (fog, glow over the horizon, stars, lit ground under the lines) and effects (chromatic aberration, scan lines, film grain, vignette), all off by default, how the frequencies lie across a line (low to high, or each line its own way), motion without music, glow.
- Scenes can move with the sound: `"audio": true` in scene.json gives the shader the music's spectrum (64 bands, a history of it, the loudness). Prostir+ listens to the default output device only while such a scene is on screen and moving; nothing is recorded or stored. The scene guide (`src/scenes/README.md`) describes it.

### Changed
- Scenes no longer follow the mouse unless that is turned on.

### Fixed
- Program icons on the desktop update when a program is replaced by a new build at the same path (they are read from the file, not from Windows' icon cache).
- Shortcuts to Microsoft Store apps keep their icon after the app updates (Unity Hub showed a blank page).
- Icons are no longer kept by the desktop page forever; Prostir+ refreshes them after a few minutes.

## 1.1.1 (2026-12-19)

### Changed
- Start with Windows is faster: Prostir+ now starts from a sign-in task in Task Scheduler (made for your account, no administrator rights), at normal priority and with no delay, instead of the Run key, which Windows processes late (some 20-30 s after sign-in on a busy PC). An existing start-with-Windows entry moves to the task by itself; the installer and the uninstaller know about it.

### Fixed
- After a PC shutdown the desktop could stay empty at the next sign-in: Windows ended Prostir+ before its clean-up finished, and the next start stopped to ask about safe mode in a box that could sit unseen behind everything. Prostir+ no longer asks anything at start; at sign-out or shutdown it saves and marks a clean exit first. Safe mode now starts by itself only when the previous run ended within two minutes of its own start.

## 1.1.0 (2026-12-18)

Edge tabs: zones and the system monitor fold into tabs on the screen edges and slide out like drawers.

### Added
- Edge tabs. A zone dragged to a screen edge folds into a tab there, like the tab of a folder divider; clicking the tab slides the zone out like a drawer, flush against the screen edge, with the tab riding on its outer side, no step (smooth inward curves where the tab meets the zone); it stays out until its tab is clicked again (or Esc). Files dropped on a tab go into its zone, and holding dragged files (from the desktop or from Explorer) over a tab opens it. Tabs placed next to each other on one edge join into one block. A tab can be dragged along its edge, to another edge, or away from the edges to become an ordinary zone again; the zone menu has "Tab on a screen edge" too. An open tab's zone can be resized from the sides that face away from its edge. Each tab has its own name, size (70-200 %) and tint, or the zone's colour, in the Look panel; tabs show only their name. While an open zone is resized or dragged, its tab stays on its outer side; dragging an open zone by its header slides it along its edge with its tab, and pulling it well away from the edge makes it an ordinary zone again.
- The system monitor can live on a screen edge too: its tab shows short readings (CPU %, RAM in GB, GPU %, battery %) kept current, upright and stacked on a side edge, and clicking it slides the full monitor out.
- A tab has the look of its zone or monitor (colour, see-through, blur). With the background turned off, the tab is only a light shade running in from its outer side.
- Several tabs can be open at once; clicking a tab opens or closes it, Esc closes them all.
- An open tab sits level with the nearer end of its zone (top or bottom, left or right), so it never hangs a step away from it. Tabs always keep the order they were set in on the edge; a closed tab the open zone covers stands just behind it, the others stay on the screen edge. Tabs behind keep their own zone's look instead of a darker shade. Tabs joined into a block all stand as thick as the thickest of them.
- Drawers opened on one edge stand one after another in the order of their tabs, shifting along the edge when together they fit; they never cover each other: when they do not fit, the older ones in the way close.
- An open drawer shows no header: its name is on its tab. A thin strip along its top moves it.
- Now playing: an optional volume slider (off by default) that sets the playing program's own volume in the Windows mixer, not the system volume. With it on, the time sits beside the progress line and the slider at the end of the buttons' row.

  ![Now playing with the volume slider](docs/images/player-volume.jpg)


### Removed
- Folding a zone up to its header (the arrow in the header, double-clicking the header, "Collapse" in the menu). Zones folded by an older version open again.

### Fixed
- Hover notes could pop up on another display (the browser's tooltip does not know which screen the desktop page is on). The desktop now shows its own note beside the pointer, on the same screen; for a file it also gives the size and when it changed.
- Adding a zone could leave the desktop blank: the new zone's name box was taken off the page by the rebuild that followed, closed itself in the middle of it and stopped it. The name box now stays through a rebuild, and a rebuild asked for during another waits for it to finish.
- A desktop could go blank (only the background left) when one part of it failed to draw. Each zone, bar, icon and widget is now drawn on its own: one that fails is left out and the rest of the desktop is still shown; the still picture shown while switching spaces never stays on screen for more than a moment.
- Script errors in the desktop pages are now written to prostir.log, so a fault like this can be traced.

## 1.0.2 (2026-12-18)

### Fixed
- After Explorer was ended and started again (a crash, Task Manager, or an installer that restarts Explorer), the desktops came back empty: their windows died with Explorer, and Prostir+ put the empty shells back instead of building new desktops, then filled its log with errors. Prostir+ now notices that a desktop's window or browser view is gone and builds a new desktop as soon as Explorer is back (within about a second).

## 1.0.1 (2026-12-18)

### Fixed
- Prostir+ and the programs opened from its desktop no longer close together with the program that started Prostir+. A start from a terminal, an IDE, an AI agent, a packaged (MSIX) app or a launcher put Prostir+ into that program's Windows job; when the program quit or updated, Windows ended the whole job, including, for example, a Blender window opened from a desktop icon. Prostir+ now restarts itself through Explorer at once when it finds itself in such a job, so it and everything opened from it belong to the desktop, like programs opened from the Windows desktop.

## 1.0.0 (2026-12-16)

The first public release of Prostir+, a from-scratch rewrite of the earlier "Spaces" prototype.

### Desktop
- A space per display in place of the Windows desktop: real files with Windows icons, the full Windows context menu, rename, new folder, cut, copy, paste, Recycle Bin, double-click to open.
- Drag and drop from Explorer and back, out of archives (7-Zip, ZIP), between zones, bars, displays and spaces.
- Zones (grid, shelves, list, free grid) and bars with separators; smart guides when moving or resizing; colour, transparency, blur, border; hideable titles.
- Move all files from the Windows desktop into a space and back (a real move).
- The folder that holds the spaces can be on any drive.

### Spaces
- Win+Tab overview with live previews; hold Win and press Tab to step, release to switch. Windows Task View is one button away.
- Smooth switching; spaces stay on their displays across Explorer restarts and monitor unplug and replug.

### Backgrounds and scenes
- Colour or gradient, picture or slideshow, video, and live 3D scenes; each kind remembers its settings; recent backgrounds with a remove button.
- Five built-in scenes (Aurora, Droplets, Neon grid, Tunnel, Waves) with 7–10 settings each.
- Scene packages (`scene.json` + GLSL) can be added from a `.zip`, a folder or the scenes folder, with live reload and error lines mapped to your file. A template and a guide for authors and AI agents are in `src/scenes/`.

### Widgets
- Clock, calendar, system, notes, timer and stopwatch, now playing.
- System widget: processor (graph, cores, speed), every graphics card with video memory, memory, page file, disk space, network, battery, uptime, processes; bars, rings or compact.
- Now playing: reliable cover art, glow in the cover colour, seven equalizer styles driven by the real sound level.
- Proportional scaling; the content sets each widget's smallest size; one shared style for all widgets, zones and bars.

### Performance
- Scenes and video pause while you work in an app; widgets sleep while the desktop is covered.
- Energy saver: on battery, always or off.
- Draws on the integrated graphics card on laptops with two.

### App
- Installer and uninstaller, per user, no administrator rights; autostart is optional and kept on update.
- Updates from GitHub Releases, verified by SHA-256, installed only when you ask.
- Right-click menus without duplicates.
- Safe mode after a crash.

### Known limits
- The installer is not signed, so SmartScreen may warn on first install.
- No 3D scene editor yet; hotkeys cannot be changed yet.

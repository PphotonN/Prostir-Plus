# Changelog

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

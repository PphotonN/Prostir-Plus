<p align="center">
  <img src="docs/images/banner.png" alt="Prostir+: a desktop of its own for every display" width="100%">
</p>

<p align="center">
  <a href="https://github.com/PphotonN/Prostir-Plus/releases/latest"><b>Download for Windows</b></a>
  &nbsp;·&nbsp; <a href="README.uk.md">Українською</a>
  &nbsp;·&nbsp; <a href="CHANGELOG.md">What's new</a>
  &nbsp;·&nbsp; <a href="src/scenes/README.md">Make a scene</a>
</p>

# Prostir+

**A desktop of its own for every display**, for Windows 10 and 11.

Prostir+ takes the place of the Windows desktop. Each monitor shows its own *space*: its own folder of files, its own background, zones, bars and widgets. Switch spaces with **Win+Tab**, move files between them by dragging, and keep work, games and personal things apart without a second user account. It looks and behaves like Windows 11 (Fluent).

<p align="center">
  <img src="docs/images/switch.webp" alt="Switching spaces" width="800">
</p>

## Highlights

| | |
|---|---|
| ![Work space with zones, a clock and a system widget](docs/images/work.jpg) | ![Studio space with a 3D scene, media player, calendar and notes](docs/images/studio.jpg) |
| **Zones, bars and widgets.** Files sorted into zones, shortcuts on a bar, a big clock and live system readings. | **Live 3D scenes.** Procedural backgrounds that react to the mouse, with a now-playing widget that follows the music. |
| ![Home space with waves, a photo zone, a timer and an analog clock](docs/images/home.jpg) | ![Games space with the neon grid scene](docs/images/games.jpg) |
| **One look for everything.** Glass cards that pick up the background, in any colour and transparency. | **As quiet or as bold as you like.** A space can be just a scene and a clock. |
| ![Edge tabs: Documents open as a drawer on the left, the system monitor open on the right](docs/images/tabs-open.jpg) | ![Edge tabs: Downloads open on the left, Inbox open from the top edge](docs/images/tabs-open2.jpg) |
| **Edge tabs (new in 1.1).** Zones fold into tabs on the screen edges and slide out like drawers; tabs keep their order and several can be open at once. | **Any edge, your colours.** Tabs on every side, each with its own name, size and tint; the system monitor shows short readings on its tab. |

<p align="center">
  <img src="docs/images/tabs.webp" alt="Opening and closing edge tabs" width="800">
</p>

<p align="center">
  <img src="docs/images/pulsar.jpg" alt="The Pulsar scene: neon ridge lines rising with the music" width="800">
  <br><b>Pulsar (new in 1.2).</b> Lines fly towards you and rise with the music the PC is playing.
</p>

## What it does

- **A space per display.** Real files with their Windows icons, the full Windows context menu with every extension, rename with F2, new folder, cut, copy and paste, Recycle Bin, double-click to open.
- **Drag and drop everywhere.** From Explorer and back, out of archives (7-Zip, ZIP), between zones, bars, the desktop, other displays and other spaces. Moves and copies are done by Windows itself.
- **Zones and bars.** Zones hold files as a grid, shelves, a list or a free grid. Bars hold shortcuts, with separators. Smart guides as in Figma when you move or resize. Colour, transparency, blur and border for each one; the title can be hidden.
- **Edge tabs.** Drag a zone to a screen edge and it folds into a tab there, like the tab of a folder divider; click the tab and the zone slides out of the edge like a drawer, with the tab on its outer side; it stays open until you click the tab again. Hold dragged files over a tab and it opens for the drop. Tabs placed next to each other join into one block; drag a tab along the edge, to another edge, or away from the edge to make it an ordinary zone again. Each tab has its own name, size and tint (Look in its menu). The system monitor can sit on an edge too, with short readings (CPU, RAM, GPU, battery) on its tab.
- **Backgrounds.** Colour or gradient, picture or slideshow, video, and **live 3D scenes**. Each kind remembers its settings, and recent backgrounds are one click away.
- **Scenes you can add.** Six built-in scenes (Aurora, Droplets, Neon grid, Tunnel, Waves, and Pulsar, whose ridge lines move with the music the PC is playing), each with its own settings. Add your own as a small package: a `scene.json` with settings and a GLSL shader. The [scene guide](src/scenes/README.md) is written so that an AI agent can make or port a scene from it.
- **Widgets.** Clock (digital or analog, second time zone), calendar, system (processor, every graphics card, memory, page file, disk space, network, battery, uptime), notes, timer and stopwatch, and now playing for any Windows media player, with seven equalizer styles and an optional slider for the playing app's own volume. They scale without distortion, and one click gives them all the same style.
- **Win+Tab overview** with live previews: hold Win and press Tab to step through spaces, release to switch. Windows Task View stays one button away.
- **Your Windows desktop files** can be moved into a space and back: a real move, not a copy. The folder that holds the spaces can be on any drive.
- **Light on the machine.** Scenes and video slow down and pause while you work in an app. Widgets do nothing while the desktop is covered. An energy saver (on battery, always, or off) lowers frame rate and resolution. On laptops with two graphics cards, Prostir+ draws on the integrated one.
- **Updates from GitHub.** Prostir+ checks for a new release once a day, downloads it only when you ask, checks its SHA-256 and installs it with one click.
- Survives Explorer restarts and monitor unplug and replug; safe mode after a crash; starts with Windows if you want.

<p align="center">
  <img src="docs/images/personalize.png" alt="Personalize: choosing a scene" width="49%">
  <img src="docs/images/widget-settings.jpg" alt="Widget settings" width="49%">
</p>

## Install

Download `Prostir-Setup-1.2.0.exe` from [Releases](https://github.com/PphotonN/Prostir-Plus/releases/latest) and run it.

- It installs for your account only, without administrator rights, into `%LOCALAPPDATA%\Programs\Prostir`.
- It adds a Start menu shortcut and, if you leave the box ticked, starts with Windows.
- Everything it needs is inside. It also uses the Microsoft Edge WebView2 Runtime, which is part of Windows 11 and of most Windows 10 installs.
- The installer is not signed yet, so Windows SmartScreen may warn the first time: choose *More info → Run anyway*.

Remove it in **Settings → Apps → Prostir+**. Uninstalling never deletes the files on your spaces' desktops, and it asks whether to keep your settings.

Silent install: `Prostir-Setup-1.2.0.exe /S [/D=<folder>] [/NOAUTOSTART] [/NOLAUNCH]`.

## Build from source

Needs Windows, the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and, for the tests, Node.js 18 or later.

```
Build.cmd             builds dist\app\Prostir.exe (framework-dependent)
Build.cmd installer   builds dist\installer\Prostir-Setup-<version>.exe (self-contained)
Run.cmd               runs dist\app in place of the Windows desktop
Run.cmd window        test mode: the desktops open as ordinary windows
```

`Prostir.exe` options: `--data <folder>` (data folder, default `%LOCALAPPDATA%\Prostir`), `--windowed`, `--safe` (no backgrounds), `--exit` (closes the running instance), `--uninstall [--quiet]`.

Tests: `node --test tests/layout.test.mjs`.

## Project layout

```
src/
  Program.cs, Prostir.csproj, app.manifest
  Core/      data model, storage (atomic writes, backups, migrations), log
  Interop/   Win32 and Shell COM
  Desktop/   attaching to the desktop, monitors, the desktop window (WebView2), drag and drop
  Shell/     icons, file operations, context menu, folder watching
  App/       spaces, menus, layout, tray, Win+Tab, Personalize, overview, widgets, scenes, updates
  ui/        desktop, Personalize and overview pages (plain HTML, CSS and JS modules, no bundler)
  scenes/    built-in scenes, the scene template and the scene guide
installer/   Setup (one file, built with the C# compiler that ships with Windows)
tests/       layout tests
tools/       icon generator, public export
docs/        specification, feature status, images
```

## Licence

Prostir+ is free software under the [GNU General Public License v3.0](LICENSE).

It uses the Microsoft Edge WebView2 SDK (BSD-style licence) and, in the installer build, the .NET runtime (MIT).

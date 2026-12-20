# Prostir+ scenes: guide for authors and AI agents

A **scene** is a live background: a GLSL fragment shader that Prostir+ draws full-screen behind
the desktop icons with WebGL 2. Each scene is a folder with a manifest and a shader. The folder
can also list **settings** (colours, sliders, switches, choices). The user changes them in
*Personalize → Background → Scene*, and the shader reads them as uniforms.

This file is copied into the user's scene folder (`%LOCALAPPDATA%\Prostir\Scenes`) together with
`_template\`. If you are an AI agent asked to make or prepare a scene, follow the
**Checklist for agents** at the end.

## Folder layout

```
Scenes\
  my-scene\              ← folder name = the scene's id: a-z, 0-9, '-', '_', '.' (max 64)
    scene.json           ← manifest (required)
    scene.glsl           ← shader (required; the name is set by "shader" in scene.json)
    preview.jpg          ← picture for the scene library, 16:9, ≤ 640 px wide (optional)
```

* Prostir+ skips folders whose names start with `_` or `.`. Use that for work in progress and for the template.
* Prostir+ watches the scene folder: a new or changed scene shows up within a second, with no restart.
* To share a scene, zip its folder. The user adds it with *Add a scene…* (`.zip` or `scene.json`).
  The zip may hold the files directly or inside a single folder.
* A package may be at most 64 MB. Prostir+ serves only these file types: `.glsl .frag .fs .shader .png .jpg .jpeg .webp .json`.

## scene.json

```json
{
  "format": 1,
  "id": "my-scene",
  "name": { "uk": "Моя сцена", "en": "My scene" },
  "description": { "uk": "…", "en": "…" },
  "author": "Name",
  "version": "1.0.0",
  "shader": "scene.glsl",
  "preview": "preview.jpg",
  "thumb": "linear-gradient(135deg, #1e3a8a, #0f172a)",
  "params": [ … ]
}
```

| field | | meaning |
|---|---|---|
| `format` | required | always `1` for now |
| `id` | optional | the folder name used when the scene is installed from a zip |
| `name`, `description` | `name` required | a string, or `{ "uk": …, "en": … }`. Ukrainian and English are shown. |
| `author`, `version` | optional | shown as a tooltip |
| `shader` | optional | the shader file, default `scene.glsl` |
| `preview` | optional | a picture for the library tile |
| `thumb` | optional | CSS background used for the tile when there is no preview |
| `params` | optional | the settings, see below |
| `audio` | optional | `true`: the scene moves with the music the PC plays (see *Sound* below) |
| `heavy` | optional | `true`: the scene asks a lot of the graphics card; its tile says so. Mark a scene heavy when one frame at full size on a 1707 x 1067 screen takes more than ~5 ms of GPU time on integrated graphics |

Comments (`//`) and trailing commas are allowed in scene.json.

### Settings (`params`)

Each setting becomes a uniform with the same name. Prostir+ declares it for you; if the shader
already declares it, that declaration is used instead.

| `type` | control | uniform | extra fields |
|---|---|---|---|
| `float` | slider | `float` | `min`, `max`, `step`, `default` |
| `int` | slider | `int` | `min`, `max`, `step` (≥ 1), `default` |
| `bool` | switch | `bool` | `default` (`true`/`false`) |
| `color` | colour picker | `vec3`, 0..1 | `default` as `"#rrggbb"` |
| `choice` | list | `int` | `options: [{ "value": 0, "label": … }, …]`, `default` = a value |

Common fields: `id` (a GLSL name such as `uSpeed`; it must not start with `gl_` or be one of the
`i…` inputs below), `label` (a string or `{uk, en}`), and an optional `description`.

* Values are clamped to `min`/`max`.
* Settings are saved per space and per scene. *Reset* returns them to `default`.
* Name settings with a `u` prefix (`uColor`, `uDensity`) so they never clash with your own variables.
* Aim for 3–10 settings that change the look in visible ways. Don't make a setting for everything.

## The shader

GLSL ES 3.00 (WebGL 2), in the Shadertoy form:

```glsl
void mainImage(out vec4 fragColor, in vec2 fragCoord) {
  vec2 uv = (fragCoord - 0.5 * iResolution.xy) / iResolution.y;
  fragColor = vec4(mix(uColorA, uColorB, uv.y + 0.5), 1.0);
}
```

Already declared (do not write `#version`, `precision`, `main()` or these uniforms):

| name | type | meaning |
|---|---|---|
| `iResolution` | `vec3` | canvas size in pixels. The canvas is often smaller than the screen (the user's quality setting), so never assume a size. |
| `iTime` | `float` | seconds. It is scaled by the user's speed setting, and it eases to a stop when an app has the focus. |
| `iTimeDelta` | `float` | seconds since the last frame (0 while resting) |
| `iFrame` | `int` | frame counter |
| `iMouse` | `vec4` | `xy`: the pointer in pixels, smoothed (the centre when *follow the mouse* is off). `zw`: where the button went down, negative while it is up. |
| `iChannel0..3` | `sampler2D` | declared if the code mentions them, but **empty**: scenes have no textures yet |

Helpers: `hash(vec2)`, `noise(vec2)` (value noise 0..1), `fbm(vec2)` (5 octaves), and
`mouseN()` (the pointer as -0.5..0.5, 0 = centre).

### Sound (`"audio": true`)

A scene with `"audio": true` in scene.json moves with the sound the PC is playing. Prostir+ listens
to the default output device only while such a scene is on screen and moving, turns the last
~40 ms into 64 band levels (40 Hz to 16 kHz, log-spaced) about 30 times a second, and keeps a
history of them: one row per moment, 20 rows a second of scene time (`AUDIO_RATE`); the newest
row (age 0) is live, rewritten every frame. Nothing is recorded or stored.

| name | type | meaning |
|---|---|---|
| `audioAt(band, age)` | `float` | the level 0..1 of `band` (0 = lowest, 1 = highest) in the row `age` rows before the newest; fractional ages blend two rows |
| `iAudioHead` | `float` | the newest row, growing steadily: `fract(iAudioHead)` scrolls a history smoothly |
| `iAudioLevel` | `float` | the overall loudness now, 0..1 |
| `AUDIO_RATE` | `const float` | rows a second (20): an age in seconds is `seconds * AUDIO_RATE` rows |
| `AUDIO_KEEP` | `const float` | the oldest age kept (1022 rows, ~51 s); older ages read as this one |
| `iAudio` | `sampler2D` | the history itself (64 x 1024, `.r`); `audioAt` reads it for you |

With nothing playing every level is 0, so give the scene some motion of its own as well. The
built-in *Pulsar* scene (`pulsar/`) is a worked example.

Rules:

* **Alpha is ignored.** The scene is always opaque; the space's *dim* setting is applied on top.
* **Use `iTime` for all motion,** never `iFrame`. Then speed, pause and resting work as expected.
* **Loops need a constant bound.** To loop to a setting, write `for (int i = 0; i < 16; i++) { if (i >= uCount) break; … }`.
* **Mind the cost.** The desktop is visible all day, on a laptop too:
  * at most ~100 raymarch steps and ~6 `fbm` calls per pixel;
  * no loops that grow with the screen size;
  * test at *High* quality on a large screen.
* **The mouse is a gentle influence** (parallax, a tilt, an attractor), not a requirement. With *follow the mouse* off the pointer sits in the centre, and the scene must still look complete.
* **Keep it calm.** Icons and text sit on top, so avoid harsh flashing, very high contrast behind the icons, and full-white areas.
* Ported Shadertoy code mostly works as is if it uses no textures, no buffers (`iChannel`), and no `iDate` or `iSampleRate`.

## Errors

If the shader does not compile, the background falls back to the space's colour. Prostir+ then:

* marks the scene tile with a warning sign; the tooltip shows the compiler's message with **line numbers of your file**;
* writes the message to the log (tray icon → *Diagnostics*, or `%LOCALAPPDATA%\Prostir\prostir.log`) as
  `Scene pkg:<folder> does not compile: ERROR: line N: …`.

Problems in scene.json are reported the same way: a bad setting is skipped, and the rest still loads.

## Checklist for agents

1. Copy `_template\` to a new folder in the scene folder (`%LOCALAPPDATA%\Prostir\Scenes\<id>\`), or
   anywhere if you are building a package to hand over. Name the folder in lowercase with `-`.
2. Write `scene.json`:
   * `"format": 1`;
   * `name` and `description` in Ukrainian and English;
   * the settings the scene really uses, each with sensible `min`/`max`/`default`.
     The defaults must look good as they are.
3. Write `scene.glsl` with `mainImage` only, using the declared inputs and settings above. Don't declare them again.
4. Check the shader by eye: constant loop bounds; every setting used; no `texture()`; output in 0..1.
   Use a tone curve such as `1.0 - exp(-col)` if light can add up.
5. Optional: a `preview.jpg` (16:9). If you cannot render one, set a `thumb` gradient in the scene's main colours.
6. Test:
   * In the scene folder, Prostir+ picks the scene up by itself.
   * Choose it in *Personalize → Background → Scene* and try each setting.
   * Then read the log (`prostir.log`) for `does not compile` lines and fix any you find.
     Without access to the app, say that it is untested.
7. To deliver it as a file, zip the scene folder (`<id>.zip`).

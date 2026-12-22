<h1 align="center">Legion Ambient Keyboard</h1>

<p align="center">
  <b>Real-time screen → keyboard ambient lighting for the Lenovo Legion 5 Gen 11 24-zone RGB keyboard.</b><br>
  Games, movies, YouTube, Wallpaper Engine, the desktop: whatever is on screen lights up the keys.
</p>

<p align="center">
  <a href="https://github.com/Dyckduckgo/legion-ambient-kb/releases/latest"><img alt="Download the latest release" src="https://img.shields.io/github/v/release/Dyckduckgo/legion-ambient-kb?label=download&style=flat-square&color=22d3ee"></a>
  <img alt="Windows 11" src="https://img.shields.io/badge/Windows-11-0078D4?style=flat-square">
  <img alt=".NET Framework 4.8, built into Windows" src="https://img.shields.io/badge/.NET%20Framework-4.8%20(built%20in)-512BD4?style=flat-square">
  <img alt="Memory about 2 MB" src="https://img.shields.io/badge/memory-~2%20MB-34d399?style=flat-square">
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/github/license/Dyckduckgo/legion-ambient-kb?style=flat-square&color=818cf8"></a>
</p>

<p align="center">
  <img src="docs/images/hero-live-sync.jpg" alt="Live screen sync: a rainbow on screen, and the keyboard below showing the same rainbow as it is sent to the real keys" width="100%">
  <br>
  <sub>The built-in showcase during live screen sync: the keyboard reads the rainbow on screen in real time. The keyboard drawing mirrors the exact colours sent to the real keys.</sub>
</p>

## Highlights

- **Real time.** 60 keyboard updates per second, about 15 ms from a frame appearing on screen to the keys changing.
- **Tiny.** About 2 MB of memory and about 3% of one CPU core while the screen changes. Near zero on a still screen.
- **Works with everything on screen.** Games, video players, YouTube, Wallpaper Engine and HDR desktops.
- **Smart colour.** Each of the 24 zones reads the part of the screen directly above it. Vivid colours win over grey, and movie letterbox bars are ignored.
- **Visible in dark scenes too.** Dark mode, dark wallpapers and night scenes are lifted automatically, like a camera's auto-exposure, without changing their colours. Black stays black.
- **Netflix and other protected video handled.** Windows blacks out copy-protected video for every screen-capture tool. The app notices, switches to reacting to the movie's sound (or a soft glow), and goes back to the screen by itself when the video is gone.
- **Nothing to install.** A single small exe that lives in the tray. It builds with the C# compiler that ships inside Windows.
- **Showcase mode.** A 65-second full-screen demo, made for presenting the project.

| Measured on the Legion 5 Gen 11 (15AGP11) | |
|---|---|
| Memory (Task Manager "Memory" column) | **~2.4 MB** |
| CPU while the screen is changing (60 fps) | ~3% of one core (0.14% of the whole CPU) |
| CPU on a still screen | ~0 (it sleeps until the screen changes) |
| One full keyboard update (all 24 zones) | ~8 ms |
| Screen → keys (frame on screen to keyboard written) | ~15 ms |

## Supported keyboards

The app finds out by itself which kind of keyboard the laptop has.

| Keyboard | Laptops | Status |
|---|---|---|
| **24-zone** | Legion 5 / Pro 5 and similar, 2025 and newer | Tested on the Legion 5 Gen 11; reported working on the Legion Pro 5 Gen 10 |
| **Per-key**, newer | 2025 and newer | **Beta**, not tested on a real one yet |
| **Per-key**, older ("Spectrum") | Mostly Legion 7 / Pro 7 up to 2024 | **Beta**, not tested on a real one yet |
| **4-zone** | Many Legion 5 / 5 Pro, LOQ and IdeaPad Gaming models, 2020 to 2024 | **Beta**, not tested on a real one yet |
| White backlight only | | Not possible: there is no colour to control |

On a per-key keyboard, every key shows the colour of its own spot on screen: the back row is the top of the picture and the space bar the bottom. Untick **Each key shows its own spot on screen** in the tray menu for whole columns instead.

**Can you test a beta keyboard?** Run the app, watch a colourful video, and right-click the tray icon > **Create support report**. Post the report in an [issue](https://github.com/Dyckduckgo/legion-ambient-kb/issues) with a few words on how it looked. The report lists the laptop model, its lighting channels, the settings and the last log lines. It contains no names, file paths, serial numbers or screenshots.

For the older per-key and 4-zone keyboards:
- The Dynamic Lighting setup below is not needed.
- Close Lenovo Vantage, Legion Zone and Lenovo Legion Toolkit if the keys flicker or stop following the screen, because those apps set the same lights.
- Colours are sent up to 30 times a second.
- A 4-zone keyboard may not return to its own effect when the app exits. It then stays dim white; set your effect again with **Fn + Space** or Lenovo's app.

## How it works

```mermaid
flowchart LR
    A["Screen"] --> B["DXGI<br/>capture"] --> C["GPU<br/>128×80 grid"] --> D["Colour<br/>engine"] --> E["HID<br/>LampArray"] --> F["24-zone<br/>keyboard"]
```

1. **Capture.** DXGI Desktop Duplication runs on the GPU that drives the panel: the Radeon 880M in Hybrid mode, the RTX in dGPU mode, picked automatically. HDR desktops are supported.
2. **Shrink on the GPU.** A small shader averages the full frame down to a 128×80 grid in linear light. Only that 40 KB grid is copied to the CPU, never the full frame.
3. **Map to zones.** The keyboard reports its 24 zones as a single row with exact physical positions, from 9 mm to 324 mm. Each zone takes the slice of the screen directly above it. Colourful pixels get extra weight so the light isn't muddy, and letterbox/pillarbox bars are ignored.
4. **Boost dark scenes.** When the whole screen is dark, all zones are lifted by the same factor, so hues and the differences between zones stay the same. Darker scenes get a bigger lift but still end up darker than bright ones. A dark-mode page goes from about 3% to 17% LED brightness (34% on Strong), a dark wallpaper from about 13% to 35%; black and full brightness don't change.
5. **Output.** The colours go out as standard HID LampArray reports, the same protocol Windows Dynamic Lighting uses, with smoothing so they glide instead of flicker.

**When the screen can't be read.** Copy-protected video (Netflix, Prime Video, Disney+ and similar) appears black to every screen-capture tool, and Windows flags each frame where it did that. On those frames the app switches to the PC's sound, captured with WASAPI loopback (no microphone involved):
- Left and right audio light the left and right of the keyboard.
- Bass-heavy sound (explosions, drums) shifts the colours warm; bright, sharp sound shifts them cool.
- Bass hits send a wave of light out from the centre.
- In quiet scenes it settles into a slow ambient glow.

About 1.5 seconds after the protected video is gone, the app goes back to screen colours.

## Setup

### 1. One-time Windows setting (required for 2025 and newer laptops)

The keyboard firmware only shows these colours while **Dynamic Lighting is on**, and Legion Space's own lighting service must not be streaming over them.

**Settings → Personalization → Dynamic Lighting**
- **Use Dynamic Lighting on my devices**: **On**
- **Background light control**: drag **Dynamic Lighting Background Controller** to the **top**, above "Legion Lighting Controller"
- **Effects**: Solid Color

The app checks this setup and shows a tray notification if it's wrong, for example after a Windows or Legion Space update changes it. To get Legion Space's own effects back while the app is paused, move "Legion Lighting Controller" back to the top.

### 2. Run it

**Download:** get the `LegionAmbientKeyboard-vX.Y.Z.zip` file from the [latest release](https://github.com/Dyckduckgo/legion-ambient-kb/releases/latest), extract it anywhere and run `LegionAmbient.exe`. Windows may say *"Windows protected your PC"* because the exe isn't code-signed. Click **More info → Run anyway**.

**Or build it yourself:** double-click `build.cmd` (see [Building](#building)), then run `bin\LegionAmbient.exe`.

## Using it

<img src="docs/images/tray-menu.png" alt="The tray menu" align="right" width="290">

A small rainbow keyboard icon appears in the system tray (it may be inside the `^` overflow). Right-click it for:

- **Pause / Resume sync**. Paused hands the keyboard back to its own lighting.
- **Keyboard showcase**: the full-screen demo (see below).
- **React to sound instead of screen**: the keyboard follows the PC's sound all the time, ignoring the screen.
- **Copy-protected video (Netflix...)**: what to show while protected video is blacked out: **React to sound** (default), **Ambient glow** or **Go dark**. The first time it happens, a notification explains it.
- **Brightness**: 100 / 75 / 50 / 25 / 10 %
- **Boost dark scenes**: Off / Normal (default) / Strong. Try Strong if the keys look dim with dark mode or dark wallpapers.
- **Smoothing**: Fast / Normal / Smooth
- **Screen area**: whole screen, top half, middle band or bottom half
- **Colour style**: Vivid (default) or Natural (exact average)
- **Update rate**: 30 / 60 / 120 fps
- **Each key shows its own spot on screen**: only on per-key keyboards (see [Supported keyboards](#supported-keyboards)).
- **Start with Windows**
- **Create support report**: a text file for getting a keyboard supported or fixed. It opens in Notepad; you decide whether to send it.
- **Reconnect keyboard**, **Edit settings file**, **Open log**, **Windows Dynamic Lighting settings**
- **Exit** hands the keyboard back to its own lighting.

All options live in `bin\LegionAmbient.ini`, which is commented. Edits apply within about 2 seconds, with no restart. Extras there: `boost` (`off` / `normal` / `strong`), `gamma`, `saturation`, `whiteBalance`, `minBrightness` (keeps keys faintly lit on black scenes), `spread`, `mirror`, `eachKey`, `protectedVideo` (`sound` / `glow` / `dark`), `soundOnly`, and `keyboard` (`auto` / `lamparray` / `perkey` / `4zone`) in case a keyboard is detected wrongly.

<br clear="right">

## Keyboard showcase

A full-screen presentation of about 65 seconds, built for showing the project to someone. Start it from the tray menu (**Keyboard showcase**) or with `LegionAmbient.exe --showcase`. Live sync pauses while it runs and resumes by itself afterwards.

<table>
  <tr>
    <td width="50%"><img src="docs/images/showcase-zones.jpg" alt="Zones act"><br><sub><b>Zones</b>: the 24 zones switch on one by one, left to right</sub></td>
    <td width="50%"><img src="docs/images/showcase-colour.jpg" alt="Colour act"><br><sub><b>Colour</b>: red, green, blue and white wipe across the keyboard</sub></td>
  </tr>
  <tr>
    <td><img src="docs/images/showcase-motion.jpg" alt="Motion act"><br><sub><b>Motion</b>: a comet bounces between the edges, its tail stretching with speed</sub></td>
    <td><img src="docs/images/showcase-wave.jpg" alt="Wave act"><br><sub><b>Wave</b>: a rainbow scrolling across, every frame calculated live</sub></td>
  </tr>
  <tr>
    <td><img src="docs/images/showcase-ripple.jpg" alt="Ripple act"><br><sub><b>Ripple</b>: coloured ripples spreading from different points</sub></td>
    <td><img src="docs/images/showcase-finish.jpg" alt="Finish act"><br><sub><b>Finish</b>: back to normal live sync after a rainbow fade-out</sub></td>
  </tr>
</table>

**Live screen sync** is the part that shows what the app really does. The window plays four test scenes: a split screen, a moving bar of light, a scrolling rainbow and drifting colour blobs. The keyboard follows them through screen capture, exactly as it does with games and video.

<table>
  <tr>
    <td width="50%"><img src="docs/images/live-split-screen.jpg" alt="Live sync: split screen"><br><sub>Split screen: each half of the keyboard takes the colour above it</sub></td>
    <td width="50%"><img src="docs/images/live-ambient-scene.jpg" alt="Live sync: ambient scene"><br><sub>Ambient scene: soft moving colours, like an animated wallpaper</sub></td>
  </tr>
</table>

| Act | What the keyboard does |
|---|---|
| 1 Intro | light opens out from the centre into a cyan → violet glow |
| 2 Zones | the 24 zones switch on one by one, each its own colour |
| 3 Colour | red, green, blue and white wipe across the keyboard |
| 4 Motion | a comet bounces between the edges |
| 5 Wave | a scrolling rainbow |
| 6 Breathe | slow, eased breathing with shifting hue |
| 7 Ripple | coloured ripples spreading from different points |
| 8 Screen sync | **the real pipeline, live**: four test scenes on screen, followed by the keyboard |
| 9 Finish | rainbow fade-out, then normal live sync |

**On screen:**
- **The keyboard drawing** mirrors the exact colours sent to the real keyboard, frame by frame.
- **The stats at the top right** are measured live:
  - **Updates / s**: complete keyboard updates per second, target 60.
  - **HID write**: how long one 24-zone update takes, about 8 ms.
  - **Screen → keys** (during screen sync): from a frame appearing on screen to its colours being written to the keyboard, about 15 ms.

**Controls** (a presentation clicker works too):

| Key | Action |
|---|---|
| → or Page Down | next act |
| ← or Page Up | previous act |
| Space | pause or resume |
| Home | restart |
| Esc | exit |

The mouse pointer hides itself after a moment. A dim room makes the keyboard pop.

## Good to know

- **Copy-protected video.** Netflix, Prime Video, Disney+, rented YouTube movies and similar appear black to every screen-capture tool, so the keyboard can't follow their picture. It reacts to their sound instead (see [When the screen can't be read](#how-it-works)). Regular YouTube, local video players (VLC, mpv, MPC), games and Wallpaper Engine are not protected and sync normally.
  - If you'd rather have screen colours for these too: in Chrome or Edge, turning off *Settings → System → "Use graphics acceleration when available"* often makes them play through a path Windows doesn't black out, at lower video quality. The Netflix and Prime desktop apps have no such option.
- **Lock screen and UAC prompts.** Windows hides these from capture. If capture is unavailable for more than 3 seconds, the keyboard goes back to its own lighting, and sync resumes by itself once the desktop is back.
- **HDR on/off, resolution or display changes.** Handled automatically; the capture re-initialises in well under a second.
- **Sleep/resume and GPU mode switches (Hybrid ↔ dGPU).** The app is built to reconnect to the keyboard and screen after these. If the lights ever stay stuck, use **Reconnect keyboard** in the tray menu.
- **Multiple monitors.** It follows the primary display. Set `monitor=2` (and so on) in the ini to pick another one.

## Building

Double-click `build.cmd`, or run:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This produces `bin\LegionAmbient.exe` and its `.exe.config`. If the app is running, exit it from the tray first. Nothing needs installing: the build uses the C# compiler and WPF that ship with the .NET Framework inside Windows. Only the showcase window loads WPF, as a separate process, so the tray app stays at about 2 MB.

## Diagnostics

- `LegionAmbient.exe --probe` makes no lighting changes. It writes `diagnostics.txt` and `diagnostics-grid.bmp`:
  - `diagnostics.txt` lists the keyboard zones and the Dynamic Lighting state.
  - It records a 3-second screen capture test, the current zone colours with your settings, and how bright they are at each boost level.
  - It records a 3-second sound test: loudness, left/right, bass hits, warmth, and the colours sound mode would show.
  - `diagnostics-grid.bmp` is what the keyboard "sees" on screen.
- `LegionAmbient.exe --test 20` cycles red, green, blue and white, runs a light from left to right, then shows a rainbow, for 20 s.
- `tools\test-pattern.ps1` plays a 22-second full-screen pattern for checking live sync while the app is running.

## Project layout

```
src\LightDevice.cs      what every kind of keyboard has in common, and which one to use
src\LampArray.cs        HID LampArray driver, 2025 and newer (layout discovered from the device and verified)
src\PerKeyDevice.cs     older per-key keyboards (Lenovo Spectrum protocol)
src\FourZoneDevice.cs   4-zone keyboards
src\ScreenCapture.cs    DXGI duplication + GPU downscale shader (SDR and HDR)
src\ColorEngine.cs      screen grid -> 24 zone colours, black-bar detection, colour shaping, dark-scene boost
src\Engine.cs           capture/colour/keyboard loop, smoothing, recovery, protected-video switch
src\AudioMeter.cs       WASAPI loopback: loudness, left/right, bass/treble balance, bass hits
src\SoundLight.cs       sound-reactive light and ambient glow
src\Tray.cs             Win32 tray icon and menu (no WinForms, to keep memory low)
src\Config.cs           ini settings
src\Program.cs          entry point, logging, Dynamic Lighting setup check, diagnostics
src\Showcase.cs         showcase timeline, keyboard effects and the 60 Hz light thread
src\ShowcaseWindow.cs   showcase window (WPF): stage, live test scenes, keyboard mirror, stats
docs\images\            screenshots used in this README
```

## Credits

The older keyboards' protocols were worked out by the people behind [Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit), [L5P-Keyboard-RGB](https://github.com/4JX/L5P-Keyboard-RGB) and [LegionDynamicLighting](https://github.com/hemiipatu/LegionDynamicLighting). This app contains none of their code, only its own implementation of what they documented.

## License

[MIT](LICENSE)

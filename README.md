# Legion Ambient Keyboard

Real-time screen → keyboard ambient lighting for the **Lenovo Legion 5 Gen 11 (15AGP11)** 24-zone RGB keyboard.
Anything on screen drives it: games, movies, YouTube, Wallpaper Engine, the desktop.

It is a tiny tray app with no installer and no dependencies. It builds with the C# compiler that ships inside Windows.

| | Measured on this laptop |
|---|---|
| Memory (Task Manager "Memory" column) | **~2.3 MB** |
| Working set | ~6 MB |
| CPU while the screen is changing (60 fps) | ~3 % of one core (0.14 % of the whole CPU) |
| CPU on a static screen | ~0 (it sleeps until the screen changes) |
| Keyboard update (all 24 zones) | ~8 ms |

## How it works

1. **Capture**: DXGI Desktop Duplication on the GPU that drives the panel (the Radeon 880M in Hybrid mode, the RTX in dGPU mode, picked automatically). HDR desktops are supported.
2. **Shrink on the GPU**: a small shader averages the 2560×1600 frame down to a 128×80 grid in linear light. Only that grid (40 KB) is copied to the CPU, never the full frame.
3. **Map to zones**: the keyboard reports its 24 zones as a single row with exact physical positions (9 mm to 324 mm). Each zone takes the slice of the screen directly above it. Colourful pixels get extra weight so the light isn't muddy, and movie letterbox/pillarbox bars are ignored.
4. **Output**: standard HID LampArray reports, the same protocol Windows Dynamic Lighting uses, with smoothing so colours glide instead of flicker.

## One-time Windows setting (important)

The keyboard firmware only shows these colours while **Dynamic Lighting is on**, and Legion Space's own lighting service must not be streaming over them:

**Settings → Personalization → Dynamic Lighting**
- **Use Dynamic Lighting on my devices**: **On**
- **Background light control**: drag **Dynamic Lighting Background Controller** to the **top**, above "Legion Lighting Controller"
- **Effects**: Solid Color

The app checks this setup and shows a tray notification if it's wrong, for example after a Windows or Legion Space update changes it.
To get Legion Space's own lighting effects back while the app is paused, move "Legion Lighting Controller" back to the top.

## Using it

Build it once (double-click `build.cmd`, see [Building](#building)), then run `bin\LegionAmbient.exe`. A small rainbow keyboard icon appears in the tray (it may be inside the `^` overflow). Right-click it for:

- **Pause / Resume sync**. Paused hands the keyboard back to its own lighting.
- **Keyboard showcase**: the full-screen demo described below.
- **Brightness**: 100 / 75 / 50 / 25 / 10 %
- **Smoothing**: Fast / Normal / Smooth
- **Screen area**: whole screen, top half, middle band or bottom half
- **Colour style**: Vivid (default) or Natural (exact average)
- **Update rate**: 30 / 60 / 120 fps
- **Start with Windows**
- **Edit settings file**, **Open log**, **Reconnect keyboard**, **Windows Dynamic Lighting settings**
- **Exit** hands the keyboard back to its own lighting.

All options live in `bin\LegionAmbient.ini`, which is commented. Edits apply within about 2 seconds, with no restart needed. Useful extras there: `gamma`, `saturation`, `whiteBalance`, `minBrightness` (keeps keys faintly lit on black scenes), `spread` and `mirror`.

## Keyboard showcase

A full-screen presentation of about 65 seconds that demonstrates the keyboard and the screen sync, built for showing the project to someone. Start it from the tray menu (**Keyboard showcase**) or with `LegionAmbient.exe --showcase`. Live sync pauses while it runs and resumes by itself afterwards.

| Act | What the keyboard does |
|---|---|
| 1 Intro | light opens out from the centre into a cyan → violet glow |
| 2 Zones | the 24 zones switch on one by one, left to right, each its own colour |
| 3 Colour | red, green, blue and white wipe across the keyboard |
| 4 Motion | a comet bounces between the edges, its tail stretching with speed |
| 5 Wave | a scrolling rainbow |
| 6 Breathe | slow, eased breathing with shifting hue |
| 7 Ripple | coloured ripples spreading from different points |
| 8 Screen sync | **the real pipeline, live.** The window shows four test scenes (split screen, a moving bar of light, a scrolling rainbow, drifting colour blobs) and the keyboard follows them through screen capture, exactly as it does with games and video |
| 9 Finish | rainbow fade-out, then the keyboard goes back to normal live sync |

What's on screen:
- **The on-screen keyboard** mirrors the exact colours being sent to the real keyboard, frame by frame.
- **The stats at the top right** are measured live:
  - **Updates / s**: complete keyboard updates per second. The target is 60.
  - **HID write**: how long one 24-zone update takes over USB, about 8 ms.
  - **Screen → keys** (during screen sync): the time from a frame appearing on screen to its colours being written to the keyboard, about 15 ms.

Controls (a presentation clicker works too):

| Key | Action |
|---|---|
| → or Page Down | next act |
| ← or Page Up | previous act |
| Space | pause or resume |
| Home | restart |
| Esc | exit |

The mouse pointer hides itself after a moment.

Tip for a demo: a dim room makes the keyboard pop.

## Good to know

- **DRM video**: Netflix, Prime Video and similar in Edge/Chrome with hardware DRM appear black to every screen-capture tool, so the keyboard goes dark there. YouTube, local video players (VLC, mpv, MPC), games and Wallpaper Engine all work.
- **Lock screen / UAC prompts**: Windows hides these from capture. If capture is unavailable for more than 3 seconds, the keyboard goes back to its own lighting, and sync resumes by itself once the desktop is back.
- **HDR on/off, resolution or display changes**: handled automatically; the capture re-initialises in well under a second. Tested on this laptop.
- **Sleep/resume and switching GPU mode (Hybrid ↔ dGPU)**: the app reconnects to the keyboard and screen after these. The code handles them, but they haven't been tested on this machine yet. If the lights ever stay stuck, use **Reconnect keyboard** in the tray menu.
- **Multiple monitors**: follows the primary display. Set `monitor=2` and so on in the ini to pick another one.

## Building

Double-click `build.cmd`, or run:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Output: `bin\LegionAmbient.exe` (+ `.exe.config`). Exit the running app from the tray first.

The showcase window uses WPF, which is part of the same in-box .NET Framework. Only the showcase process loads it; the tray app stays at about 2 MB.

## Diagnostics

- `LegionAmbient.exe --probe` makes no lighting changes. It writes `diagnostics.txt` (keyboard zones, Dynamic Lighting state, a 3-second capture test, current zone colours) and `diagnostics-grid.bmp` (what the keyboard "sees").
- `LegionAmbient.exe --test 20` cycles red/green/blue/white, runs a light left→right, then a rainbow, for 20 s.
- `tools\test-pattern.ps1` is a 22-second full-screen pattern for checking the live sync (run it while the app is running).

## Files

```
src\LampArray.cs      HID LampArray driver (layout discovered from the device and verified)
src\ScreenCapture.cs  DXGI duplication + GPU downscale shader (SDR and HDR)
src\ColorEngine.cs    screen grid -> 24 zone colours, black-bar detection, colour shaping
src\Engine.cs         capture/colour/keyboard loop, smoothing, recovery
src\Tray.cs           Win32 tray icon and menu (no WinForms, to keep memory low)
src\Config.cs         ini settings
src\Program.cs        entry point, logging, Dynamic Lighting setup check, diagnostics
src\Showcase.cs       showcase timeline, keyboard effects, and the 60 Hz light thread (incl. the live capture part)
src\ShowcaseWindow.cs showcase window (WPF): stage, live test scenes, on-screen keyboard mirror, stats, timeline
```

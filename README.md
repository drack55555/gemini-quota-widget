# Gemini Quota Widget

A lightweight, cyberpunk-styled **Windows desktop liquid plasma widget** that tracks your live **Google Antigravity / Gemini** quota in real time—without having to open Antigravity to check it.

<p align="center">
  <img src="assets/preview.png" alt="Gemini Quota Widget Preview" width="220" />
</p>

## Features

- **Cyberpunk Plasma Core UI**
  - Chamfered dark-armor containment chamber with glowing corner reticle brackets, top emitter cap, tactical background grid, calibration tick marks, CRT micro-scanlines, and a sweeping holographic scan beam.
  - Smooth 60 FPS dual-layer animated plasma waves with rising pixel micro-bubbles and slosh physics when you drag the widget around your screen.
  - RGB chromatic-offset percentage readout (`Consolas`) and adaptive neon palettes:
    - **> 85%:** Electric acid mint (`#00FFB3`)
    - **55–85%:** Neon cyan (`#00F0FF`) with magenta accents (`#FF2A6D`)
    - **25–55%:** Cyber gold / amber (`#FCEE0A`)
    - **< 25%:** Alert crimson / magenta (`#FF2A6D`)
- **Dual Quota at a Glance**
  - Main plasma core displays your active quota (**5-Hour** or **Weekly**).
  - Bottom **10-segment LED bar** continuously displays the secondary quota bucket.
  - Hover HUD popup shows exact percentages, progress bars, and live reset countdown timers.
- **Official Data Source**
  - Asynchronously polls the official `agy usage --json` CLI command every 60 seconds (no console window flash, auto-refreshes shortly after a reset window passes).
  - Zero private API probing or hardcoded credentials.
- **Non-Intrusive Desktop Overlay**
  - Always-on-top overlay by default (`WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`)—stays out of Alt+Tab and never steals focus.
  - Optional **Click-Through Lock** so clicks pass right through to apps underneath.
  - Global **`Ctrl + Alt + G`** hotkey to toggle Click-Through Lock anytime.
  - Persistent settings & position saved in `%APPDATA%\GeminiLiquidWidget\config.json`.
- **Tiny & Zero External Dependencies**
  - Pure C# + WPF compiled directly with the built-in Windows .NET Framework 4.x compiler (`csc.exe`).
  - No Python, Node, NuGet packages, or installers required.

## Controls

| Action | Behavior |
| :--- | :--- |
| **Drag** | Move widget anywhere across monitors (with liquid slosh reaction) |
| **Single-click** | Switch main plasma view between **5-Hour (`5H`)** and **Weekly (`WK`)** |
| **Double-click** | Force an immediate quota refresh |
| **Hover** | Open the cyberpunk HUD card with exact % and live reset countdown |
| **Right-click** *(or system tray icon)* | Switch bucket, Refresh Now, Preview Drain/Fill, Always on Top, Click-Through Lock, Size (`108×143` / `140×185` / `180×238`), Opacity (`55%–100%`), Start with Windows, Reset Position, Exit |
| **`Ctrl + Alt + G`** | Global hotkey to lock / unlock Click-Through mode |

## Requirements

- Windows 10 / 11 with .NET Framework 4.x (built into Windows)
- [Google Antigravity CLI (`agy`)](https://antigravity.google) installed and signed in (`agy usage --json` must work in your terminal)

## Build & Run

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
.\GeminiLiquidWidget.exe
```

## License

[MIT](LICENSE)

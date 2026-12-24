# Gemini Quota Widget

A lightweight, **borderless neon liquid-wave desktop widget** for Windows that tracks your live **Google Antigravity / Gemini** quota in real time—without having to open Antigravity to check it.

<p align="center">
  <img src="assets/preview.png" alt="Gemini Quota Widget Preview" width="220" />
</p>

## Features

- **Borderless Living Neon Waves**
  - Zero boxes, frames, or hard edges: 3 overlapping multi-harmonic translucent wave sheets float directly in open air with wide feathered left/right edges, curved zero-gravity underside, rising glowing micro-bubbles, evaporating crest droplets, and slosh physics when dragged.
  - Pure **zero-blue neon palette** that adapts automatically to your remaining quota:
    - **> 60%:** Neon lime → acid green → electric mint (`#39FF14` / `#CCFF00` / `#00FF87`)
    - **30–60%:** Hot neon magenta → electric pink → neon violet (`#FF1CF7` / `#FF0080` / `#9D00FF`)
    - **< 30%:** Laser neon red → radioactive orange → hot pink (`#FF1744` / `#FF5500` / `#FF006E`)
- **Crystal-Clear Dual Quota Readout**
  - Large `%` rides the live wave crest with a crisp lime/magenta chromatic edge and clean rim shadow (readable on both light and dark wallpapers).
  - Compact high-contrast **micro-pill** beneath the wave (`● 5H · WK 45%`) keeps both buckets readable at small font sizes above a matching gradient progress hairline.
  - Hovering opens a compact opaque dark **HUD card** (`204 px`) showing exact percentages, gradient bars, and live reset countdown timers—plus subtle hover-only calibration dots (`25% / 50% / 75% / 100%`).
- **Automatic Fullscreen & Borderless Game Handling**
  - Enabled by default (`Auto-Hide in Fullscreen / Games`).
  - Uses Win32 `SHQueryUserNotificationState` (`QUNS_RUNNING_D3D_FULL_SCREEN` / `QUNS_PRESENTATION_MODE`) for exclusive fullscreen games and a chrome-less `GetWindowRect` / `WS_CAPTION | WS_THICKFRAME` check for borderless windowed games and fullscreen videos (YouTube, Netflix, VLC, F11)—works accurately even when the Windows taskbar is set to **Auto-Hide**.
  - Multi-monitor aware: only hides if the fullscreen app is on the same monitor as the widget.
  - Pauses the 60 FPS animation loop while hidden to save GPU/CPU/battery, and smoothly restores the widget when you exit fullscreen or Alt+Tab back.
- **Official Data Source**
  - Asynchronously polls the official `agy usage --json` CLI command every 60 seconds (no console window flash, auto-refreshes shortly after a reset window passes).
  - Zero private API probing or hardcoded credentials.
- **Non-Intrusive & Safe Recovery**
  - Always-on-top overlay by default (`WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`)—stays out of Alt+Tab and never steals focus.
  - Optional **Click-Through Lock** with global **`Ctrl + Alt + G`** hotkey.
  - **`Show / Bring to Front`** in the system tray menu (and tray icon double-click) always restores `Topmost`, Z-order (`SetWindowPos(HWND_TOPMOST)`), safe opacity, and on-screen bounds.
  - Persistent settings saved in `%APPDATA%\GeminiLiquidWidget\config.json`.
- **Tiny & Zero External Dependencies**
  - Pure C# + WPF compiled directly with the built-in Windows .NET Framework 4.x compiler (`csc.exe`).
  - No Python, Node, NuGet packages, or installers required.

## Controls

| Action | Behavior |
| :--- | :--- |
| **Drag** | Move widget anywhere across monitors (with liquid slosh reaction) |
| **Single-click** | Switch main wave view between **5-Hour (`5H`)** and **Weekly (`WK`)** |
| **Double-click** | Force an immediate quota refresh |
| **Hover** | Open the compact HUD card with exact % and live reset countdown |
| **Right-click** *(or system tray icon)* | Show / Bring to Front, switch bucket, Refresh Now, Preview Drain/Fill, Always on Top, Auto-Hide in Fullscreen / Games, Click-Through Lock, Size (`136×118` / `164×143` / `208×181`), Opacity (`55%–100%`), Start with Windows, Reset Position, Exit |
| **Double-click tray icon** | Immediately restore widget on top and visible on-screen |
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

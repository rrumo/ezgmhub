# ezgmhub

English | [한국어](README.ko.md)

**A lightweight native Windows gaming hub, in-game quick-menu overlay, and handheld performance companion.**

`ezgmhub` (`v0.0.2`) pairs a native .NET 8 WPF/WebView2 host with a fast React + TypeScript interface. It brings a unified game launcher, real-time performance HUD, capture & instant replay, controller-first navigation, and safe PawnIO-based hardware control to Windows PCs and AMD Ryzen handhelds.

---

## What's new in 0.0.2

The Quick Menu releases its WebView after 20 seconds out of sight. An idle Home page can also release its renderer after 30 seconds in the tray or minimized. Returning may take a moment while the page reloads with the last selected game. Open settings, searches, dialogs and pending requests keep the page in memory.

The library now opens from the top toolbar. This release also fixes instant replay exports, preserves source recordings when an export fails and validates backups before scheduling a restore.

[Download the Windows x64 portable ZIP](https://github.com/rrumo/ezgmhub/releases/download/v0.0.2/ezgmhub_v0.0.2.zip). Exit the previous version, extract the full archive to a new folder and run `ezgmhub.exe`. Existing settings remain under `%LOCALAPPDATA%\ezgmhub`.

## Key Features

- **Unified Game Library** — Auto-discovers installed games from Steam, Epic Games, Xbox / Game Pass, GOG, Battle.net, and desktop shortcuts. Supports custom covers/heroes, collections, playtime history, per-game profiles, and Spotlight quick search.
- **In-Game Quick-Menu & HUD** — Slide-out overlay for TDP presets, thermal/battery targets, brightness, volume, Bluetooth audio switching, macros, virtual keyboard/touchpad, and Magpie upscaling. Includes a lightweight ETW/RTSS FPS & frametime HUD.
- **Safe Handheld Performance Control** — Adjusts Ryzen SMU TDP, fan curves, battery charge limits/bypass, and RGB lighting through signed **PawnIO** modules (with `libryzenadj.dll` fallback). No unsigned kernel drivers (`inpoutx64` removed).
- **Per-Game Auto-Tune** — Learns per-game TDP, refresh rate, and FPS cap targets on battery vs. AC power, plus wake-up recovery after sleep/hibernate.
- **Capture & Instant Replay** — One-tap screenshots, hardware-accelerated video recording (AMD AMF / Intel QSV / x264 via FFmpeg), and rolling instant replay clips.
- **Controller & Touch First** — Full XInput UI navigation, automatic desktop mouse mode (switches back to gamepad automatically in games), customizable button chords, macros, and touchscreen edge gestures.

## Design & Localization Highlights

- **Monochrome Dark & Light Modes** — High-contrast, distraction-free monochrome palette in both Dark and Light appearances, paired with customizable quick-menu opacity and a Reduce Motion toggle.
- **Built-in English & Korean (`EN` / `KO`)** — Instant bilingual UI switching with bundled `Pretendard` webfonts for crisp Latin and Korean legibility on both handheld and desktop displays.

---

## Supported Hardware Matrix

| Capability | AYANEO 2 / AMD Ryzen Handhelds | Universal Windows 10/11 PCs |
| :--- | :---: | :---: |
| Game library, collections, playtime & Spotlight | Full | Full |
| Quick-menu overlay, HUD (ETW/RTSS), display & audio | Full | Full |
| XInput navigation, desktop mouse mode & macros | Full | Full |
| Screenshots, FFmpeg recording & instant replay | Full | Full |
| Magpie upscaling integration | Full | Full |
| Touch edge gestures & virtual keyboard/touchpad | Full | Touch-capable PCs |
| Ryzen SMU TDP & thermal limits (PawnIO / `libryzenadj`) | Full | Supported AMD Ryzen APUs |
| EC fan curves, charge limit/bypass, RGB & hardware keys | Full (AYANEO 2 EC) | Gracefully disabled |

> On non-handheld PCs or systems without PawnIO installed, hardware-specific EC/SMU panels degrade cleanly without crashing or blocking launcher features.

---

## Requirements

### Runtime
- **OS:** Windows 10 (build 19041+) or Windows 11 (64-bit)
- **.NET 8 Desktop Runtime:** Included in self-contained release builds (`dist/ezgmhub_v<ver>.zip`); required separately only for framework-dependent builds
- **Microsoft Edge WebView2 Runtime:** Pre-installed on Windows 11 and modern Windows 10 systems

### Optional Integrations
- **[PawnIO](https://github.com/namazso/PawnIO):** Recommended for Ryzen SMU TDP control and AYANEO EC fan/RGB/charge management (compatible with Windows Memory Integrity / HVCI)
- **FFmpeg:** Required for video recording and instant replay (auto-detected on `PATH` or configured in settings)
- **[Magpie](https://github.com/Blinue/Magpie):** Optional upscaling integration (FSR, NIS, Lanczos, Anime4K, Nearest)
- **RTSS (RivaTuner Statistics Server):** Optional frame-rate cap and telemetry integration

---

## Building from Source

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`net8.0-windows10.0.19041.0`)
- [Node.js 20+](https://nodejs.org/) (with `npm`)
- [Python 3.10+](https://www.python.org/) (for `scripts/release.py`)

### Unified Build Script (Recommended)

```powershell
# Full build (React frontend + self-contained win-x64 .NET publish)
python scripts/release.py

# Build and package portable zip -> dist/ezgmhub_v0.0.2.zip
python scripts/release.py --zip
python scripts/verify_release.py dist/ezgmhub_v0.0.2.zip

# Fast backend-only rebuild (skip npm run build)
python scripts/release.py --skip-frontend

# Frontend-only rebuild into src/EzgmHub.App/wwwroot
python scripts/release.py --frontend-only

# Build + automated QA (--self-test, --diag, --qa-keys, --qa-live)
python scripts/release.py --test --qa-keys --qa-live
```

### Manual Steps

```powershell
# 1. Build frontend into src/EzgmHub.App/wwwroot
cd src/frontend
npm ci
npm run build

# 2. Publish Windows x64 app
cd ../EzgmHub.App
dotnet publish EzgmHub.App.csproj -c Release -r win-x64 --self-contained true -o ../../dist/ezgmhub_v0.0.2
```

---

## Default Controls

### Global Keyboard Hotkeys

| Action | Default Shortcut |
| :--- | :--- |
| Toggle Quick-Menu Sidebar | `Ctrl + Alt + A` |
| Toggle Main Hub | `Ctrl + Alt + H` |
| Start / Stop Recording | `Ctrl + Alt + R` |
| Save Instant Replay | `Ctrl + Alt + S` |
| Take Screenshot | `Ctrl + Alt + P` |
| Toggle Virtual Keyboard | `Ctrl + Alt + K` |
| Toggle Desktop Mouse Mode | `Ctrl + Alt + M` |

### Gamepad (XInput)

| Input | Default Action |
| :--- | :--- |
| D-Pad / Left Stick | Navigate UI (or move cursor in Desktop Mouse Mode) |
| `A` / `B` | Confirm / Back |
| `LB` / `RB` | Switch sections or tabs |
| Hold `LB + RB + Start` (0.7s on desktop) | Toggle Desktop Mouse Mode |

### AYANEO Hardware Buttons

| Button | Short Tap | Hold (0.55s) |
| :--- | :--- | :--- |
| `AYA` | Toggle Quick-Menu Sidebar | Toggle Main Hub |
| `Small (Home)` | Show Desktop | Toggle Main Hub |
| `LC` | Take Screenshot | Start / Stop Recording |
| `RC` | Toggle On-Screen Keyboard | Toggle Virtual Touchpad |
| `=` (Equals) | Open Spotlight | Open Task Manager |

### Touch Edge Gestures

| Edge Swipe | Default Action |
| :--- | :--- |
| Right Edge | Toggle Quick-Menu Sidebar |
| Left Edge | Back / Spotlight (Screenshot while in-game) |
| Top Edge | Open Spotlight |
| Bottom Edge | Toggle On-Screen Keyboard |

All hotkeys, button mappings, and edge gestures can be customized inside **Settings**.

---

## Migrating from Legacy Setups

- **Configuration & Logs:** `ezgmhub` stores its settings and logs in `%LOCALAPPDATA%\ezgmhub\` (`config.json`) and saves captures to `%USERPROFILE%\Videos\ezgmhub\` by default.
- **Importing Legacy Config:** If you previously used an older local configuration (such as `%LOCALAPPDATA%\AYANova\config.json`), you can copy `config.json` into `%LOCALAPPDATA%\ezgmhub\config.json` before launching; `ezgmhub` automatically sanitizes and migrates older config fields on startup.
- **Driver Transition:** Legacy `inpoutx64` support was removed for security and HVCI compatibility. Install **PawnIO** to enable hardware TDP, fan curve, charge limit, and RGB control.

---

## Contributing

Contributions, bug reports, and hardware compatibility feedback are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for development setup and pull request guidelines.

## License & Third-Party Credits

`ezgmhub` is released under the [MIT License](LICENSE).
Third-party licenses and upstream source attributions (PawnIO, RyzenAdj, LibreHardwareMonitor, HidSharp, NAudio, WebView2, TraceEvent, Pretendard, React, Vite, Lucide) are documented in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

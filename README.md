<h1 align="center"><img src="src/frontend/public/favicon.svg" width="38" height="38" align="absmiddle" alt=""> ezgmhub</h1>

<p align="center">
  <strong>A controller-first game launcher for Windows handhelds and PCs.</strong><br>
  Scan Steam, Epic, GOG, Xbox, EA, Ubisoft, and Battle.net libraries. Open the Quick Menu in-game and save the last 30 seconds of play.
</p>

<p align="center">
  <a href="https://github.com/rrumo/ezgmhub/releases/latest"><img src="https://img.shields.io/github/v/release/rrumo/ezgmhub?label=release" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/rrumo/ezgmhub" alt="MIT license"></a>
  <a href="https://github.com/rrumo/ezgmhub/actions/workflows/windows.yml"><img src="https://github.com/rrumo/ezgmhub/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows build"></a>
</p>

<p align="center">
  <a href="https://github.com/rrumo/ezgmhub/releases/latest"><strong>Download Latest Release</strong></a> ·
  <a href="https://rrumo.github.io/ezgmhub/">Showcase</a> ·
  <a href="https://github.com/rrumo/ezgmhub/releases/download/v0.0.2/ezgmhub_v0.0.2.zip">v0.0.2 ZIP</a> ·
  <a href="docs/controls.md">Controls</a> ·
  <a href="README.ko.md">한국어</a>
</p>

<p align="center">
  <a href="docs/images/home-en.png"><img src="docs/images/home-en.png" width="74%" alt="Home with the game carousel, playtime and controller prompts"></a><a href="docs/images/sidebar-en.png"><img src="docs/images/sidebar-en.png" width="25.1%" alt="Quick Menu showing game performance and handheld controls"></a>
  <br><sub>Home and Quick Menu in demo mode. Playtime and sensor readings are simulated. Game artwork belongs to its respective owners.</sub>
</p>

## Features

- **Controller-first library.** Scans Steam and Epic Games first, then GOG, Ubisoft Connect, Xbox, EA, and Battle.net. Detection depends on how each game was installed. Games still use their original launchers and accounts.
- **In-game Quick Menu.** Press `Ctrl + Alt + A` to open the Quick Menu. Switch audio outputs or bring up the on-screen keyboard. The HUD shows FPS and frame times.
- **Per-game TDP optimization.** On compatible hardware, Auto Optimization learns separate power limits for each game on battery and AC power.
- **Instant replay.** Install FFmpeg, turn on **Capture → Replay Buffer**, then press `Ctrl + Alt + S` to save the last 30 seconds by default.

## Get started

Use Windows 11 or Windows 10 build 19041 or later on x64. The ZIP includes .NET 8. The interface needs the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).

1. If ezgmhub is running, exit it from the system tray. Extract the entire [portable ZIP](https://github.com/rrumo/ezgmhub/releases/download/v0.0.2/ezgmhub_v0.0.2.zip) to a new folder and run `ezgmhub.exe`.
2. Select a game on Home and press `A`. Missing a game? Drop its executable (`.exe`) or shortcut (`.lnk`) onto the window.
3. Press `Ctrl + Alt + A` in a game to open the Quick Menu. Use `Ctrl + Alt + H` to bring the hub back.

> [!NOTE]
> Automatic optimization is on by default on supported devices. Starting a game or plugging in can change performance settings. Review **Performance → Auto Optimization** on first launch.

## From library to replay

**Find your games.** ezgmhub scans Steam and Epic Games first, then looks for GOG, Ubisoft Connect, Xbox, EA and Battle.net titles. Detection depends on how each game was installed. Games still use their original launchers and accounts.

**Adjust settings in-game.** Switch audio outputs or bring up the on-screen keyboard from the Quick Menu. The HUD shows FPS and frame times. On compatible hardware, the optimizer learns separate power limits for each game on battery and AC power.

**Save a moment.** Press `Ctrl + Alt + P` for a screenshot. For video and instant replay, install FFmpeg. Turn on **Capture → Replay Buffer** each time you start the app, then press `Ctrl + Alt + S` to save the last 30 seconds by default.

## What works on your device

| Feature | Requirements |
| --- | --- |
| Library, search, play history and screenshots | Windows x64 with WebView2. English and Korean, light and dark themes |
| Controller navigation and edge swipes | An XInput controller and a touchscreen, respectively |
| Recording and replay | [FFmpeg](https://ffmpeg.org/download.html). Put `ffmpeg.exe` and `ffprobe.exe` in the app’s `tools` folder or on your Windows `PATH` |
| Power limits (TDP) and thermal controls | A supported AMD Ryzen APU with [PawnIO](https://github.com/namazso/PawnIO) or a compatible RyzenAdj setup |
| Fan curves, charge limits, RGB and hardware buttons | Designed around AYANEO 2. Fan, charging and lighting controls depend on firmware and PawnIO support |

Optional integrations include [Magpie](https://github.com/Blinue/Magpie) for upscaling and RTSS for frame limiting.

## FAQ

<details>
<summary>Why does Home take a moment to reopen?</summary>

In v0.0.2, the Quick Menu releases its web view 20 seconds after it closes. An idle Home page can release its renderer after about 30 seconds minimized or in the tray. Reopening restores your selected game. Settings, searches and pending requests keep the page in memory.

The [release notes](https://github.com/rrumo/ezgmhub/releases/tag/v0.0.2) include the memory measurements and test conditions.

</details>

<details>
<summary>Where are my settings and captures after an upgrade?</summary>

Settings and play history stay in `%LOCALAPPDATA%\ezgmhub`. Captures go to **Videos → ezgmhub** by default. On first launch, if there is no existing ezgmhub configuration, the app can import local AYANova settings and history once. It leaves the originals in place.

</details>

## Development

The desktop host uses .NET 8, WPF and WebView2. The UI uses React and TypeScript. On Windows with the .NET 8 SDK, Node.js 22 and Python 3.12, build and verify the portable ZIP from the repository root.

```powershell
python -X utf8 scripts/release.py --zip
```

The static showcase lives in [`site/`](site/) and is published to [GitHub Pages](https://rrumo.github.io/ezgmhub/) from `main`.

[Contributing](CONTRIBUTING.md) · [Report a bug](https://github.com/rrumo/ezgmhub/issues/new?template=bug_report.yml) · [Suggest a feature](https://github.com/rrumo/ezgmhub/issues/new?template=feature_request.yml) · [MIT](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)

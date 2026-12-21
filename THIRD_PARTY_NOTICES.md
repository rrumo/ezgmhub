# Third-Party Notices

`ezgmhub` is licensed under the [MIT License](LICENSE). It incorporates, loads, or interoperates with the following third-party open-source and proprietary components, each governed by its own license terms.

> **Security & Driver Notice (`inpoutx64` removed):** Legacy `inpoutx64` (`inpoutx64.dll` / `inpoutx64.sys`) support has been completely removed from `ezgmhub`. Low-level Ryzen SMU and EC access now uses the signed, open-source **PawnIO** driver and its signed modules instead.

---

## Summary Table

| Component | Usage in `ezgmhub` | License | Upstream Source |
| :--- | :--- | :--- | :--- |
| **PawnIO** & signed `.bin` modules (`IntelMSR.bin`, `LpcACPIEC.bin`, `LpcIO.bin`, `RyzenSMU.bin`) | Separate user-installed kernel driver & signed hardware modules invoked via Win32 IOCTL | GPL-2.0 | [namazso/PawnIO](https://github.com/namazso/PawnIO) / [namazso/PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) |
| **RyzenAdj** (`libryzenadj.dll`) | Dynamically linked (P/Invoke), user-replaceable AMD Ryzen power/SMU library | LGPL-3.0 | [FlyGoat/RyzenAdj](https://github.com/FlyGoat/RyzenAdj) |
| **LibreHardwareMonitor** (`LibreHardwareMonitorLib.dll`) | Hardware temperature, clock, power, and sensor telemetry | MPL-2.0 | [LibreHardwareMonitor/LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) |
| **HidSharp** (`HidSharp.dll`) | USB/HID device communication helper | Apache-2.0 | [Interkarma/HidSharp](https://github.com/Interkarma/HidSharp) / [zer7.com/software/hidsharp](https://www.zer7.com/software/hidsharp) |
| **NAudio** | Windows audio endpoint control & audio capture | MIT | [naudio/NAudio](https://github.com/naudio/NAudio) |
| **Microsoft.Web.WebView2** | Embedded Edge WebView2 host for the React UI | BSD-3-Clause / Microsoft WebView2 SDK License | [MicrosoftEdge/WebView2Feedback](https://github.com/MicrosoftEdge/WebView2Feedback) |
| **Microsoft.Diagnostics.Tracing.TraceEvent** | ETW present-event FPS & frametime measurement | MIT | [microsoft/perfview](https://github.com/microsoft/perfview) |
| **Pretendard** (`Pretendard-{Regular,SemiBold,Bold}.woff2`) | Bundled Latin/Korean UI typeface | SIL OFL 1.1 | [orioncactus/pretendard](https://github.com/orioncactus/pretendard) |
| **React** & **React DOM** | Frontend UI framework | MIT | [facebook/react](https://github.com/facebook/react) |
| **Vite** | Frontend build tool and dev server | MIT | [vitejs/vite](https://github.com/vitejs/vite) |
| **Lucide** (`lucide-react`) | UI icon set | ISC | [lucide-icons/lucide](https://github.com/lucide-icons/lucide) |
| **Tailwind CSS** | Utility-first CSS framework (build-time) | MIT | [tailwindlabs/tailwindcss](https://github.com/tailwindlabs/tailwindcss) |

---

## Component License Details

### 1. PawnIO Driver & Signed Modules (`IntelMSR.bin`, `LpcACPIEC.bin`, `LpcIO.bin`, `RyzenSMU.bin`)
- **License:** GNU General Public License v2.0 (GPL-2.0)
- **Upstream:** <https://github.com/namazso/PawnIO> and <https://github.com/namazso/PawnIO.Modules>
- **Notice:** `ezgmhub` communicates with an independently installed PawnIO system driver over standard Windows device IOCTLs (`\\?\GLOBALROOT\Device\PawnIO`) and loads unmodified upstream signed `.bin` modules from `native/PawnIo/`. Source code for PawnIO and its signed modules is available at the upstream repositories above under GPL-2.0.

### 2. RyzenAdj (`libryzenadj.dll`)
- **License:** GNU Lesser General Public License v3.0 (LGPL-3.0)
- **Upstream:** <https://github.com/FlyGoat/RyzenAdj>
- **Notice:** `libryzenadj.dll` is loaded dynamically at runtime via P/Invoke (`DllImport` / `NativeLibrary`) and is not statically linked into `ezgmhub.exe`. In accordance with Section 4 of the LGPL-3.0, users may replace `libryzenadj.dll` in the application directory with a compatible modified version built from upstream source.

### 3. LibreHardwareMonitor (`LibreHardwareMonitorLib.dll`)
- **License:** Mozilla Public License 2.0 (MPL-2.0)
- **Upstream:** <https://github.com/LibreHardwareMonitor/LibreHardwareMonitor>
- **Notice:** `ezgmhub` uses an unmodified upstream binary of `LibreHardwareMonitorLib.dll`. Complete source code for LibreHardwareMonitor is available at the upstream repository under MPL-2.0.

### 4. HidSharp (`HidSharp.dll`)
- **License:** Apache License 2.0 (Apache-2.0)
- **Upstream:** <https://www.zer7.com/software/hidsharp>
- **Notice:** Distributed under the Apache License, Version 2.0. You may obtain a copy of the license at <https://www.apache.org/licenses/LICENSE-2.0>.

### 5. NAudio
- **License:** MIT License
- **Upstream:** <https://github.com/naudio/NAudio>
- **Copyright:** Copyright (c) 2020 Mark Heath

### 6. Microsoft.Web.WebView2
- **License:** BSD-3-Clause / Microsoft Edge WebView2 SDK License
- **Upstream:** <https://www.nuget.org/packages/Microsoft.Web.WebView2>
- **Notice:** Redistributed in accordance with the Microsoft Edge WebView2 SDK license terms included in the NuGet package.

### 7. Microsoft.Diagnostics.Tracing.TraceEvent
- **License:** MIT License
- **Upstream:** <https://github.com/microsoft/perfview>
- **Copyright:** Copyright (c) .NET Foundation and Contributors

### 8. Pretendard Webfonts
- **License:** SIL Open Font License 1.1 (OFL-1.1)
- **Upstream:** <https://github.com/orioncactus/pretendard>
- **Copyright:** Copyright (c) 2021, Kil Hyung-jin (orioncactus), with Reserved Font Name `Pretendard`.

### 9. Frontend Packages (React, Vite, Lucide, Tailwind CSS)
- **React / React DOM:** MIT License — Copyright (c) Meta Platforms, Inc. and affiliates (<https://github.com/facebook/react>)
- **Vite:** MIT License — Copyright (c) 2019-present, VoidZero Inc. and Vite contributors (<https://github.com/vitejs/vite>)
- **Lucide (`lucide-react`):** ISC License — Copyright (c) for portions of Lucide are held by Cole Bemis 2013-2022 as part of Feather (MIT). All other copyright (c) for Lucide are held by Lucide Contributors 2022 (<https://github.com/lucide-icons/lucide>)
- **Tailwind CSS:** MIT License — Copyright (c) Tailwind Labs, Inc. (<https://github.com/tailwindlabs/tailwindcss>)

---

## Optional External Tools (Not Bundled)

`ezgmhub` can optionally invoke external user-installed tools if present on the system:
- **FFmpeg** (LGPL/GPL depending on build) — video recording and instant replay
- **Magpie** (GPL-3.0, <https://github.com/Blinue/Magpie>) — window upscaling
- **RivaTuner Statistics Server (RTSS)** (proprietary freeware) — optional frame-rate limiting and telemetry integration

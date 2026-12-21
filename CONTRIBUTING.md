# Contributing to ezgmhub

Thank you for your interest in contributing to `ezgmhub`. This guide covers the repository layout, local development setup, verification steps, and pull request standards.

---

## Repository Structure

```text
ezgmhub/
├── src/
│   ├── EzgmHub.App/        # .NET 8 WPF + WebView2 host, services, native/hardware bridges
│   └── frontend/           # React + TypeScript + Vite + Tailwind CSS UI
├── scripts/
│   └── release.py          # Unified build, QA, version-bump, and packaging pipeline
├── LICENSE                 # MIT License
├── THIRD_PARTY_NOTICES.md  # Open-source & third-party component attributions
└── README.md / README.ko.md
```

---

## Development Setup

### Prerequisites
- Windows 10 (19041+) or Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Node.js 20+](https://nodejs.org/) with `npm`
- [Python 3.10+](https://www.python.org/)

### Frontend Development

```powershell
cd src/frontend
npm ci
npm run dev       # Vite dev server for UI iteration
npm run build     # TypeScript check + production bundle into ../EzgmHub.App/wwwroot + CSS audit
```

### Full App Build & Local Verification

Use `scripts/release.py` to build and validate the end-to-end desktop application:

```powershell
# Full build (frontend + self-contained win-x64 publish)
python scripts/release.py

# Fast C#-only rebuild while iterating on backend services
python scripts/release.py --skip-frontend

# Run automated checks (safely backs up and restores %LOCALAPPDATA%\ezgmhub\config.json)
python scripts/release.py --test

# Optional extended audits (hardware shortcuts & live UI check)
python scripts/release.py --qa-keys --qa-live
```

> **Note:** Running `scripts/release.py` stops any running `ezgmhub.exe` instance to prevent publish file-lock errors. Hardware diagnostic checks (`--diag`) may exercise EC/TDP paths on supported devices; run them intentionally on hardware you control.

---

## Engineering & Design Guidelines

1. **Hardware Safety & Graceful Degradation**
   - Clamp and validate all user-supplied or migrated hardware values (TDP watts, fan curves, thermal caps, deadzones) before sending them to Ryzen SMU or EC bridges.
   - Never assume handheld-specific hardware or drivers are present; every feature must degrade cleanly on standard Windows desktops and laptops.
   - **No unsigned kernel drivers:** Do not reintroduce `inpoutx64` or other unsigned ring-0 drivers. Low-level hardware access must use signed, open-source PawnIO modules or standard Win32/WMI/DXGI APIs.
2. **UI, Theme & Localization Parity**
   - Keep the UI aligned with `ezgmhub`'s monochrome Dark and Light themes and ensure both keyboard/gamepad focus navigation and mouse/touch interaction work cleanly.
   - Add both English (`en`) and Korean (`ko`) strings for any new user-facing copy.
3. **Configuration Compatibility**
   - Keep `config.json` backwards-compatible. When introducing or renaming config fields, provide safe defaults and migration logic in `AppConfig.Migrate()`.
4. **Repository Hygiene**
   - Never commit build outputs (`bin/`, `obj/`, `dist/`, `wwwroot/`, `node_modules/`), logs, personal API keys, or `*.local.json` files.
   - If you add or update a third-party dependency or native binary, update `THIRD_PARTY_NOTICES.md` in the same pull request.

---

## Submitting a Pull Request

1. Fork the repository and create a focused branch from `main` (e.g., `fix/sidebar-focus` or `feat/gog-scanner`).
2. Keep commits clean and scoped to a single change or feature.
3. Run `npm run build` in `src/frontend` and `python scripts/release.py --test` before opening your PR.
4. In the PR description, include:
   - What changed and why
   - How you verified it (commands run, UI states checked)
   - Hardware/OS environment tested (e.g., Windows 11 desktop, AYANEO 2, PawnIO installed or not)
   - Before/after screenshots for UI changes

For larger architectural proposals or new hardware backends, open an issue first to discuss scope and safety constraints.

# Contributing to ezgmhub

[English overview](README.md) · [한국어 소개](README.ko.md) · [Report a bug or request a feature](https://github.com/rrumo/ezgmhub/issues/new/choose)

Reports and pull requests in English or Korean are welcome. For a new hardware backend, describe the model, firmware and controls in an issue first. Keep account names, full configuration files, keys and personal paths out of public reports.

## Preview the interface

Use Node.js 22 with npm. From the repository root, run these commands in PowerShell.

```powershell
Set-Location src/frontend
npm ci
npm run dev
```

Open the local URL printed by Vite. Append `?lang=en` or `?lang=ko` to switch languages, or `?pc=1&lang=en` to preview a desktop PC. The browser uses [sample data](src/frontend/src/mock.ts). It cannot validate real hardware, global shortcuts, game detection or recording.

Run `npm run build` in the same directory to check TypeScript, bundle the UI into `src/EzgmHub.App/wwwroot` and run the CSS audit.

## Build and verify on Windows

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), [Node.js 22](https://nodejs.org/) and [Python 3.12](https://www.python.org/). Run the following from the **repository root** on Windows x64.

```powershell
python -X utf8 scripts/release.py --zip
```

This is the same command used by [Windows CI](https://github.com/rrumo/ezgmhub/actions/workflows/windows.yml). It installs frontend dependencies when needed, builds the UI, publishes the self-contained WPF host and verifies the ZIP under `dist/`. The [archive check](scripts/verify_release.py) tests CRCs, required runtime files and frontend entry points. It rejects duplicate Windows paths and common local data files. The build does not launch ezgmhub. If a previous build has locked files, finish recording and exit it from the tray before retrying.

| Task | Command from the repository root |
| --- | --- |
| Rebuild just the UI | `python -X utf8 scripts/release.py --frontend-only` |
| Reuse an existing frontend build | `python -X utf8 scripts/release.py --skip-frontend` |
| Recheck an existing archive | `python -X utf8 scripts/verify_release.py dist/ezgmhub_v0.0.2.zip` |

> [!WARNING]
> The optional `--test` flag launches the app with `--self-test` and `--diag`. Diagnostics can change fan or power settings on supported devices. The `--qa-keys` and `--qa-live` flags also run the desktop app. These checks are optional and excluded from CI. Only run them on a device you control, after reviewing the relevant code.

## Where to make changes

| Area | Start here |
| --- | --- |
| Windows lifecycle, tray, commands and windows | [App.xaml.cs](src/EzgmHub.App/App.xaml.cs) |
| Game discovery, recording and hardware services | [Services](src/EzgmHub.App/Services) |
| Messages between the UI and the host | [bridge.ts](src/frontend/src/bridge.ts) and [BridgeRouter.cs](src/EzgmHub.App/Services/BridgeRouter.cs) |
| Configuration defaults and migrations | [AppModels.cs](src/EzgmHub.App/Models/AppModels.cs) |
| Screens and translations | [Sections](src/frontend/src/sections) and [English / Korean strings](src/frontend/src/i18n) |
| Packaging and verification | [scripts](scripts) |

## Before opening a pull request

- Keep the change focused. Describe the problem, the fix, tests run and anything you could not verify.
- For UI changes, check both languages, both themes and keyboard or gamepad focus. Include a compact-window screenshot with personal data hidden.
- For native changes, preserve existing profiles and handle missing drivers and unsupported devices. Validate hardware values before applying them. Keep low-level access on supported driver paths and do not add unsigned kernel drivers.
- Run the relevant checks above. For packaging or host changes, include the portable build result and your Windows version.
- Keep build outputs, logs and user data out of Git. Update [third-party notices](THIRD_PARTY_NOTICES.md) when dependencies or bundled binaries change.

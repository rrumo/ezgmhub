# Default controls

[Home](../README.md) · [한국어](controls.ko.md)

Recording and replay need FFmpeg. Enable **Capture → Replay Buffer** before the moment you want to save. The buffer starts off each time you launch the app.

## Global Keyboard Hotkeys

| Action | Default Shortcut |
| :--- | :--- |
| Toggle Quick Menu | `Ctrl + Alt + A` |
| Show or hide Home | `Ctrl + Alt + H` |
| Start / Stop Recording | `Ctrl + Alt + R` |
| Save Instant Replay | `Ctrl + Alt + S` |
| Take Screenshot | `Ctrl + Alt + P` |
| Toggle Virtual Keyboard | `Ctrl + Alt + K` |
| Toggle Desktop Mouse Mode | `Ctrl + Alt + M` |

## Gamepad (XInput)

| Input | Default Action |
| :--- | :--- |
| D-Pad / Left Stick | Navigate UI (or move cursor in Desktop Mouse Mode) |
| `A` / `B` | Confirm / Back |
| `LB` / `RB` | Switch sections or tabs |
| Hold `LB + RB + Start` (0.7s on desktop) | Toggle Desktop Mouse Mode |

## AYANEO Hardware Buttons

| Button | Short Tap | Hold (0.55s) |
| :--- | :--- | :--- |
| `AYA` | Toggle Quick Menu | Show or hide Home |
| `Small (Home)` | Show Desktop | Show or hide Home |
| `LC` | Take Screenshot | Start / Stop Recording |
| `RC` | Toggle On-Screen Keyboard | Toggle Virtual Touchpad |
| `=` (Equals) | Open Spotlight | Open Task Manager |

## Touch edge gestures

| Edge Swipe | Default Action |
| :--- | :--- |
| Right Edge | Toggle Quick Menu |
| Left Edge | Back / Spotlight (Screenshot while in-game) |
| Top edge inside the app | Open Spotlight |
| Bottom edge inside the app | Toggle On-Screen Keyboard |

Windows can intercept edge swipes. If a swipe fails, try the corresponding keyboard shortcut. Hardware button mappings depend on the device and firmware.

[Configuration defaults](../src/EzgmHub.App/Models/AppModels.cs) · [Input handling](../src/EzgmHub.App/Services/InputControllerService.cs)

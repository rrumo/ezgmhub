using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EzgmHub.Models;
using EzgmHub.Native;

namespace EzgmHub.Services;

/// <summary>
/// Handles:
/// 1. Global hotkeys + AYANEO 2 hardware buttons (AYA, LC, RC, =) via WH_KEYBOARD_LL
/// 2. 120Hz XInput polling for Seamless Auto Gamepad <-> Desktop Mouse Mode
/// 3. 1-Click Auto Stick Deadzone & Trigger Calibration Wizard
/// 4. Console UI gamepad navigation broadcast
/// </summary>
public sealed class InputControllerService : IDisposable
{
    private readonly ConfigService _config;
    private readonly HardwareTelemetryService _telemetry;

    private IntPtr _hookHandle = IntPtr.Zero;
    private Win32Interop.LowLevelKeyboardProc? _hookProc;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private long _lastButtonFireTick = long.MinValue / 2;
    private ushort _prevButtons;
    private bool _prevLeftClick;
    private bool _prevRightClick;
    private double _accumX, _accumY;
    private bool _manualMouseToggle;
    private uint _activeUserIndex;
    private string? _lastRepeatDir;
    private long _repeatStartTick;
    private long _lastRepeatFireTick;
    private long _lastRightStickScrollTick = long.MinValue / 2;
    private long _lastMicroHapticTick = long.MinValue / 2;
    private bool _xinputErrorLogged;
    private bool _wasConnectedLogged;
    private readonly ConcurrentDictionary<string, HoldTracker> _activeHolds = new(StringComparer.OrdinalIgnoreCase);

    private sealed class HoldTracker
    {
        public uint VkCode { get; init; }
        public string Button { get; init; } = string.Empty;
        public string TapFallback { get; init; } = string.Empty;
        public string HoldFallback { get; init; } = string.Empty;
        public long CreatedTick { get; init; } = Environment.TickCount64;
        public int Completed;
        public CancellationTokenSource Cts { get; } = new();
    }

    private readonly object _mouseLock = new();
    private long _rumbleGen;
    private long _suppressSlideUntilTick;
    private int _slideGuardRunning;
    private int _disposed;

    public bool IsMouseModeActive { get; private set; }
    public bool IsConnected { get; private set; }
    /// <summary>Enabled only while the Controller tester UI is mounted (0 IPC overhead during normal play).</summary>
    public volatile bool LiveMonitorEnabled;
    public Func<bool>? IsUiForegroundProvider { get; set; }
    public Func<bool>? IsMainVisibleProvider { get; set; }
    /// <summary>The running game's per-game mouse setting ("auto" | "gamepad" | "mouse"), null when no game is in front.</summary>
    public Func<string?>? GameMouseOverrideProvider { get; set; }

    public event Action<string>? ActionTriggered;
    public event Action<object>? LiveControllerState;
    public event Action<string>? GamepadNavEvent;

    public InputControllerService(ConfigService config, HardwareTelemetryService telemetry)
    {
        _config = config;
        _telemetry = telemetry;
        // A mouse-mode switch is a choice for the window in front, not a lasting setting: restoring it at start-up
        // made every later game (Phantom Blade Zero et al.) get mouse moves and clicks from the sticks.
        _manualMouseToggle = !config.Current.Controller.AutoMouseMode && config.Current.Controller.ManualMouseMode;
        _telemetry.MouseModeStateProvider = () => IsMouseModeActive;
    }

    public void Start()
    {
        InstallKeyboardHook();
        if (_cts == null)
        {
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loopTask = Task.Run(() => XInputLoopAsync(token));
        }
    }

    // Auto mode treats every non-fullscreen window as "desktop → mouse". Turning mouse mode off there was undone
    // by the next poll while the toast said "게임패드 모드 ON"; this remembers that choice until the
    // foreground switches between windowed and fullscreen.
    private bool _desktopGamepadOverride;
    private int _manualTogglePid;          // the window the manual choice was made for (auto mode only)
    private int _lastFgPid;
    private bool _fgIsGame;
    private long _fgCheckedTick = long.MinValue / 2;
    private long _comboSinceTick = -1;
    private bool _comboFired;

    /// <summary>True while a game (library match, fullscreen / borderless window or a known engine window) is in front.</summary>
    public bool GameInFront => _fgIsGame;

    public void ToggleMouseMode(bool? explicitState = null)
    {
        bool want;
        lock (_mouseLock)
        {
            want = explicitState ?? !IsMouseModeActive;
            RefreshForeground(force: true);
            _manualMouseToggle = want;
            _manualTogglePid = _lastFgPid;
            _desktopGamepadOverride = !want && _config.Current.Controller.AutoMouseMode && !_fgIsGame;
            IsMouseModeActive = want;
        }
        _config.Update(c => c.Controller.ManualMouseMode = want);
        ActionTriggered?.Invoke("toast:" + (want
            ? LocalizationService.Pick("Mouse Mode ON", "마우스 모드 ON")
            : LocalizationService.Pick("Gamepad Mode ON", "게임패드 모드 ON")));
    }

    /// <summary>Re-reads the foreground window at most every 200 ms (cheap Win32 calls, no WMI).</summary>
    private void RefreshForeground(bool force = false)
    {
        long now = Environment.TickCount64;
        if (!force && now - _fgCheckedTick < 200) return;
        _fgCheckedTick = now;
        bool game;
        int pid;
        try { game = Win32Interop.ForegroundLooksLikeGame(out pid); }
        catch { game = false; pid = 0; }
        // Our own windows (quick menu, home) sit over the game: keep judging the window behind them, so a
        // mouse-mode switch made from the quick menu applies to that game once the menu closes.
        if (pid == Environment.ProcessId || pid == 0) return;
        if (!game && GameInFrontProvider?.Invoke() == true) game = true;
        if (pid != _lastFgPid)
        {
            _lastFgPid = pid;
            // A new window in front starts from the automatic choice again.
            if (_config.Current.Controller.AutoMouseMode && _manualTogglePid != pid)
            {
                _manualMouseToggle = false;
                _desktopGamepadOverride = false;
            }
        }
        _fgIsGame = game;
    }

    /// <summary>True when the optimizer has a game session in front (library games running in a small window).</summary>
    public Func<bool>? GameInFrontProvider { get; set; }

    public void TestVibration(int strengthPercent = 70)
    {
        long gen = Interlocked.Increment(ref _rumbleGen);
        _ = Task.Run(async () =>
        {
            uint slot = _activeUserIndex;
            ushort val = (ushort)(Math.Clamp(strengthPercent, 0, 100) * 655);
            XInputInterop.SetVibration(slot, val, val);
            await Task.Delay(260);
            if (Volatile.Read(ref _rumbleGen) == gen)
                XInputInterop.SetVibration(slot, 0, 0);
        });
    }

    public void PulseMicroHaptic(string kind = "move")
    {
        var cfg = _config.Current.Controller;
        if (!cfg.MicroHapticsEnabled || !IsConnected || cfg.VibrationStrength <= 0) return;
        // Our pulse ends with SetVibration(0,0), which would cancel the game's own rumble.
        if (_fgIsGame && !(IsUiForegroundProvider?.Invoke() ?? false)) return;
        long now = Environment.TickCount64;
        if (now - _lastMicroHapticTick < 70) return;
        _lastMicroHapticTick = now;

        long gen = Interlocked.Increment(ref _rumbleGen);
        _ = Task.Run(async () =>
        {
            uint slot = _activeUserIndex;
            double scale = Math.Clamp(cfg.VibrationStrength, 0, 100) / 100.0;
            ushort low = (ushort)((kind == "confirm" ? 18500 : 10500) * scale);
            ushort high = (ushort)((kind == "confirm" ? 23500 : 13500) * scale);
            XInputInterop.SetVibration(slot, low, high);
            await Task.Delay(kind == "confirm" ? 42 : 26);
            if (Volatile.Read(ref _rumbleGen) == gen)
                XInputInterop.SetVibration(slot, 0, 0);
        });
    }

    public (bool Connected, uint Slot) ProbeGamepadOnce()
    {
        bool ok = TryReadActiveGamepad(out uint slot, out _);
        return (ok, slot);
    }

    private bool TryReadActiveGamepad(out uint activeSlot, out XInputInterop.XINPUT_STATE state)
    {
        if (XInputInterop.TryGetState(_activeUserIndex, out state))
        {
            activeSlot = _activeUserIndex;
            return true;
        }
        for (uint i = 0; i < 4; i++)
        {
            if (i == _activeUserIndex) continue;
            if (XInputInterop.TryGetState(i, out state))
            {
                _activeUserIndex = i;
                activeSlot = i;
                return true;
            }
        }
        activeSlot = _activeUserIndex;
        state = default;
        return false;
    }

    public async Task<CalibrationResult> RunAutoCalibrationAsync(string stage)
    {
        if (!TryReadActiveGamepad(out uint slot, out _))
        {
            return new CalibrationResult
            {
                Success = false,
                Stage = stage,
                LeftDeadzone = _config.Current.Controller.LeftDeadzone,
                RightDeadzone = _config.Current.Controller.RightDeadzone,
                TriggerThreshold = _config.Current.Controller.TriggerThreshold,
                Message = LocalizationService.Pick(
                    "No XInput controller detected. Connect a gamepad and try again.",
                    "연결된 XInput 컨트롤러가 감지되지 않았습니다. 컨트롤러를 연결한 상태에서 다시 실행하세요.")
            };
        }

        if (stage == "rest")
        {
            double maxL = 0, maxR = 0, maxTrig = 0;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 1800)
            {
                if (XInputInterop.TryGetState(slot, out var st))
                {
                    double lx = Math.Abs(st.Gamepad.sThumbLX / 32768.0);
                    double ly = Math.Abs(st.Gamepad.sThumbLY / 32768.0);
                    double rx = Math.Abs(st.Gamepad.sThumbRX / 32768.0);
                    double ry = Math.Abs(st.Gamepad.sThumbRY / 32768.0);
                    maxL = Math.Max(maxL, Math.Sqrt(lx * lx + ly * ly));
                    maxR = Math.Max(maxR, Math.Sqrt(rx * rx + ry * ry));
                    maxTrig = Math.Max(maxTrig, Math.Max(st.Gamepad.bLeftTrigger, st.Gamepad.bRightTrigger) / 255.0);
                }
                await Task.Delay(12);
            }

            double recL = Math.Round(Math.Clamp(maxL + 0.03, 0.04, 0.25), 2);
            double recR = Math.Round(Math.Clamp(maxR + 0.03, 0.04, 0.25), 2);
            double recT = Math.Round(Math.Clamp(maxTrig + 0.05, 0.08, 0.30), 2);

            _config.Update(c =>
            {
                c.Controller.LeftDeadzone = recL;
                c.Controller.RightDeadzone = recR;
                c.Controller.TriggerThreshold = recT;
            });

            TestVibration(45);
            return new CalibrationResult
            {
                Success = true,
                Stage = "rest",
                LeftDeadzone = recL,
                RightDeadzone = recR,
                TriggerThreshold = recT,
                Message = LocalizationService.Pick(
                    $"Neutral drift measured: Left deadzone {(int)(recL * 100)}%, Right {(int)(recR * 100)}%, Trigger {(int)(recT * 100)}%.",
                    $"중립 드리프트 측정 완료! 왼쪽 데드존 {(int)(recL * 100)}%, 오른쪽 {(int)(recR * 100)}%, 트리거 민감도 {(int)(recT * 100)}%로 자동 최적화했습니다.")
            };
        }

        return new CalibrationResult
        {
            Success = true,
            Stage = stage,
            LeftDeadzone = _config.Current.Controller.LeftDeadzone,
            RightDeadzone = _config.Current.Controller.RightDeadzone,
            TriggerThreshold = _config.Current.Controller.TriggerThreshold,
            Message = "범위 확인 완료"
        };
    }

    private void InstallKeyboardHook()
    {
        if (_hookHandle != IntPtr.Zero) return;
        _hookProc = HookCallback;
        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        _hookHandle = Win32Interop.SetWindowsHookEx(
            Win32Interop.WH_KEYBOARD_LL,
            _hookProc,
            Win32Interop.GetModuleHandle(curMod?.ModuleName),
            0);
        AppLogger.Info("Input", $"Keyboard hook installed: {_hookHandle != IntPtr.Zero}");
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            bool isDown = wParam == (IntPtr)Win32Interop.WM_KEYDOWN || wParam == (IntPtr)Win32Interop.WM_SYSKEYDOWN;
            bool isUp = wParam == (IntPtr)Win32Interop.WM_KEYUP || wParam == (IntPtr)Win32Interop.WM_SYSKEYUP;

            if (isDown || isUp)
            {
                var kb = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);

                if (isUp)
                {
                    if (IsAyaneoHardware && kb.vkCode == 0x7F) ArmSlideToShutDownGuard();
                    var hit = _activeHolds.Values.FirstOrDefault(h => h.VkCode == kb.vkCode);
                    if (hit != null && _activeHolds.TryRemove(hit.Button, out var removed))
                    {
                        try { removed.Cts.Cancel(); } catch { }
                        long nowTick = Environment.TickCount64;
                        if (Interlocked.CompareExchange(ref removed.Completed, 1, 0) == 0 &&
                            nowTick - _lastButtonFireTick > 120)
                        {
                            _lastButtonFireTick = nowTick;
                            string act = GetMapped(removed.Button, removed.TapFallback);
                            string btnName = removed.Button;
                            ThreadPool.QueueUserWorkItem(_ =>
                            {
                                AppLogger.Info("Input", $"Hardware button {btnName} tap → {act}");
                                ActionTriggered?.Invoke(act);
                            });
                        }
                        return (IntPtr)1;
                    }
                    // Never allow AYANEO hardware key-up events (F15-F18: LC/RC/AYA/=) to leak to Windows.
                    // In particular, Win+F16 (0x7F) triggers Windows' hidden SlideToShutDown.exe hotkey.
                    bool upInjected = (kb.flags & 0x10) != 0;
                    if ((!upInjected || QaAcceptInjected) && IsAyaneoHardware &&
                        kb.vkCode is 0x7E or 0x7F or 0x80 or 0x81)
                    {
                        return (IntPtr)1;
                    }
                    return Win32Interop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }

                // Ignore pure modifier key presses
                if (kb.vkCode is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5)
                    return Win32Interop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);

                bool ctrl = (Win32Interop.GetAsyncKeyState(0x11) & 0x8000) != 0;
                bool alt = (Win32Interop.GetAsyncKeyState(0x12) & 0x8000) != 0;
                bool shift = (Win32Interop.GetAsyncKeyState(0x10) & 0x8000) != 0;
                bool win = ((Win32Interop.GetAsyncKeyState(0x5B) | Win32Interop.GetAsyncKeyState(0x5C)) & 0x8000) != 0;

                // AYANEO hardware buttons (CEc firmware, as HandheldCompanion maps them), short tap vs 0.55 s hold:
                //   big AYA   = RCtrl+Win+F17   small (home) = Win+D
                //   top left  = RCtrl+Win+F15   top right    = RCtrl+Win+F16
                // Older firmware used Ctrl+Win+F12 / F11 / F10 / F9; both are accepted.
                bool injected = (kb.flags & 0x10) != 0; // LLKHF_INJECTED: our own SendInput (macros, dummy keys)
                string? hwBtn = null;
                string tapFb = "";
                string holdFb = "";
                if (!injected || QaAcceptInjected)
                {
                    if (kb.vkCode == 0x80 || (win && ctrl && kb.vkCode == 0x7B))
                    {
                        hwBtn = "AYA"; tapFb = "toggle_sidebar"; holdFb = "toggle_main";
                    }
                    else if (win && !ctrl && !alt && kb.vkCode == 0x44 && IsAyaneoHardware)
                    {
                        hwBtn = "SMALL"; tapFb = "show_desktop"; holdFb = "toggle_main";
                    }
                    else if (kb.vkCode == 0x7E || (win && ctrl && kb.vkCode == 0x7A))
                    {
                        hwBtn = "LC"; tapFb = "take_screenshot"; holdFb = "toggle_record";
                    }
                    else if (kb.vkCode == 0x7F || (win && ctrl && kb.vkCode == 0x79))
                    {
                        hwBtn = "RC"; tapFb = "osk_toggle"; holdFb = "touchpad_toggle";
                    }
                    else if (kb.vkCode == 0x81 || (win && ctrl && kb.vkCode == 0x78))
                    {
                        hwBtn = "EQUALS"; tapFb = "open_spotlight"; holdFb = "task_manager";
                    }
                }

                if (hwBtn != null)
                {
                    // Return (IntPtr)1 immediately with zero synchronous disk I/O or SendInput inside WH_KEYBOARD_LL.
                    // Any blocking here risks Windows LowLevelHooksTimeout dropping the hook and leaking Win+F16 (RC)
                    // directly to explorer.exe, which launches SlideToShutDown.exe.
                    if (hwBtn == "RC") ArmSlideToShutDownGuard();
                    if (win) ThreadPool.QueueUserWorkItem(_ => SendDummyKey());

                    long nowDown = Environment.TickCount64;
                    if (_activeHolds.TryGetValue(hwBtn, out var existing))
                    {
                        if (nowDown - existing.CreatedTick < 6000)
                            return (IntPtr)1;
                        if (_activeHolds.TryRemove(hwBtn, out var stale))
                            try { stale.Cts.Cancel(); } catch { }
                    }

                    var tracker = new HoldTracker
                    {
                        VkCode = kb.vkCode,
                        Button = hwBtn,
                        TapFallback = tapFb,
                        HoldFallback = holdFb,
                        CreatedTick = nowDown
                    };
                    if (_activeHolds.TryAdd(hwBtn, tracker))
                    {
                        string btnLog = hwBtn;
                        uint vkLog = kb.vkCode;
                        ThreadPool.QueueUserWorkItem(_ => AppLogger.Info("Input", $"Hardware button {btnLog} down (vk=0x{vkLog:X2})"));
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Task.Delay(550, tracker.Cts.Token);
                                if (!tracker.Cts.IsCancellationRequested &&
                                    Interlocked.CompareExchange(ref tracker.Completed, 1, 0) == 0)
                                {
                                    // Keep tracker in _activeHolds until key-up so F15-F18 UP is also swallowed.
                                    _lastButtonFireTick = Environment.TickCount64;
                                    PulseMicroHaptic("confirm");
                                    string holdAct = GetMapped($"{tracker.Button}_HOLD", tracker.HoldFallback);
                                    AppLogger.Info("Input", $"Hardware button {tracker.Button} hold → {holdAct}");
                                    ActionTriggered?.Invoke(holdAct);
                                }
                            }
                            catch { }
                            finally
                            {
                                tracker.Cts.Dispose();
                            }
                        });
                    }
                    return (IntPtr)1;
                }

                // Custom user hotkeys (arbitrary modifier combos + A-Z / 0-9 / F1-F12)
                var matchedAction = MatchHotkey(kb.vkCode, ctrl, alt, shift, win, _config.Current.Recorder.Hotkeys);
                long hkNow = Environment.TickCount64;
                if (matchedAction != null && hkNow - _lastButtonFireTick > 220)
                {
                    _lastButtonFireTick = hkNow;
                    var actionCopy = matchedAction;
                    Task.Run(() => ActionTriggered?.Invoke(actionCopy));
                    return (IntPtr)1;
                }
            }
        }
        return Win32Interop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    /// <summary>Win+D is only the AYANEO "small" button on AYANEO hardware; elsewhere it stays Show Desktop.</summary>
    public static bool ForceAyaneoKeys { get; set; }
    /// <summary>Test harness only: treat injected chords as real hardware presses.</summary>
    public static bool QaAcceptInjected { get; set; }
    private bool IsAyaneoHardware => ForceAyaneoKeys || _telemetry.IsAyaneoDevice || _config.Current.General.ForceHardwareMode;

    private void ArmSlideToShutDownGuard()
    {
        // On AYANEO 2 / Windows 11, pressing RC (Win+F16 / HID chord) can still trigger SlideToShutDown.exe
        // outside WH_KEYBOARD_LL. Guard strictly during the 1.8s window around an RC press/release so normal
        // power-button hold SlideToShutDown continues to work untouched.
        Volatile.Write(ref _suppressSlideUntilTick, Environment.TickCount64 + 1800);
        if (Interlocked.CompareExchange(ref _slideGuardRunning, 1, 0) != 0) return;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                while (Volatile.Read(ref _disposed) == 0 &&
                       Environment.TickCount64 < Volatile.Read(ref _suppressSlideUntilTick))
                {
                    try
                    {
                        var procs = Process.GetProcessesByName("SlideToShutDown");
                        foreach (var p in procs)
                        {
                            try
                            {
                                int pid = p.Id;
                                p.Kill(entireProcessTree: true);
                                AppLogger.Info("Input", $"Blocked spurious SlideToShutDown.exe (pid={pid}) after RC press");
                            }
                            catch { }
                            finally { p.Dispose(); }
                        }
                    }
                    catch { }
                    Thread.Sleep(10);
                }
            }
            finally
            {
                Volatile.Write(ref _slideGuardRunning, 0);
            }
        });
    }

    private static void SendDummyKey()
    {
        // VK 0xE8 is unassigned; flagged so our own hook ignores it.
        var inputs = new[]
        {
            new Win32Interop.INPUT { type = Win32Interop.INPUT_KEYBOARD, U = new Win32Interop.InputUnion { ki = new Win32Interop.KEYBDINPUT { wVk = 0xE8 } } },
            new Win32Interop.INPUT { type = Win32Interop.INPUT_KEYBOARD, U = new Win32Interop.InputUnion { ki = new Win32Interop.KEYBDINPUT { wVk = 0xE8, dwFlags = 2 } } },
        };
        Win32Interop.SendInput(2, inputs, Marshal.SizeOf<Win32Interop.INPUT>());
    }

    private string GetMapped(string btn, string fallback) =>
        _config.Current.Controller.ButtonMappings.TryGetValue(btn, out var act) && !string.IsNullOrWhiteSpace(act)
            ? act
            : fallback;

    private static string? MatchHotkey(uint vk, bool ctrl, bool alt, bool shift, bool win, Dictionary<string, string> hotkeys)
    {
        string? pressedKey = VkToKeyToken(vk);
        if (pressedKey == null) return null;

        foreach (var (name, combo) in hotkeys)
        {
            if (string.IsNullOrWhiteSpace(combo)) continue;
            var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                             .Select(p => p.ToUpperInvariant())
                             .ToList();
            if (parts.Count == 0) continue;

            bool needCtrl = parts.Contains("CTRL") || parts.Contains("CONTROL");
            bool needAlt = parts.Contains("ALT");
            bool needShift = parts.Contains("SHIFT");
            bool needWin = parts.Contains("WIN") || parts.Contains("META");
            string mainKey = parts.Last();

            // Guard against intercepting normal single-key typing
            if (!needCtrl && !needAlt && !needWin && !(mainKey.StartsWith("F") && mainKey.Length >= 2))
                continue;

            if (ctrl == needCtrl && alt == needAlt && shift == needShift && win == needWin && mainKey == pressedKey)
            {
                return name switch
                {
                    "Sidebar" => "toggle_sidebar",
                    "MainHub" => "toggle_main",
                    "RecordToggle" => "toggle_record",
                    "SaveReplay" => "save_replay",
                    "Screenshot" => "take_screenshot",
                    "Keyboard" => "osk_toggle",
                    "MouseModeToggle" => "toggle_mouse_mode",
                    "Spotlight" => "open_spotlight",
                    _ => null
                };
            }
        }
        return null;
    }

    private static string? VkToKeyToken(uint vk)
    {
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString(); // A-Z
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString(); // 0-9
        if (vk is >= 0x70 and <= 0x7B) return $"F{vk - 0x6F}"; // F1-F12
        return null;
    }

    private async Task XInputLoopAsync(CancellationToken ct)
    {
        int liveBroadcastCounter = 0;
        while (!ct.IsCancellationRequested)
        {
            int pollDelayMs = 250;
            try
            {
                if (TryReadActiveGamepad(out uint slot, out var state))
                {
                    IsConnected = true;
                    if (!_wasConnectedLogged)
                    {
                        _wasConnectedLogged = true;
                        AppLogger.Info("Input", $"XInput controller active on slot {slot}");
                    }

                    var gp = state.Gamepad;
                    var cfg = _config.Current.Controller;

                    // LB + RB + Start combo -> toggle mouse mode
                    const ushort comboMask = (ushort)(XInputInterop.GamepadButtons.LeftShoulder |
                                                      XInputInterop.GamepadButtons.RightShoulder |
                                                      XInputInterop.GamepadButtons.Start);
                    bool uiActive = IsUiForegroundProvider?.Invoke() ?? false;
                    RefreshForeground();
                    bool gameFront = !uiActive && _fgIsGame;

                    if ((gp.wButtons & comboMask) == comboMask)
                    {
                        long comboNow = Environment.TickCount64;
                        if (_comboSinceTick < 0) _comboSinceTick = comboNow;
                        if (!_comboFired && !gameFront && comboNow - _comboSinceTick >= 700)
                        {
                            _comboFired = true;
                            ToggleMouseMode();
                        }
                    }
                    else
                    {
                        _comboSinceTick = -1;
                        _comboFired = false;
                    }

                    // Determine effective mouse mode. A game in front never gets synthetic mouse input unless its
                    // own page says "마우스" or the player switched it on for this very window.
                    if (uiActive)
                    {
                        IsMouseModeActive = false;
                    }
                    else if (cfg.AutoMouseMode)
                    {
                        string? ov = GameMouseOverrideProvider?.Invoke();
                        IsMouseModeActive = ov switch
                        {
                            "mouse" => true,
                            "gamepad" => _manualMouseToggle && _manualTogglePid == _lastFgPid,
                            _ => gameFront
                                ? _manualMouseToggle && _manualTogglePid == _lastFgPid
                                : !_desktopGamepadOverride || _manualMouseToggle
                        };
                    }
                    else
                    {
                        IsMouseModeActive = _manualMouseToggle && !(gameFront && GameMouseOverrideProvider?.Invoke() == "gamepad");
                    }
                    // In a game we only watch for the combo; polling at 60 Hz there cost CPU for nothing.
                    pollDelayMs = (uiActive || IsMouseModeActive) ? 8 : gameFront ? 40 : 16;

                    // UI navigation when AYANova window is focused
                    if (uiActive)
                    {
                        ReleaseMouseButtonsIfHeld();
                        EmitUiNav(gp, cfg);
                    }
                    else
                    {
                        _lastRepeatDir = null;
                        if (IsMouseModeActive)
                        {
                            ProcessDesktopMouse(gp, cfg);
                        }
                        else
                        {
                            ReleaseMouseButtonsIfHeld();
                        }
                    }

                    _prevButtons = gp.wButtons;

                    if (LiveMonitorEnabled && LiveControllerState != null && liveBroadcastCounter++ % 4 == 0 && (IsMainVisibleProvider?.Invoke() ?? false))
                    {
                        LiveControllerState?.Invoke(new
                        {
                            connected = true,
                            lx = Math.Round(gp.sThumbLX / 32768.0, 3),
                            ly = Math.Round(gp.sThumbLY / 32768.0, 3),
                            rx = Math.Round(gp.sThumbRX / 32768.0, 3),
                            ry = Math.Round(gp.sThumbRY / 32768.0, 3),
                            lt = Math.Round(gp.bLeftTrigger / 255.0, 3),
                            rt = Math.Round(gp.bRightTrigger / 255.0, 3),
                            buttons = gp.wButtons,
                            mouseMode = IsMouseModeActive
                        });
                    }
                }
                else
                {
                    IsConnected = false;
                    IsMouseModeActive = false;
                    _comboSinceTick = -1;
                    _comboFired = false;
                    _accumX = _accumY = 0;
                    RefreshForeground(); // GameInFront stays current without a pad too
                    _prevButtons = 0;
                    _lastRepeatDir = null;
                    ReleaseMouseButtonsIfHeld();
                }
            }
            catch (Exception ex)
            {
                if (!_xinputErrorLogged)
                {
                    _xinputErrorLogged = true;
                    AppLogger.Error("Input", "XInput loop error", ex);
                }
            }

            try { await Task.Delay(pollDelayMs, ct); } catch { break; }
        }
    }

    private void EmitUiNav(XInputInterop.XINPUT_GAMEPAD gp, ControllerConfig cfg)
    {
        ushort buttons = gp.wButtons;
        void Check(XInputInterop.GamepadButtons b, string name)
        {
            ushort mask = (ushort)b;
            if ((buttons & mask) != 0 && (_prevButtons & mask) == 0)
            {
                PulseMicroHaptic(name is "a" or "b" ? "confirm" : "move");
                GamepadNavEvent?.Invoke(name);
            }
        }
        Check(XInputInterop.GamepadButtons.A, cfg.SwapAbxy ? "b" : "a");
        Check(XInputInterop.GamepadButtons.B, cfg.SwapAbxy ? "a" : "b");
        Check(XInputInterop.GamepadButtons.X, "x");
        Check(XInputInterop.GamepadButtons.Y, "y");
        Check(XInputInterop.GamepadButtons.LeftShoulder, "lb");
        Check(XInputInterop.GamepadButtons.RightShoulder, "rb");
        Check(XInputInterop.GamepadButtons.Start, "start");
        Check(XInputInterop.GamepadButtons.Back, "back");

        // Directional navigation: D-Pad + Left Analog Stick with repeat
        string? dir = null;
        if ((buttons & (ushort)XInputInterop.GamepadButtons.DPadUp) != 0) dir = "up";
        else if ((buttons & (ushort)XInputInterop.GamepadButtons.DPadDown) != 0) dir = "down";
        else if ((buttons & (ushort)XInputInterop.GamepadButtons.DPadLeft) != 0) dir = "left";
        else if ((buttons & (ushort)XInputInterop.GamepadButtons.DPadRight) != 0) dir = "right";
        else
        {
            double lx = gp.sThumbLX / 32768.0;
            double ly = gp.sThumbLY / 32768.0;
            double stickThresh = Math.Max(0.48, cfg.LeftDeadzone + 0.25);
            if (Math.Abs(lx) >= stickThresh || Math.Abs(ly) >= stickThresh)
            {
                if (Math.Abs(lx) > Math.Abs(ly))
                    dir = lx > 0 ? "right" : "left";
                else
                    dir = ly > 0 ? "up" : "down";
            }
        }

        long now = Environment.TickCount64;
        if (dir != null)
        {
            if (dir != _lastRepeatDir)
            {
                _lastRepeatDir = dir;
                _repeatStartTick = now;
                _lastRepeatFireTick = now;
                PulseMicroHaptic("move");
                GamepadNavEvent?.Invoke(dir);
            }
            // Held: first repeat after 320 ms, then every 115 ms, speeding up to 65 ms after 1.4 s for long lists.
            else if (now - _repeatStartTick >= 320 &&
                     now - _lastRepeatFireTick >= (now - _repeatStartTick >= 1400 ? 65 : 115))
            {
                _lastRepeatFireTick = now;
                GamepadNavEvent?.Invoke(dir);
            }
        }
        else
        {
            _lastRepeatDir = null;
        }

        // Right Analog Stick smooth scroll inside UI
        double ry = gp.sThumbRY / 32768.0;
        double rightThresh = Math.Max(0.28, cfg.RightDeadzone + 0.12);
        if (Math.Abs(ry) > rightThresh && now - _lastRightStickScrollTick >= 40)
        {
            _lastRightStickScrollTick = now;
            double mag = Math.Clamp((Math.Abs(ry) - rightThresh) / (1.0 - rightThresh), 0.15, 1.0);
            int deltaPx = (int)Math.Round(-Math.Sign(ry) * mag * 140);
            if (deltaPx != 0)
                GamepadNavEvent?.Invoke($"scroll:{deltaPx}");
        }
    }

    private void ProcessDesktopMouse(XInputInterop.XINPUT_GAMEPAD gp, ControllerConfig cfg)
    {
        double rx = gp.sThumbRX / 32768.0;
        double ry = gp.sThumbRY / 32768.0;
        double rMag = Math.Sqrt(rx * rx + ry * ry);
        if (rMag > cfg.RightDeadzone)
        {
            double norm = (rMag - cfg.RightDeadzone) / (1.0 - cfg.RightDeadzone);
            double speed = Math.Pow(norm, 1.7) * 18.0 * cfg.MouseSensitivity;
            _accumX += (rx / rMag) * speed;
            _accumY -= (ry / rMag) * speed;

            int dx = (int)_accumX;
            int dy = (int)_accumY;
            _accumX -= dx;
            _accumY -= dy;
            if (dx != 0 || dy != 0)
                Win32Interop.SendMouseMove(dx, dy);
        }

        // Left Stick Scroll
        double ly = gp.sThumbLY / 32768.0;
        if (Math.Abs(ly) > Math.Max(0.2, cfg.LeftDeadzone))
        {
            Win32Interop.SendMouseWheel((int)(ly * 28));
        }

        // Confirm (A, or B when SwapAbxy) or RT = Left Click
        ushort leftMask = (ushort)(cfg.SwapAbxy ? XInputInterop.GamepadButtons.B : XInputInterop.GamepadButtons.A);
        ushort rightMask = (ushort)(cfg.SwapAbxy ? XInputInterop.GamepadButtons.A : XInputInterop.GamepadButtons.B);
        bool lDown = (gp.wButtons & leftMask) != 0 ||
                     (gp.bRightTrigger / 255.0) > (1.0 - cfg.TriggerThreshold * 2);
        if (lDown != _prevLeftClick)
        {
            Win32Interop.SendMouseButton(lDown ? Win32Interop.MOUSEEVENTF_LEFTDOWN : Win32Interop.MOUSEEVENTF_LEFTUP);
            _prevLeftClick = lDown;
        }

        // Cancel (B, or A when SwapAbxy) or LT = Right Click
        bool rDown = (gp.wButtons & rightMask) != 0 ||
                     (gp.bLeftTrigger / 255.0) > (1.0 - cfg.TriggerThreshold * 2);
        if (rDown != _prevRightClick)
        {
            Win32Interop.SendMouseButton(rDown ? Win32Interop.MOUSEEVENTF_RIGHTDOWN : Win32Interop.MOUSEEVENTF_RIGHTUP);
            _prevRightClick = rDown;
        }
    }

    private void ReleaseMouseButtonsIfHeld()
    {
        if (_prevLeftClick)
        {
            Win32Interop.SendMouseButton(Win32Interop.MOUSEEVENTF_LEFTUP);
            _prevLeftClick = false;
        }
        if (_prevRightClick)
        {
            Win32Interop.SendMouseButton(Win32Interop.MOUSEEVENTF_RIGHTUP);
            _prevRightClick = false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var kv in _activeHolds)
        {
            if (_activeHolds.TryRemove(kv.Key, out var t))
            {
                Interlocked.Exchange(ref t.Completed, 1);
                try { t.Cts.Cancel(); } catch { }
            }
        }
        try { _cts?.Cancel(); } catch { }
        try { _loopTask?.Wait(500); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        try { XInputInterop.SetVibration(_activeUserIndex, 0, 0); } catch { }
        ReleaseMouseButtonsIfHeld();
        if (_hookHandle != IntPtr.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }
}

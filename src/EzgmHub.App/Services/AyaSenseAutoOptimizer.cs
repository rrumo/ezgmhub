using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using EzgmHub.Models;
using EzgmHub.Native;
using Microsoft.Win32;

namespace EzgmHub.Services;

/// <summary>
/// The "just make it run well" engine.
///
/// Per game (AutoTune):
///   1. Known game → apply its learned TDP, frame cap and refresh rate immediately.
///   2. New game   → probe ~20 s at full power to see what it can do, pick a target the device can
///      hold (60 / 40 / 30 fps), set the matching refresh rate and RTSS frame cap, then walk TDP down
///      until the target just holds. The result is saved per game, separately for battery and AC.
///   3. While playing → small corrections if FPS sags or there is headroom.
///   4. Game closes → refresh rate, resolution, frame cap and CPU boost go back to how they were.
/// Without an FPS source (no admin / ETW and no RTSS) it falls back to a GPU-load heuristic.
///
/// Also owns: fan policy (EC curve by default, custom curve, fixed), charge limit with hysteresis,
/// bypass charging, GPU clock cap, CPU boost, low-battery and overheat warnings.
/// </summary>
public sealed class AyaSenseAutoOptimizer : IDisposable
{
    private readonly ConfigService _config;
    private readonly HardwareTelemetryService _telemetry;
    private readonly RyzenAdjBridge _ryzen;
    private readonly AyaneoEcBridge _ec;
    private readonly GameLibraryService _library;
    private readonly DisplayAudioService _displayAudio;
    private readonly FpsMonitorService _fps;
    private CancellationTokenSource? _cts;
    private readonly object _tickLock = new();

    private int _currentTdp = 15;
    private int _lastAppliedTdp = -1;
    private DateTime _lastTdpAssertUtc = DateTime.MinValue;
    private DateTime _tdpRetryUtc = DateTime.MinValue;
    private bool _everAppliedTdp;
    private DateTime _chargeRetryUtc = DateTime.MinValue;
    private bool? _lastPluggedState;

    private string _fanState = string.Empty;
    private DateTime _lastFanAssertUtc = DateTime.MinValue;
    private int _curvePct = -1;

    private bool? _chargeHold;
    private bool? _boostApplied = true; // assume the user's plan is in charge until we turn boost off
    private (string Ac, string Dc)? _boostOriginal;
    private int _gpuCapApplied = -1;

    private int _lowBatteryWarned = 101;
    private int _hotTicks;
    private DateTime _lastHotToastUtc = DateTime.MinValue;
    private DateTime _lastAutoHibernateUtc = DateTime.MinValue;

    // ── current game session ──
    private sealed class Session
    {
        public string Key = "";
        public string Title = "";
        public int Pid;
        public DateTime StartUtc = DateTime.UtcNow;
        public string Phase = "probe"; // probe | tune | hold | manual | heuristic
        public int TargetFps;
        public int Tdp;
        public int ProbeSum, ProbeN, ProbeLowSum;
        public DateTime LastStepUtc = DateTime.UtcNow;
        public int StableTicks;
        public int SagTicks;
        public DateTime LastSaveUtc = DateTime.MinValue;
        public (string Res, int Hz)? RestoreMode;
        public bool CapApplied;
        public readonly DateTime RealStartUtc = DateTime.UtcNow;
        public bool Background;          // game still running, AYANova (home or quick menu) is in front
        public DateTime BackgroundSinceUtc;
        public DateTime GoneSinceUtc;      // process vanished; kept briefly for a launcher → game hand-off
        public volatile bool QuitRequested;
        public long FpsSum, FpsN;
    }

    /// <summary>A game came to the front (just started, or the player went back to it).</summary>
    public event Action<string, string>? GameEntered;
    /// <summary>The game process exited: id, title, minutes played this session, average fps (0 = unknown).</summary>
    public event Action<string, string, int, int>? GameEnded;

    private static bool IsAlive(int pid)
    {
        if (pid <= 0) return false;
        Process p;
        try { p = Process.GetProcessById(pid); }
        catch { return false; } // ArgumentException: no such process
        using (p)
        {
            // HasExited needs a handle; an elevated game (or one with anti-cheat) denies that to a normal-rights
            // EzgmHub. The process is in the list, so it is running: never end its session for that.
            try { return !p.HasExited; }
            catch { return true; }
        }
    }
    private volatile Session? _session;
    private volatile bool _disposed;
    private readonly object _boostLock = new();
    private volatile bool _boostWanted = true;
    private bool? _lastAcBypassSetting;

    private int _liveFps, _low1;
    private string _fpsSource = "";

    public string CurrentStatusText { get; private set; } = "대기 중";
    public string ActiveScenarioText { get; private set; } = "";
    public string AutoTuneNote { get; private set; } = "";
    public bool ChargeLimitHolding => _chargeHold == true;
    public event Action<string>? ToastRequested;

    public AyaSenseAutoOptimizer(
        ConfigService config,
        HardwareTelemetryService telemetry,
        RyzenAdjBridge ryzen,
        AyaneoEcBridge ec,
        GameLibraryService library,
        DisplayAudioService displayAudio,
        FpsMonitorService fps)
    {
        _config = config;
        _telemetry = telemetry;
        _ryzen = ryzen;
        _ec = ec;
        _library = library;
        _displayAudio = displayAudio;
        _fps = fps;
        _telemetry.OptimizerStatusProvider = () => CurrentStatusText;
        _telemetry.PowerScenarioProvider = () => ActiveScenarioText;
        _telemetry.LiveFpsProvider = () => _liveFps;
        _telemetry.ExtraProvider = snap =>
        {
            snap.FpsLow1 = _low1;
            snap.FpsSource = _fpsSource;
            snap.AutoTuneNote = AutoTuneNote;
            snap.ActiveGameId = _session?.Key ?? "";
            snap.ActiveGameTitle = _session?.Title ?? "";
            snap.ActiveGameMinutes = _session is { } ss ? (int)(DateTime.UtcNow - ss.RealStartUtc).TotalMinutes : 0;
            snap.ChargeLimitHolding = ChargeLimitHolding;
        };

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => LoopAsync(_cts.Token));
    }

    public static int ComputeBatteryGuardTdp(double remainingWh, int targetMinutes)
    {
        if (targetMinutes <= 0 || remainingWh <= 0) return 20;
        double hours = Math.Max(0.25, targetMinutes / 60.0);
        double totalSystemBudgetW = remainingWh / hours;
        // Screen + RAM + SSD + VRM overhead on the AYANEO 2 is roughly 5.5 W.
        int tdp = (int)Math.Round(totalSystemBudgetW - 5.5);
        return Math.Clamp(tdp, 6, 26);
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.Mode == PowerModes.StatusChange)
            Task.Run(() =>
            {
                try { CheckAndApplyPowerScenario(emitToast: true, refreshTelemetry: true); }
                catch (Exception ex) { AppLogger.Warn("AyaSense", $"Power scenario warning: {ex.Message}"); }
            });
        else if (e.Mode == PowerModes.Resume)
            ForceReassert();
    }

    /// <summary>Clears cached state so the next tick rewrites everything (after sleep the EC and SMU forget).</summary>
    public void ForceReassert()
    {
        lock (_tickLock)
        {
            _lastAppliedTdp = -1;
            _tdpRetryUtc = _chargeRetryUtc = DateTime.MinValue;
            _fanState = string.Empty;
            _chargeHold = null;
            if (_boostApplied == false) _boostApplied = null;
            _gpuCapApplied = -1;
        }
    }

    public void CheckAndApplyPowerScenario(bool emitToast, bool refreshTelemetry = false)
    {
        var snap = refreshTelemetry || _telemetry.Latest.RamTotalMb == 0 ? _telemetry.CollectOnce() : _telemetry.Latest;
        // The 2 s loop and the PowerModeChanged handler both land here; without the lock a plug event could be
        // handled twice (two toasts, brightness set twice) or the bypass sync could interleave with a tick.
        lock (_tickLock)
        {
            var perf = _config.Current.Performance;
            bool plugged = snap.IsPluggedIn;

            if (_lastPluggedState == plugged)
            {
                // Settings changed while the power state stayed the same: keep the label and the AC bypass in step.
                if (plugged && perf.AutoPowerScenarioEnabled && _lastAcBypassSetting is bool lastAc && lastAc != perf.AcScenarioBypassCharge)
                {
                    _lastAcBypassSetting = perf.AcScenarioBypassCharge;
                    if (perf.ChargeBypassEnabled != perf.AcScenarioBypassCharge)
                        _config.Update(c => c.Performance.ChargeBypassEnabled = perf.AcScenarioBypassCharge);
                }
                ActiveScenarioText = ScenarioLabel(perf, plugged);
                return;
            }
            bool firstInit = _lastPluggedState == null;
            _lastPluggedState = plugged;
            _lowBatteryWarned = 101;
            _chargeHold = null;
            // The AYANEO firmware resets STAPM when the power source changes: send ours again on the next tick.
            _lastAppliedTdp = -1;
            _tdpRetryUtc = _chargeRetryUtc = DateTime.MinValue;

            if (!perf.AutoPowerScenarioEnabled)
            {
                ActiveScenarioText = ScenarioLabel(perf, plugged);
                return;
            }

            if (plugged)
            {
                _lastAcBypassSetting = perf.AcScenarioBypassCharge;
                if (perf.AcScenarioBypassCharge != perf.ChargeBypassEnabled)
                    _config.Update(c => c.Performance.ChargeBypassEnabled = perf.AcScenarioBypassCharge);
                ActiveScenarioText = ScenarioLabel(perf, plugged);
                if (!firstInit)
                {
                    _displayAudio.SetBrightness(perf.AcScenarioBrightness);
                    if (emitToast) ToastRequested?.Invoke(perf.AcScenarioBypassCharge ? "전원 연결됨 · 바이패스 충전" : "전원 연결됨");
                }
            }
            else
            {
                _lastAcBypassSetting = null;
                if (perf.ChargeBypassEnabled) _config.Update(c => c.Performance.ChargeBypassEnabled = false);
                ActiveScenarioText = ScenarioLabel(perf, plugged);
                if (!firstInit)
                {
                    _displayAudio.SetBrightness(perf.BatteryScenarioBrightness);
                    if (emitToast) ToastRequested?.Invoke("배터리로 전환됨");
                }
            }
        }
    }

    /// <summary>Label from the live settings, so it never claims bypass charging after the user turned it off.</summary>
    private static string ScenarioLabel(PerformanceConfig perf, bool plugged)
    {
        if (!perf.AutoPowerScenarioEnabled) return plugged ? "충전 중" : "배터리";
        if (!plugged) return "배터리";
        return perf.ChargeBypassEnabled ? "독 모드 · 바이패스 충전" : "독 모드";
    }

    public void ReapplyCurrentState()
    {
        try
        {
            ForceReassert();
            CheckAndApplyPowerScenario(emitToast: false);
            lock (_tickLock) { if (!_disposed) Tick(); }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AyaSense", $"ReapplyCurrentState warning: {ex.Message}");
        }
    }

    /// <summary>Forgets what was learned for a game so the next launch measures again.</summary>
    public void ResetLearning(string gameId)
    {
        if (string.IsNullOrEmpty(gameId)) return;
        _config.Update(c =>
        {
            if (c.PerGameProfiles.TryGetValue(gameId, out var p)) p.AutoTune = null;
        });
        lock (_tickLock)
        {
            var s = _session;
            // A fixed per-game TDP ("manual") or AutoTune switched off is not learning; leave those alone.
            if (s == null || s.Key != gameId || s.Phase == "manual" || !_config.Current.Performance.AutoTuneEnabled) return;
            var snap = _telemetry.Latest;
            int maxTdp = snap.IsPluggedIn ? 28 : Math.Min(25, _config.Current.Performance.BatteryTdpCapWatts);
            // Measure again from scratch: full power, fresh timers, and no learned frame cap holding the probe down.
            if (s.CapApplied && _config.Current.PerGameProfiles.TryGetValue(gameId, out var prof) && prof.FpsCapOverride is not > 0)
            {
                RtssBridge.SetFrameLimit(0);
                s.CapApplied = false;
            }
            s.Phase = "probe";
            s.ProbeN = s.ProbeSum = s.ProbeLowSum = 0;
            s.StableTicks = s.SagTicks = 0;
            s.TargetFps = 0;
            s.Tdp = maxTdp;
            s.StartUtc = s.LastStepUtc = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Quick-menu FPS limit for the game that is running now: applies through RTSS at once and remembers it
    /// as that game's override (0 = no limit, -1 = back to automatic).
    /// </summary>
    public string ActiveGameTitle => _session?.Title ?? "";

    /// <summary>Id of the game session that is in front right now (null while in menus / on the desktop).</summary>
    public string? ForegroundGameId => _session is { Background: false } s ? s.Key : null;

    /// <summary>Brings the running game back to the front (from the home screen or the quick menu).</summary>
    public bool ResumeGame()
    {
        var s = _session;
        if (s == null || !IsAlive(s.Pid)) return false;
        IntPtr h = Win32Interop.FindMainWindow(s.Pid);
        if (h == IntPtr.Zero) return false;
        if (Win32Interop.IsIconic(h)) Win32Interop.ShowWindow(h, 9); // SW_RESTORE
        // Plain SetForegroundWindow is refused while another app holds the foreground lock (it only flashes).
        return Win32Interop.ForceForeground(h);
    }

    /// <summary>Closes the running game like its own window's X button; with <paramref name="force"/> ends the process tree.</summary>
    public async Task<(bool Ok, string Message)> QuitGameAsync(bool force)
    {
        var s = _session;
        if (s == null) return (false, "실행 중인 게임이 없습니다");
        s.QuitRequested = true; // closed on purpose: no launcher hand-off grace
        try
        {
            using var p = Process.GetProcessById(s.Pid);
            if (force)
            {
                p.Kill(entireProcessTree: true);
                return (true, $"{s.Title}을(를) 강제로 껐습니다");
            }
            IntPtr h = Win32Interop.FindMainWindow(s.Pid);
            // PostMessage, not SendMessage: a hung game would block the UI thread (and with it the keyboard hook).
            if (h != IntPtr.Zero) Win32Interop.PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
            else p.CloseMainWindow();
            var exited = await Task.Run(() => p.WaitForExit(6000));
            return exited ? (true, $"{s.Title}을(를) 껐습니다") : (false, "게임이 아직 켜져 있습니다. 게임 안에서 종료 확인 창이 떴는지 보고, 한 번 더 누르면 강제로 끕니다");
        }
        catch (ArgumentException)
        {
            return (true, "게임이 이미 꺼졌습니다");
        }
        catch (Exception ex)
        {
            return (false, $"게임을 끄지 못했습니다 ({ex.Message})");
        }
    }

    public (bool Applied, string GameId, string Message) SetSessionFpsCap(int fps)
    {
        var s = _session;
        if (s == null) return (false, "", "실행 중인 게임이 없습니다");
        // -1 = automatic, 0 = no limit, otherwise a sane frame limit.
        fps = fps < 0 ? -1 : fps == 0 ? 0 : Math.Clamp(fps, 15, 240);
        _config.Update(c =>
        {
            if (!c.PerGameProfiles.TryGetValue(s.Key, out var p)) c.PerGameProfiles[s.Key] = p = new GameProfile();
            p.FpsCapOverride = fps < 0 ? null : fps;
        });
        if (!RtssBridge.IsInstalled) return (false, s.Key, "FPS 제한에는 RivaTuner(RTSS)가 필요합니다");
        int effective = fps;
        if (fps < 0)
        {
            var perf = _config.Current.Performance;
            effective = perf.AutoFpsCap && s.TargetFps > 0 && s.Phase is "hold" or "tune" ? s.TargetFps : 0;
        }
        bool ok = RtssBridge.SetFrameLimit(effective);
        lock (_tickLock)
        {
        s.CapApplied = ok && effective > 0;
        if (ok && effective > 0 && s.TargetFps > effective)
        {
            // Lower limit than the learned target: re-tune downward so the TDP follows the new ceiling.
            s.TargetFps = effective;
            if (s.Phase == "hold") { s.Phase = "tune"; s.StableTicks = 0; s.LastStepUtc = DateTime.UtcNow; }
        }
        }
        return (ok, s.Key, ok ? (effective > 0 ? $"{effective}fps로 제한" : "FPS 제한 해제") : "RTSS가 실행 중이 아닙니다");
    }

    public void ExecuteSafeHibernate()
    {
        try
        {
            lock (_tickLock)
            {
                EndSession();
                _ec.SetFanAuto();
                _fanState = "auto";
            }
            AppLogger.Info("AyaSense", "Executing safe hibernate");
            _displayAudio.ExecutePowerAction("hibernate");
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AyaSense", $"ExecuteSafeHibernate warning: {ex.Message}");
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        int n = 0;
        while (!ct.IsCancellationRequested && !_disposed)
        {
            try
            {
                CheckAndApplyPowerScenario(emitToast: true);
                // Dispose may run between the loop check and here; a tick after it would re-apply TDP / bypass.
                lock (_tickLock) { if (_disposed) break; Tick(); }
                CheckAutoHibernateIdle();
                if (++n % 12 == 0) _fps.Prune();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AyaSense", $"Tick error: {ex.Message}");
            }
            try { await Task.Delay(2000, ct); } catch { break; }
        }
    }

    private void CheckAutoHibernateIdle()
    {
        int idleMins = _config.Current.General.AutoHibernateIdleMinutes;
        if (idleMins <= 0) return;
        var snap = _telemetry.Latest;
        if (snap.IsPluggedIn || snap.ForegroundIsFullscreen) return;
        // Gamepad input does not reset the Windows idle timer: a windowed game played with the built-in
        // controller looked "idle" and was hibernated mid-session.
        if (_session != null) return;
        if ((DateTime.UtcNow - _lastAutoHibernateUtc).TotalMinutes < 3) return;
        if (Win32Interop.GetLastInputIdleSeconds() >= idleMins * 60)
        {
            _lastAutoHibernateUtc = DateTime.UtcNow;
            AppLogger.Info("AyaSense", $"Battery idle {idleMins}m reached; hibernating.");
            ExecuteSafeHibernate();
        }
    }

    // ───────────────────────────── main tick ─────────────────────────────

    private void Tick()
    {
        var cfg = _config.Current;
        var perf = cfg.Performance;
        var snap = _telemetry.Latest;
        int maxTdp = snap.IsPluggedIn ? 28 : Math.Min(25, perf.BatteryTdpCapWatts);

        // Name, pid and fullscreen state must come from the same moment. The telemetry snapshot is up to 5 s old
        // while the UI is hidden; pairing its stale game name with the desktop's fresh pid "handed the session
        // over" to explorer.exe, so the game never ended (no TDP / refresh-rate / frame-cap restore).
        var (fgProc, _, fgFullscreen, _, _, fgPid) = Win32Interop.GetForegroundAppInfoWithPid();
        var matched = IsDesktopApp(fgProc) ? null : _library.MatchProcess(fgProc, fgPid);
        // an unknown app covering the screen counts only if it is not a known desktop program (ChatGPT maximised was a "game")
        bool inGame = fgPid > 0 && fgPid != Environment.ProcessId
                      && (matched != null || (fgFullscreen && !IsDesktopApp(fgProc) && !GameLibraryService.NotGameNames.Contains(fgProc)));

        // Keep measuring a game that is still running behind the quick menu.
        ReadFps(inGame ? fgPid : _session?.Pid ?? 0);

        // Session bookkeeping. A session lives as long as the game *process*: opening AYANova or the quick menu
        // over a running game pauses tuning instead of tearing down the FPS cap and display mode.
        string key = matched?.Id ?? (inGame ? "proc:" + fgProc.ToLowerInvariant() : "");
        var nowUtc = DateTime.UtcNow;
        if (!inGame)
        {
            if (_session is { } bg)
            {
                // Only real library games outlive the foreground; an unknown fullscreen app ends its session.
                bool gone = !IsAlive(bg.Pid);
                if (gone && !bg.QuitRequested && !bg.Key.StartsWith("proc:", StringComparison.Ordinal) && (nowUtc - bg.RealStartUtc).TotalMinutes < 5
                    && (bg.GoneSinceUtc == default || (nowUtc - bg.GoneSinceUtc).TotalSeconds < 10))
                {
                    // Launcher → game hand-off: the launcher exits a few seconds before the game window appears.
                    // Ending at once fired GameEnded, so Home jumped in front of the starting game and the learned
                    // settings were torn down and probed again. Wait for the same library entry to come back
                    // (only early in a session; a game quit after real play ends at once).
                    if (bg.GoneSinceUtc == default) bg.GoneSinceUtc = nowUtc;
                    if (!bg.Background) { bg.Background = true; bg.BackgroundSinceUtc = nowUtc; }
                }
                else if (gone) EndSession(exited: true);
                // Opening the quick menu / home over an unrecognised game ended its session too: the refresh rate
                // and frame cap were undone and re-probed (screen blanking twice) on every menu visit.
                else if (bg.Key.StartsWith("proc:", StringComparison.Ordinal) && fgPid != Environment.ProcessId) EndSession();
                else if (!bg.Background) { bg.Background = true; bg.BackgroundSinceUtc = nowUtc; }
            }
        }
        else if (_session == null || _session.Key != key)
        {
            if (_session != null) EndSession(exited: !IsAlive(_session.Pid));
            var started = BeginSession(key, matched?.Title ?? fgProc, fgPid, maxTdp, snap.IsPluggedIn);
            GameEntered?.Invoke(key, started.Title);
        }
        else
        {
            var s0 = _session;
            if (s0.Pid != fgPid && !IsAlive(s0.Pid)) s0.Pid = fgPid; // launcher handed over to the real game (same library entry)
            s0.GoneSinceUtc = default;
            if (s0.Background)
            {
                s0.Background = false;
                var away = nowUtc - s0.BackgroundSinceUtc;
                s0.StartUtc += away;      // measuring windows do not count time spent in menus
                s0.LastStepUtc += away;
                GameEntered?.Invoke(s0.Key, s0.Title);
            }
        }

        if (_session is { } live) SyncSessionProfile(live, cfg, maxTdp);

        int desiredTdp;
        string label;

        if (!perf.AutoOptimizeEnabled && perf.ManualPreset != "auto")
        {
            desiredTdp = perf.ManualPreset switch
            {
                "eco" => 8,
                "balanced" => 15,
                "performance" => 22,
                "turbo" => maxTdp,
                "custom" => perf.CustomTdpWatts,
                _ => 15
            };
            label = perf.ManualPreset switch
            {
                "eco" => LocalizationService.Pick("Eco", "절전"),
                "balanced" => LocalizationService.Pick("Balanced", "균형"),
                "performance" => LocalizationService.Pick("Performance", "성능"),
                "turbo" => LocalizationService.Pick("Turbo", "터보"),
                "custom" => LocalizationService.Pick("Custom", "직접 설정"),
                _ => LocalizationService.Pick("Balanced", "균형")
            };
            AutoTuneNote = "";
        }
        else if (_session == null)
        {
            desiredTdp = 8;
            label = LocalizationService.Pick("Idle", "대기");
            AutoTuneNote = "";
        }
        else
        {
            (desiredTdp, label) = TuneSession(_session, perf, snap, maxTdp);
        }

        if (!snap.IsPluggedIn && perf.TargetPlaytimeMinutes > 0)
        {
            int guard = ComputeBatteryGuardTdp(snap.BatteryRemainingWh, perf.TargetPlaytimeMinutes);
            if (desiredTdp > guard)
            {
                desiredTdp = guard;
                label += LocalizationService.Pick(" · Battery Guard", " · 배터리 목표");
            }
        }

        if (snap.CpuTempC >= perf.ThermalCapCelsius)
        {
            // Never *raise* the limit to cool down: a 6 W target used to become 8 W here.
            desiredTdp = Math.Min(desiredTdp, Math.Max(8, desiredTdp - 3));
            label += LocalizationService.Pick(" · Thermal Cap", " · 과열 방지");
        }

        desiredTdp = Math.Clamp(desiredTdp, 5, 30);
        // Ramp in 2 W steps so the fan does not spike when a game starts.
        if (Math.Abs(desiredTdp - _currentTdp) > 2) _currentTdp += Math.Sign(desiredTdp - _currentTdp) * 2;
        else _currentTdp = desiredTdp;

        // A failed apply (SMU busy, backend not ready yet) used to be cached as done and never retried, and the
        // firmware puts its own STAPM back on power-source changes: retry failures every 10 s, re-send every 60 s.
        var tdpNow = DateTime.UtcNow;
        if (!_ryzen.IsReady)
        {
            // No backend: ApplyTdp only records the target (HUD / battery estimate), so call it on changes only.
            if (_currentTdp != _lastAppliedTdp)
            {
                _ryzen.ApplyTdp(_currentTdp, perf.ThermalCapCelsius);
                _lastAppliedTdp = _currentTdp;
            }
        }
        else if (_currentTdp != _lastAppliedTdp ? tdpNow >= _tdpRetryUtc : (tdpNow - _lastTdpAssertUtc).TotalSeconds >= 60)
        {
            _lastTdpAssertUtc = tdpNow;
            if (_ryzen.ApplyTdp(_currentTdp, perf.ThermalCapCelsius))
            {
                _lastAppliedTdp = _currentTdp;
                _everAppliedTdp = true;
            }
            else
            {
                _lastAppliedTdp = -1;
                _tdpRetryUtc = tdpNow.AddSeconds(10);
            }
        }

        ApplyGpuAndBoost(perf, snap);
        ApplyCharging(perf, snap);
        string rawFan = ApplyFan(perf, snap.CpuTempC, _session != null);
        string fan = rawFan == "자동" ? LocalizationService.Pick("Auto", "자동") : rawFan;
        Warn(perf, snap);

        string fpsPart = _liveFps > 0 ? $" · {_liveFps}fps" : "";
        CurrentStatusText = LocalizationService.Pick(
            $"{label} · {_currentTdp}W · Fan {fan}{fpsPart}",
            $"{label} · {_currentTdp}W · 팬 {fan}{fpsPart}");
    }

    private void ReadFps(int pid)
    {
        if (pid <= 0) { _liveFps = _low1 = 0; _fpsSource = ""; return; }
        if (_fps.IsRunning)
        {
            var (f, l) = _fps.Read(pid);
            if (f > 0) { _liveFps = f; _low1 = l; _fpsSource = "etw"; return; }
        }
        int r = ReadRtssForegroundFps();
        _liveFps = r;
        _low1 = 0;
        _fpsSource = r > 0 ? "rtss" : "";
    }

    private Session BeginSession(string key, string title, int pid, int maxTdp, bool plugged)
    {
        var cfg = _config.Current;
        var perf = cfg.Performance;
        cfg.PerGameProfiles.TryGetValue(key, out var prof);
        var s = new Session { Key = key, Title = title, Pid = pid };
        _session = s;

        // Manual per-game overrides always win.
        int? hz = prof?.RefreshOverride;
        string? res = prof?.ResolutionOverride;
        int? cap = prof?.FpsCapOverride;

        // The per-game power tier was saved from the game page but never used; a fixed tier behaves like a fixed TDP.
        int? tierTdp = TierTdp(prof?.AutoTier, maxTdp);

        if (prof?.TdpOverride is int fixedTdp and > 0)
        {
            s.Phase = "manual";
            s.Tdp = Math.Clamp(fixedTdp, 5, 30);
        }
        else if (tierTdp is int tier)
        {
            s.Phase = "manual";
            s.Tdp = Math.Clamp(tier, 5, 30);
        }
        else if (perf.AutoTuneEnabled && prof?.AutoTune is { State: "tuned" } learned)
        {
            s.Phase = "hold";
            s.TargetFps = learned.TargetFps;
            int saved = plugged ? learned.TdpAc : learned.TdpBattery;
            s.Tdp = saved > 0 ? Math.Min(saved, maxTdp) : Math.Min(15, maxTdp);
            hz ??= perf.AutoRefreshRate && learned.RefreshHz > 0 ? learned.RefreshHz : null;
            cap ??= perf.AutoFpsCap && learned.FpsCap > 0 ? learned.FpsCap : null;
            if (string.IsNullOrEmpty(res) && perf.AutoResolution && !string.IsNullOrEmpty(learned.Resolution)) res = learned.Resolution;
            ToastRequested?.Invoke($"{title} · 저장된 최적 설정 적용 ({learned.TargetFps}fps · {s.Tdp}W)");
        }
        else if (perf.AutoTuneEnabled)
        {
            s.Phase = "probe";
            s.Tdp = maxTdp;
        }
        else
        {
            s.Phase = "heuristic";
            s.Tdp = 15;
        }

        if (hz != null || res != null) ApplyDisplay(s, res, hz);
        if (cap is int c && c > 0) s.CapApplied = RtssBridge.SetFrameLimit(c);
        AppLogger.Info("AyaSense", $"Session start {key} phase={s.Phase} tdp={s.Tdp} hz={hz} cap={cap} res={res}");
        return s;
    }

    private static int? TierTdp(string? tier, int maxTdp) => tier switch
    {
        "eco" => 8,
        "balanced" => 15,
        "performance" => 22,
        "turbo" => maxTdp,
        _ => null
    };

    /// <summary>
    /// Per-game TDP / tier edits made while the game runs (game page, 딸깍 최적화) only reached the session on the
    /// next launch: a cleared fixed TDP kept the game pinned, and a new one was ignored.
    /// </summary>
    private void SyncSessionProfile(Session s, AppConfig cfg, int maxTdp)
    {
        cfg.PerGameProfiles.TryGetValue(s.Key, out var prof);
        int? fixedTdp = prof?.TdpOverride is int t and > 0 ? t : TierTdp(prof?.AutoTier, maxTdp);
        if (fixedTdp is int f)
        {
            f = Math.Clamp(f, 5, 30);
            if (s.Phase != "manual" || s.Tdp != f)
            {
                s.Phase = "manual";
                s.Tdp = f;
            }
            return;
        }
        if (s.Phase != "manual") return;

        // The fixed value was removed: hand the game back to learning (or its learned result).
        var now = DateTime.UtcNow;
        s.ProbeN = s.ProbeSum = s.ProbeLowSum = 0;
        s.StableTicks = s.SagTicks = 0;
        s.StartUtc = s.LastStepUtc = now;
        if (cfg.Performance.AutoTuneEnabled && prof?.AutoTune is { State: "tuned" } learned)
        {
            s.Phase = "hold";
            s.TargetFps = learned.TargetFps;
            int saved = _lastPluggedState == true ? learned.TdpAc : learned.TdpBattery;
            s.Tdp = saved > 0 ? Math.Min(saved, maxTdp) : Math.Min(15, maxTdp);
        }
        else if (cfg.Performance.AutoTuneEnabled)
        {
            s.Phase = "probe";
            s.TargetFps = 0;
            s.Tdp = maxTdp;
        }
        else
        {
            s.Phase = "heuristic";
            s.Tdp = 15;
        }
        AppLogger.Info("AyaSense", $"Session {s.Key}: fixed TDP removed, phase={s.Phase}");
    }

    private void EndSession(bool exited = false)
    {
        var s = _session;
        if (s == null) return;
        _session = null;
        try
        {
            if (s.CapApplied) RtssBridge.SetFrameLimit(0);
            if (s.RestoreMode is { } m)
            {
                var parts = m.Res.Split('x');
                if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
                    _displayAudio.SetDisplayMode(w, h, m.Hz, persist: false);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AyaSense", $"Session restore warning: {ex.Message}");
        }
        AutoTuneNote = "";
        AppLogger.Info("AyaSense", $"Session end {s.Key} exited={exited}");
        if (exited)
        {
            int minutes = (int)Math.Round((DateTime.UtcNow - s.RealStartUtc).TotalMinutes);
            int avg = s.FpsN > 0 ? (int)(s.FpsSum / s.FpsN) : 0;
            GameEnded?.Invoke(s.Key, s.Title, minutes, avg);
        }
    }

    private void ApplyDisplay(Session s, string? res, int? hz)
    {
        try
        {
            // The full list: the UI's top-8 cut drops 1280x800 on a 1920x1200 panel, so AutoResolution never applied.
            var (curRes, curHz, resList, hzList) = _displayAudio.GetDisplayModes(int.MaxValue);
            string targetRes = !string.IsNullOrEmpty(res) && resList.Contains(res) ? res : curRes;
            int targetHz = hz is int h && hzList.Contains(h) ? h : curHz;
            if (targetRes == curRes && targetHz == curHz) return;
            var p = targetRes.Split('x');
            if (_displayAudio.SetDisplayMode(int.Parse(p[0]), int.Parse(p[1]), targetHz, persist: false))
                s.RestoreMode ??= (curRes, curHz);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AyaSense", $"Display mode change failed: {ex.Message}");
        }
    }

    /// <summary>Returns the TDP this tick wants for the running game, and a short label.</summary>
    private (int Tdp, string Label) TuneSession(Session s, PerformanceConfig perf, HardwareSnapshot snap, int maxTdp)
    {
        int fps = _liveFps;
        bool haveFps = fps > 0;
        var now = DateTime.UtcNow;
        // Game paused behind the menus: never sit at the probe maximum while the player browses.
        if (s.Background) return (Math.Min(s.Phase is "probe" or "heuristic" ? 12 : s.Tdp, maxTdp), $"{s.Title} · 메뉴 보는 중");
        if (haveFps) { s.FpsSum += fps; s.FpsN++; }

        switch (s.Phase)
        {
            case "manual":
                AutoTuneNote = $"{s.Title} 전용 {s.Tdp}W";
                return (s.Tdp, $"{s.Title} 전용");

            case "probe":
            {
                if (!haveFps)
                {
                    // Give the game time to start presenting; then fall back to the load heuristic.
                    if ((now - s.StartUtc).TotalSeconds > 45) { s.Phase = "heuristic"; }
                    AutoTuneNote = "게임 측정 준비 중";
                    return (Math.Min(s.Tdp, maxTdp), "측정 중");
                }
                if ((now - s.StartUtc).TotalSeconds < 8) return (maxTdp, "측정 중"); // skip loading screens
                s.ProbeSum += fps; s.ProbeLowSum += _low1 > 0 ? _low1 : fps; s.ProbeN++;
                AutoTuneNote = $"최대 성능 측정 중 ({s.ProbeN * 2}/20초)";
                if (s.ProbeN < 10) return (maxTdp, "측정 중");

                int avg = s.ProbeSum / s.ProbeN;
                int low = s.ProbeLowSum / s.ProbeN;
                int target = perf.TargetFpsAutopilot > 0 ? perf.TargetFpsAutopilot
                    : avg >= 57 && low >= 45 ? 60
                    : avg >= 38 ? 40
                    : 30;
                // A limit the user picked for this game wins over the automatic one.
                _config.Current.PerGameProfiles.TryGetValue(s.Key, out var userProf);
                int? userCap = userProf?.FpsCapOverride;
                if (userCap is int uc && uc > 0) target = Math.Min(target, uc);
                s.TargetFps = target;
                s.Phase = "tune";
                s.Tdp = maxTdp;
                s.LastStepUtc = now;

                // 40 fps looks smooth only at 40 Hz; 30 and 60 divide 60 Hz evenly.
                if (perf.AutoRefreshRate) ApplyDisplay(s, null, target == 40 ? 40 : 60);
                if (userCap == null && perf.AutoFpsCap && RtssBridge.SetFrameLimit(target)) s.CapApplied = true;
                if (target == 30 && perf.AutoResolution) ApplyDisplay(s, "1280x800", null);
                ToastRequested?.Invoke($"{s.Title} · {target}fps 목표로 맞추는 중");
                return (s.Tdp, $"{target}fps 맞추는 중");
            }

            case "tune":
            {
                if (!haveFps) return (s.Tdp, $"{s.TargetFps}fps 맞추는 중");
                AutoTuneNote = $"{s.TargetFps}fps를 지키는 최소 전력 찾는 중 · {s.Tdp}W";
                if ((now - s.LastStepUtc).TotalSeconds < 4) return (s.Tdp, $"{s.TargetFps}fps 맞추는 중");
                s.LastStepUtc = now;
                int ceiling = s.CapApplied ? s.TargetFps - 1 : s.TargetFps + 3;
                if (fps >= ceiling && s.Tdp > 6)
                {
                    s.Tdp--;
                    s.StableTicks = 0;
                }
                else if (fps < s.TargetFps - 2 && s.Tdp < maxTdp)
                {
                    s.Tdp++;
                    s.StableTicks++;
                }
                else s.StableTicks++;

                if (s.StableTicks >= 5)
                {
                    s.Phase = "hold";
                    SaveLearned(s, snap.IsPluggedIn);
                    ToastRequested?.Invoke($"{s.Title} 최적화 완료 · {s.TargetFps}fps · {s.Tdp}W");
                }
                return (s.Tdp, $"{s.TargetFps}fps 맞추는 중");
            }

            case "hold":
            {
                AutoTuneNote = $"최적화됨 · {s.TargetFps}fps · {s.Tdp}W";
                if (haveFps && (now - s.LastStepUtc).TotalSeconds >= 5)
                {
                    s.LastStepUtc = now;
                    if (fps < s.TargetFps - 3) s.SagTicks++;
                    else s.SagTicks = 0;
                    // Heavier scene for 15 s straight: give it a watt and remember.
                    if (s.SagTicks >= 3 && s.Tdp < maxTdp)
                    {
                        s.Tdp++;
                        s.SagTicks = 0;
                        if ((now - s.LastSaveUtc).TotalSeconds > 60) SaveLearned(s, snap.IsPluggedIn);
                    }
                }
                return (s.Tdp, $"{s.TargetFps}fps 유지");
            }

            default: // heuristic: no FPS source
            {
                // Fallen back after 45 s without frames (long shader compile / loading screen, RTSS started late):
                // that session never learned even once frames were readable. Measure again when they appear.
                if (haveFps && perf.AutoTuneEnabled)
                {
                    s.Phase = "probe";
                    s.ProbeN = s.ProbeSum = s.ProbeLowSum = 0;
                    s.Tdp = maxTdp;
                    s.StartUtc = s.LastStepUtc = now;
                    AutoTuneNote = "게임 측정 준비 중";
                    return (maxTdp, "측정 중");
                }
                double load = Math.Max(snap.GpuUsagePercent, snap.CpuUsagePercent * 0.85);
                int tdp = load < 35 ? 11 : load < 72 ? 16 : maxTdp;
                AutoTuneNote = _fps.IsRunning ? "FPS를 읽지 못해 부하로 조절" : "FPS 측정 불가 · 부하로 조절 (관리자 권한 필요)";
                return (tdp, load < 35 ? "가벼운 게임" : load < 72 ? "일반 게임" : "고사양 게임");
            }
        }
    }

    private void SaveLearned(Session s, bool plugged)
    {
        s.LastSaveUtc = DateTime.UtcNow;
        // AvgFps is the session average, not whatever the last 2 s sample happened to be.
        int avg = s.FpsN > 0 ? (int)(s.FpsSum / s.FpsN) : _liveFps, low = _low1;
        _config.Update(c =>
        {
            if (!c.PerGameProfiles.TryGetValue(s.Key, out var p))
            {
                p = new GameProfile();
                c.PerGameProfiles[s.Key] = p;
            }
            var a = p.AutoTune ?? new AutoTuneResult();
            a.State = "tuned";
            a.TargetFps = s.TargetFps;
            if (plugged) a.TdpAc = s.Tdp; else a.TdpBattery = s.Tdp;
            if (a.TdpAc == 0) a.TdpAc = Math.Min(28, s.Tdp + 3);
            if (a.TdpBattery == 0) a.TdpBattery = s.Tdp;
            a.RefreshHz = c.Performance.AutoRefreshRate ? (s.TargetFps == 40 ? 40 : 60) : 0;
            a.FpsCap = s.CapApplied ? s.TargetFps : 0;
            a.Resolution = s.TargetFps == 30 && c.Performance.AutoResolution ? "1280x800" : "";
            a.AvgFps = avg;
            a.Low1Fps = low;
            a.UpdatedUtc = DateTime.UtcNow.ToString("O");
            p.AutoTune = a;
        });
    }

    // ───────────────────────────── power bits ─────────────────────────────

    private void ApplyGpuAndBoost(PerformanceConfig perf, HardwareSnapshot snap)
    {
        if (perf.GpuClockCapMhz != _gpuCapApplied)
        {
            if (_ryzen.SetGpuClockCap(perf.GpuClockCapMhz)) _gpuCapApplied = perf.GpuClockCapMhz;
            else _gpuCapApplied = perf.GpuClockCapMhz; // do not retry every tick on unsupported hardware
        }

        bool wantBoost = perf.CpuBoostMode switch
        {
            "on" => true,
            "off" => false,
            // Auto: on battery, light targets do not need 4.7 GHz bursts; they only cost heat and battery.
            _ => snap.IsPluggedIn || _session == null || _session.TargetFps == 0 || _session.TargetFps >= 60
        };
        if (_boostApplied != wantBoost)
        {
            _boostApplied = wantBoost;
            _boostWanted = wantBoost;
            // Off→on→off in quick succession queued tasks that could run out of order (or the "on" ran before
            // the "off" had saved the original value and returned early), leaving boost off for good. Each task
            // applies the *latest* wish under one lock instead of the value it was queued with.
            Task.Run(() =>
            {
                try { lock (_boostLock) { if (!_disposed) SetCpuBoost(_boostWanted); } }
                catch (Exception ex) { AppLogger.Warn("AyaSense", $"CPU boost change failed: {ex.Message}"); }
            });
        }
    }

    /// <summary>Turns processor boost off, or puts back exactly what the power plan had before.</summary>
    private void SetCpuBoost(bool on)
    {
        if (!on && _boostOriginal == null)
        {
            // "Current AC/DC Power Setting Index: 0x00000002" (localized text, so match the hex values).
            var q = RunHiddenCapture("powercfg.exe", "/q scheme_current sub_processor PERFBOOSTMODE");
            var hex = System.Text.RegularExpressions.Regex.Matches(q, @"0x0000000[0-9a-fA-F]").Select(m => m.Value).ToList();
            _boostOriginal = hex.Count >= 2 ? (hex[^2], hex[^1]) : ("2", "2");
        }
        var (ac, dc) = on ? (_boostOriginal ?? ("2", "2")) : ("0", "0");
        if (on && _boostOriginal == null) return; // never touched it
        RunHidden("powercfg.exe", $"/setacvalueindex scheme_current sub_processor PERFBOOSTMODE {ac}");
        RunHidden("powercfg.exe", $"/setdcvalueindex scheme_current sub_processor PERFBOOSTMODE {dc}");
        RunHidden("powercfg.exe", "/setactive scheme_current");
    }

    private static string RunHiddenCapture(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            if (p == null) return "";
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(); } catch { }
                return "";
            }
            return read.Wait(1000) ? read.Result : "";
        }
        catch { return ""; }
    }

    private void ApplyCharging(PerformanceConfig perf, HardwareSnapshot snap)
    {
        bool hold;
        if (!snap.IsPluggedIn) hold = false;
        else if (perf.ChargeBypassEnabled) hold = true;
        else if (perf.ChargeLimitEnabled)
        {
            // Stop at the limit, resume 3% below it so the EC is not toggled every minute.
            if (snap.BatteryPercent >= perf.ChargeLimitPercent) hold = true;
            else if (snap.BatteryPercent <= perf.ChargeLimitPercent - 3) hold = false;
            else hold = _chargeHold ?? false;
        }
        else hold = false;

        // A failed EC write (busy EC, another tool holding the EC mutex) was cached as applied and never retried
        // until the next plug event; keep the old state and try again in 10 s.
        if (_chargeHold != hold && DateTime.UtcNow >= _chargeRetryUtc)
        {
            if (_ec.SetChargeBypass(hold)) _chargeHold = hold;
            else _chargeRetryUtc = DateTime.UtcNow.AddSeconds(10);
        }
    }

    private string ApplyFan(PerformanceConfig perf, double tempC, bool inGame)
    {
        string mode = perf.FanMode;
        if (mode == "manual")
        {
            SetFanState($"pct:{perf.ManualFanPercent}", () => _ec.SetFanManual(perf.ManualFanPercent));
            return $"{perf.ManualFanPercent}%";
        }

        if (mode is "quiet" or "balanced" or "cool" or "custom" && tempC >= 25)
        {
            int target = mode == "custom" ? Interpolate(perf.FanCurve, tempC) : CurveFor(mode, tempC, inGame);
            // Hysteresis: only move when the curve changes by 5% or more.
            if (_curvePct < 0 || Math.Abs(target - _curvePct) >= 5) _curvePct = target;
            int pct = _curvePct;
            SetFanState($"pct:{pct}", () => _ec.SetFanManual(pct));
            return $"{pct}%";
        }

        _curvePct = -1;
        SetFanState("auto", _ec.SetFanAuto);
        return "자동";
    }

    public static int Interpolate(List<FanPoint> curve, double t)
    {
        var pts = curve.OrderBy(p => p.TempC).ToList();
        if (pts.Count == 0) return 40;
        if (t <= pts[0].TempC) return pts[0].Percent;
        for (int i = 1; i < pts.Count; i++)
        {
            if (t <= pts[i].TempC)
            {
                var a = pts[i - 1];
                var b = pts[i];
                double k = (t - a.TempC) / Math.Max(1, b.TempC - a.TempC);
                return (int)Math.Round(a.Percent + (b.Percent - a.Percent) * k);
            }
        }
        return pts[^1].Percent;
    }

    private static int CurveFor(string mode, double t, bool inGame) => mode switch
    {
        "quiet" => t < 60 ? 20 : t < 70 ? 30 : t < 80 ? 45 : t < 88 ? 65 : 85,
        "cool" => t < 50 ? 40 : t < 60 ? 55 : t < 70 ? 70 : 90,
        _ => t < 55 ? (inGame ? 30 : 22) : t < 65 ? 38 : t < 75 ? 52 : t < 85 ? 70 : 90,
    };

    private void SetFanState(string state, Func<bool> apply)
    {
        bool stale = (DateTime.UtcNow - _lastFanAssertUtc).TotalSeconds >= 60;
        if (state == _fanState && !stale) return;
        _fanState = state;
        _lastFanAssertUtc = DateTime.UtcNow;
        // A failed write (EC busy) left e.g. 20% on a hot APU for a full minute; retry it in 10 s instead.
        if (!apply()) _lastFanAssertUtc = DateTime.UtcNow.AddSeconds(-50);
    }

    private void Warn(PerformanceConfig perf, HardwareSnapshot snap)
    {
        if (perf.LowBatteryWarning && !snap.IsPluggedIn)
        {
            // Lowest matching level first: starting at 4% used to fire the 20%, 10% and 5% toasts on three
            // consecutive ticks.
            foreach (int level in new[] { 5, 10, 20 })
            {
                if (snap.BatteryPercent <= level && _lowBatteryWarned > level)
                {
                    _lowBatteryWarned = level;
                    ToastRequested?.Invoke(level == 5 ? $"배터리 {snap.BatteryPercent}% · 곧 꺼집니다. 저장하세요" : $"배터리 {snap.BatteryPercent}% 남음");
                    break;
                }
            }
        }
        if (perf.OverheatWarning && snap.CpuTempC >= perf.ThermalCapCelsius + 3)
        {
            if (++_hotTicks >= 3 && (DateTime.UtcNow - _lastHotToastUtc).TotalMinutes >= 5)
            {
                _lastHotToastUtc = DateTime.UtcNow;
                ToastRequested?.Invoke($"온도 {snap.CpuTempC:0}°C · 전력을 낮춰 식히는 중");
            }
        }
        else _hotTicks = 0;
    }

    private static void RunHidden(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false });
            p?.WaitForExit(3000);
        }
        catch { }
    }

    private static int ReadRtssForegroundFps()
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.Read);
            using var acc = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            uint sig = acc.ReadUInt32(0);
            if (sig != 0x53535452) return 0; // 'RTSS'
            uint appEntrySize = acc.ReadUInt32(8);
            uint appArrOffset = acc.ReadUInt32(12);
            uint appArrSize = acc.ReadUInt32(16);
            if (appEntrySize < 280 || appArrOffset == 0 || appArrSize == 0 || appArrSize > 512) return 0;

            var fg = Win32Interop.GetForegroundWindow();
            Win32Interop.GetWindowThreadProcessId(fg, out uint fgPid);
            uint nowTick = unchecked((uint)Environment.TickCount);

            for (uint i = 0; i < appArrSize; i++)
            {
                long offset = appArrOffset + (long)i * appEntrySize;
                uint pid = acc.ReadUInt32(offset);
                if (pid == 0) continue;
                if (fgPid > 0 && pid != fgPid) continue;
                uint time0 = acc.ReadUInt32(offset + 268);
                uint time1 = acc.ReadUInt32(offset + 272);
                uint frames = acc.ReadUInt32(offset + 276);
                if (time1 > time0 && frames > 0 && unchecked(nowTick - time1) < 2500)
                {
                    int fps = (int)Math.Round(frames * 1000.0 / (time1 - time0));
                    if (fps is > 0 and <= 500) return fps;
                }
            }
        }
        catch { }
        return 0;
    }

    private static bool IsDesktopApp(string proc)
    {
        if (string.IsNullOrWhiteSpace(proc)) return true;
        if (proc.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("firefox", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("brave", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("ezgmhub", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("vlc", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("mpv", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("Magpie", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("LosslessScaling", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("RTSS", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("Discord", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("steam", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("obs64", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("Taskmgr", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("cmd", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("notepad", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("WeMod", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("SlideToShutDown", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("AYANova", StringComparison.OrdinalIgnoreCase) ||
            proc.Equals("AYASpace", StringComparison.OrdinalIgnoreCase))
            return true;

        return proc.Contains("trainer", StringComparison.OrdinalIgnoreCase) ||
               proc.Contains("cheatengine", StringComparison.OrdinalIgnoreCase) ||
               proc.Contains("crashreport", StringComparison.OrdinalIgnoreCase) ||
               proc.Contains("crashhandler", StringComparison.OrdinalIgnoreCase) ||
               proc.Contains("overlay", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _cts?.Cancel();
        lock (_tickLock)
        {
            if (_disposed) return;
            _disposed = true;
            try { EndSession(); } catch { }
            try { _ec.SetChargeBypass(false); } catch { }
            try { if (_gpuCapApplied > 0) _ryzen.SetGpuClockCap(0); } catch { }
            // The SMU keeps the last limit until reboot: quitting from the menus left the idle 8 W (or a 6 W
            // battery-guard value) in place for games started afterwards. Leave the balanced 15 W instead.
            try { if (_everAppliedTdp && _ryzen.IsReady) _ryzen.ApplyTdp(15, _config.Current.Performance.ThermalCapCelsius); } catch { }
        }
        // After a resume ForceReassert turns _boostApplied=false into null, so "== false" missed it; restore
        // whenever we ever saved the plan's original value (SetCpuBoost(true) is a no-op otherwise).
        try { lock (_boostLock) SetCpuBoost(true); } catch { }
        _cts?.Dispose();
    }
}

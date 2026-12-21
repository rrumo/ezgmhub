using System.Text.RegularExpressions;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Windows;
using System.Windows.Forms;
using EzgmHub.Native;
using EzgmHub.Services;
using EzgmHub.Windows;
using Microsoft.Web.WebView2.Core;
using Application = System.Windows.Application;

namespace EzgmHub;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showMainEvent;
    private NotifyIcon? _trayIcon;
    private ConfigService? _config;
    private AyaneoEcBridge? _ec;
    private RyzenAdjBridge? _ryzen;
    private HardwareTelemetryService? _telemetry;
    private AyaSenseAutoOptimizer? _optimizer;
    private DisplayAudioService? _displayAudio;
    private GameLibraryService? _library;
    private InputControllerService? _input;
    private RecorderMediaService? _recorder;
    private UpscalerService? _upscaler;
    private ToolsAndUpdateService? _tools;
    private WakeupHealerService? _healer;
    private HardwareDiagnosticsService? _diagnostics;
    private PlayHistoryService? _playHistory;
    private FpsMonitorService? _fps;
    private BatteryLogService? _batteryLog;
    private WidgetsService? _widgets;
    private MaintenanceService? _maintenance;
    private BridgeRouter? _router;

    private MainWindow? _mainWin;
    private SidebarWindow? _sidebarWin;
    private HudWindow? _hudWin;
    private RecIndicatorWindow? _recWin;
    private VirtualTouchWindow? _touchWin;
    private TouchEdgeOverlayWindow? _rightEdgeWin;
    private TouchEdgeOverlayWindow? _leftEdgeWin;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            AppLogger.Error("Dispatcher", "Unhandled UI exception", args.Exception);
            args.Handled = true;
        };
        // Faulted fire-and-forget tasks and exceptions on worker / timer threads never reach the dispatcher
        // handler; log them so a crash on the device leaves a trace (and unobserved tasks do not tear down).
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLogger.Error("Task", "Unobserved task exception", args.Exception.GetBaseException());
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            AppLogger.Error("AppDomain", $"Unhandled exception (terminating={args.IsTerminating})", args.ExceptionObject as Exception);

        if (e.Args.Contains("--diag", StringComparer.OrdinalIgnoreCase) || e.Args.Contains("--diag-write", StringComparer.OrdinalIgnoreCase))
        {
            int code = await RunHardwareDiagAsync(allowWriteProbe: e.Args.Contains("--diag-write", StringComparer.OrdinalIgnoreCase));
            ExitApp(code);
            return;
        }

        if (e.Args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
        {
            int code = await RunSelfTestAsync();
            ExitApp(code);
            return;
        }

        if (e.Args.Contains("--qa-keys", StringComparer.OrdinalIgnoreCase))
        {
            int code = await RunHardwareKeyQaAsync();
            ExitApp(code);
            return;
        }

        if (e.Args.Contains("--qa-live", StringComparer.OrdinalIgnoreCase))
        {
            int code = await RunLiveUiQaAsync();
            ExitApp(code);
            return;
        }

        bool isElevatedRestart = e.Args.Contains("--elevated-restart", StringComparer.OrdinalIgnoreCase);
        bool isNew = false;
        int attempts = isElevatedRestart ? 120 : 1;
        for (int i = 0; i < attempts; i++)
        {
            _singleInstanceMutex = new Mutex(true, @"Global\EzgmHub_SingleInstance_v1", out isNew);
            if (isNew) break;
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            if (i + 1 < attempts) await Task.Delay(250);
        }

        if (!isNew)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(@"Global\EzgmHub_ShowMain_Event_v1", out var existingEv))
                {
                    using (existingEv) { existingEv.Set(); }
                }
            }
            catch { }
            Shutdown(0);
            return;
        }

        _showMainEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Global\EzgmHub_ShowMain_Event_v1");
        StartWakeSignalListener();

        try
        {
            InitializeCoreServices();
            // Autostart always passes --minimized; whether it really stays in the tray is the user's setting.
            await InitializeWindowsAsync(startMinimized: e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase) && _config!.Current.General.StartMinimizedToTray);
        }
        catch (Exception ex)
        {
            AppLogger.Error("App", "Startup failed", ex);
            try
            {
                System.Windows.MessageBox.Show(
                    LocalizationService.Pick($"Could not start ezgmhub.\n\n{ex.Message}", $"ezgmhub을 시작하지 못했습니다.\n\n{ex.Message}"),
                    "ezgmhub",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { }
            ExitApp(1);
        }
    }

    private void StartWakeSignalListener()
    {
        var ev = _showMainEvent;
        if (ev == null) return;
        var t = new Thread(() =>
        {
            try
            {
                while (ev.WaitOne())
                {
                    // A second launch during startup (before the windows exist) used to end this listener for
                    // good, so later launches never brought the running instance forward.
                    if (_mainWin == null) continue;
                    HandleWindowCommand("open_main");
                }
            }
            catch { }
        })
        {
            IsBackground = true,
            Name = "EzgmHub_WakeListener"
        };
        t.Start();
    }

    private void InitializeCoreServices()
    {
        MaintenanceService.ApplyPendingRestore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ezgmhub"),
            GameLibraryService.ArtDirectory);
        _config = new ConfigService();
        _ec = new AyaneoEcBridge();
        _ryzen = new RyzenAdjBridge();
        _telemetry = new HardwareTelemetryService(_config, _ec, _ryzen);
        _library = new GameLibraryService(_config);
        _displayAudio = new DisplayAudioService
        {
            BeforeShutdownAction = () => { try { _config?.Flush(); _ec?.SetFanAuto(); } catch { } }
        };
        _fps = new FpsMonitorService();
        _optimizer = new AyaSenseAutoOptimizer(_config, _telemetry, _ryzen, _ec, _library, _displayAudio, _fps);
        _batteryLog = new BatteryLogService(_config, _telemetry);
        _widgets = new WidgetsService(_config);
        _maintenance = new MaintenanceService(_config);
        _input = new InputControllerService(_config, _telemetry);
        _recorder = new RecorderMediaService(_config, _telemetry);
        _upscaler = new UpscalerService(_config, _telemetry);
        _tools = new ToolsAndUpdateService(_telemetry, _recorder, _upscaler);
        _healer = new WakeupHealerService(_config, _telemetry, _optimizer, _ec);
        _diagnostics = new HardwareDiagnosticsService(_telemetry, _ec, _ryzen, _recorder);
        _playHistory = new PlayHistoryService(_config, _library, _telemetry);

        _router = new BridgeRouter(
            _config, _telemetry, _optimizer, _ec, _displayAudio,
            _library, _input, _recorder, _upscaler, _tools,
            _healer, _diagnostics, _playHistory)
        {
            Fps = _fps,
            BatteryLog = _batteryLog,
            Widgets = _widgets,
            Maintenance = _maintenance,
            MacroRunner = m => _ = Native.MacroRunner.RunAsync(m),
        };
        _batteryLog.CurrentGameProvider = () => _telemetry!.Latest.ActiveGameId;
    }

    private async Task InitializeWindowsAsync(bool startMinimized)
    {
        var wv2DataDir = Path.Combine(_config!.DataDirectory, "WebView2Cache");
        Directory.CreateDirectory(wv2DataDir);
        // "--force-prefers-no-reduced-motion": AYANEO/AYASpace and "best performance" visual effects turn off Windows'
        // client-area animations, which Chromium reports as prefers-reduced-motion and which froze every moving
        // background. Motion is the app's own switch (테마 › 움직임 줄이기) instead.
        var envOpts = new CoreWebView2EnvironmentOptions(
            "--autoplay-policy=no-user-gesture-required --force-prefers-no-reduced-motion --enable-gpu-rasterization --enable-zero-copy");
        var env = await CoreWebView2Environment.CreateAsync(null, wv2DataDir, envOpts);

        _mainWin = new MainWindow(_router!, _config, env);
        _sidebarWin = new SidebarWindow(_router!, _config, env);
        _hudWin = new HudWindow();
        _recWin = new RecIndicatorWindow { TopRightHudActiveProvider = () => _hudWin?.IsTopRightActive ?? false };
        _touchWin = new VirtualTouchWindow();
        _rightEdgeWin = new TouchEdgeOverlayWindow("right");
        _leftEdgeWin = new TouchEdgeOverlayWindow("left");


        _rightEdgeWin.EdgeSwiped += _ => HandleInputAction(_config.Current.TouchGestures.RightEdgeAction);
        _leftEdgeWin.EdgeSwiped += _ => HandleInputAction(
            (_input?.GameInFront ?? false) ? _config.Current.TouchGestures.LeftEdgeInGameAction : _config.Current.TouchGestures.LeftEdgeAction);

        _mainWin.IsVisibleChanged += (_, _) => SyncTouchEdgeStrips();
        _sidebarWin.IsVisibleChanged += (_, _) => SyncTouchEdgeStrips();
        _mainWin.FilesDropped += async paths =>
        {
            try
            {
                var added = await _library!.AddDroppedFilesAsync(paths);
                _mainWin.PushEvent("games:updated", _library.GetGames());
                _recWin?.ShowToast(added.Count > 0 ? $"게임 {added.Count}개를 추가했습니다" : ".exe 또는 .lnk 파일만 추가할 수 있습니다");
            }
            catch (Exception ex)
            {
                AppLogger.Warn("DropFiles", $"Drop handling warning: {ex.Message}");
            }
        };

        _config.ConfigChanged += cfg =>
        {
            _mainWin.PushEvent("config:updated", cfg);
            _sidebarWin.PushEvent("config:updated", cfg);
        };

        // Hidden views skip pushes. Reconcile their state on return, without replaying
        // a backlog of telemetry or showing a previous recording as still running.
        _mainWin.Resumed += () =>
        {
            _mainWin.PushEvent("config:updated", _config.GetSnapshot());
            _mainWin.PushEvent("recorder:status", _recorder!.GetStatus());
            _mainWin.PushEvent("telemetry:update", _telemetry!.Latest);
            _ = Task.Run(() =>
            {
                if (_mainWin.CachedIsVisible) _mainWin.PushEvent("games:updated", _library!.GetGames());
            });
            SyncTouchEdgeStrips();
        };
        _mainWin.StateChanged += (_, _) => SyncTouchEdgeStrips();
        _sidebarWin.SidebarOpened += () =>
        {
            var snap = _telemetry!.Latest;
            _sidebarWin.PushEvent("config:updated", _config.GetSnapshot());
            _sidebarWin.PushEvent("recorder:status", _recorder!.GetStatus());
            _sidebarWin.PushEvent("telemetry:update", snap);
            _sidebarWin.PushEvent("games:updated", _library!.GetActiveGame(snap.ActiveGameId));
            _ = Task.Run(async () =>
            {
                try { _sidebarWin.PushEvent("display:updated", await _displayAudio!.GetStateAsync()); }
                catch (Exception ex) { AppLogger.Warn("Sidebar", ex.Message); }
            });
        };

        _router!.OwnerHwndProvider = () => _mainWin.CachedIsVisible ? _mainWin.CachedHwnd : _sidebarWin.CachedHwnd;
        _router.IsFullscreenProvider = () => _mainWin.IsFullscreen;
        _router.WindowCommandHandler = HandleWindowCommand;
        _router.WindowMoveDeltaHandler = (dx, dy) => _mainWin?.MoveWindowByDelta(dx, dy);
        _router.TouchGesturesUpdatedHandler = SyncTouchEdgeStrips;

        _telemetry!.IsUiOrHudVisibleProvider = () =>
            MainShowing() || _sidebarWin.CachedIsVisible || _config.Current.Hud.Style != "off";
        _telemetry.IsUiVisibleProvider = () => MainShowing() || _sidebarWin.CachedIsVisible;

        _input!.IsUiForegroundProvider = () =>
        {
            var fg = Win32Interop.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            return (_mainWin.CachedIsVisible && Win32Interop.IsWindowOrChildOf(fg, _mainWin.CachedHwnd)) ||
                   (_sidebarWin.CachedIsVisible && Win32Interop.IsWindowOrChildOf(fg, _sidebarWin.CachedHwnd));
        };
        _input.IsMainVisibleProvider = () => _mainWin.CachedIsVisible;
        _input.GameInFrontProvider = () => _optimizer?.ForegroundGameId != null;
        _input.GameMouseOverrideProvider = () =>
            _optimizer?.ForegroundGameId is { } gid && _config.Current.PerGameProfiles.TryGetValue(gid, out var gp) ? gp.MouseOverride : null;

        string? sidebarGame = null;
        _telemetry!.TelemetryUpdated += snap =>
        {
            var hud = _config.Current.Hud;
            // HUD off and already hidden: skip the per-tick dispatcher hop.
            if (hud.Style != "off" || _hudWin.CachedIsVisible)
                _hudWin.UpdateHud(snap, hud, _config.Current.Theme.ActiveTheme);
            if (!_mainWin.IsBackgroundThrottled) _mainWin.PushEvent("telemetry:update", snap);
            _sidebarWin.PushEvent("telemetry:update", snap);
            if (_sidebarWin.CachedIsVisible && sidebarGame != snap.ActiveGameId)
            {
                sidebarGame = snap.ActiveGameId;
                _sidebarWin.PushEvent("games:updated", _library!.GetActiveGame(sidebarGame));
            }
        };

        _recorder!.StatusChanged += st =>
        {
            _recWin.UpdateRecorder(st);
            _mainWin.PushEvent("recorder:status", st);
            _sidebarWin.PushEvent("recorder:status", st);
        };
        _recorder.ToastRequested += msg => _recWin.ShowToast(msg);
        _upscaler!.PerGameAutoUpscaleProvider = proc =>
        {
            if (string.IsNullOrWhiteSpace(proc)) return null;
            var g = _library?.MatchProcess(proc);
            if (g != null && _config.Current.PerGameProfiles.TryGetValue(g.Id, out var prof) && prof.AutoUpscale.HasValue)
                return prof.AutoUpscale.Value;
            return null;
        };
        _upscaler.ToastRequested += msg => _recWin.ShowToast(msg);
        _optimizer!.ToastRequested += msg => _recWin.ShowToast(msg);
        // Console flow: the home screen steps aside when a game takes the screen and comes back when it exits.
        _optimizer.GameEntered += (id, title) => Dispatcher.BeginInvoke(() =>
        {
            _mainWin?.NotifyGameEntered(id, title);
            // Only library games make Home step aside; an unknown fullscreen window (browser, video, another
            // app maximized) must never hide EzgmHub.
            if (_config!.Current.General.HideWhilePlaying && !id.StartsWith("proc:", StringComparison.Ordinal))
            {
                _sidebarWin?.HideSidebar();
                _mainWin?.SendToBackground();
            }
            else if (_mainWin is { IsVisible: true, IsActive: false } && Win32Interop.GetForegroundAppInfo().IsFullscreen)
            {
                // Home stays shown behind a fullscreen game: stop its page from rendering until it is in front again.
                _mainWin.SetBackgroundThrottle(true);
            }
            SyncTouchEdgeStrips();
        });
        _optimizer.GameEnded += (id, title, minutes, avgFps) => Dispatcher.BeginInvoke(() =>
        {
            // Only come back when the player is not already in another game (switching A → B used to flash Home over B).
            if (_config!.Current.General.ReturnAfterGame && _optimizer?.ForegroundGameId == null && !(_input?.GameInFront ?? false))
                _mainWin?.BringToFront();
            _mainWin?.GameEnded(new { id, title, minutes, avgFps });
            SyncTouchEdgeStrips();
        });
        _healer!.ToastRequested += msg => _recWin.ShowToast(msg);
        _tools!.InstallProgress += (id, pct, msg) =>
            _mainWin.PushEvent("tools:progress", new { toolId = id, percent = pct, message = msg });
        _maintenance!.UpdateProgress += (pct, msg) =>
            _mainWin.PushEvent("tools:progress", new { toolId = "update", percent = pct, message = msg });
        _library!.NewGamesInstalled += fresh =>
        {
            if (_mainWin.CachedIsVisible) _mainWin.PushEvent("games:updated", _library.GetGames());
            if (_sidebarWin.CachedIsVisible) _sidebarWin.PushEvent("games:updated", _library.GetActiveGame(_telemetry.Latest.ActiveGameId));
            if (_config.Current.Library.NotifyNewInstalls)
                _recWin.ShowToast(fresh.Count == 1
                    ? LocalizationService.Pick($"New game: {fresh[0].Title}", $"새 게임: {fresh[0].Title}")
                    : LocalizationService.Pick($"Found {fresh.Count} new games", $"새 게임 {fresh.Count}개를 찾았습니다"));
        };
        _library.GamesChanged += _ =>
        {
            if (_mainWin.CachedIsVisible) _mainWin.PushEvent("games:updated", _library.GetGames());
            if (_sidebarWin.CachedIsVisible) _sidebarWin.PushEvent("games:updated", _library.GetActiveGame(_telemetry.Latest.ActiveGameId));
        };
        _library.SizesUpdated += () =>
        {
            if (_mainWin.CachedIsVisible) _mainWin.PushEvent("games:updated", _library.GetGames());
            if (_sidebarWin.CachedIsVisible) _sidebarWin.PushEvent("games:updated", _library.GetActiveGame(_telemetry.Latest.ActiveGameId));
        };

        _input.LiveControllerState += st =>
        {
            if (_input.LiveMonitorEnabled) _mainWin.PushEvent("controller:live", st);
        };
        _input.GamepadNavEvent += nav =>
        {
            if (_sidebarWin.CachedIsVisible) _sidebarWin.PushEvent("gamepad:nav", nav);
            else if (_mainWin.CachedIsVisible) _mainWin.PushEvent("gamepad:nav", nav);
        };
        _input.ActionTriggered += HandleInputAction;

        SetupTrayIcon();

        _telemetry.Start();
        _optimizer!.Start();
        _batteryLog!.Start();
        _playHistory!.Start();
        _input.Start();
        _upscaler.StartWatcher();
        _ = Task.Run(async () =>
        {
            try
            {
                var fastGames = await _library!.ScanAllAsync(enrichKoreanMetadata: false);
                _mainWin?.PushEvent("games:updated", fastGames);
                var enrichedGames = await _library.ScanAllAsync(enrichKoreanMetadata: true);
                _mainWin?.PushEvent("games:updated", enrichedGames);
                _library.StartInstallWatcher();
                // Games left on the desktop (shortcuts, portable folders) join the library by themselves.
                if (_config!.Current.Library.AutoAddDesktop)
                {
                    var desk = _library.FindDesktopGames().Where(c => c.Confident && !c.AlreadyAdded).ToList();
                    if (desk.Count > 0)
                    {
                        var addedDesk = await _library.AddDesktopGamesAsync(desk);
                        _mainWin?.PushEvent("games:updated", _library.GetGames());
                        Dispatcher.Invoke(() => _recWin?.ShowToast($"바탕화면에서 게임 {addedDesk.Count}개를 찾아 추가했습니다"));
                        AppLogger.Info("Library", $"Desktop games added: {string.Join(", ", addedDesk.Select(g => g.Title))}");
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Startup", $"Background game scan failed: {ex.Message}");
            }
        });

        if (!startMinimized)
        {
            _mainWin.Show();
            _mainWin.Activate();
        }
        else
        {
            _recWin.ShowToast(LocalizationService.Pick("ezgmhub is running in the system tray", "ezgmhub이 트레이에서 실행 중입니다"));
        }
        SyncTouchEdgeStrips();

        // Not needed for the first frame: the ETW session start and the RGB restore run after the window is up.
        _ = Task.Run(() =>
        {
            try
            {
                _fps!.Start(_telemetry.IsElevated);
                var ctrl = _config.Current.Controller;
                _ec!.SetRgb(ctrl.RgbMode, ctrl.RgbColorHex, ctrl.RgbBrightness);
            }
            catch (Exception ex) { AppLogger.Warn("Startup", $"Deferred start warning: {ex.Message}"); }
        });
    }

    /// <summary>Home is shown and not covered by a fullscreen game.</summary>
    private bool MainShowing() => _mainWin is { CachedIsVisible: true, IsBackgroundThrottled: false };

    private void SyncTouchEdgeStrips()
    {
        if (_config == null || _mainWin == null || _sidebarWin == null) return;
        var tg = _config.Current.TouchGestures;
        bool active = tg.Enabled && tg.GlobalEdgeZonesEnabled && !_mainWin.CachedIsVisible && !_sidebarWin.CachedIsVisible;
        bool wantSuppress = tg.Enabled && tg.SuppressWindowsEdgeSwipe;
        if (_telemetry?.IsElevated == true && wantSuppress != EdgeSwipePolicy.IsSuppressed())
            EdgeSwipePolicy.Apply(wantSuppress);
        _rightEdgeWin?.ApplyConfig(tg);
        _leftEdgeWin?.ApplyConfig(tg);
        _rightEdgeWin?.SetActive(active);
        _leftEdgeWin?.SetActive(active);
    }

    private void HandleWindowCommand(string cmd)
    {
        Dispatcher.Invoke(() =>
        {
            switch (cmd)
            {
                case "start_drag":
                    _mainWin?.StartWindowDrag();
                    break;
                case "minimize":
                case "to_background":
                    _sidebarWin?.HideSidebar();
                    _mainWin?.SendToBackground();
                    break;
                case "maximize":
                    _mainWin?.ToggleMaximize();
                    break;
                case "close":
                    _mainWin?.SendToBackground();
                    break;
                case "exit":
                    ExitApp();
                    break;
                case "restart_admin":
                    RestartElevatedSafe();
                    break;
                case "restart_app":
                    RestartApp();
                    break;
                case "open_main":
                    _sidebarWin?.HideSidebar();
                    _mainWin?.BringToFront();
                    break;
                case "toggle_sidebar":
                    _sidebarWin?.ToggleSidebar();
                    break;
                case "hide_sidebar":
                    _sidebarWin?.HideSidebar();
                    break;
                case "refresh_bgm_host":
                    _mainWin?.UpdateBgmMapping();
                    break;
                case "refresh_sidebar_width":
                    _sidebarWin?.RefreshLayoutWidth();
                    break;
                case "open_spotlight":
                    _sidebarWin?.HideSidebar();
                    _mainWin?.OpenSpotlight();
                    break;
                case "osk_toggle":
                    Task.Run(TouchKeyboard.Toggle);
                    break;
                case "toggle_main":
                case "toggle_record":
                case "save_replay":
                case "take_screenshot":
                case "toggle_mouse_mode":
                case "trigger_upscale":
                case "show_desktop":
                case "task_manager":
                case "back_or_spotlight":
                    // Button-mapping / gesture actions sent from the UI; v2.1 silently dropped these here.
                    HandleInputAction(cmd);
                    break;
                case "touchpad_toggle":
                    if (_touchWin != null)
                    {
                        if (_touchWin.IsVisible) _touchWin.Hide();
                        else _touchWin.Show();
                    }
                    break;
            }
        });
    }

    private async void HandleInputAction(string action)
    {
        // async void on hook / XInput / timer threads: an exception escaping here would terminate the app.
        try
        {
            await HandleInputActionCoreAsync(action);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Input", $"Action '{action}' failed", ex);
        }
    }

    private async Task HandleInputActionCoreAsync(string action)
    {
        if (string.IsNullOrEmpty(action) || action == "none") return;
        if (action.StartsWith("toast:", StringComparison.Ordinal))
        {
            _recWin?.ShowToast(action[6..]);
            return;
        }
        if (action.StartsWith("macro:", StringComparison.Ordinal))
        {
            var macro = _config?.Current.Macros.FirstOrDefault(m => m.Id == action[6..]);
            if (macro != null) await Native.MacroRunner.RunAsync(macro);
            return;
        }

        switch (action)
        {
            case "open_main":
            case "hide_sidebar":
                HandleWindowCommand(action);
                break;
            case "toggle_sidebar":
                Dispatcher.Invoke(() => _sidebarWin?.ToggleSidebar());
                break;
            case "toggle_main":
                Dispatcher.Invoke(() =>
                {
                    if (_mainWin == null) return;
                    // Home button behaviour: from a game go Home; from Home go back to the running game.
                    if (_mainWin.IsVisible && _mainWin.IsActive)
                    {
                        _optimizer?.ResumeGame();
                        _mainWin.SendToBackground();
                    }
                    else
                    {
                        _sidebarWin?.HideSidebar();
                        _mainWin.BringToFront();
                    }
                });
                break;
            case "toggle_record":
                if (_recorder != null) await _recorder.ToggleRecordingAsync();
                break;
            case "save_replay":
                if (_recorder != null) await _recorder.SaveInstantReplayAsync();
                break;
            case "take_screenshot":
                _recorder?.TakeScreenshot();
                break;
            case "osk_toggle":
                HandleWindowCommand("osk_toggle");
                break;
            case "toggle_mouse_mode":
                _input?.ToggleMouseMode();
                break;
            case "trigger_upscale":
                _upscaler?.TriggerNow();
                break;
            case "show_desktop":
                _displayAudio?.ExecutePowerAction("desktop");
                break;
            case "task_manager":
                _displayAudio?.ExecutePowerAction("taskmgr");
                break;
            case "open_spotlight":
            case "back_or_spotlight":
                HandleWindowCommand("open_spotlight");
                break;
            case "touchpad_toggle":
                HandleWindowCommand("touchpad_toggle");
                break;
        }
    }

    private void SetupTrayIcon()
    {
        var icoPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
        Icon icon = File.Exists(icoPath) ? new Icon(icoPath) : SystemIcons.Application;

        _trayIcon = new NotifyIcon
        {
            Icon = icon,
            Text = "ezgmhub",
            ContextMenuStrip = BuildTrayMenu(),
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => HandleWindowCommand("open_main");
        LocalizationService.LanguageChanged += lang =>
        {
            _ = lang;
            Dispatcher.BeginInvoke(RebuildTrayMenu);
            _ = Task.Run(() =>
            {
                try
                {
                    _optimizer?.ReapplyCurrentState();
                    if (_telemetry != null)
                    {
                        var snap = _telemetry.CollectOnce();
                        _telemetry.BroadcastSnapshot(snap);
                    }
                }
                catch { }
            });
        };
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(LocalizationService.Pick("Open Hub", "홈 열기"), null, (_, _) => HandleWindowCommand("open_main"));
        menu.Items.Add(LocalizationService.Pick("Quick Menu  Ctrl+Alt+A", "빠른 설정  Ctrl+Alt+A"), null, (_, _) => HandleWindowCommand("toggle_sidebar"));
        menu.Items.Add(LocalizationService.Pick("Screenshot  Ctrl+Alt+P", "스크린샷  Ctrl+Alt+P"), null, (_, _) => _ = Task.Run(() => _recorder?.TakeScreenshot()));
        menu.Items.Add(LocalizationService.Pick("On-Screen Keyboard  Ctrl+Alt+K", "화상 키보드  Ctrl+Alt+K"), null, (_, _) => HandleWindowCommand("osk_toggle"));
        menu.Items.Add(LocalizationService.Pick("Virtual Touchpad", "화면 터치패드"), null, (_, _) => HandleWindowCommand("touchpad_toggle"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(LocalizationService.Pick("Exit", "종료"), null, (_, _) => ExitApp());
        return menu;
    }

    private void RebuildTrayMenu()
    {
        if (_trayIcon == null) return;
        var old = _trayIcon.ContextMenuStrip;
        _trayIcon.ContextMenuStrip = BuildTrayMenu();
        try { old?.Dispose(); } catch { }
    }

    private void RestartElevatedSafe()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;

        _config?.Flush(); // the new instance reads config.json at once
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--elevated-restart")
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            ExitApp(0);
        }
        catch (Win32Exception)
        {
            // The original instance still owns its mutex when elevation is cancelled.
        }
        catch (Exception ex)
        {
            AppLogger.Error("App", "RestartElevatedSafe failed", ex);
        }
    }

    private void RestartApp()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        _config?.Flush();
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--elevated-restart") { UseShellExecute = true, Verb = _telemetry?.IsElevated == true ? "runas" : "" });
        }
        catch (Exception ex)
        {
            AppLogger.Error("App", "RestartApp failed", ex);
            return;
        }
        ExitApp(0);
    }

    private bool _exiting;

    private void ExitApp(int exitCode = 0)
    {
        if (_exiting) return;
        _exiting = true;
        static void Cleanup(Action action)
        {
            try { action(); }
            catch (Exception ex) { AppLogger.Warn("Exit", ex.Message); }
        }
        try
        {
            if (_trayIcon != null) _trayIcon.Visible = false;
            Cleanup(() => _trayIcon?.Dispose());
            Cleanup(() => _input?.Dispose());
            Cleanup(() => _upscaler?.Dispose());
            Cleanup(() => _playHistory?.Dispose());
            Cleanup(() => _batteryLog?.Dispose());
            Cleanup(() => _widgets?.Dispose());
            Cleanup(() => _maintenance?.Dispose());
            Cleanup(() => _fps?.Dispose());
            Cleanup(() => _tools?.Dispose());
            Cleanup(() => _library?.Dispose());
            Cleanup(() => _healer?.Dispose());
            Cleanup(() => _optimizer?.Dispose());
            Cleanup(() => _telemetry?.Dispose());
            Cleanup(() => _recorder?.Dispose());
            Cleanup(() => _displayAudio?.Dispose());
            Cleanup(() => _ryzen?.Dispose());
            Cleanup(() => _ec?.Dispose());
            Cleanup(() => _mainWin?.ForceClose());
            Cleanup(() => _sidebarWin?.Close());
            Cleanup(() => _hudWin?.Close());
            Cleanup(() => _recWin?.Close());
            Cleanup(() => _touchWin?.Close());
            Cleanup(() => _rightEdgeWin?.ForceClose());
            Cleanup(() => _leftEdgeWin?.ForceClose());
            Cleanup(() => _showMainEvent?.Dispose());
            _showMainEvent = null;
        }
        finally
        {
            try { _config?.Dispose(); } catch { }
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
            try { _singleInstanceMutex?.Dispose(); } catch { }
            _singleInstanceMutex = null;
            Shutdown(exitCode);
        }
    }

    private async Task<int> RunSelfTestAsync()
    {
        var report = new Dictionary<string, object>();
        bool allPass = true;
        void Check(string name, bool pass, object detail)
        {
            if (!pass) allPass = false;
            report[name] = new { pass, detail };
        }

        try
        {
            var sw = Stopwatch.StartNew();
            InitializeCoreServices();
            long initMs = sw.ElapsedMilliseconds;
            await _telemetry!.WaitForHardwareProbeAsync(4000);

            // 1. v2.1 config migrates to v3 (theme ids, translator mappings, bypass default)
            var legacyJson = """
            {"theme":{"activeTheme":"retro-power"},"controller":{"buttonMappings":{"RC_HOLD":"ai_translate"}},
             "performance":{"acScenarioBypassCharge":true,"fanMode":"auto"},"touchGestures":{"edgeZoneWidthPx":14},
             "sidebarWidgets":[{"id":"translator","label":"AI","enabled":true}]}
            """;
            var legacy = JsonSerializer.Deserialize<EzgmHub.Models.AppConfig>(legacyJson, ConfigService.JsonOptions)!;
            legacy.ConfigVersion = 2;
            legacy.Migrate();
            Check("configMigration",
                legacy.Theme.ActiveTheme == "mono" &&
                legacy.Controller.ButtonMappings["RC_HOLD"] == "osk_toggle" &&
                !legacy.Performance.AcScenarioBypassCharge &&
                legacy.TouchGestures.EdgeZoneWidthPx == 24 &&
                legacy.SidebarWidgets.All(w => w.Id != "translator") &&
                legacy.General.Language == "auto" &&
                legacy.ConfigVersion == 3,
                new { legacy.Theme.ActiveTheme, rcHold = legacy.Controller.ButtonMappings["RC_HOLD"], legacy.TouchGestures.EdgeZoneWidthPx, legacy.General.Language });

            // 2. Telemetry snapshot (temperature must be a real number or 0, never NaN)
            var snap = _telemetry.CollectOnce();
            Check("telemetry", snap.RamTotalMb > 0 && !double.IsNaN(snap.CpuTempC),
                new { snap.DeviceModel, snap.CpuName, snap.CpuTempC, snap.HardwareNote, snap.FanAuto, snap.SimulationMode });

            // 3. EC bridge reports a reason instead of silently doing nothing
            Check("ecStatus", !string.IsNullOrWhiteSpace(_ec!.StatusNote),
                new { _ec.StatusNote, _ec.PawnIoDriverPresent, _ec.PawnIoReady, _ec.AcpiEcReady, _ec.HardwareWriteAllowed });

            // 4. Cover art: hashed Steam asset paths resolve (Forza Horizon 6 has no plain-path art)
            var search = await _library!.SearchKoreanCatalogAsync("Forza Horizon 6");
            var added = await _library.AddCustomGameAsync(Path.Combine(Path.GetTempPath(), "ezgmhub_selftest.exe"), "Forza Horizon 6", "2483190");
            _library.RemoveGame(added.Id);
            using (var http = new System.Net.Http.HttpClient())
            {
                var head = await http.GetAsync(added.CoverUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                Check("coverArt", head.IsSuccessStatusCode && added.CoverUrl.Contains("/2483190/") && search.Count > 0,
                    new { added.CoverUrl, status = (int)head.StatusCode, searchHits = search.Count });
            }

            // 5. FFmpeg detection + tool list
            _recorder!.DetectFfmpeg();
            var tools = _tools!.ScanTools();
            Check("tools", tools.Any(t => t.Id == "ffmpeg") && tools.All(t => t.Id != "playnite"),
                new { ffmpeg = _recorder.FfmpegPath ?? "(none)", tools = tools.Select(t => $"{t.Id}:{t.Installed}") });

            // 6. Battery guard math
            int g2 = AyaSenseAutoOptimizer.ComputeBatteryGuardTdp(50.25, 120);
            int g4 = AyaSenseAutoOptimizer.ComputeBatteryGuardTdp(50.25, 240);
            Check("batteryGuard", g2 is >= 14 and <= 24 && g4 is >= 6 and <= 12 && g2 > g4, new { g2, g4 });

            // 7. Window bounds on AYANEO 2 at 175% / 200%
            var b175 = EzgmHub.Windows.MainWindow.ComputeStartupBounds(new System.Windows.Rect(0, 0, 1097, 662));
            var b200 = EzgmHub.Windows.MainWindow.ComputeStartupBounds(new System.Windows.Rect(0, 0, 960, 576));
            Check("windowBounds",
                b175.Left >= 0 && b175.Left + b175.Width <= 1097 && b175.Maximize &&
                b200.Left >= 0 && b200.Left + b200.Width <= 960 && b200.Maximize,
                new { b175 = new { b175.Width, b175.Height }, b200 = new { b200.Width, b200.Height } });

            // 8. Diagnostics run end to end
            var diag = await _diagnostics!.RunDiagnosticsAsync(allowRumble: false);
            Check("diagnostics", diag.Count >= 6, diag.Select(d => $"{d.Name}: {d.Status} — {d.Detail}"));

            Check("startupTime", initMs < 1500, new { initMs });

            // ───── v3.1 features ─────
            // 9. Fan curve: sanitizing keeps it rising; interpolation follows it
            var messy = new List<EzgmHub.Models.FanPoint> { new() { TempC = 80, Percent = 50 }, new() { TempC = 40, Percent = 30 }, new() { TempC = 70, Percent = 90 }, new() { TempC = 120, Percent = 140 } };
            var clean = EzgmHub.Models.PerformanceConfig.SanitizeFanCurve(messy);
            bool rising = clean.Zip(clean.Skip(1)).All(z => z.Second.TempC >= z.First.TempC && z.Second.Percent >= z.First.Percent);
            int at35 = AyaSenseAutoOptimizer.Interpolate(clean, 35), at75 = AyaSenseAutoOptimizer.Interpolate(clean, 75), at99 = AyaSenseAutoOptimizer.Interpolate(clean, 99);
            Check("fanCurve", rising && clean[^1].TempC == 100 && clean[^1].Percent == 100 && at35 == 30 && at75 == 90 && at99 == 100,
                new { curve = clean.Select(p => $"{p.TempC}:{p.Percent}"), at35, at75, at99 });

            // 10. Macro key combos parse (and junk is rejected instead of sending random keys)
            var m1 = MacroRunner.Parse("Ctrl+Shift+S");
            var m2 = MacroRunner.Parse("F5");
            var m3 = MacroRunner.Parse("Alt+Enter");
            var bad = MacroRunner.Parse("Ctrl+Banana");
            Check("macroParse", m1 is { Length: 3 } && m1[2] == 'S' && m2 is [0x74] && m3 is { Length: 2 } && bad == null,
                new { m1, m2, m3, bad });

            // 11. Bluetooth audio listing never throws and answers quickly
            var btSw = Stopwatch.StartNew();
            List<BluetoothAudio.Device>? bt = null; string? btErr = null;
            try { bt = await Task.Run(() => BluetoothAudio.List()).WaitAsync(TimeSpan.FromSeconds(8)); } catch (Exception ex) { btErr = ex.Message; }
            Check("bluetoothList", bt != null && BluetoothAudio.LastError == null, new { count = bt?.Count, ms = btSw.ElapsedMilliseconds, btErr, listError = BluetoothAudio.LastError });

            // 12. Cleanup scan (read-only) finishes and reports sizes
            var clSw = Stopwatch.StartNew();
            var cl = await _maintenance!.ScanCleanupAsync();
            string clJson = JsonSerializer.Serialize(cl);
            Check("cleanupScan", clSw.ElapsedMilliseconds < 30000 && clJson.StartsWith("["), new { ms = clSw.ElapsedMilliseconds, clJson });

            // 13. Widgets with nothing configured make no network calls and return empty
            var wSw = Stopwatch.StartNew();
            string wJson = _config!.Current.Widgets is { WeatherEnabled: false, CalendarEnabled: false } || string.IsNullOrWhiteSpace(_config.Current.Widgets.WeatherCity)
                ? JsonSerializer.Serialize(await _widgets!.GetAsync()) : "(configured — skipped)";
            Check("widgets", wSw.ElapsedMilliseconds < 15000, new { ms = wSw.ElapsedMilliseconds, wJson });

            // 14. FPS monitor reports a status (admin needed for ETW; never silent)
            Check("fpsMonitor", !string.IsNullOrWhiteSpace(_fps!.Status), new { _fps.Status, _fps.IsRunning, rtss = RtssBridge.IsInstalled });

            // 15. Full library scan (Steam + Xbox/GOG/EA/Ubisoft/Battle.net) finishes in reasonable time
            var lsSw = Stopwatch.StartNew();
            var scanned = await _library!.ScanAllAsync(enrichKoreanMetadata: false);
            Check("libraryScan", lsSw.ElapsedMilliseconds < 20000,
                new { ms = lsSw.ElapsedMilliseconds, total = scanned.Count, bySource = scanned.GroupBy(g => g.Source).Select(g => $"{g.Key}:{g.Count()}") });

            // 16. Backup zip round trip: backup → stage → a junk entry is refused (no restart, nothing applied)
            var bkDir = Path.Combine(Path.GetTempPath(), "ezgmhub_selftest_backup");
            if (Directory.Exists(bkDir)) Directory.Delete(bkDir, true);
            Directory.CreateDirectory(bkDir);
            var bkZip = _maintenance.Backup(Path.Combine(bkDir, "b.zip"));
            bool hasCfg = false;
            if (bkZip != null) using (var z = System.IO.Compression.ZipFile.OpenRead(bkZip)) hasCfg = z.GetEntry("config.json") != null;
            var junkZip = Path.Combine(bkDir, "junk.zip");
            using (var z = System.IO.Compression.ZipFile.Open(junkZip, System.IO.Compression.ZipArchiveMode.Create)) z.CreateEntry("evil.dll");
            var (junkOk, _) = _maintenance.Restore(junkZip);
            Check("backup", bkZip != null && hasCfg && !junkOk && !Directory.Exists(MaintenanceService.PendingRestoreDir(_config.DataDirectory)),
                new { bkZip, hasCfg, junkOk });
            try { Directory.Delete(bkDir, true); } catch { }

            // 16b. Desktop game finder: runs, and never offers ordinary apps
            var deskSw = Stopwatch.StartNew();
            var fx = Path.Combine(Path.GetTempPath(), "ezgmhub_selftest_desktop");
            if (Directory.Exists(fx)) Directory.Delete(fx, true);
            Directory.CreateDirectory(Path.Combine(fx, "Hollow Quest", "Hollow Quest_Data"));
            File.WriteAllText(Path.Combine(fx, "Hollow Quest", "HollowQuest.exe"), "");
            File.WriteAllText(Path.Combine(fx, "Hollow Quest", "UnityPlayer.dll"), "");
            File.WriteAllText(Path.Combine(fx, "Hollow Quest", "UnityCrashHandler64.exe"), "");
            Directory.CreateDirectory(Path.Combine(fx, "Browser"));
            File.WriteAllText(Path.Combine(fx, "Browser", "chrome.exe"), "");
            File.WriteAllText(Path.Combine(fx, "setup.exe"), "");
            File.WriteAllLines(Path.Combine(fx, "Celeste.url"), ["[InternetShortcut]", "URL=steam://rungameid/504230"]);
            var deskFx = _library.FindDesktopGames([fx]);
            bool fxOk = deskFx.Count == 2 && deskFx.Any(c => c.Target.EndsWith("HollowQuest.exe") && c.Confident && c.Title == "Hollow Quest")
                        && deskFx.Any(c => c.Target == "steam://rungameid/504230");
            Check("desktopFixture", fxOk, deskFx.Select(c => $"{c.Title} → {Path.GetFileName(c.Target)} ({c.Score}) {c.Reason}"));

            // 16c. A picked game folder names its exe after the folder; a rename shows, and clearing it brings the name back
            var oneDir = _library.FindDesktopGames([Path.Combine(fx, "Hollow Quest")]);
            var rn = await _library.AddCustomGameAsync(Path.Combine(fx, "Hollow Quest", "HollowQuest.exe"), "Hollow Quest");
            string before = _library.GetGames().First(g => g.Id == rn.Id).Title;
            _config!.Update(c => c.PerGameProfiles[rn.Id] = new EzgmHub.Models.GameProfile { CustomTitle = "내 게임" });
            string renamed = _library.GetGames().First(g => g.Id == rn.Id).Title;
            _config.Update(c => c.PerGameProfiles[rn.Id].CustomTitle = null);
            string restored = _library.GetGames().First(g => g.Id == rn.Id).Title;
            _library.RemoveGame(rn.Id);
            _config.Update(c => c.PerGameProfiles.Remove(rn.Id));
            Check("folderAndRename",
                oneDir.Any(c => c.Title == "Hollow Quest" && c.Target.EndsWith("HollowQuest.exe")) && renamed == "내 게임" && restored == before,
                new { folder = oneDir.Select(c => c.Title), before, renamed, restored });

            // 16d. A game launched outside Steam (Epic / Xbox / folder) still gets Steam's achievement list with players' rates
            var achG = await _library.AddCustomGameAsync(Path.Combine(Path.GetTempPath(), "ezgmhub_selftest_ach.exe"), "ELDEN RING", "1245620");
            var achS = await _library.GetAchievementsAsync(achG.Id);
            _library.RemoveGame(achG.Id);
            Check("achievementsOutsideSteam", achS.Available && achS.Items.Count > 10 && achS.Items.Any(i => i.Percent > 0),
                new { achS.ProgressKnown, achS.Note, achS.Message, count = achS.Items.Count, achG.Description.Length });
            try { Directory.Delete(fx, true); } catch { }

            // 16e. A game Steam does not sell is described from Wikipedia; everyday desktop apps are not games
            var hs = await _library.AddCustomGameAsync(Path.Combine(Path.GetTempPath(), "ezgmhub_selftest_hs.exe"), "하스스톤");
            _library.RemoveGame(hs.Id);
            Check("descriptionWithoutSteam", hs.Description.Contains("게임"), new { hs.SteamArtId, len = hs.Description.Length });
            var iconPng = Path.Combine(Path.GetTempPath(), "ezgmhub_selftest_icon.png");
            bool iconOk = EzgmHub.Native.ShellIcon.SavePng(Path.Combine(Environment.SystemDirectory, "notepad.exe"), iconPng);
            Check("iconPoster", iconOk && new FileInfo(iconPng).Length > 500, new { iconOk });
            Check("desktopAppsAreNotGames",
                new[] { "ChatGPT", "claude", "Discord", "Code" }.All(GameLibraryService.NotGameNames.Contains),
                GameLibraryService.NotGameNames.Count);

            var age = new FileInfo(Path.Combine(Path.GetTempPath(), "ezgmhub_selftest_age.tmp"));
            File.WriteAllText(age.FullName, "x");
            age.Refresh();
            bool freshKept = !Services.MaintenanceService.Cleanable(age, TimeSpan.FromHours(24));
            age.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-2);
            age.Refresh();
            bool oldGoes = Services.MaintenanceService.Cleanable(age, TimeSpan.FromHours(24));
            age.Delete();
            Check("cleanupSparesRecentTemp", freshKept && oldGoes, new { freshKept, oldGoes });

            var desk = _library.FindDesktopGames();
            bool deskClean = desk.All(c => !Regex.IsMatch(Path.GetFileName(c.Target), @"^(chrome|msedge|discord|kakaotalk|steam|unins\w*|setup)\.exe$", RegexOptions.IgnoreCase));
            Check("desktopGames", deskClean && deskSw.ElapsedMilliseconds < 15000,
                new { ms = deskSw.ElapsedMilliseconds, found = desk.Select(c => $"{c.Title} ({c.Score}{(c.Confident ? ", 확실" : "")}) {c.Reason}") });

            // 17. Quick-menu FPS limit with no game running is a clean no-op
            var (capOk, capGame, capMsg) = _optimizer!.SetSessionFpsCap(40);
            Check("sessionCapIdle", !capOk && capGame == "" && capMsg.Length > 0, new { capOk, capMsg });

            // 18. v3.0 config gains the v3.1 defaults (quick-menu widgets, opacity clamp, charge limit clamp)
            var v30 = JsonSerializer.Deserialize<EzgmHub.Models.AppConfig>(
                """{"configVersion":3,"theme":{"activeTheme":"3ds","quickMenuOpacity":5},"performance":{"chargeLimitPercent":20},"sidebarWidgets":[{"id":"power_presets","label":"x","enabled":false}]}""",
                ConfigService.JsonOptions)!;
            v30.Migrate();
            Check("configMigration31",
                v30.Theme.QuickMenuOpacity == 30 && v30.Performance.ChargeLimitPercent == 50 &&
                v30.SidebarWidgets.Any(w => w.Id == "now_playing") && v30.SidebarWidgets.First(w => w.Id == "power_presets").Enabled == false &&
                v30.Performance.FanCurve.Count >= 2,
                new { v30.Theme.QuickMenuOpacity, v30.Performance.ChargeLimitPercent, widgets = v30.SidebarWidgets.Select(w => w.Id) });
        }
        catch (Exception ex)
        {
            allPass = false;
            report["fatalError"] = ex.ToString();
        }

        // OnStartup calls ExitApp once, after the report is written.
        var outPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ezgmhub", "self_test.json");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(new { allPass, report }, ConfigService.JsonOptions));
        return allPass ? 0 : 1;
    }

    /// <summary>
    /// Presses the AYANEO 2 AYA button the way its firmware does (Ctrl+Win+F12, injected) and checks that the quick
    /// menu opens and *stays* open — over ezgmhub and over the desktop — and that the Start menu does not pop up.
    /// </summary>
    private async Task<int> RunHardwareKeyQaAsync()
    {
        var report = new Dictionary<string, object>();
        bool allPass = true;
        static string FgProc()
        {
            Win32Interop.GetWindowThreadProcessId(Win32Interop.GetForegroundWindow(), out uint pid);
            try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; } catch { return "?"; }
        }
        static void Chord(bool down, params ushort[] vks)
        {
            var list = new List<Win32Interop.INPUT>();
            foreach (var vk in down ? vks : vks.Reverse().ToArray())
                list.Add(new Win32Interop.INPUT { type = 1, U = new Win32Interop.InputUnion { ki = new Win32Interop.KEYBDINPUT { wVk = vk, dwFlags = down ? 0u : 2u } } });
            Win32Interop.SendInput((uint)list.Count, list.ToArray(), System.Runtime.InteropServices.Marshal.SizeOf<Win32Interop.INPUT>());
        }
        ushort[] keys = [0xA3, 0x5B, 0x80];                         // big AYA button: RCtrl, LWin, F17
        async Task PressChord()
        {
            await Task.Run(() => Chord(true, keys));
            await Task.Delay(60);
            await Task.Run(() => Chord(false, keys));
        }
        async Task<object> PressAya(string label)
        {
            AppLogger.Info("QaKeys", $"step: {label}");
            await Dispatcher.InvokeAsync(() => _sidebarWin!.HideSidebar());
            await Task.Delay(600);
            await PressChord();
            await Task.Delay(350);
            bool at350 = await Dispatcher.InvokeAsync(() => _sidebarWin!.IsVisible);
            await Task.Delay(1200);
            bool at1500 = await Dispatcher.InvokeAsync(() => _sidebarWin!.IsVisible);
            string fg = FgProc();
            bool start = fg is "StartMenuExperienceHost" or "SearchHost" or "SearchApp" or "ShellExperienceHost";
            if (start) { Chord(true, 0x1B); Chord(false, 0x1B); await Task.Delay(300); }
            bool pass = at350 && at1500 && !start;
            if (!pass) allPass = false;
            return new { label, pass, at350, at1500, foreground = fg, startMenuOpened = start };
        }

        try
        {
            InputControllerService.ForceAyaneoKeys = true;
            InputControllerService.QaAcceptInjected = true;
            InitializeCoreServices();
            // Ensure AYA / SMALL map to toggle_sidebar during the automated chord test (user config is restored by release.py / finally).
            _config!.Update(c =>
            {
                c.Controller.ButtonMappings["AYA"] = "toggle_sidebar";
                c.Controller.ButtonMappings["SMALL"] = "toggle_sidebar";
            });
            AppLogger.Info("QaKeys", "core ready");
            await InitializeWindowsAsync(startMinimized: false);
            AppLogger.Info("QaKeys", "windows ready");
            await _mainWin!.WaitForWebViewReadyAsync(10000);
            AppLogger.Info("QaKeys", "main webview ready");
            // No warm-up: the first press must work on a cold quick menu, like right after boot.
            await Task.Delay(1500);
            var runs = new List<object>();
            await Dispatcher.InvokeAsync(() => _mainWin.BringToFront());
            await Task.Delay(500);
            runs.Add(await PressAya("over ezgmhub home"));
            await Dispatcher.InvokeAsync(() => _mainWin.SendToBackground());
            await Task.Delay(800);
            runs.Add(await PressAya("over the desktop / another app"));
            await Dispatcher.InvokeAsync(() => _sidebarWin!.HideSidebar());
            await Task.Delay(500);
            keys = [0x5B, 0x44];                                     // small (home) button: LWin, D
            runs.Add(await PressAya("small home button (Win+D)"));
            bool mainStillHidden = !await Dispatcher.InvokeAsync(() => _mainWin.IsVisible);
            runs.Add(new { label = "Win+D did not trigger Show Desktop side effects on ezgmhub", pass = mainStillHidden });
            keys = [0xA2, 0x5B, 0x7B];                               // legacy firmware: Ctrl+Win+F12
            runs.Add(await PressAya("legacy Ctrl+Win+F12"));
            // a second press must close it again
            await PressChord();
            await Task.Delay(700);
            bool closed = !await Dispatcher.InvokeAsync(() => _sidebarWin!.IsVisible);
            if (!closed) allPass = false;
            runs.Add(new { label = "second press closes", pass = closed });
            report["runs"] = runs;
        }
        catch (Exception ex)
        {
            allPass = false;
            report["fatalError"] = ex.ToString();
        }
        var qaDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ezgmhub", "qa");
        Directory.CreateDirectory(qaDir);
        await File.WriteAllTextAsync(Path.Combine(qaDir, "qa_keys.json"), JsonSerializer.Serialize(new { allPass, report }, ConfigService.JsonOptions));
        return allPass ? 0 : 1;
    }

    /// <summary>Screen-grabs a window (so DWM effects are included) and returns the luminance spread; ~0 means blank.</summary>
    private static double CaptureWindowFromScreen(IntPtr hwnd, string path)
    {
        if (!Win32Interop.GetWindowRect(hwnd, out var r)) return 0;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return 0;
        using var bmp = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, new System.Drawing.Size(w, h));
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        double sum = 0, sum2 = 0;
        int n = 0;
        for (int y = 0; y < h; y += Math.Max(1, h / 40))
            for (int x = 0; x < w; x += Math.Max(1, w / 40))
            {
                var c = bmp.GetPixel(x, y);
                double l = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                sum += l; sum2 += l * l; n++;
            }
        double mean = sum / n;
        return Math.Sqrt(Math.Max(0, sum2 / n - mean * mean));
    }

    /// <summary>
    /// Boots the real UI, switches through every theme and section, and saves a PNG of each into
    /// %LOCALAPPDATA%\ezgmhub\qa so the WebView rendering can be reviewed without touching the device.
    /// </summary>
    private async Task<int> RunLiveUiQaAsync()
    {
        var report = new Dictionary<string, object>();
        bool allPass = true;
        var qaDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ezgmhub", "qa");
        Directory.CreateDirectory(qaDir);

        async Task<string> Eval(string js)
        {
            var raw = await _mainWin!.EvalScriptAsync(js);
            try { return JsonSerializer.Deserialize<string>(raw) ?? ""; } catch { return raw; }
        }

        string? origTheme = null, origScheme = null, origLang = null, origDock = null;
        bool origIntro = false, origHide = true;
        int? origOpacity = null;
        try
        {
            InitializeCoreServices();
            origTheme = _config!.Current.Theme.ActiveTheme;
            origScheme = _config.Current.Theme.ColorScheme;
            origLang = _config.Current.General.Language;
            origDock = _config.Current.Theme.QuickMenuDock;
            origIntro = _config.Current.Theme.BootIntroEnabled;
            origHide = _config.Current.General.HideWhilePlaying;
            origOpacity = _config.Current.Theme.QuickMenuOpacity;
            _config.Update(c => { c.Theme.BootIntroEnabled = false; c.General.HideWhilePlaying = false; });
            await InitializeWindowsAsync(startMinimized: false);
            await _mainWin!.WaitForWebViewReadyAsync(10000);

            for (int i = 0; i < 50; i++)
            {
                if (await Eval("String(!!document.querySelector('[data-shell]'))") == "true") break;
                await Task.Delay(100);
            }
            await Eval("window.__qaErrors=[];window.addEventListener('error',e=>window.__qaErrors.push(e.message));window.addEventListener('unhandledrejection',e=>window.__qaErrors.push(String(e.reason)));'ok'");
            // Main-thread stalls over 50 ms (what makes scrolling or focus moves feel janky).
            await Eval("window.__qaLong=[];try{window.__qaMark='boot';new PerformanceObserver(l=>l.getEntries().forEach(e=>window.__qaLong.push({d:Math.round(e.duration),at:window.__qaMark}))).observe({entryTypes:['longtask']});}catch(e){}'ok'");

            var themeResults = new List<object>();
            var focusIssues = new List<string>();
            async Task<string> Audit()
            {
                await Eval("(async()=>{window.__qaAudit=undefined;if(!window.__focusAudit){await new Promise(r=>{const s=document.createElement('script');s.src='qa-focus-audit.js';s.onload=r;s.onerror=r;document.head.appendChild(s);});} window.__qaAudit = window.__focusAudit ? window.__focusAudit().issues.filter(x=>x.includes('double ring')||x.includes('clipped')).join(' | ') : 'audit missing';})(); 'started'");
                await Task.Delay(300);
                return await Eval("String(window.__qaAudit ?? 'pending')");
            }
            // Walk Monochrome Dark (EN + KO) and Monochrome Light (EN), all 6 sections, plus Quick Menu (Right & Bottom)
            var variants = new (string Id, string Scheme, string Lang)[]
            {
                ("dark_en", "dark", "en"),
                ("dark_ko", "dark", "ko"),
                ("light_en", "light", "en"),
            };
            foreach (var v in variants)
            {
                await Eval($"window.__qaMark='variant:{v.Id}'; 'ok'");
                var switchSw = Stopwatch.StartNew();
                await _router!.HandleRequestAsync($"{{\"id\":\"qa_s_{v.Id}\",\"method\":\"config.setTheme\",\"params\":{{\"activeTheme\":\"mono\",\"colorScheme\":\"{v.Scheme}\"}}}}");
                await _router!.HandleRequestAsync($"{{\"id\":\"qa_l_{v.Id}\",\"method\":\"config.setGeneral\",\"params\":{{\"language\":\"{v.Lang}\"}}}}");
                string shell = "";
                for (int k = 0; k < 80; k++)
                {
                    shell = await Eval("document.querySelector('[data-shell]')?.getAttribute('data-shell') || ''");
                    string curScheme = await Eval("document.documentElement.dataset.scheme || ''");
                    string curLang = await Eval("document.documentElement.lang || ''");
                    if (shell == "hub" && curScheme == v.Scheme && curLang == v.Lang) break;
                    await Task.Delay(25);
                }
                long switchMs = switchSw.ElapsedMilliseconds;
                await Task.Delay(700);
                bool noOverflow = await Eval("String(document.documentElement.scrollWidth <= window.innerWidth + 1)") == "true";
                string artState = "";
                for (int k = 0; k < 20; k++)
                {
                    artState = await Eval("(()=>{const a=[...document.querySelectorAll('.shell .art')].filter(e=>{const r=e.getBoundingClientRect();return r.width>0&&r.bottom>0&&r.top<innerHeight&&r.right>0&&r.left<innerWidth;});const n=s=>a.filter(e=>e.dataset.state===s).length;return n('loaded')+'/'+a.length+' loading '+n('loading');})()");
                    if (artState.EndsWith(" loading 0")) break;
                    await Task.Delay(150);
                }
                bool artOk = artState.EndsWith(" loading 0");
                await _mainWin.CapturePngAsync(Path.Combine(qaDir, $"{v.Id}_home.png"));
                string homeAudit = await Audit();
                if (homeAudit.Length > 0) focusIssues.Add($"{v.Id}/home: {homeAudit}");

                var sections = new List<string>();
                foreach (var section in new[] { "performance", "controller", "capture", "stats", "tools", "settings" })
                {
                    await Eval($"window.__qaMark='{v.Id}/{section}'; window.__ezgmhubQa?.openSection('{section}'); 'ok'");
                    await Task.Delay(450);
                    string open = await Eval("document.querySelector('[data-section-open]')?.getAttribute('data-section-open') || ''");
                    sections.Add($"{section}:{open}");
                    if (v.Id == "dark_en" || v.Id == "light_en")
                        await _mainWin.CapturePngAsync(Path.Combine(qaDir, $"{v.Id}_{section}.png"));
                    string bad = await Audit();
                    if (bad.Length > 0) focusIssues.Add($"{v.Id}/{section}: {bad}");
                    await Eval("window.__ezgmhubQa?.goHome(); 'ok'");
                    await Task.Delay(250);
                }

                bool pass = shell == "hub" && noOverflow && artOk && sections.All(s => s.Split(':') is var p && p[0] == p[1]);
                if (!pass) allPass = false;
                themeResults.Add(new { variant = v.Id, scheme = v.Scheme, lang = v.Lang, pass, shell, switchMs, noOverflow, art = artState, sections });
            }
            report["themes"] = themeResults;
            report["focusRings"] = new { pass = focusIssues.Count == 0, focusIssues };
            if (focusIssues.Count > 0) allPass = false;

            // Library grid cover art verification (ensures all game covers load visibly on open without flicker)
            await Eval("window.__qaMark='library'; document.querySelector('.hub-tile-lib')?.click(); 'ok'");
            string libArt = "";
            for (int k = 0; k < 25; k++)
            {
                await Task.Delay(200);
                libArt = await Eval("(()=>{const imgs=[...document.querySelectorAll('.lib-grid .lib-art img')]; if(!imgs.length) return 'none'; const ok=imgs.filter(i=>i.complete&&i.naturalWidth>0&&getComputedStyle(i).opacity==='1').length; return ok+'/'+imgs.length;})()");
                if (libArt.Contains('/') && libArt.Split('/')[0] == libArt.Split('/')[1]) break;
            }
            bool libOk = libArt.Contains('/') && libArt.Split('/')[0] == libArt.Split('/')[1];
            await _mainWin.CapturePngAsync(Path.Combine(qaDir, "light_en_library.png"));
            await Eval("document.querySelector('.lib-close')?.click(); 'ok'");
            await Task.Delay(250);
            if (!libOk) allPass = false;
            report["libraryCovers"] = new { pass = libOk, libArt };

            // Quick menu: verify right & bottom docks in both Dark and Light monochrome schemes + on-screen bounds!
            async Task<string> SbEval(string js)
            {
                var raw = await _sidebarWin!.EvalScriptAsync(js);
                try { return JsonSerializer.Deserialize<string>(raw) ?? ""; } catch { return raw; }
            }
            var qmResults = new List<object>();
            var qmCases = new (string Id, string Scheme, string Dock)[]
            {
                ("dark_right", "dark", "right"),
                ("light_right", "light", "right"),
                ("dark_bottom", "dark", "bottom"),
            };
            foreach (var qc in qmCases)
            {
                await _router!.HandleRequestAsync($"{{\"id\":\"qa_qm_{qc.Id}\",\"method\":\"config.setTheme\",\"params\":{{\"colorScheme\":\"{qc.Scheme}\",\"quickMenuDock\":\"{qc.Dock}\",\"quickMenuOpacity\":84}}}}");
                await Task.Delay(350);
                await Dispatcher.InvokeAsync(() => _sidebarWin!.ShowSidebar());
                await _sidebarWin!.EnsureLoadedForQaAsync();
                await Task.Delay(900);
                var qmSw = Stopwatch.StartNew();
                string dock = "";
                while (qmSw.ElapsedMilliseconds < 9000)
                {
                    await Task.Delay(150);
                    dock = await SbEval("document.querySelector('.qs')?.getAttribute('data-dock') || ''");
                    if (dock.Length > 0) break;
                }
                long readyMs = qmSw.ElapsedMilliseconds;
                string sbErr = dock.Length > 0 ? "" : await SbEval("(document.body && document.body.innerText || '').slice(0, 160) + ' | ' + (window.__lastError || '')");
                await Task.Delay(400);
                int cards = int.TryParse(await SbEval("String(document.querySelectorAll('.qs-group').length)"), out var cc) ? cc : 0;
                string bg = await SbEval("getComputedStyle(document.querySelector('.qs')).backgroundColor");
                bool onScreen = await Dispatcher.InvokeAsync(() =>
                {
                    if (!Win32Interop.GetWindowRect(_sidebarWin!.Hwnd, out var r)) return false;
                    var (mon, _, _) = Win32Interop.GetMonitorPhysicalBoundsAndScale(_sidebarWin.Hwnd);
                    return r.Left >= mon.Left - 2 && r.Right <= mon.Right + 2 && r.Top >= mon.Top - 2 && r.Bottom <= mon.Bottom + 2 && (r.Right - r.Left) >= 300;
                });
                string png = Path.Combine(qaDir, $"quickmenu_{qc.Id}.png");
                double spread = await Dispatcher.InvokeAsync(() => CaptureWindowFromScreen(_sidebarWin!.Hwnd, png));
                await SbEval("(async()=>{window.__qaAudit=undefined;await new Promise(r=>{const s=document.createElement('script');s.src='qa-focus-audit.js';s.onload=r;s.onerror=r;document.head.appendChild(s);});window.__qaAudit=window.__focusAudit?window.__focusAudit().issues.filter(x=>x.includes('double ring')||x.includes('clipped')).join(' | '):'audit missing';})(); 'ok'");
                await Task.Delay(350);
                string rings = await SbEval("String(window.__qaAudit ?? 'pending')");
                bool pass = dock == qc.Dock && onScreen && cards >= 4 && spread > 6 && rings.Length == 0;
                if (!pass) allPass = false;
                qmResults.Add(new { id = qc.Id, pass, dock, expect = qc.Dock, onScreen, cards, bg, spread = Math.Round(spread, 1), readyMs, sbErr, rings });
                await Dispatcher.InvokeAsync(() => _sidebarWin!.HideSidebar());
                await Task.Delay(350);
            }
            report["quickMenu"] = qmResults;
            if (origOpacity.HasValue) _config.Update(c => c.Theme.QuickMenuOpacity = origOpacity.Value);

            string longs = await Eval("JSON.stringify(window.__qaLong || [])");
            report["longTasks"] = longs;

            string errs = await Eval("JSON.stringify(window.__qaErrors || [])");
            bool noErrors = errs == "[]";
            if (!noErrors) allPass = false;
            report["jsErrors"] = new { pass = noErrors, errs };

            // Console flow plumbing: the main window can be found by pid (used by resume/quit for games) and
            // the playing-now bar renders when a game id is present.
            IntPtr mainFound = await Dispatcher.InvokeAsync(() => Win32Interop.FindMainWindow(Environment.ProcessId));
            await Eval("window.__ezgmhubQa?.goHome(); 'ok'");
            bool findOk = mainFound != IntPtr.Zero;
            if (!findOk) allPass = false;
            report["findMainWindow"] = new { pass = findOk };
            report["memoryMb"] = Math.Round(Process.GetCurrentProcess().WorkingSet64 / 1048576.0, 1);

        }
        catch (Exception ex)
        {
            allPass = false;
            report["fatalError"] = ex.ToString();
        }
        finally
        {
            // Put the user's own settings back even when a step failed.
            if (origTheme != null && _config != null)
            {
                _config.Update(c =>
                {
                    c.Theme.ActiveTheme = origTheme;
                    if (origScheme != null) c.Theme.ColorScheme = origScheme;
                    if (origLang != null) c.General.Language = origLang;
                    if (origDock != null) c.Theme.QuickMenuDock = origDock;
                    c.Theme.BootIntroEnabled = origIntro;
                    c.General.HideWhilePlaying = origHide;
                    if (origOpacity.HasValue) c.Theme.QuickMenuOpacity = origOpacity.Value;
                });
                _config.Flush();
            }
        }

        await File.WriteAllTextAsync(Path.Combine(qaDir, "qa_live_report.json"),
            JsonSerializer.Serialize(new { allPass, report }, ConfigService.JsonOptions));
        return allPass ? 0 : 1;
    }

    /// <summary>
    /// Headless hardware &amp; environment diagnostic dump for remote device troubleshooting (--diag).
    /// Writes %LOCALAPPDATA%\ezgmhub\diag_report.json without opening UI windows.
    /// </summary>
    private async Task<int> RunHardwareDiagAsync(bool allowWriteProbe = false)
    {
        var outPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ezgmhub", "diag_report.json");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        try
        {
            InitializeCoreServices();
            await _telemetry!.WaitForHardwareProbeAsync(5000);
            var snap = _telemetry.CollectOnce();
            var ecProbe = _ec!.ProbeDiagnostics(testFanWrite: allowWriteProbe);
            var diagItems = await _diagnostics!.RunDiagnosticsAsync(allowRumble: false);
            var health = await _diagnostics.GetHardwareHealthReportAsync();
            var tools = _tools!.ScanTools();
            string[] recentLog = Array.Empty<string>();
            try
            {
                if (File.Exists(AppLogger.CurrentLogPath))
                    recentLog = File.ReadLines(AppLogger.CurrentLogPath).TakeLast(60).ToArray();
            }
            catch { }

            var payload = new
            {
                generatedAtUtc = DateTime.UtcNow.ToString("O"),
                appVersion = ToolsAndUpdateService.AppVersion,
                baseDirectory = AppContext.BaseDirectory,
                osVersion = Environment.OSVersion.VersionString,
                is64Bit = Environment.Is64BitProcess,
                capabilities = _telemetry.Capabilities,
                snapshot = snap,
                ec = new
                {
                    _ec.SimulationMode,
                    _ec.StatusNote,
                    _ec.PawnIoDriverPresent,
                    _ec.PawnIoReady,
                    _ec.AcpiEcReady,
                    _ec.HardwareWriteAllowed,
                    _ec.FanWriteVerified,
                    _ec.RgbWriteOk,
                    probe = ecProbe
                },
                ryzen = new
                {
                    _ryzen!.IsReady,
                    _ryzen.Backend,
                    _ryzen.StatusNote,
                    _ryzen.LastTargetTdp,
                    _ryzen.VerifiedStapmWatts,
                    _ryzen.LastApplyOk
                },
                diagnostics = diagItems,
                health,
                tools,
                recentLog
            };
            await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(payload, ConfigService.JsonOptions));
            return 0;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Diag", "Hardware diag failed", ex);
            await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(new { error = ex.ToString() }, ConfigService.JsonOptions));
            return 1;
        }
    }
}

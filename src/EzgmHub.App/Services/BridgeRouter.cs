using System.Diagnostics;
using System.Text.Json;
using EzgmHub.Models;
using EzgmHub.Native;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace EzgmHub.Services;

/// <summary>
/// Central JSON-RPC dispatcher for all WebView2 windows (MainWindow & SidebarWindow).
/// </summary>
public sealed class BridgeRouter
{
    internal static JsonSerializerOptions WireOptions => ConfigService.CompactJsonOptions;
    private readonly ConfigService _config;
    private readonly HardwareTelemetryService _telemetry;
    private readonly AyaSenseAutoOptimizer _optimizer;
    private readonly AyaneoEcBridge _ec;
    private readonly DisplayAudioService _displayAudio;
    private readonly GameLibraryService _library;
    private readonly InputControllerService _input;
    private readonly RecorderMediaService _recorder;
    private readonly UpscalerService _upscaler;
    private readonly ToolsAndUpdateService _tools;
    private readonly WakeupHealerService _healer;
    private readonly HardwareDiagnosticsService _diagnostics;
    private readonly PlayHistoryService _playHistory;

    public Func<IntPtr>? OwnerHwndProvider { get; set; }
    public Func<bool>? IsFullscreenProvider { get; set; }
    public Action<string>? WindowCommandHandler { get; set; }
    public Action<double, double>? WindowMoveDeltaHandler { get; set; }
    public Action? TouchGesturesUpdatedHandler { get; set; }
    public FpsMonitorService? Fps { get; set; }
    public BatteryLogService? BatteryLog { get; set; }
    public WidgetsService? Widgets { get; set; }
    public MaintenanceService? Maintenance { get; set; }
    public Action<MacroDef>? MacroRunner { get; set; }

    public BridgeRouter(
        ConfigService config,
        HardwareTelemetryService telemetry,
        AyaSenseAutoOptimizer optimizer,
        AyaneoEcBridge ec,
        DisplayAudioService displayAudio,
        GameLibraryService library,
        InputControllerService input,
        RecorderMediaService recorder,
        UpscalerService upscaler,
        ToolsAndUpdateService tools,
        WakeupHealerService healer,
        HardwareDiagnosticsService diagnostics,
        PlayHistoryService playHistory)
    {
        _config = config;
        _telemetry = telemetry;
        _optimizer = optimizer;
        _ec = ec;
        _displayAudio = displayAudio;
        _library = library;
        _input = input;
        _recorder = recorder;
        _upscaler = upscaler;
        _tools = tools;
        _healer = healer;
        _diagnostics = diagnostics;
        _playHistory = playHistory;
    }

    public async Task<string> HandleRequestAsync(string rawJson)
    {
        string id = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new RpcArgumentException("요청 형식이 올바르지 않습니다");
            if (root.TryGetProperty("id", out var idEl))
                id = idEl.ValueKind switch
                {
                    JsonValueKind.String => idEl.GetString() ?? "",
                    JsonValueKind.Number => idEl.GetRawText(),
                    _ => ""
                };
            string method = root.TryGetProperty("method", out var mEl) && mEl.ValueKind == JsonValueKind.String ? mEl.GetString() ?? "" : "";
            if (method.Length == 0) throw new RpcArgumentException("method가 없습니다");
            JsonElement args = root.TryGetProperty("params", out var pEl) ? pEl : default;

            object? result = await DispatchAsync(method, args).ConfigureAwait(false);
            return JsonSerializer.Serialize(new { id, ok = true, data = result }, WireOptions);
        }
        catch (RpcArgumentException ex)
        {
            AppLogger.Warn("Bridge", $"RPC rejected: {ex.Message}");
            return JsonSerializer.Serialize(new { id, ok = false, error = ex.Message }, WireOptions);
        }
        catch (JsonException ex)
        {
            AppLogger.Warn("Bridge", $"RPC bad JSON: {ex.Message}");
            return JsonSerializer.Serialize(new { id, ok = false, error = "파라미터 형식이 올바르지 않습니다" }, WireOptions);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Bridge", $"RPC error: {ex.Message}", ex);
            return JsonSerializer.Serialize(new { id, ok = false, error = ex.Message }, WireOptions);
        }
    }

    private async Task<object?> DispatchAsync(string method, JsonElement args)
    {
        switch (method)
        {
            case "app.getBootstrap":
                bool sidebar = TryBool(args, "sidebar", out var quick) && quick;
                return await Task.Run(() => BuildBootstrapAsync(sidebar));

            case "config.get":
                return _config.GetSnapshot();

            case "config.setTheme":
                var tUpdated = _config.Update(c =>
                {
                    c.Theme.ActiveTheme = "mono";
                    if (TryBool(args, "soundEnabled", out var s)) c.Theme.SoundEnabled = s;
                    if (TryStr(args, "colorScheme", out var cs) && OneOf(cs, "dark", "light", "auto")) c.Theme.ColorScheme = cs;
                    if (TryBool(args, "ambientEnabled", out var amb)) c.Theme.AmbientEnabled = amb;
                    if (TryBool(args, "reduceMotion", out var rm)) c.Theme.ReduceMotion = rm;
                    if (TryBool(args, "bootIntroEnabled", out var bi)) c.Theme.BootIntroEnabled = bi;
                    if (TryBool(args, "bgmEnabled", out var bg)) c.Theme.BgmEnabled = bg;
                    if (TryInt(args, "bgmVolume", out var bv)) c.Theme.BgmVolume = Math.Clamp(bv, 0, 100);
                    if (TryStr(args, "customBgmPath", out var bp)) c.Theme.CustomBgmPath = bp;
                    if (TryStr(args, "bgmPreset", out var bpre)) c.Theme.BgmPreset = bpre;
                    if (TryBool(args, "heroBackdropEnabled", out var hbe)) c.Theme.HeroBackdropEnabled = hbe;
                    if (TryBool(args, "dynamicAccentEnabled", out var dae)) c.Theme.DynamicAccentEnabled = dae;
                    if (TryStr(args, "sidebarLayout", out var sl) && OneOf(sl, "single", "compact-grid")) c.Theme.SidebarLayout = sl;
                    if (TryInt(args, "quickMenuOpacity", out var qo)) c.Theme.QuickMenuOpacity = Math.Clamp(qo, 30, 100);
                    if (TryStr(args, "quickMenuDock", out var qd) && OneOf(qd, "auto", "right", "bottom")) c.Theme.QuickMenuDock = qd;
                });
                if (TryStr(args, "sidebarLayout", out _) || TryStr(args, "colorScheme", out _) || TryStr(args, "quickMenuDock", out _))
                    WindowCommandHandler?.Invoke("refresh_sidebar_width");
                if (TryStr(args, "customBgmPath", out _))
                    WindowCommandHandler?.Invoke("refresh_bgm_host");
                return tUpdated;

            case "config.setHud":
                return _config.Update(c =>
                {
                    if (TryStr(args, "style", out var st) && OneOf(st, "pill", "oneline", "twoline", "off")) c.Hud.Style = st;
                    if (TryStr(args, "position", out var pos) && OneOf(pos, "top-left", "top-right", "bottom-left", "bottom-right")) c.Hud.Position = pos;
                    if (TryDouble(args, "opacity", out var op)) c.Hud.Opacity = Math.Clamp(op, 0.3, 1.0);
                });

            case "config.setWidgets":
            {
                // Accept the bare array (what the UI sends) or { widgets: [...] }; drop null / id-less rows.
                var wEl = args.ValueKind == JsonValueKind.Array ? args
                    : args.ValueKind == JsonValueKind.Object && args.TryGetProperty("widgets", out var we2) && we2.ValueKind == JsonValueKind.Array ? we2
                    : throw new RpcArgumentException("위젯 목록이 없습니다");
                var list = (JsonSerializer.Deserialize<List<SidebarWidgetItem?>>(wEl.GetRawText(), ConfigService.JsonOptions) ?? [])
                    .OfType<SidebarWidgetItem>()
                    .Where(x => !string.IsNullOrWhiteSpace(x.Id))
                    .ToList();
                if (list.Count > 0)
                    return _config.Update(c => c.SidebarWidgets = list);
                return _config.GetSnapshot();
            }

            case "config.setGeneral":
            {
                bool autoStartOk = true;
                bool hasStartWithWin = TryBool(args, "startWithWindows", out var sw);
                if (hasStartWithWin)
                    autoStartOk = await Task.Run(() => ApplyAutoStartRegistry(sw));
                bool hasForceHw = TryBool(args, "forceHardwareMode", out var fh);
                var updated = _config.Update(c =>
                {
                    if (TryStr(args, "language", out var lang) && OneOf(lang, "auto", "en", "ko")) c.General.Language = lang;
                    if (hasStartWithWin && autoStartOk) c.General.StartWithWindows = sw;
                    if (TryBool(args, "startMinimizedToTray", out var sm)) c.General.StartMinimizedToTray = sm;
                    if (hasForceHw) c.General.ForceHardwareMode = fh;
                    if (TryBool(args, "wakeupHealerEnabled", out var wh)) c.General.WakeupHealerEnabled = wh;
                    if (TryInt(args, "autoHibernateIdleMinutes", out var ahi)) c.General.AutoHibernateIdleMinutes = Math.Clamp(ahi, 0, 180);
                    if (TryBool(args, "hideWhilePlaying", out var hwp)) c.General.HideWhilePlaying = hwp;
                    if (TryBool(args, "returnAfterGame", out var rag)) c.General.ReturnAfterGame = rag;
                });
                if (hasForceHw) _telemetry.RefreshCapabilities();
                if (!autoStartOk)
                    throw new RpcArgumentException(LocalizationService.Pick(
                        "Could not update Windows autostart (Administrator privileges may be required).",
                        "Windows 시작 프로그램 등록을 바꾸지 못했습니다 (관리자 권한 필요)"));
                return updated;
            }

            case "controller.setLiveMonitor":
                _input.LiveMonitorEnabled = TryBool(args, "enabled", out var liveEn) && liveEn;
                return true;

            case "config.setTouchGestures":
                var tgCfg = _config.Update(c =>
                {
                    if (TryBool(args, "enabled", out var en)) c.TouchGestures.Enabled = en;
                    if (TryBool(args, "globalEdgeZonesEnabled", out var gz)) c.TouchGestures.GlobalEdgeZonesEnabled = gz;
                    if (TryInt(args, "edgeZoneWidthPx", out var ezw)) c.TouchGestures.EdgeZoneWidthPx = Math.Clamp(ezw, 12, 48);
                    if (TryBool(args, "suppressWindowsEdgeSwipe", out var sws)) c.TouchGestures.SuppressWindowsEdgeSwipe = sws;
                    if (TryInt(args, "swipeThresholdPx", out var stp)) c.TouchGestures.SwipeThresholdPx = Math.Clamp(stp, 28, 120);
                    if (TryStr(args, "rightEdgeAction", out var rea)) c.TouchGestures.RightEdgeAction = rea;
                    if (TryStr(args, "leftEdgeAction", out var lea)) c.TouchGestures.LeftEdgeAction = lea;
                    if (TryStr(args, "leftEdgeInGameAction", out var leig)) c.TouchGestures.LeftEdgeInGameAction = leig;
                    if (TryStr(args, "topEdgeAction", out var tea)) c.TouchGestures.TopEdgeAction = tea;
                    if (TryStr(args, "bottomEdgeAction", out var bea)) c.TouchGestures.BottomEdgeAction = bea;
                    if (TryStr(args, "twoFingerHorizontalAction", out var tfha)) c.TouchGestures.TwoFingerHorizontalAction = tfha;
                    if (TryStr(args, "threeFingerTapAction", out var tfta)) c.TouchGestures.ThreeFingerTapAction = tfta;
                });
                TouchGesturesUpdatedHandler?.Invoke();
                return tgCfg;

            case "perf.setBatteryGuard":
                var bgCfg = _config.Update(c =>
                {
                    if (TryInt(args, "targetPlaytimeMinutes", out var tpm)) c.Performance.TargetPlaytimeMinutes = Math.Clamp(tpm, 0, 480);
                    if (TryBool(args, "autoPowerScenarioEnabled", out var aps)) c.Performance.AutoPowerScenarioEnabled = aps;
                    if (TryBool(args, "acScenarioBypassCharge", out var acb)) c.Performance.AcScenarioBypassCharge = acb;
                    if (TryInt(args, "acScenarioBrightness", out var acbr)) c.Performance.AcScenarioBrightness = Math.Clamp(acbr, 10, 100);
                    if (TryInt(args, "batteryScenarioBrightness", out var bbr)) c.Performance.BatteryScenarioBrightness = Math.Clamp(bbr, 10, 100);
                });
                var bgSnap = await Task.Run(ReapplyAndCollect);
                return new { config = bgCfg, telemetry = bgSnap };

            case "healer.getHistory":
                return _healer.GetHistory();

            case "healer.healNow":
                return new { healed = await _healer.HealNowAsync("수동 즉시 복구"), history = _healer.GetHistory() };

            case "diagnostics.run":
                return await Task.Run(() => _diagnostics.RunDiagnosticsAsync());

            case "diagnostics.getHealth":
                return await Task.Run(() => _diagnostics.GetHardwareHealthReportAsync());

            case "stats.getSummary":
                return await Task.Run(() => _playHistory.GetSummary(_library.GetGames()));

            case "bgm.pickCustomFile":
                var pickedBgm = PickFileDialog("오디오 파일 (*.mp3;*.wav;*.ogg;*.flac)|*.mp3;*.wav;*.ogg;*.flac");
                if (string.IsNullOrWhiteSpace(pickedBgm)) return null;
                var bgmCfg = _config.Update(c => { c.Theme.CustomBgmPath = pickedBgm; c.Theme.BgmEnabled = true; });
                WindowCommandHandler?.Invoke("refresh_bgm_host");
                return new { config = bgmCfg, customBgmUrl = BuildCustomBgmUrl(pickedBgm) };

            case "perf.set":
                var perfCfg = _config.Update(c =>
                {
                    if (TryBool(args, "autoOptimizeEnabled", out var ao)) c.Performance.AutoOptimizeEnabled = ao;
                    if (TryStr(args, "manualPreset", out var mp) && OneOf(mp, "auto", "eco", "balanced", "performance", "turbo", "custom")) c.Performance.ManualPreset = mp;
                    // The optimizer never applies more than 30 W; storing 31-33 showed a value that was not in effect.
                    if (TryInt(args, "customTdpWatts", out var tdp)) c.Performance.CustomTdpWatts = Math.Clamp(tdp, 5, 30);
                    if (TryStr(args, "fanMode", out var fm) && OneOf(fm, "auto", "quiet", "balanced", "cool", "manual", "custom")) c.Performance.FanMode = fm;
                    if (TryInt(args, "manualFanPercent", out var fp)) c.Performance.ManualFanPercent = Math.Clamp(fp, 20, 100);
                    if (TryInt(args, "thermalCapCelsius", out var tc)) c.Performance.ThermalCapCelsius = Math.Clamp(tc, 65, 95);
                    if (TryBool(args, "chargeBypassEnabled", out var cb)) c.Performance.ChargeBypassEnabled = cb;
                    if (TryInt(args, "batteryTdpCapWatts", out var bc)) c.Performance.BatteryTdpCapWatts = Math.Clamp(bc, 8, 30);
                    if (TryInt(args, "targetFpsAutopilot", out var fpsAuto)) c.Performance.TargetFpsAutopilot = fpsAuto <= 0 ? 0 : Math.Clamp(fpsAuto, 20, 144);
                    if (TryBool(args, "autoTuneEnabled", out var ate)) c.Performance.AutoTuneEnabled = ate;
                    if (TryBool(args, "autoRefreshRate", out var arr)) c.Performance.AutoRefreshRate = arr;
                    if (TryBool(args, "autoFpsCap", out var afc)) c.Performance.AutoFpsCap = afc;
                    if (TryBool(args, "autoResolution", out var ares)) c.Performance.AutoResolution = ares;
                    if (TryBool(args, "chargeLimitEnabled", out var cle)) c.Performance.ChargeLimitEnabled = cle;
                    if (TryInt(args, "chargeLimitPercent", out var clp)) c.Performance.ChargeLimitPercent = Math.Clamp(clp, 50, 100);
                    if (TryInt(args, "gpuClockCapMhz", out var gcc)) c.Performance.GpuClockCapMhz = gcc <= 0 ? 0 : Math.Clamp(gcc, 400, 2200);
                    if (TryStr(args, "cpuBoostMode", out var cbm) && OneOf(cbm, "auto", "on", "off")) c.Performance.CpuBoostMode = cbm;
                    if (TryBool(args, "lowBatteryWarning", out var lbw)) c.Performance.LowBatteryWarning = lbw;
                    if (TryBool(args, "overheatWarning", out var ohw)) c.Performance.OverheatWarning = ohw;
                    if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("fanCurve", out var fcEl) && fcEl.ValueKind == JsonValueKind.Array)
                    {
                        var pts = JsonSerializer.Deserialize<List<FanPoint?>>(fcEl.GetRawText(), ConfigService.JsonOptions)?.OfType<FanPoint>().ToList();
                        if (pts is { Count: >= 2 }) c.Performance.FanCurve = PerformanceConfig.SanitizeFanCurve(pts);
                    }
                });
                var perfSnap = await Task.Run(ReapplyAndCollect);
                return new { config = perfCfg, telemetry = perfSnap };

            // Brightness is a WMI call and the reply walks WMI + display modes (100+ ms): that froze the UI
            // thread (and the keyboard hook on it) on every slider commit. Off the UI thread, in arrival order.
            case "display.getState":
                return await OnDisplayQueueAsync(null);

            case "display.setBrightness":
                return await OnDisplayQueueAsync(TryInt(args, "value", out var bri) ? () => _displayAudio.SetBrightness(bri) : null);

            case "audio.setVolume":
                return await OnDisplayQueueAsync(TryInt(args, "value", out var vol) ? () => _displayAudio.SetVolume(vol) : null);

            case "audio.setMute":
                return await OnDisplayQueueAsync(TryBool(args, "muted", out var muted) ? () => _displayAudio.SetMute(muted) : null);

            case "display.setMode":
            {
                int w = ReqInt(args, "width");
                int h = ReqInt(args, "height");
                int hz = TryInt(args, "hz", out var hzv) ? hzv : 0;
                if (w < 640 || h < 360 || w > 7680 || h > 4320 || hz < 0 || hz > 360)
                    throw new RpcArgumentException("지원하지 않는 화면 모드입니다");
                return await OnDisplayQueueAsync(() => _displayAudio.SetDisplayMode(w, h, hz));
            }

            case "system.toggleRadio":
            {
                string kindStr = ReqStr(args, "kind");
                bool en = ReqBool(args, "enabled");
                await _displayAudio.ToggleRadioAsync(kindStr == "bluetooth" ? RadioKind.Bluetooth : RadioKind.WiFi, en);
                return await _displayAudio.GetStateAsync();
            }

            case "system.powerAction":
                return _displayAudio.ExecutePowerAction(ReqStr(args, "action"));

            case "system.safeHibernate":
                _optimizer.ExecuteSafeHibernate();
                return true;

            case "system.restartAsAdmin":
                WindowCommandHandler?.Invoke("restart_admin");
                return true;

            case "games.scan":
                // The Steam / launcher walk before the first await ran on the UI thread.
                return await Task.Run(() => _library.ScanAllAsync(true));

            case "games.list":
                return await Task.Run(() => _library.GetGames());

            case "games.searchKorean":
                return await _library.SearchKoreanCatalogAsync(TryStr(args, "query", out var sq) ? sq : "");

            case "games.addCustom":
            {
                string? exePath = TryStr(args, "exePath", out var ep) ? ep : null;
                if (string.IsNullOrWhiteSpace(exePath))
                    exePath = PickFileDialog("게임 실행 파일 (*.exe)|*.exe");
                if (string.IsNullOrWhiteSpace(exePath)) return null;
                if (!File.Exists(exePath)) throw new RpcArgumentException("실행 파일을 찾을 수 없습니다");
                string? title = TryStr(args, "title", out var tt) ? tt : null;
                string? steamId = TryStr(args, "appId", out var aid) ? aid : TryInt(args, "appId", out var aidNum) && aidNum > 0 ? aidNum.ToString() : null;
                return await _library.AddCustomGameAsync(exePath, title, steamId);
            }

            case "games.remove":
            {
                string rid = ReqStr(args, "gameId");
                var gone = _library.GetGames().FirstOrDefault(g => g.Id == rid);
                if (gone?.Source == "custom") _library.ForgetDesktopGame(gone);
                _library.RemoveGame(rid);
                return _library.GetGames();
            }

            case "games.findDesktop":
            {
                var scanIn = ScanFolders(args);
                return await Task.Run(() => _library.FindDesktopGames(scanIn));
            }

            case "games.addDesktop":
            {
                var want = ReqStrArray(args, "targets");
                var scanIn = ScanFolders(args);
                var picks = (await Task.Run(() => _library.FindDesktopGames(scanIn))).Where(c => want.Contains(c.Target, StringComparer.OrdinalIgnoreCase)).ToList();
                var addedDesk = await _library.AddDesktopGamesAsync(picks);
                return new { added = addedDesk.Count, games = _library.GetGames() };
            }

            case "games.pickFolder":
                return PickFolderDialog();

            case "games.rename":
            {
                string gid = ReqStr(args, "gameId");
                if (_library.GetGames().All(g => g.Id != gid)) throw new RpcArgumentException("게임을 찾지 못했습니다");
                string name = (TryStr(args, "title", out var nt) ? nt : "").Trim();
                if (name.Length > 80) name = name[..80];
                _config.Update(c =>
                {
                    if (!c.PerGameProfiles.TryGetValue(gid, out var p)) c.PerGameProfiles[gid] = p = new GameProfile();
                    p.CustomTitle = name.Length > 0 ? name : null; // empty = back to the store / folder name
                });
                return new { config = _config.GetSnapshot(), games = _library.GetGames() };
            }

            case "games.resume":
            {
                bool resumed = _optimizer.ResumeGame();
                if (resumed) WindowCommandHandler?.Invoke("to_background");
                return new { ok = resumed };
            }

            case "games.quit":
            {
                var (quitOk, quitMsg) = await _optimizer.QuitGameAsync(TryBool(args, "force", out var qf) && qf);
                return new { ok = quitOk, message = quitMsg };
            }

            case "games.launch":
                return new { launched = _library.LaunchGame(ReqStr(args, "gameId")) };

            case "games.setProfile":
            {
                string gid = ReqStr(args, "gameId");
                var prof = JsonSerializer.Deserialize<GameProfile>(ReqProp(args, "profile", JsonValueKind.Object).GetRawText(), ConfigService.JsonOptions);
                if (!string.IsNullOrEmpty(gid) && prof != null)
                {
                    SanitizeProfile(prof);
                    _config.Update(c =>
                    {
                        // The UI edits settings only: keep what the app tracks itself (play time, learned tuning, art).
                        if (c.PerGameProfiles.TryGetValue(gid, out var old))
                        {
                            prof.PlayTimeSeconds = Math.Max(prof.PlayTimeSeconds, old.PlayTimeSeconds);
                            prof.LastPlayedUtc ??= old.LastPlayedUtc;
                            prof.AutoTune ??= old.AutoTune;
                            // set only by games.art.set / games.rename: the sheet's copy may predate them
                            prof.CustomCoverUrl = old.CustomCoverUrl;
                            prof.CustomHeroUrl = old.CustomHeroUrl;
                            prof.CustomLogoUrl = old.CustomLogoUrl;
                            prof.CustomTitle = old.CustomTitle;
                        }
                        c.PerGameProfiles[gid] = prof;
                    });
                }
                return new { config = _config.GetSnapshot(), games = _library.GetGames() };
            }

            case "games.openFolder":
                return new { opened = _library.OpenInstallFolder(ReqStr(args, "gameId")) };

            case "games.addDroppedPaths":
            {
                var dropped = ReqStrArray(args, "paths");
                var addedDropped = await _library.AddDroppedFilesAsync(dropped);
                return new { added = addedDropped, games = _library.GetGames() };
            }

            case "recorder.getStatus":
                return _recorder.GetStatus();

            case "recorder.toggleRecord":
                return await _recorder.ToggleRecordingAsync();

            case "recorder.setReplay":
                bool repOn = ReqBool(args, "enabled");
                return repOn ? _recorder.StartInstantReplayBuffer() : await _recorder.StopInstantReplayBufferAsync();

            case "recorder.saveReplay":
                return new { file = await _recorder.SaveInstantReplayAsync(), status = _recorder.GetStatus() };

            case "recorder.screenshot":
                // Full-screen grab + PNG encode (~100 ms at 1920x1200).
                return new { file = await Task.Run(() => _recorder.TakeScreenshot()), status = _recorder.GetStatus() };

            case "recorder.setConfig":
                return _config.Update(c =>
                {
                    if (TryInt(args, "videoFps", out var fps)) c.Recorder.VideoFps = Math.Clamp(fps, 15, 120);
                    if (TryInt(args, "bitrateMbps", out var br)) c.Recorder.BitrateMbps = Math.Clamp(br, 4, 50);
                    if (TryStr(args, "encoderPreference", out var enc) && OneOf(enc, "auto", "amf", "qsv", "x264", "h264_amf", "h264_qsv", "libx264")) c.Recorder.EncoderPreference = enc;
                    if (TryStr(args, "captureMethod", out var cm) && OneOf(cm, "gdigrab", "ddagrab")) c.Recorder.CaptureMethod = cm;
                    if (TryBool(args, "recordSystemAudio", out var rsa)) c.Recorder.RecordSystemAudio = rsa;
                    if (TryInt(args, "replayDurationSeconds", out var rd)) c.Recorder.ReplayDurationSeconds = Math.Clamp(rd, 5, 300);
                    // Case-insensitive like the defaults, so "sidebar" and "Sidebar" cannot both exist.
                    if (TryStrDict(args, "hotkeys") is { } dict) c.Recorder.Hotkeys = dict;
                });

            case "media.list":
                return await Task.Run(() => _recorder.ListGallery());

            case "media.share":
            {
                var sharePaths = ReqStrArray(args, "paths");
                bool quickShare = TryBool(args, "quickShare", out var qs) && qs;
                var hwnd = OwnerHwndProvider?.Invoke() ?? IntPtr.Zero;
                return new { shared = await _recorder.ShareFilesAsync(sharePaths, hwnd, quickShare) };
            }

            case "media.copy":
                return new { copied = _recorder.CopyImageToClipboard(ReqStr(args, "path")) };

            case "media.reveal":
                return _recorder.RevealInExplorer(TryStr(args, "path", out var rp) ? rp : "");

            case "media.delete":
            {
                var delPaths = ReqStrArray(args, "paths");
                return new { deleted = _recorder.DeleteMedia(delPaths), gallery = _recorder.ListGallery() };
            }

            case "controller.set":
                var ctrlCfg = _config.Update(c =>
                {
                    if (TryBool(args, "autoMouseMode", out var am)) c.Controller.AutoMouseMode = am;
                    // A deadzone of 1.0 divides by zero in the stick-to-mouse math; keep every value in a usable range.
                    if (TryDouble(args, "mouseSensitivity", out var ms)) c.Controller.MouseSensitivity = Math.Clamp(ms, 0.1, 5.0);
                    if (TryDouble(args, "leftDeadzone", out var ld)) c.Controller.LeftDeadzone = Math.Clamp(ld, 0.0, 0.5);
                    if (TryDouble(args, "rightDeadzone", out var rd)) c.Controller.RightDeadzone = Math.Clamp(rd, 0.0, 0.5);
                    if (TryDouble(args, "triggerThreshold", out var tt)) c.Controller.TriggerThreshold = Math.Clamp(tt, 0.02, 0.45);
                    if (TryInt(args, "vibrationStrength", out var vib)) c.Controller.VibrationStrength = Math.Clamp(vib, 0, 100);
                    if (TryBool(args, "microHapticsEnabled", out var mh)) c.Controller.MicroHapticsEnabled = mh;
                    if (TryBool(args, "swapAbxy", out var sw)) c.Controller.SwapAbxy = sw;
                    if (TryBool(args, "autoSyncGlyphsWithTheme", out var ag)) c.Controller.AutoSyncGlyphsWithTheme = ag;
                    if (TryStr(args, "rgbMode", out var rm) && OneOf(rm, "solid", "breathe", "rainbow", "off")) c.Controller.RgbMode = rm;
                    if (TryStr(args, "rgbColorHex", out var rc) && System.Text.RegularExpressions.Regex.IsMatch(rc, "^#?[0-9A-Fa-f]{6}$")) c.Controller.RgbColorHex = rc.StartsWith('#') ? rc : "#" + rc;
                    if (TryInt(args, "rgbBrightness", out var rb)) c.Controller.RgbBrightness = Math.Clamp(rb, 0, 100);
                    if (TryBool(args, "virtualKeyboardEnabled", out var vk)) c.Controller.VirtualKeyboardEnabled = vk;
                    if (TryBool(args, "touchPadOverlayEnabled", out var tp)) c.Controller.TouchPadOverlayEnabled = tp;
                    if (TryStrDict(args, "buttonMappings") is { } dict) c.Controller.ButtonMappings = dict;
                });
                if (TryStr(args, "rgbMode", out _) || TryStr(args, "rgbColorHex", out _) || TryInt(args, "rgbBrightness", out _))
                    _ec.SetRgb(ctrlCfg.Controller.RgbMode, ctrlCfg.Controller.RgbColorHex, ctrlCfg.Controller.RgbBrightness);
                return ctrlCfg;

            case "controller.toggleMouse":
                _input.ToggleMouseMode();
                return new { mouseMode = _input.IsMouseModeActive };

            case "controller.calibrate":
                return await _input.RunAutoCalibrationAsync(TryStr(args, "stage", out var cst) ? cst : "rest");

            case "controller.testVibration":
                _input.TestVibration(TryInt(args, "strength", out var s) ? s : 75);
                return true;

            case "controller.haptic":
                _input.PulseMicroHaptic(TryStr(args, "kind", out var hk) ? hk : "move");
                return true;

            case "upscaler.set":
                return _config.Update(c =>
                {
                    if (TryBool(args, "autoUpscaleEnabled", out var au)) c.Upscaler.AutoUpscaleEnabled = au;
                    if (TryStr(args, "filter", out var flt) && OneOf(flt, "FSR", "Lanczos", "NIS", "Anime4K", "Nearest")) c.Upscaler.Filter = flt;
                    if (TryDouble(args, "sharpness", out var sh)) c.Upscaler.Sharpness = Math.Clamp(sh, 0.0, 1.0);
                });

            case "upscaler.triggerNow":
                _upscaler.TriggerNow();
                return true;

            case "perf.oneClick":
            {
                // 딸깍 최적화: everything that can run itself goes back to automatic for what is happening now,
                // and the game in front loses its hand-fixed values so the learned ones take over.
                var notes = new List<string>();
                bool rtss = EzgmHub.Native.RtssBridge.IsInstalled;
                string oneGame = TryStr(args, "gameId", out var og) ? og : "";
                var oneCfg = _config.Update(c =>
                {
                    var p = c.Performance;
                    if (!p.AutoOptimizeEnabled || p.ManualPreset != "auto") { p.AutoOptimizeEnabled = true; p.ManualPreset = "auto"; notes.Add("전력 자동"); }
                    if (!p.AutoTuneEnabled) { p.AutoTuneEnabled = true; notes.Add("게임별 학습"); }
                    if (!p.AutoRefreshRate) { p.AutoRefreshRate = true; notes.Add("주사율 맞추기"); }
                    if (rtss && !p.AutoFpsCap) { p.AutoFpsCap = true; notes.Add("FPS 제한"); }
                    if (p.FanMode == "manual") { p.FanMode = "auto"; notes.Add("팬 자동"); }
                    if (p.CpuBoostMode != "auto") { p.CpuBoostMode = "auto"; notes.Add("CPU 부스트 자동"); }
                    if (!p.LowBatteryWarning || !p.OverheatWarning) { p.LowBatteryWarning = true; p.OverheatWarning = true; notes.Add("배터리 · 과열 알림"); }
                    if (!string.IsNullOrEmpty(oneGame) && c.PerGameProfiles.TryGetValue(oneGame, out var gp) && gp != null &&
                        (gp.TdpOverride != null || gp.FpsCapOverride != null || gp.RefreshOverride != null || gp.ResolutionOverride != null || (gp.AutoTier ?? "auto") != "auto"))
                    {
                        gp.TdpOverride = null; gp.FpsCapOverride = null; gp.RefreshOverride = null; gp.ResolutionOverride = null; gp.AutoTier = "auto";
                        notes.Add("이 게임 고정값 해제");
                    }
                });
                var oneSnap = await Task.Run(ReapplyAndCollect);
                string oneMsg = notes.Count == 0 ? "이미 가장 좋은 자동 설정입니다" : "딸깍! " + string.Join(" · ", notes);
                AppLogger.Info("Bridge", $"perf.oneClick: {oneMsg}");
                return new { changed = notes.Count, message = oneMsg, config = oneCfg, telemetry = oneSnap };
            }

            case "perf.resetLearning":
            {
                string rlId = ReqStr(args, "gameId");
                await Task.Run(() => _optimizer.ResetLearning(rlId));
                return _config.GetSnapshot();
            }

            case "perf.setSessionCap":
            {
                int capFps = TryInt(args, "fps", out var cf) ? cf : -1;
                var (capOk, capGame, capMsg) = await Task.Run(() => _optimizer.SetSessionFpsCap(capFps));
                return new { applied = capOk, gameId = capGame, message = capMsg, config = _config.GetSnapshot() };
            }

            case "battery.history":
                return BatteryLog?.GetHistory(TryInt(args, "hours", out var bh) ? bh : 12) ?? [];

            case "games.achievements":
                // The "업적 보기" switch was saved but the profile was fetched from Steam anyway.
                if (!_config.Current.Integrations.AchievementsEnabled)
                    return new GameLibraryService.AchievementSummary { Message = "설정에서 업적 표시가 꺼져 있습니다" };
                return await _library.GetAchievementsAsync(ReqStr(args, "gameId"));

            case "games.uninstall":
                return new { opened = _library.Uninstall(ReqStr(args, "gameId")) };

            case "games.art.search":
                return await _library.SearchGridDbAsync(
                    ReqStr(args, "gameId"),
                    TryStr(args, "kind", out var sk) ? sk : "cover",
                    _config.Current.Integrations.SteamGridDbApiKey);

            case "games.art.set":
            {
                string gameId = ReqStr(args, "gameId");
                if (gameId.Length == 0) throw new RpcArgumentException("게임이 지정되지 않았습니다");
                string kind = TryStr(args, "kind", out var ak) ? ak : "cover";
                string? url = TryStr(args, "url", out var au) ? au : null;
                if (TryBool(args, "pickFile", out var pf) && pf)
                {
                    var file = PickFileDialog("이미지 (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp");
                    if (string.IsNullOrEmpty(file)) return null;
                    url = GameLibraryService.ImportArtFile(file);
                }
                _config.Update(c =>
                {
                    if (!c.PerGameProfiles.TryGetValue(gameId, out var prof)) { prof = new GameProfile(); c.PerGameProfiles[gameId] = prof; }
                    string? v = string.IsNullOrEmpty(url) ? null : url;
                    if (kind == "hero") prof.CustomHeroUrl = v;
                    else if (kind == "logo") prof.CustomLogoUrl = v;
                    else prof.CustomCoverUrl = v;
                });
                return new { config = _config.GetSnapshot(), games = _library.GetGames() };
            }

            case "collections.set":
            {
                var cols = (JsonSerializer.Deserialize<List<GameCollection?>>(ReqProp(args, "collections", JsonValueKind.Array).GetRawText(), ConfigService.JsonOptions) ?? [])
                    .OfType<GameCollection>().ToList();
                foreach (var col in cols)
                {
                    col.Name ??= string.Empty;
                    col.GameIds = (col.GameIds ?? []).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                    if (string.IsNullOrWhiteSpace(col.Id)) col.Id = Guid.NewGuid().ToString("N")[..8];
                }
                return _config.Update(c => c.Collections = cols);
            }

            case "config.setLibrary":
                return _config.Update(c =>
                {
                    if (TryStr(args, "sort", out var so) && OneOf(so, "recent", "name", "playtime", "size")) c.Library.Sort = so;
                    if (TryBool(args, "notifyNewInstalls", out var nn)) c.Library.NotifyNewInstalls = nn;
                    if (TryBool(args, "autoAddDesktop", out var aad)) c.Library.AutoAddDesktop = aad;
                });

            case "config.setHomeWidgets":
                return _config.Update(c =>
                {
                    if (TryBool(args, "weatherEnabled", out var we)) c.Widgets.WeatherEnabled = we;
                    if (TryStr(args, "weatherCity", out var wc)) c.Widgets.WeatherCity = wc;
                    if (TryBool(args, "calendarEnabled", out var ce)) c.Widgets.CalendarEnabled = ce;
                    if (TryStr(args, "icalUrl", out var iu)) c.Widgets.IcalUrl = iu;
                });

            case "widgets.get":
                return Widgets == null ? new { } : await Widgets.GetAsync();

            case "config.setIntegrations":
                return _config.Update(c =>
                {
                    if (TryStr(args, "steamGridDbApiKey", out var gk)) c.Integrations.SteamGridDbApiKey = gk.Trim();
                    if (TryStr(args, "updateRepo", out var ur)) c.Integrations.UpdateRepo = ur.Trim();
                    if (TryBool(args, "achievementsEnabled", out var ae)) c.Integrations.AchievementsEnabled = ae;
                });

            case "macros.set":
            {
                var macros = (JsonSerializer.Deserialize<List<MacroDef?>>(ReqProp(args, "macros", JsonValueKind.Array).GetRawText(), ConfigService.JsonOptions) ?? [])
                    .OfType<MacroDef>().ToList();
                foreach (var m in macros)
                {
                    if (string.IsNullOrWhiteSpace(m.Id)) m.Id = Guid.NewGuid().ToString("N")[..8];
                    m.Name ??= string.Empty;
                    m.Steps = (m.Steps ?? []).Where(s => s != null).Select(s => { s.Keys ??= string.Empty; s.DelayMs = Math.Clamp(s.DelayMs, 0, 5000); return s; }).ToList();
                }
                return _config.Update(c => c.Macros = macros);
            }

            case "macros.run":
            {
                string mid = ReqStr(args, "id");
                var macro = _config.Current.Macros.FirstOrDefault(m => m.Id == mid);
                if (macro != null) MacroRunner?.Invoke(macro);
                return macro != null;
            }

            case "macros.parse":
                return EzgmHub.Native.MacroRunner.Parse(TryStr(args, "keys", out var mk) ? mk : "") != null;

            case "bluetooth.list":
                return await Task.Run(EzgmHub.Native.BluetoothAudio.List);

            case "bluetooth.connect":
            {
                string name = ReqStr(args, "id");
                bool connect = !TryBool(args, "connect", out var cn) || cn;
                bool btOk = await Task.Run(() => EzgmHub.Native.BluetoothAudio.SetConnected(name, connect));
                await Task.Delay(connect ? 2500 : 800);
                // List() walks every audio endpoint over COM; keep it off the UI thread like bluetooth.list does.
                return new { ok = btOk, devices = await Task.Run(EzgmHub.Native.BluetoothAudio.List) };
            }

            case "cleanup.scan":
                return Maintenance == null ? Array.Empty<object>() : await Maintenance.ScanCleanupAsync();

            case "cleanup.run":
            {
                var ids = ReqStrArray(args, "ids");
                return Maintenance == null ? new { } : await Maintenance.RunCleanupAsync(ids);
            }

            case "backup.save":
            {
                var path = SaveFileDialog($"ezgmhub_backup_{DateTime.Now:yyyyMMdd}.zip", "ezgmhub Backup (*.zip)|*.zip");
                if (path == null || Maintenance == null) return new { saved = false };
                return new { saved = await Task.Run(() => Maintenance.Backup(path)) != null, path };
            }

            case "backup.restore":
            {
                var path = PickFileDialog("ezgmhub Backup (*.zip)|*.zip");
                if (path == null || Maintenance == null) return new { ok = false, message = "" };
                var (restored, restoreMsg) = await Task.Run(() => Maintenance.Restore(path));
                if (restored) WindowCommandHandler?.Invoke("restart_app");
                return new { ok = restored, message = restoreMsg };
            }

            case "update.check":
                return Maintenance == null ? new { } : await Maintenance.CheckUpdateAsync();

            case "update.apply":
            {
                if (Maintenance == null) return new { ok = false, message = "" };
                string? local = null;
                if (TryBool(args, "local", out var lz) && lz)
                {
                    local = PickFileDialog("ezgmhub Release Archive (*.zip)|*.zip");
                    if (local == null) return new { ok = false, message = "" };
                }
                var url = TryStr(args, "url", out var uu) ? uu : null;
                var (applied, applyMsg) = await Task.Run(() => Maintenance.ApplyUpdateAsync(url, local));
                if (applied) WindowCommandHandler?.Invoke("exit");
                return new { ok = applied, message = applyMsg };
            }

            case "tools.scan":
                return await Task.Run(() => _tools.ScanTools());

            case "tools.install":
                var (ok, msg) = await _tools.InstallToolAsync(ReqStr(args, "toolId"));
                return new { ok, message = msg, tools = _tools.ScanTools() };

            case "updates.check":
                return await _tools.CheckUpdatesAsync();

            case "window.command":
                WindowCommandHandler?.Invoke(ReqStr(args, "command"));
                return true;

            case "window.moveDelta":
                double dx = TryDouble(args, "dx", out var dxv) ? Math.Clamp(dxv, -4000, 4000) : 0;
                double dy = TryDouble(args, "dy", out var dyv) ? Math.Clamp(dyv, -4000, 4000) : 0;
                WindowMoveDeltaHandler?.Invoke(dx, dy);
                return true;

            default:
                throw new RpcArgumentException($"Unknown RPC method: {method}");
        }
    }

    private async Task<object> BuildBootstrapAsync(bool sidebar)
    {
        var display = OnDisplayQueueAsync(null);
        var snap = _telemetry.Latest;
        List<GameEntry> allGames = sidebar ? [.. _library.GetActiveGame(snap.ActiveGameId)] : _library.GetGames();
        return new
        {
            config = _config.GetSnapshot(),
            capabilities = _telemetry.Capabilities,
            resolvedLanguage = LocalizationService.ResolvedLanguage,
            telemetry = snap,
            displayAudio = await display,
            recorder = _recorder.GetStatus(),
            games = allGames,
            tools = sidebar ? new List<ToolStatusItem>() : _tools.ScanTools(),
            magpieInstalled = _upscaler.IsMagpieInstalled,
            playStats = sidebar ? new PlayStatsSummary() : _playHistory.GetSummary(allGames),
            healerHistory = _healer.GetHistory(),
            customBgmUrl = BuildCustomBgmUrl(_config.Current.Theme.CustomBgmPath),
            isFullscreen = IsFullscreenProvider?.Invoke() ?? false,
            appVersion = ToolsAndUpdateService.AppVersion,
            fpsMonitor = Fps?.Status ?? LocalizationService.Pick("Off", "꺼짐"),
            rtssInstalled = EzgmHub.Native.RtssBridge.IsInstalled,
            edgeSwipeSuppressed = EzgmHub.Windows.EdgeSwipePolicy.IsSuppressed()
        };
    }

    /// <summary>Re-applies power settings and returns a fresh snapshot; runs on the pool (EC / SMU / WMI).</summary>
    private HardwareSnapshot ReapplyAndCollect()
    {
        _optimizer.ReapplyCurrentState();
        var snap = _telemetry.CollectOnce();
        _telemetry.BroadcastSnapshot(snap);
        return snap;
    }

    // FIFO: SemaphoreSlim releases async waiters in order, so slider values are applied in the order sent.
    private readonly SemaphoreSlim _displayQueue = new(1, 1);

    private async Task<DisplayAudioState> OnDisplayQueueAsync(Action? change)
    {
        await _displayQueue.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(async () =>
            {
                change?.Invoke();
                return await _displayAudio.GetStateAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        finally { _displayQueue.Release(); }
    }

    private static string? BuildCustomBgmUrl(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        return "https://bgm.local/" + Uri.EscapeDataString(Path.GetFileName(path));
    }

    private static bool ApplyAutoStartRegistry(bool enable)
    {
        try
        {
            const string taskName = "EzgmHub_AutoStart";
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (!enable)
            {
                key?.DeleteValue("ezgmhub", false);
                try
                {
                    using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{taskName}\" /F")
                    { CreateNoWindow = true, UseShellExecute = false });
                    p?.WaitForExit(3000);
                }
                catch { }
                return true;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;

            // Prefer an elevated logon scheduled task so PawnIO/EC/TDP/ETW work on boot without a UAC prompt.
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            bool isAdmin = new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            if (isAdmin)
            {
                string tr = $"\\\"{exe}\\\" --minimized";
                using var p = Process.Start(new ProcessStartInfo("schtasks.exe",
                    $"/Create /TN \"{taskName}\" /TR \"{tr}\" /SC ONLOGON /RL HIGHEST /F")
                { CreateNoWindow = true, UseShellExecute = false });
                if (p != null && p.WaitForExit(5000) && p.ExitCode == 0)
                {
                    key?.DeleteValue("ezgmhub", false); // avoid double-launching non-elevated instance
                    return true;
                }
            }

            if (key == null) return false;
            key.SetValue("ezgmhub", $"\"{exe}\" --minimized");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Bridge", $"Autostart update failed: {ex.Message}");
            return false;
        }
    }

    private static string? SaveFileDialog(string fileName, string filter)
    {
        string? picked = null;
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp == null || disp.HasShutdownStarted) return null;
        disp.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { FileName = fileName, Filter = filter };
            if (dlg.ShowDialog() == true) picked = dlg.FileName;
        });
        return picked;
    }

    /// <summary>"folder" in the request: scan that folder instead of the desktop (must exist).</summary>
    private static string[]? ScanFolders(JsonElement args)
    {
        if (!TryStr(args, "folder", out var f) || string.IsNullOrWhiteSpace(f)) return null;
        if (!Directory.Exists(f)) throw new RpcArgumentException("폴더를 찾을 수 없습니다");
        return [f];
    }

    private static string? PickFolderDialog()
    {
        string? picked = null;
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp == null || disp.HasShutdownStarted) return null;
        disp.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "게임이 들어 있는 폴더를 고르세요" };
            if (dlg.ShowDialog() == true) picked = dlg.FolderName;
        });
        return picked;
    }

    private static string? PickFileDialog(string filter)
    {
        string? picked = null;
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp == null || disp.HasShutdownStarted) return null;
        disp.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = filter };
            if (dlg.ShowDialog() == true) picked = dlg.FileName;
        });
        return picked;
    }

    private static bool TryStr(JsonElement el, string prop, out string val)
    {
        val = string.Empty;
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String)
        {
            val = p.GetString() ?? string.Empty;
            return true;
        }
        return false;
    }

    private static bool TryBool(JsonElement el, string prop, out bool val)
    {
        val = false;
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            val = p.GetBoolean();
            return true;
        }
        return false;
    }

    private static bool TryInt(JsonElement el, string prop, out int val)
    {
        val = 0;
        // TryGetInt32 throws on non-numbers; sliders also send fractions (e.g. 15.5) which we round.
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var p) || p.ValueKind != JsonValueKind.Number)
            return false;
        if (p.TryGetInt32(out val)) return true;
        if (p.TryGetDouble(out double d) && double.IsFinite(d))
        {
            val = (int)Math.Clamp(Math.Round(d), int.MinValue, int.MaxValue);
            return true;
        }
        return false;
    }

    private static bool TryDouble(JsonElement el, string prop, out double val)
    {
        val = 0;
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number &&
            p.TryGetDouble(out val) && double.IsFinite(val))
            return true;
        val = 0;
        return false;
    }

    /// <summary>A required parameter was missing or had the wrong type; reported to the UI as a plain error.</summary>
    private sealed class RpcArgumentException(string message) : Exception(message);

    private static string ReqStr(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String)
            return p.GetString() ?? "";
        throw new RpcArgumentException($"필수 값 '{prop}'이(가) 없습니다");
    }

    private static int ReqInt(JsonElement el, string prop) =>
        TryInt(el, prop, out int v) ? v : throw new RpcArgumentException($"필수 값 '{prop}'이(가) 없습니다");

    private static bool ReqBool(JsonElement el, string prop) =>
        TryBool(el, prop, out bool v) ? v : throw new RpcArgumentException($"필수 값 '{prop}'이(가) 없습니다");

    private static JsonElement ReqProp(JsonElement el, string prop, JsonValueKind kind)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var p) && p.ValueKind == kind)
            return p;
        throw new RpcArgumentException($"필수 값 '{prop}'이(가) 없습니다");
    }

    private static string[] ReqStrArray(JsonElement el, string prop) =>
        ReqProp(el, prop, JsonValueKind.Array).EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString() ?? "")
            .Where(s => s.Length > 0)
            .ToArray();

    private static Dictionary<string, string>? TryStrDict(JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var p) || p.ValueKind != JsonValueKind.Object) return null;
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in p.EnumerateObject())
            if (kv.Value.ValueKind == JsonValueKind.String) dict[kv.Name] = kv.Value.GetString() ?? "";
        return dict;
    }

    private static bool OneOf(string value, params string[] allowed) => allowed.Contains(value, StringComparer.Ordinal);

    /// <summary>Per-game values go straight to RyzenAdj / RTSS / the display driver, so keep them in range.</summary>
    private static void SanitizeProfile(GameProfile p)
    {
        if (p.TdpOverride is int t) p.TdpOverride = t <= 0 ? null : Math.Clamp(t, 5, 30);
        if (p.FpsCapOverride is int f) p.FpsCapOverride = f < 0 ? null : f == 0 ? 0 : Math.Clamp(f, 15, 240);
        if (p.RefreshOverride is int r) p.RefreshOverride = r <= 0 ? null : Math.Clamp(r, 30, 360);
        if (p.ResolutionOverride is { } res && !System.Text.RegularExpressions.Regex.IsMatch(res, @"^\d{3,5}x\d{3,5}$")) p.ResolutionOverride = null;
        if (!OneOf(p.AutoTier ?? "", "auto", "eco", "balanced", "performance", "turbo")) p.AutoTier = "auto";
        if (!OneOf(p.MouseOverride ?? "", "auto", "gamepad", "mouse")) p.MouseOverride = "auto";
        p.LaunchArgs ??= string.Empty;
        p.PlayTimeSeconds = Math.Max(0, p.PlayTimeSeconds);
    }
}

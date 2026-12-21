namespace EzgmHub.Models;

public sealed class AppConfig
{
    public const int CurrentVersion = 3;

    public int ConfigVersion { get; set; } = CurrentVersion;
    public ThemeConfig Theme { get; set; } = new();
    public PerformanceConfig Performance { get; set; } = new();
    public HudConfig Hud { get; set; } = new();
    public UpscalerConfig Upscaler { get; set; } = new();
    public ControllerConfig Controller { get; set; } = new();
    public TouchGesturesConfig TouchGestures { get; set; } = new();
    public RecorderConfig Recorder { get; set; } = new();
    public List<SidebarWidgetItem> SidebarWidgets { get; set; } = DefaultWidgets();
    public Dictionary<string, GameProfile> PerGameProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public GeneralConfig General { get; set; } = new();
    public List<GameCollection> Collections { get; set; } = [];
    public List<MacroDef> Macros { get; set; } = [];
    public WidgetsConfig Widgets { get; set; } = new();
    public IntegrationsConfig Integrations { get; set; } = new();
    public LibraryConfig Library { get; set; } = new();

    public static readonly string[] ThemeIds = ["mono"];

    public static List<SidebarWidgetItem> DefaultWidgets() =>
    [
        new("now_playing", "Now Playing · FPS", true),
        new("power_presets", "Performance", true),
        new("battery_guard", "Battery Target", true),
        new("display_audio", "Brightness · Volume", true),
        new("recorder", "Capture · Record", true),
        new("mouse_mode", "Mouse Mode · Keyboard", true),
        new("bt_audio", "Bluetooth Audio", true),
        new("macros", "Macros", true),
        new("fan_rgb", "Fan · RGB · Charge", true),
        new("upscaler", "Upscaler (Magpie)", false),
        new("connectivity", "Wi-Fi · Bluetooth · Power", true)
    ];

    /// <summary>Brings configs written by v2.x up to v3 (theme ids, removed features, unsafe defaults).</summary>
    public void Migrate()
    {
        Theme ??= new();
        Performance ??= new();
        Hud ??= new();
        Upscaler ??= new();
        Controller ??= new();
        TouchGestures ??= new();
        Recorder ??= new();
        General ??= new();
        Collections ??= [];
        Macros ??= [];
        Widgets ??= new();
        Integrations ??= new();
        Library ??= new();
        // `null` entries in hand-edited / half-written JSON threw NullReferenceException here, and a throwing
        // Migrate makes the loader fall back to defaults: every setting lost over one bad array element.
        var curvePts = Performance.FanCurve?.Where(p => p != null).ToList();
        Performance.FanCurve = curvePts is { Count: >= 2 } fc ? PerformanceConfig.SanitizeFanCurve(fc) : PerformanceConfig.DefaultFanCurve();
        Performance.ChargeLimitPercent = Math.Clamp(Performance.ChargeLimitPercent, 50, 100);
        Theme.QuickMenuOpacity = Math.Clamp(Theme.QuickMenuOpacity, 30, 100);
        PerGameProfiles = new Dictionary<string, GameProfile>(
            (PerGameProfiles ?? []).Where(kv => kv.Value != null), StringComparer.OrdinalIgnoreCase);
        Collections = Collections.Where(c => c != null).ToList();
        Macros = Macros.Where(m => m != null).ToList();
        foreach (var m in Macros) m.Steps = (m.Steps ?? []).Where(s => s != null).ToList();
        Library.IgnoredPaths ??= [];

        // Values that go straight to RyzenAdj / the EC / XInput math: a hand-edited or older config could hold
        // anything (a 100 W TDP, a deadzone of 1.0 that divides by zero).
        Performance.CustomTdpWatts = Math.Clamp(Performance.CustomTdpWatts, 5, 30);
        Performance.BatteryTdpCapWatts = Math.Clamp(Performance.BatteryTdpCapWatts, 8, 30);
        Performance.ThermalCapCelsius = Math.Clamp(Performance.ThermalCapCelsius, 65, 95);
        Performance.TargetPlaytimeMinutes = Math.Clamp(Performance.TargetPlaytimeMinutes, 0, 480);
        Performance.GpuClockCapMhz = Performance.GpuClockCapMhz <= 0 ? 0 : Math.Clamp(Performance.GpuClockCapMhz, 400, 2200);
        Controller.LeftDeadzone = Math.Clamp(Controller.LeftDeadzone, 0.0, 0.5);
        Controller.RightDeadzone = Math.Clamp(Controller.RightDeadzone, 0.0, 0.5);
        Controller.TriggerThreshold = Math.Clamp(Controller.TriggerThreshold, 0.02, 0.45);
        Controller.MouseSensitivity = Math.Clamp(Controller.MouseSensitivity, 0.1, 5.0);
        Controller.VibrationStrength = Math.Clamp(Controller.VibrationStrength, 0, 100);
        Controller.RgbBrightness = Math.Clamp(Controller.RgbBrightness, 0, 100);
        Hud.Opacity = Math.Clamp(Hud.Opacity, 0.3, 1.0);
        Theme.BgmVolume = Math.Clamp(Theme.BgmVolume, 0, 100);

        // Single original monochrome theme in ezgmhub 1.0 (any legacy console theme ID migrates cleanly).
        Theme.ActiveTheme = "mono";
        if (Theme.ColorScheme is not ("dark" or "light" or "auto"))
            Theme.ColorScheme = "dark";
        if (Theme.QuickMenuDock is not ("auto" or "right" or "bottom"))
            Theme.QuickMenuDock = "auto";
        if (General.Language is not ("auto" or "en" or "ko"))
            General.Language = "auto";

        var defaults = new ControllerConfig().ButtonMappings;
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in Controller.ButtonMappings ?? [])
            merged[kv.Key] = kv.Value == "ai_translate" ? "osk_toggle" : kv.Value;
        foreach (var kv in defaults)
            merged.TryAdd(kv.Key, kv.Value);
        Controller.ButtonMappings = merged;

        var hotkeys = new Dictionary<string, string>(Recorder.Hotkeys ?? [], StringComparer.OrdinalIgnoreCase);
        hotkeys.Remove("AiTranslate");
        foreach (var kv in new RecorderConfig().Hotkeys) hotkeys.TryAdd(kv.Key, kv.Value);
        Recorder.Hotkeys = hotkeys;

        foreach (var prop in typeof(TouchGesturesConfig).GetProperties())
        {
            if (prop.PropertyType == typeof(string) && (string?)prop.GetValue(TouchGestures) == "ai_translate")
                prop.SetValue(TouchGestures, "osk_toggle");
        }

        var known = DefaultWidgets();
        var widgets = (SidebarWidgets ?? []).Where(w => w != null && known.Any(k => k.Id == w.Id)).DistinctBy(w => w.Id).ToList();
        foreach (var k in known)
        {
            var existing = widgets.FirstOrDefault(w => w.Id == k.Id);
            if (existing == null) widgets.Add(k);
            else existing.Label = k.Label;
        }
        SidebarWidgets = widgets;

        if (ConfigVersion < 3)
        {
            // Bypass charging never reached the EC in v2.x; turning it on now would silently stop charging.
            Performance.AcScenarioBypassCharge = false;
            Performance.ChargeBypassEnabled = false;
            if (TouchGestures.EdgeZoneWidthPx < 20) TouchGestures.EdgeZoneWidthPx = 24;
            Theme.BgmEnabled = false;
            Hud.Style = "off";
        }
        Performance.ManualFanPercent = Math.Clamp(Performance.ManualFanPercent, 20, 100);
        TouchGestures.EdgeZoneWidthPx = Math.Clamp(TouchGestures.EdgeZoneWidthPx, 12, 48);
        ConfigVersion = CurrentVersion;
    }
}

public sealed class ThemeConfig
{
    public string ActiveTheme { get; set; } = "mono"; // single monochrome theme
    public bool SoundEnabled { get; set; } = true;
    public string ColorScheme { get; set; } = "dark"; // dark | light | auto
    public bool BootIntroEnabled { get; set; } = true;
    public bool BgmEnabled { get; set; } = false;
    public int BgmVolume { get; set; } = 35;
    public string CustomBgmPath { get; set; } = string.Empty;
    public string BgmPreset { get; set; } = "auto";
    public bool HeroBackdropEnabled { get; set; } = true;
    public bool DynamicAccentEnabled { get; set; } = false;
    public string SidebarLayout { get; set; } = "single"; // single | compact-grid
    /// <summary>In-game quick menu panel tint, 30..100 (%). The game shows through the rest, blurred.</summary>
    public int QuickMenuOpacity { get; set; } = 82;
    public bool AmbientEnabled { get; set; } = true;
    /// <summary>App-only reduced motion switch.</summary>
    public bool ReduceMotion { get; set; } = false;
    public string QuickMenuDock { get; set; } = "auto"; // auto (right) | right | bottom
}

public sealed class PerformanceConfig
{
    public bool AutoOptimizeEnabled { get; set; } = true;
    public string ManualPreset { get; set; } = "auto"; // auto | eco | balanced | performance | turbo | custom
    public int CustomTdpWatts { get; set; } = 15;
    public string FanMode { get; set; } = "auto"; // auto (EC firmware) | quiet | balanced | cool | manual
    public int ManualFanPercent { get; set; } = 40;
    public bool ChargeBypassEnabled { get; set; } = false;
    public int BatteryTdpCapWatts { get; set; } = 20;
    public int ThermalCapCelsius { get; set; } = 85;

    public int TargetPlaytimeMinutes { get; set; } = 0; // 0 = off
    public bool AutoPowerScenarioEnabled { get; set; } = true;
    public bool AcScenarioBypassCharge { get; set; } = false;
    public int AcScenarioBrightness { get; set; } = 85;
    public int BatteryScenarioBrightness { get; set; } = 60;
    public int TargetFpsAutopilot { get; set; } = 0; // 0 = auto (learned per game), 30, 40, 60

    /// <summary>One switch for "just make it run well": learns TDP, frame cap and refresh rate per game.</summary>
    public bool AutoTuneEnabled { get; set; } = true;
    public bool AutoRefreshRate { get; set; } = true;
    public bool AutoFpsCap { get; set; } = true;
    public bool AutoResolution { get; set; } = false;
    public bool AutoCpuBoost { get; set; } = true;

    public bool ChargeLimitEnabled { get; set; } = false;
    public int ChargeLimitPercent { get; set; } = 80;

    public List<FanPoint> FanCurve { get; set; } = DefaultFanCurve();
    public int GpuClockCapMhz { get; set; } = 0; // 0 = no cap
    public string CpuBoostMode { get; set; } = "auto"; // auto | on | off

    public bool LowBatteryWarning { get; set; } = true;
    public bool OverheatWarning { get; set; } = true;

    /// <summary>Clamps, sorts by temperature and makes the curve non-decreasing (hotter never spins slower).</summary>
    public static List<FanPoint> SanitizeFanCurve(IEnumerable<FanPoint> pts)
    {
        int floor = 0;
        return pts
            .Select(p => new FanPoint { TempC = Math.Clamp(p.TempC, 30, 100), Percent = Math.Clamp(p.Percent, 0, 100) })
            .OrderBy(p => p.TempC)
            .Select(p => { floor = Math.Max(floor, p.Percent); return new FanPoint { TempC = p.TempC, Percent = floor }; })
            .ToList();
    }

    public static List<FanPoint> DefaultFanCurve() =>
    [
        new() { TempC = 45, Percent = 20 },
        new() { TempC = 60, Percent = 30 },
        new() { TempC = 70, Percent = 45 },
        new() { TempC = 78, Percent = 62 },
        new() { TempC = 85, Percent = 80 },
        new() { TempC = 92, Percent = 100 },
    ];
}

public sealed class FanPoint
{
    public int TempC { get; set; }
    public int Percent { get; set; }
}

public sealed class GameCollection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public List<string> GameIds { get; set; } = [];
}

public sealed class MacroStep
{
    public string Keys { get; set; } = string.Empty; // e.g. "Ctrl+Shift+S", "F5", "Enter"
    public int DelayMs { get; set; } = 60;
}

public sealed class MacroDef
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "새 매크로";
    public List<MacroStep> Steps { get; set; } = [];
}

public sealed class WidgetsConfig
{
    public bool WeatherEnabled { get; set; } = false;
    public string WeatherCity { get; set; } = string.Empty;
    public bool CalendarEnabled { get; set; } = false;
    public string IcalUrl { get; set; } = string.Empty;
}

public sealed class IntegrationsConfig
{
    public string SteamGridDbApiKey { get; set; } = string.Empty;
    public string UpdateRepo { get; set; } = "rrumo/ezgmhub"; // "owner/repo" whose GitHub releases carry ezgmhub zips
    public bool AchievementsEnabled { get; set; } = true;
}

public sealed class LibraryConfig
{
    public string Sort { get; set; } = "recent"; // recent | name | playtime | size
    public bool NotifyNewInstalls { get; set; } = true;
    /// <summary>Add games found on the desktop automatically when they are clearly games.</summary>
    public bool AutoAddDesktop { get; set; } = true;
    /// <summary>Desktop games the user removed; the scan leaves them alone.</summary>
    public List<string> IgnoredPaths { get; set; } = [];
}

public sealed class AutoTuneResult
{
    public string State { get; set; } = "learning"; // learning | tuned
    public int TargetFps { get; set; }
    public int TdpBattery { get; set; }
    public int TdpAc { get; set; }
    public int RefreshHz { get; set; }
    public int FpsCap { get; set; }
    public string Resolution { get; set; } = string.Empty;
    public int AvgFps { get; set; }
    public int Low1Fps { get; set; }
    public string UpdatedUtc { get; set; } = string.Empty;
}

public sealed class HudConfig
{
    public string Style { get; set; } = "off"; // pill | oneline | twoline | off
    public string Position { get; set; } = "top-left"; // top-left | top-right | bottom-left | bottom-right
    public double Opacity { get; set; } = 0.86;
}

public sealed class UpscalerConfig
{
    public bool AutoUpscaleEnabled { get; set; } = false;
    public string Filter { get; set; } = "FSR"; // FSR | Lanczos | NIS | Anime4K | Nearest
    public double Sharpness { get; set; } = 0.65;
    public string MagpiePath { get; set; } = string.Empty;
}

public sealed class ControllerConfig
{
    public bool AutoMouseMode { get; set; } = true;
    public bool ManualMouseMode { get; set; } = false;
    public double MouseSensitivity { get; set; } = 1.0;
    public double LeftDeadzone { get; set; } = 0.08;
    public double RightDeadzone { get; set; } = 0.08;
    public double TriggerThreshold { get; set; } = 0.12;
    public int VibrationStrength { get; set; } = 80;
    public bool MicroHapticsEnabled { get; set; } = true;
    public bool SwapAbxy { get; set; } = false;
    public bool AutoSyncGlyphsWithTheme { get; set; } = true;
    public string RgbMode { get; set; } = "solid"; // solid | breathe | rainbow | off
    public string RgbColorHex { get; set; } = "#4FD1FF";
    public int RgbBrightness { get; set; } = 80;
    public Dictionary<string, string> ButtonMappings { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AYA"] = "toggle_sidebar",
        ["AYA_HOLD"] = "toggle_main",
        ["LC"] = "take_screenshot",
        ["LC_HOLD"] = "toggle_record",
        ["RC"] = "osk_toggle",
        ["RC_HOLD"] = "touchpad_toggle",
        ["SMALL"] = "show_desktop",
        ["SMALL_HOLD"] = "toggle_main",
        ["EQUALS"] = "open_spotlight",
        ["EQUALS_HOLD"] = "task_manager",
        ["COMBO_MOUSE"] = "toggle_mouse_mode"
    };
    public bool VirtualKeyboardEnabled { get; set; } = false;
    public bool TouchPadOverlayEnabled { get; set; } = false;
}

public sealed class TouchGesturesConfig
{
    public bool Enabled { get; set; } = true;
    public bool GlobalEdgeZonesEnabled { get; set; } = true;
    /// <summary>Win11 grabs edge swipes for Widgets / Notification Center before any app sees them.</summary>
    public bool SuppressWindowsEdgeSwipe { get; set; } = false;
    public int EdgeZoneWidthPx { get; set; } = 24;
    public int SwipeThresholdPx { get; set; } = 54;
    public string RightEdgeAction { get; set; } = "toggle_sidebar";
    public string LeftEdgeAction { get; set; } = "back_or_spotlight";
    public string LeftEdgeInGameAction { get; set; } = "take_screenshot";
    public string TopEdgeAction { get; set; } = "open_spotlight";
    public string BottomEdgeAction { get; set; } = "osk_toggle";
    public string TwoFingerHorizontalAction { get; set; } = "switch_tab";
    public string ThreeFingerTapAction { get; set; } = "take_screenshot";
}

public sealed class RecorderConfig
{
    public string SaveDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ezgmhub");
    public int VideoFps { get; set; } = 60;
    public int BitrateMbps { get; set; } = 16;
    public string EncoderPreference { get; set; } = "auto"; // auto | amf | qsv | x264
    public string CaptureMethod { get; set; } = "gdigrab"; // gdigrab | ddagrab
    public bool RecordSystemAudio { get; set; } = true;
    public bool RecordMic { get; set; } = false;
    public bool InstantReplayEnabled { get; set; } = false;
    public int ReplayDurationSeconds { get; set; } = 30;
    public Dictionary<string, string> Hotkeys { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sidebar"] = "Ctrl+Alt+A",
        ["MainHub"] = "Ctrl+Alt+H",
        ["RecordToggle"] = "Ctrl+Alt+R",
        ["SaveReplay"] = "Ctrl+Alt+S",
        ["Screenshot"] = "Ctrl+Alt+P",
        ["Keyboard"] = "Ctrl+Alt+K",
        ["MouseModeToggle"] = "Ctrl+Alt+M"
    };
}

public sealed class SidebarWidgetItem
{
    public SidebarWidgetItem() { }
    public SidebarWidgetItem(string id, string label, bool enabled)
    {
        Id = id;
        Label = label;
        Enabled = enabled;
    }

    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class GameProfile
{
    public string AutoTier { get; set; } = "auto"; // auto | eco | balanced | performance | turbo
    public int? TdpOverride { get; set; }
    public bool? AutoUpscale { get; set; }
    public string MouseOverride { get; set; } = "auto"; // auto | gamepad | mouse
    public long PlayTimeSeconds { get; set; }
    public string? LastPlayedUtc { get; set; }
    public bool Pinned { get; set; } = false;
    public string LaunchArgs { get; set; } = string.Empty;
    public bool ForceBorderlessWindowed { get; set; } = false;
    public string? RecommendedUpscaleFilter { get; set; }
    public double? HltbMainHours { get; set; }
    public double? HltbCompleteHours { get; set; }

    public AutoTuneResult? AutoTune { get; set; }
    public int? RefreshOverride { get; set; }
    public string? ResolutionOverride { get; set; }
    public int? FpsCapOverride { get; set; }
    public string? CustomCoverUrl { get; set; }
    public string? CustomHeroUrl { get; set; }
    public string? CustomLogoUrl { get; set; }
    /// <summary>Name the user gave the game; null shows the store / folder name.</summary>
    public string? CustomTitle { get; set; }
}

public sealed class GeneralConfig
{
    public string Language { get; set; } = "auto"; // auto | en | ko
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimizedToTray { get; set; } = true;
    public bool ForceHardwareMode { get; set; } = false;
    public bool WakeupHealerEnabled { get; set; } = true;
    public int AutoHibernateIdleMinutes { get; set; } = 0; // 0 = off, 10, 20, 30, 60
    public bool HideWhilePlaying { get; set; } = true;
    public bool ReturnAfterGame { get; set; } = true;
}

public sealed class HardwareSnapshot
{
    public string DeviceManufacturer { get; set; } = string.Empty;
    public string DeviceModel { get; set; } = string.Empty;
    public string CpuName { get; set; } = string.Empty;
    public string GpuName { get; set; } = string.Empty;
    public string GpuDriverVersion { get; set; } = string.Empty;
    public bool IsAyaneoDevice { get; set; }
    public bool IsAmdApu { get; set; }
    public bool IsElevated { get; set; }
    public bool PawnIoReady { get; set; }
    public bool RyzenAdjReady { get; set; }
    public bool SimulationMode { get; set; }
    public double CpuUsagePercent { get; set; }
    public double GpuUsagePercent { get; set; }
    public double CpuTempC { get; set; }
    public double GpuTempC { get; set; }
    public int GpuClockMhz { get; set; }
    public double CurrentTdpWatts { get; set; }
    public double TargetTdpWatts { get; set; }
    public int FanPercent { get; set; }
    public bool FanAuto { get; set; } = true;
    public bool? FanWriteVerified { get; set; }
    public bool? RgbWriteOk { get; set; }
    public bool AcpiEcReady { get; set; }
    public string HardwareNote { get; set; } = string.Empty;
    public int RamUsedMb { get; set; }
    public int RamTotalMb { get; set; }
    public int BatteryPercent { get; set; }
    public bool IsPluggedIn { get; set; }
    public int BatteryMinutesRemaining { get; set; }
    public double BatteryRemainingWh { get; set; }
    public double BatteryFullWh { get; set; }
    public double DischargeRateWatts { get; set; }
    public int EstimatedMinutesLeft { get; set; }
    public string ActivePowerScenario { get; set; } = "휴대 모드";
    public string ForegroundProcess { get; set; } = string.Empty;
    public string ForegroundTitle { get; set; } = string.Empty;
    public bool ForegroundIsFullscreen { get; set; }
    public string OptimizerStatus { get; set; } = "대기 중";
    public bool MouseModeActive { get; set; }
    public int LiveFps { get; set; }
    public int FpsLow1 { get; set; }
    public string FpsSource { get; set; } = string.Empty; // etw | rtss | ""
    public double ChargeRateWatts { get; set; }
    public bool ChargeLimitHolding { get; set; }
    public int RefreshRate { get; set; }
    public string AutoTuneNote { get; set; } = string.Empty;
    public string ActiveGameId { get; set; } = string.Empty;
    public string ActiveGameTitle { get; set; } = "";
    public int ActiveGameMinutes { get; set; }
    public string TimestampUtc { get; set; } = DateTime.UtcNow.ToString("O");
}

public sealed class DisplayAudioState
{
    public int Brightness { get; set; }
    public bool BrightnessSupported { get; set; }
    public int Volume { get; set; }
    public bool Muted { get; set; }
    public string CurrentResolution { get; set; } = string.Empty;
    public int CurrentRefreshRate { get; set; }
    public List<string> AvailableResolutions { get; set; } = [];
    public List<int> AvailableRefreshRates { get; set; } = [];
    public bool WifiAvailable { get; set; }
    public bool WifiEnabled { get; set; }
    public bool BluetoothAvailable { get; set; }
    public bool BluetoothEnabled { get; set; }
}

public sealed class GameEntry
{
    public string Id { get; set; } = string.Empty;
    public string Source { get; set; } = "custom"; // steam | epic | xbox | custom
    public string? AppId { get; set; }
    /// <summary>Steam app whose artwork we show (Epic / custom games matched by title).</summary>
    public string? SteamArtId { get; set; }
    public string Title { get; set; } = string.Empty;
    /// <summary>Title before the user's rename, so clearing the rename brings it back (also after a restart).</summary>
    public string StoreTitle { get; set; } = string.Empty;
    /// <summary>The program's own icon, for a poster when no store artwork exists.</summary>
    public string IconUrl { get; set; } = string.Empty;
    public string OriginalTitle { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Genres { get; set; } = string.Empty;
    public string Developer { get; set; } = string.Empty;
    public string ReleaseDate { get; set; } = string.Empty;
    public string ExePath { get; set; } = string.Empty;
    public string LaunchUri { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string CoverUrl { get; set; } = string.Empty;
    public string HeroUrl { get; set; } = string.Empty;
    public string HeaderUrl { get; set; } = string.Empty;
    public string LogoUrl { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public long PlayTimeSeconds { get; set; }
    public string? LastPlayedUtc { get; set; }
    public string InstallDir { get; set; } = string.Empty;
    public string KoreanPatchStatus { get; set; } = "unknown"; // official | user_patch | none | unknown
    public string KoreanPatchNote { get; set; } = string.Empty;
    public double? HltbMainHours { get; set; }
    public double? HltbCompleteHours { get; set; }
    public string RecommendedFilter { get; set; } = "FSR";
    public string RecommendedFilterReason { get; set; } = string.Empty;
}

public sealed class MediaItem
{
    public string Id { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string MediaUrl { get; set; } = string.Empty;
    public string Type { get; set; } = "image"; // image | video
    public string GameFolder { get; set; } = "일반";
    public long SizeBytes { get; set; }
    public string CreatedAtIso { get; set; } = string.Empty;
}

public sealed class RecorderStatus
{
    public bool IsRecording { get; set; }
    public bool IsReplayActive { get; set; }
    public int ElapsedSeconds { get; set; }
    public string ActiveEncoder { get; set; } = string.Empty;
    public string? LastSavedFile { get; set; }
    public string? LastError { get; set; }
    public bool FfmpegAvailable { get; set; }
    public string FfmpegPath { get; set; } = string.Empty;
}

public sealed class ToolStatusItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Installed { get; set; }
    public string InstalledVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string InstallMethod { get; set; } = string.Empty; // github | winget | manual
    public string SourceUrl { get; set; } = string.Empty;
    public string StatusNote { get; set; } = string.Empty;
}

public sealed class CalibrationResult
{
    public bool Success { get; set; }
    public string Stage { get; set; } = string.Empty;
    public double LeftDeadzone { get; set; }
    public double RightDeadzone { get; set; }
    public double TriggerThreshold { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class DiagnosticItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = "pass"; // pass | warn | sim | fail
    public string Detail { get; set; } = string.Empty;
    public string? ActionId { get; set; }
    public string? ActionLabel { get; set; }
}

public sealed class WakeupHealEvent
{
    public string TimestampIso { get; set; } = DateTime.UtcNow.ToString("O");
    public string Trigger { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public List<string> ActionsTaken { get; set; } = [];
}

public sealed class PlayDayRecord
{
    public string DateKey { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Minutes { get; set; }
}

public sealed class TopPlayedGameItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string CoverUrl { get; set; } = string.Empty;
    public string Genres { get; set; } = string.Empty;
    public int Minutes { get; set; }
}

public sealed class PlayStatsSummary
{
    public int TotalMinutesAllTime { get; set; }
    public int TotalMinutes7Days { get; set; }
    public int StreakDays { get; set; }
    public string FavoriteGenre { get; set; } = "집계 중";
    public string MostPlayedTitle { get; set; } = "아직 기록 없음";
    public List<PlayDayRecord> Daily7Days { get; set; } = [];
    public List<TopPlayedGameItem> TopGames { get; set; } = [];
}

public sealed class DriveHealthInfo
{
    public string Model { get; set; } = string.Empty;
    public string DriveLetter { get; set; } = string.Empty;
    public double TotalGb { get; set; }
    public double FreeGb { get; set; }
    public int UsedPercent { get; set; }
    public int? TemperatureC { get; set; }
    public int? WearPercent { get; set; }
    public string HealthStatus { get; set; } = "정상";
    public bool SmartSupported { get; set; }
}

public sealed class StorageBatteryHealthReport
{
    public double BatteryDesignWh { get; set; }
    public double BatteryFullWh { get; set; }
    public double BatteryHealthPercent { get; set; }
    public double BatteryWearPercent { get; set; }
    public int BatteryCycleCount { get; set; }
    public string BatteryHealthStatus { get; set; } = "양호";
    public List<DriveHealthInfo> Drives { get; set; } = [];
    public bool ElevatedForSmart { get; set; }
    public string CheckedAtIso { get; set; } = DateTime.UtcNow.ToString("O");
}

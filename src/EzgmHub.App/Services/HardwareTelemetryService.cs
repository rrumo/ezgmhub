using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;
using EzgmHub.Models;
using EzgmHub.Native;
using Microsoft.Win32;

namespace EzgmHub.Services;

public sealed class HardwareTelemetryService : IDisposable
{
    private readonly ConfigService _config;
    private readonly AyaneoEcBridge _ec;
    private readonly RyzenAdjBridge _ryzen;
    private readonly object _snapLock = new();
    private readonly object _cpuTimeLock = new();
    private readonly Task _slowInitTask;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    private Win32Interop.FILETIME _prevIdle, _prevKernel, _prevUser;
    private bool _hasPrevTimes;
    private long _lastCpuReadTick = long.MinValue / 2;
    private double _lastCpuPercent;
    private PerformanceCounterCategory? _gpuCategory;
    private Dictionary<string, CounterSample> _gpuPrev = new(StringComparer.Ordinal);
    private int _cpuUsageFailCount;
    // CollectOnce runs on the poll loop and, at the same time, from the UI thread (RPCs) and the optimizer.
    private readonly object _collectLock = new();

    // 10-second cached battery Wh & thermal readings to keep CPU overhead tiny
    private long _lastSlowWmiPollTick = long.MinValue / 2;
    private bool _fullCapacityQueried;
    private int _acpiThermalEmptyCount;
    private double _cachedFullWh;
    private double _cachedRemWh;
    private double _cachedDischargeW = 0;
    private double _cachedAcpiTempC = 0;

    public HardwareSnapshot Latest { get; private set; } = new();
    public string DeviceManufacturer { get; private set; } = "Unknown";
    public string DeviceModel { get; private set; } = "Windows PC";
    public string CpuName { get; private set; } = "Unknown CPU";
    public string GpuName { get; private set; } = "Unknown GPU";
    public string GpuDriverVersion { get; private set; } = string.Empty;
    public bool IsAyaneoDevice { get; private set; }
    public bool IsAmdApu { get; private set; }
    public bool IsElevated { get; private set; }
    public bool HasBattery { get; private set; }
    public HardwareCapabilities Capabilities { get; private set; } = new(
        "Generic", "Windows PC", false, false, false, false, false, false, false, false);

    public event Action<HardwareSnapshot>? TelemetryUpdated;
    public Func<bool>? MouseModeStateProvider { get; set; }
    public Func<string>? OptimizerStatusProvider { get; set; }
    public Func<string>? PowerScenarioProvider { get; set; }
    public Func<bool>? IsUiOrHudVisibleProvider { get; set; }
    public Func<int>? LiveFpsProvider { get; set; }
    public Func<bool>? IsUiVisibleProvider { get; set; }
    public Action<HardwareSnapshot>? ExtraProvider { get; set; }
    private double _cachedChargeW;
    private int _cachedRefreshHz;

    public void BroadcastSnapshot(HardwareSnapshot snap) => TelemetryUpdated?.Invoke(snap);

    public HardwareTelemetryService(ConfigService config, AyaneoEcBridge ec, RyzenAdjBridge ryzen)
    {
        _config = config;
        _ec = ec;
        _ryzen = ryzen;
        DetectFastStaticHardware();
        _slowInitTask = Task.Run(DetectSlowWmiAndGpuAsync);
    }

    public async Task WaitForHardwareProbeAsync(int timeoutMs = 4000)
    {
        try
        {
            await Task.WhenAny(_slowInitTask, Task.Delay(timeoutMs));
        }
        catch { }
    }

    private void DetectFastStaticHardware()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            IsElevated = principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { IsElevated = false; }

        try
        {
            using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var cpuName = cpuKey?.GetValue("ProcessorNameString")?.ToString()?.Trim();
            if (!string.IsNullOrEmpty(cpuName)) CpuName = cpuName;
        }
        catch { }

        try
        {
            using var sysKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SystemInformation");
            var mfg = sysKey?.GetValue("SystemManufacturer")?.ToString()?.Trim();
            var model = sysKey?.GetValue("SystemProductName")?.ToString()?.Trim();
            if (!string.IsNullOrEmpty(mfg)) DeviceManufacturer = mfg;
            if (!string.IsNullOrEmpty(model)) DeviceModel = model;
        }
        catch { }

        IsAyaneoDevice = DeviceManufacturer.Contains("AYANEO", StringComparison.OrdinalIgnoreCase)
            || DeviceModel.Contains("AYANEO", StringComparison.OrdinalIgnoreCase);
        IsAmdApu = CpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase)
            || CpuName.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);
        try
        {
            var ps = SystemInformation.PowerStatus;
            HasBattery = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0;
        }
        catch { HasBattery = false; }

        if (HasBattery) _cachedFullWh = _cachedRemWh = 50.25;
        _ec.Initialize(IsAyaneoDevice, IsElevated, _config.Current.General.ForceHardwareMode);
        _ryzen.TryInitialize(IsAmdApu, IsElevated);
        RefreshCapabilities();
    }

    public HardwareCapabilities RefreshCapabilities()
    {
        bool ayaneoMode = IsAyaneoDevice || _config.Current.General.ForceHardwareMode;
        string vendor = IsAyaneoDevice ? "AYANEO" : IsAmdApu ? "AMD" : "Generic";
        Capabilities = new HardwareCapabilities(
            Vendor: vendor,
            ModelName: DeviceModel,
            IsAyaneoDevice: IsAyaneoDevice,
            IsAmdApu: IsAmdApu,
            SupportsTdp: IsAmdApu,
            SupportsFanControl: ayaneoMode,
            SupportsRgb: ayaneoMode,
            SupportsChargeLimit: ayaneoMode && HasBattery,
            SupportsHardwareButtons: ayaneoMode,
            HasBattery: HasBattery
        );
        return Capabilities;
    }

    private void DetectSlowWmiAndGpuAsync()
    {
        if (DeviceModel == "Windows PC" || DeviceManufacturer == "Unknown")
        {
            try
            {
                using var cs = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
                using var results = cs.Get();
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        DeviceManufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? DeviceManufacturer;
                        DeviceModel = obj["Model"]?.ToString()?.Trim() ?? DeviceModel;
                        break;
                    }
                }
            }
            catch { }
        }

        if (CpuName == "Unknown CPU")
        {
            try
            {
                using var cpu = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
                using var results = cpu.Get();
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        CpuName = obj["Name"]?.ToString()?.Trim() ?? CpuName;
                        break;
                    }
                }
            }
            catch { }
        }

        try
        {
            using var gpu = new ManagementObjectSearcher("SELECT Name, DriverVersion FROM Win32_VideoController");
            using var results = gpu.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    var name = obj["Name"]?.ToString()?.Trim();
                    if (!string.IsNullOrEmpty(name))
                    {
                        GpuName = name;
                        GpuDriverVersion = obj["DriverVersion"]?.ToString()?.Trim() ?? string.Empty;
                        if (name.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                }
            }
        }
        catch { }

        // "GPU Engine" has one instance per process and engine. v3.4 watched the first 3D instance only,
        // i.e. one random process (often not the game), and read 0 for good once that process exited.
        if (!TryOpenGpuPdh())
        {
            try
            {
                if (PerformanceCounterCategory.Exists("GPU Engine"))
                    _gpuCategory = new PerformanceCounterCategory("GPU Engine");
            }
            catch { _gpuCategory = null; }
        }

        AppLogger.Info("Telemetry",
            $"Device={DeviceManufacturer} {DeviceModel}, CPU={CpuName}, GPU={GpuName} ({GpuDriverVersion}), IsAyaneo={IsAyaneoDevice}, IsAmd={IsAmdApu}, Admin={IsElevated}");
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => PollLoopAsync(token));
    }

    public HardwareSnapshot CollectOnce()
    {
        // The slow WMI battery / thermal queries (up to ~1 s) ran inside the collect lock, so a quick-menu RPC
        // on the UI thread that wanted a fresh snapshot froze behind them. One thread polls them; the others
        // use the cached values.
        if (Environment.TickCount64 - _lastSlowWmiPollTick >= 10000 && Monitor.TryEnter(_slowPollLock))
        {
            try
            {
                if (Environment.TickCount64 - _lastSlowWmiPollTick >= 10000)
                {
                    _lastSlowWmiPollTick = Environment.TickCount64;
                    PollSlowWmiSensors(ReadBattery().Percent);
                }
            }
            finally { Monitor.Exit(_slowPollLock); }
        }
        // Serialised: the GPU sample baseline and the EC fan read are not safe to run twice in parallel.
        lock (_collectLock) return CollectOnceCore();
    }

    private readonly object _slowPollLock = new();

    private HardwareSnapshot CollectOnceCore()
    {
        var cpuPct = ReadCpuUsage();
        var gpuPct = ReadGpuUsage();
        var (ramUsed, ramTotal) = ReadMemory();
        var (batPct, plugged, minsLeft) = ReadBattery();
        var (fgProc, fgTitle, fgFs, _, _) = Win32Interop.GetForegroundAppInfo();

        double pwr = _ryzen.LastTargetTdp;
        double cTemp;
        double gTemp;
        int gClk = 0;

        if (_ryzen.IsReady)
        {
            (pwr, cTemp, gTemp, gClk) = _ryzen.ReadTelemetry();
        }
        else
        {
            cTemp = _cachedAcpiTempC;
            gTemp = cTemp > 0 ? Math.Max(30, cTemp - 2) : 0;
        }

        int fanDuty = _ec.ReadFanDuty();

        double totalSysDraw = _cachedDischargeW > 4.0 ? _cachedDischargeW : Math.Max(6.0, pwr + 5.5);
        int estMins = plugged
            ? 0
            : (minsLeft > 0 ? minsLeft : (int)Math.Round((_cachedRemWh / totalSysDraw) * 60.0));
        int liveFps = LiveFpsProvider?.Invoke() ?? 0;

        var snap = new HardwareSnapshot
        {
            DeviceManufacturer = DeviceManufacturer,
            DeviceModel = DeviceModel,
            CpuName = CpuName,
            GpuName = GpuName,
            GpuDriverVersion = GpuDriverVersion,
            IsAyaneoDevice = IsAyaneoDevice,
            IsAmdApu = IsAmdApu,
            IsElevated = IsElevated,
            PawnIoReady = _ec.PawnIoReady,
            RyzenAdjReady = _ryzen.IsReady,
            SimulationMode = _ec.SimulationMode,
            CpuUsagePercent = Math.Round(cpuPct, 1),
            GpuUsagePercent = Math.Round(gpuPct, 1),
            CpuTempC = Math.Round(cTemp, 1),
            GpuTempC = Math.Round(gTemp, 1),
            GpuClockMhz = gClk,
            CurrentTdpWatts = Math.Round(pwr, 1),
            TargetTdpWatts = Math.Round(_ryzen.LastTargetTdp, 1),
            FanPercent = Math.Max(0, fanDuty),
            FanAuto = fanDuty < 0,
            FanWriteVerified = _ec.FanWriteVerified,
            RgbWriteOk = _ec.RgbWriteOk,
            HardwareNote = _ec.StatusNote,
            AcpiEcReady = _ec.AcpiEcReady,
            RamUsedMb = ramUsed,
            RamTotalMb = ramTotal,
            BatteryPercent = batPct,
            IsPluggedIn = plugged,
            BatteryMinutesRemaining = estMins,
            BatteryRemainingWh = Math.Round(_cachedRemWh, 2),
            BatteryFullWh = Math.Round(_cachedFullWh, 2),
            DischargeRateWatts = Math.Round(_cachedDischargeW, 1),
            EstimatedMinutesLeft = estMins,
            ActivePowerScenario = PowerScenarioProvider?.Invoke() ?? (plugged ? LocalizationService.Pick("Plugged In", "충전 중") : LocalizationService.Pick("On Battery", "배터리")),
            ForegroundProcess = fgProc,
            ForegroundTitle = fgTitle,
            ForegroundIsFullscreen = fgFs,
            OptimizerStatus = OptimizerStatusProvider?.Invoke() ?? LocalizationService.Pick("Idle", "대기 중"),
            MouseModeActive = MouseModeStateProvider?.Invoke() ?? false,
            LiveFps = liveFps,
            ChargeRateWatts = Math.Round(_cachedChargeW, 1),
            RefreshRate = _cachedRefreshHz,
            TimestampUtc = DateTime.UtcNow.ToString("O")
        };

        try { ExtraProvider?.Invoke(snap); } catch { }
        lock (_snapLock) { Latest = snap; }
        return snap;
    }

    private void PollSlowWmiSensors(int batPct)
    {
        // Battery Wh capacity & discharge rate (root\WMI)
        if (HasBattery) PollBattery(batPct);

        try
        {
            var dm = new Win32Interop.DEVMODE { dmSize = (ushort)System.Runtime.InteropServices.Marshal.SizeOf<Win32Interop.DEVMODE>() };
            if (Win32Interop.EnumDisplaySettingsEx(null, -1, ref dm, 0)) _cachedRefreshHz = (int)dm.dmDisplayFrequency;
        }
        catch { }

        if (!_ryzen.IsReady && _acpiThermalEmptyCount < 2)
        {
            double temp = ReadAcpiThermalFallback();
            if (temp > 0)
            {
                _cachedAcpiTempC = temp;
                _acpiThermalEmptyCount = 0;
            }
            else
            {
                _acpiThermalEmptyCount++;
            }
        }
    }

    private void PollBattery(int batPct)
    {
        try
        {
            if (!_fullCapacityQueried)
            {
                _fullCapacityQueried = true;
                double fullMwh = 0;
                using (var fullSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity"))
                {
                    using var results = fullSearcher.Get();
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            if (obj["FullChargedCapacity"] != null)
                            {
                                fullMwh = Convert.ToDouble(obj["FullChargedCapacity"]);
                                break;
                            }
                        }
                    }
                }
                if (fullMwh > 1000)
                    _cachedFullWh = fullMwh / 1000.0;
                else if (IsAyaneoDevice)
                    _cachedFullWh = 50.25;
            }

            bool gotRem = false;
            using (var stSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT RemainingCapacity, DischargeRate, ChargeRate FROM BatteryStatus"))
            {
                using var results = stSearcher.Get();
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        if (obj["RemainingCapacity"] != null)
                        {
                            double remMwh = Convert.ToDouble(obj["RemainingCapacity"]);
                            if (remMwh > 0 && remMwh < 300000)
                            {
                                _cachedRemWh = remMwh / 1000.0;
                                gotRem = true;
                            }
                        }
                        if (obj["DischargeRate"] != null)
                        {
                            double rateMw = Convert.ToDouble(obj["DischargeRate"]);
                            _cachedDischargeW = rateMw > 0 && rateMw < 150000 ? rateMw / 1000.0 : 0;
                        }
                        try
                        {
                            double chargeMw = obj["ChargeRate"] != null ? Convert.ToDouble(obj["ChargeRate"]) : 0;
                            _cachedChargeW = chargeMw > 0 && chargeMw < 150000 ? chargeMw / 1000.0 : 0;
                        }
                        catch { _cachedChargeW = 0; }
                        break;
                    }
                }
            }
            if (!gotRem)
                _cachedRemWh = _cachedFullWh * (batPct / 100.0);
            else if (_cachedFullWh > 1.0 && _cachedRemWh > _cachedFullWh)
                _cachedRemWh = _cachedFullWh;
        }
        catch
        {
            _cachedRemWh = _cachedFullWh * (batPct / 100.0);
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var snap = CollectOnce();
                TelemetryUpdated?.Invoke(snap);
            }
            catch (Exception ex)
            {
                if (_cpuUsageFailCount++ < 3)
                    AppLogger.Warn("Telemetry", $"Poll warning: {ex.Message}");
            }

            // 1 s while a window is open, 2 s for the HUD only, 5 s when everything is hidden.
            int delayMs = (IsUiVisibleProvider?.Invoke() ?? true) ? 1000
                : (IsUiOrHudVisibleProvider?.Invoke() ?? false) ? 2000 : 5000;
            try { await Task.Delay(delayMs, ct); } catch { break; }
        }
    }

    private double ReadCpuUsage()
    {
        lock (_cpuTimeLock)
        {
            long now = Environment.TickCount64;
            if (_hasPrevTimes && now - _lastCpuReadTick < 250)
                return _lastCpuPercent;

            if (!Win32Interop.GetSystemTimes(out var idle, out var kernel, out var user))
                return _lastCpuPercent;

            if (!_hasPrevTimes)
            {
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasPrevTimes = true;
                _lastCpuReadTick = now;
                return 0;
            }

            ulong idleDiff = idle.ToUInt64() - _prevIdle.ToUInt64();
            ulong kernelDiff = kernel.ToUInt64() - _prevKernel.ToUInt64();
            ulong userDiff = user.ToUInt64() - _prevUser.ToUInt64();
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _lastCpuReadTick = now;

            ulong total = kernelDiff + userDiff;
            if (total == 0) return _lastCpuPercent;
            _lastCpuPercent = Math.Clamp((total - idleDiff) * 100.0 / total, 0, 100);
            return _lastCpuPercent;
        }
    }

    /// <summary>Busy % of the 3D engine summed over every process (what Task Manager shows), from two samples.</summary>
    private double ReadGpuUsage()
    {
        if (Volatile.Read(ref _pdhQuery) != IntPtr.Zero) return ReadGpuUsagePdh();
        var cat = _gpuCategory;
        if (cat == null) return 0;
        try
        {
            var coll = cat.ReadCategory()["Utilization Percentage"];
            if (coll == null) return 0;
            var next = new Dictionary<string, CounterSample>(StringComparer.Ordinal);
            double sum = 0;
            foreach (InstanceData inst in coll.Values)
            {
                if (!inst.InstanceName.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase)) continue;
                var sample = inst.Sample;
                next[inst.InstanceName] = sample;
                if (_gpuPrev.TryGetValue(inst.InstanceName, out var prev))
                {
                    float v = CounterSample.Calculate(prev, sample);
                    if (float.IsFinite(v) && v > 0) sum += v;
                }
            }
            _gpuPrev = next;
            return Math.Clamp(sum, 0, 100);
        }
        catch { return 0; }
    }

    // ── GPU load through PDH ──
    // ReadCategory pulls every counter of every engine instance: measured 2-7 ms and ~400 KB of garbage per
    // sample (463 instances), on every telemetry tick while a game runs. A PDH wildcard query on the one
    // counter is ~1 ms with no managed allocation; PDH keeps the per-instance previous samples itself.
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_NOCAP100 = 0x00008000;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);
    private IntPtr _pdhQuery, _pdhCounter, _pdhBuf;
    private int _pdhBufSize;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);
    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    private bool TryOpenGpuPdh()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out var q) != 0) return false;
            if (PdhAddEnglishCounterW(q, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out var c) != 0)
            {
                PdhCloseQuery(q);
                return false;
            }
            PdhCollectQueryData(q); // baseline sample
            lock (_collectLock)
            {
                // The background probe can finish after shutdown.
                if (_disposed) PdhCloseQuery(q);
                else
                {
                    _pdhCounter = c;
                    Volatile.Write(ref _pdhQuery, q);
                }
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>Called under <see cref="_collectLock"/>.</summary>
    private double ReadGpuUsagePdh()
    {
        try
        {
            if (PdhCollectQueryData(_pdhQuery) != 0) return 0;
            uint size = (uint)_pdhBufSize;
            int st = PdhGetFormattedCounterArrayW(_pdhCounter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, _pdhBuf);
            if (st == PDH_MORE_DATA)
            {
                // Keep the existing pointer valid if allocation fails.
                int capacity = checked((int)size + 8192);
                var buffer = Marshal.AllocHGlobal(capacity);
                if (_pdhBuf != IntPtr.Zero) Marshal.FreeHGlobal(_pdhBuf);
                _pdhBuf = buffer;
                _pdhBufSize = capacity;
                size = (uint)_pdhBufSize;
                st = PdhGetFormattedCounterArrayW(_pdhCounter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, _pdhBuf);
            }
            if (st != 0) return 0;
            // PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, then { DWORD CStatus; (pad) double value }.
            int itemSize = IntPtr.Size + 16;
            double sum = 0;
            for (int i = 0; i < count; i++)
            {
                int off = i * itemSize + IntPtr.Size;
                uint status = (uint)Marshal.ReadInt32(_pdhBuf, off);
                if (status > 1) continue; // PDH_CSTATUS_VALID_DATA / NEW_DATA only
                double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(_pdhBuf, off + 8));
                if (double.IsFinite(v) && v > 0) sum += v;
            }
            return Math.Clamp(sum, 0, 100);
        }
        catch { return 0; }
    }

    private static (int UsedMb, int TotalMb) ReadMemory()
    {
        var mem = new Win32Interop.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Win32Interop.MEMORYSTATUSEX>() };
        if (!Win32Interop.GlobalMemoryStatusEx(ref mem))
            return (0, 0);
        int totalMb = (int)(mem.ullTotalPhys / (1024 * 1024));
        int availMb = (int)(mem.ullAvailPhys / (1024 * 1024));
        return (Math.Max(0, totalMb - availMb), totalMb);
    }

    private static (int Percent, bool PluggedIn, int MinutesRemaining) ReadBattery()
    {
        try
        {
            var ps = SystemInformation.PowerStatus;
            int pct = ps.BatteryLifePercent <= 1.0f ? (int)Math.Round(ps.BatteryLifePercent * 100) : 100;
            bool plugged = ps.PowerLineStatus == PowerLineStatus.Online;
            int mins = ps.BatteryLifeRemaining > 0 ? ps.BatteryLifeRemaining / 60 : 0;
            return (Math.Clamp(pct, 0, 100), plugged, mins);
        }
        catch { return (100, true, 0); }
    }

    private static double ReadAcpiThermalFallback()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    if (obj["CurrentTemperature"] != null)
                    {
                        double tenthsKelvin = Convert.ToDouble(obj["CurrentTemperature"]);
                        double c = (tenthsKelvin / 10.0) - 273.15;
                        if (c is > 10 and < 120) return c;
                    }
                }
            }
        }
        catch { }
        return 0;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _gpuCategory = null;
        lock (_collectLock)
        {
            _disposed = true;
            var q = Interlocked.Exchange(ref _pdhQuery, IntPtr.Zero);
            if (q != IntPtr.Zero) try { PdhCloseQuery(q); } catch { }
            if (_pdhBuf != IntPtr.Zero) { Marshal.FreeHGlobal(_pdhBuf); _pdhBuf = IntPtr.Zero; }
        }
    }
}

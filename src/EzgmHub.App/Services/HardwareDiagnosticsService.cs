using System.Management;
using EzgmHub.Models;
using EzgmHub.Native;

namespace EzgmHub.Services;

/// <summary>
/// Feature #3: 10-Second Real Hardware Readiness & Compatibility Check Wizard.
/// </summary>
public sealed class HardwareDiagnosticsService
{
    private readonly HardwareTelemetryService _telemetry;
    private readonly AyaneoEcBridge _ec;
    private readonly RyzenAdjBridge _ryzen;
    private readonly RecorderMediaService _recorder;

    public HardwareDiagnosticsService(
        HardwareTelemetryService telemetry,
        AyaneoEcBridge ec,
        RyzenAdjBridge ryzen,
        RecorderMediaService recorder)
    {
        _telemetry = telemetry;
        _ec = ec;
        _ryzen = ryzen;
        _recorder = recorder;
    }

    public async Task<List<DiagnosticItem>> RunDiagnosticsAsync(bool allowRumble = true)
    {
        var snap = _telemetry.CollectOnce();
        // PawnIO may have been installed (or the app restarted as admin) after start-up: try TDP control again.
        if (!_ryzen.IsReady && snap.IsAmdApu && snap.IsElevated)
        {
            await Task.Run(() => _ryzen.TryInitialize(true, true));
            if (_ryzen.IsReady) _ryzen.ApplyTdp((int)Math.Round(_ryzen.LastTargetTdp));
        }
        string tdpDetail = _ryzen.IsReady
            ? LocalizationService.Pick(
                $"Active via {_ryzen.Backend} · Target {_ryzen.LastTargetTdp:0}W"
                  + (_ryzen.VerifiedStapmWatts > 0 ? $" · SMU {_ryzen.VerifiedStapmWatts:0}W" : "")
                  + (snap.CpuTempC > 0 ? $" · Tctl {snap.CpuTempC:0}°C" : "")
                  + (_ryzen.LastApplyOk == false ? " · Last SMU write rejected" : ""),
                $"{_ryzen.Backend}로 작동 중 · 목표 {_ryzen.LastTargetTdp:0}W"
                  + (_ryzen.VerifiedStapmWatts > 0 ? $" · SMU 확인 {_ryzen.VerifiedStapmWatts:0}W" : "")
                  + (snap.CpuTempC > 0 ? $" · Tctl {snap.CpuTempC:0}°C" : "")
                  + (_ryzen.LastApplyOk == false ? " · 마지막 적용은 SMU가 거절함" : ""))
            : (snap.IsAmdApu
                ? (string.IsNullOrEmpty(_ryzen.StatusNote)
                    ? LocalizationService.Pick("Requires Administrator privileges and PawnIO", "관리자 권한과 PawnIO가 있어야 작동합니다")
                    : _ryzen.StatusNote)
                : LocalizationService.Pick("Universal PC mode (TDP control is for AMD Ryzen APUs)", "범용 PC 모드 (TDP 제어는 AMD Ryzen APU 전용)"));

        var items = new List<DiagnosticItem>
        {
            new()
            {
                Id = "device",
                Name = LocalizationService.Pick("Device", "기기"),
                Status = "pass",
                Detail = snap.IsAyaneoDevice
                    ? $"{snap.DeviceModel} · {snap.CpuName}"
                    : LocalizationService.Pick(
                        $"{snap.DeviceModel} · {snap.CpuName} (Universal PC Mode)",
                        $"{snap.DeviceModel} · {snap.CpuName} (범용 PC 모드)")
            },
            new()
            {
                Id = "admin",
                Name = LocalizationService.Pick("Administrator", "관리자 권한"),
                Status = snap.IsElevated ? "pass" : (snap.IsAyaneoDevice || snap.IsAmdApu ? "warn" : "pass"),
                Detail = snap.IsElevated
                    ? LocalizationService.Pick("Running as Administrator", "관리자로 실행 중")
                    : LocalizationService.Pick("Standard user (Administrator required for TDP / EC control)", "일반 권한 (TDP · EC 제어에는 관리자 권한 필요)"),
                ActionId = snap.IsElevated ? null : "restart_admin",
                ActionLabel = snap.IsElevated ? null : LocalizationService.Pick("Restart as Admin", "관리자로 다시 시작")
            },
            new()
            {
                Id = "pawnio",
                Name = LocalizationService.Pick("PawnIO Driver", "PawnIO 드라이버"),
                Status = _ec.PawnIoReady ? "pass"
                    : (_ec.PawnIoDriverPresent || PawnIoDriver.IsInstalled()) ? "warn"
                    : (snap.IsAyaneoDevice ? "fail" : "sim"),
                Detail = _ec.PawnIoReady
                    ? LocalizationService.Pick("Active", "작동 중")
                    : (_ec.PawnIoDriverPresent || PawnIoDriver.IsInstalled())
                        ? (snap.IsElevated
                            ? LocalizationService.Pick("Installed, module load failed — check reboot", "설치되어 있지만 모듈을 불러오지 못함 — 재부팅을 확인하세요")
                            : LocalizationService.Pick("Installed (Administrator privileges required)", "설치됨 (관리자 권한으로 실행 시 활성화)"))
                        : LocalizationService.Pick("Not installed", "설치되지 않음"),
                ActionId = (_ec.PawnIoDriverPresent || PawnIoDriver.IsInstalled() || (!snap.IsAyaneoDevice && !snap.IsAmdApu)) ? null : "install_pawnio",
                ActionLabel = (_ec.PawnIoDriverPresent || PawnIoDriver.IsInstalled() || (!snap.IsAyaneoDevice && !snap.IsAmdApu)) ? null : LocalizationService.Pick("Install PawnIO", "PawnIO 설치")
            },
            new()
            {
                Id = "ryzenadj",
                Name = LocalizationService.Pick("TDP Control", "TDP 제어"),
                Status = _ryzen.IsReady ? (_ryzen.LastApplyOk == false ? "warn" : (_ryzen.LastApplyOk == true || _ryzen.VerifiedStapmWatts > 0 ? "pass" : "warn")) : (snap.IsAmdApu ? "warn" : "sim"),
                Detail = tdpDetail
            },
            new()
            {
                Id = "ec",
                Name = LocalizationService.Pick("Fan · RGB · Charge (EC)", "팬 · RGB · 충전 (EC)"),
                Status = _ec.SimulationMode ? "sim"
                    : _ec.FanWriteVerified == false ? "fail"
                    : _ec.FanWriteVerified == true ? "pass" : "warn",
                Detail = _ec.SimulationMode ? _ec.StatusNote
                    : _ec.FanWriteVerified == false ? LocalizationService.Pick("EC rejected fan write — check logs", "EC가 팬 쓰기를 받아들이지 않음 — 로그를 확인하세요")
                    : _ec.FanWriteVerified == true
                        ? LocalizationService.Pick(
                            $"Verified · Fan {(snap.FanAuto ? "EC Auto" : snap.FanPercent + "%")} · RGB {(_ec.RgbWriteOk == true ? "Applied" : _ec.RgbWriteOk == false ? "Failed" : "Standby")}",
                            $"쓰기 확인됨 · 팬 {(snap.FanAuto ? "EC 자동" : snap.FanPercent + "%")} · RGB {(_ec.RgbWriteOk == true ? "적용됨" : _ec.RgbWriteOk == false ? "실패" : "대기")}")
                        : LocalizationService.Pick(
                            $"Ready · ACPI EC {(_ec.AcpiEcReady ? "Connected" : "Unavailable")}",
                            $"준비됨 · ACPI EC {(_ec.AcpiEcReady ? "연결" : "없음 (RGB·충전 불가)")}")
            }
        };

        // 6. XInput Controller + optional short confirmation pulse
        bool padOk = XInputInterop.TryGetAnyState(out uint padSlot, out _);
        if (padOk && allowRumble)
        {
            XInputInterop.SetVibration(padSlot, 18000, 18000);
            await Task.Delay(140);
            XInputInterop.SetVibration(padSlot, 0, 0);
        }
        items.Add(new DiagnosticItem
        {
            Id = "controller",
            Name = LocalizationService.Pick("Controller", "컨트롤러"),
            Status = padOk ? "pass" : "warn",
            Detail = padOk
                ? LocalizationService.Pick($"XInput slot {padSlot} connected", $"XInput {padSlot}번 연결됨")
                : LocalizationService.Pick("No controller detected", "연결된 컨트롤러 없음")
        });

        // 7. FFmpeg
        bool ffOk = !string.IsNullOrEmpty(_recorder.FfmpegPath);
        items.Add(new DiagnosticItem
        {
            Id = "ffmpeg",
            Name = LocalizationService.Pick("Recorder (FFmpeg)", "녹화 (FFmpeg)"),
            Status = ffOk ? "pass" : "warn",
            Detail = ffOk ? _recorder.FfmpegPath! : LocalizationService.Pick("Not installed", "설치되지 않음"),
            ActionId = ffOk ? null : "install_ffmpeg",
            ActionLabel = ffOk ? null : LocalizationService.Pick("Install FFmpeg", "FFmpeg 설치")
        });

        return items;
    }

    public Task<StorageBatteryHealthReport> GetHardwareHealthReportAsync() => Task.Run(() =>
    {
        double designWh = 0;
        double fullWh = _telemetry.Latest.BatteryFullWh > 1 ? _telemetry.Latest.BatteryFullWh : 50.25;
        int cycles = 0;

        try
        {
            using var s1 = new ManagementObjectSearcher(@"root\WMI", "SELECT DesignedCapacity FROM BatteryStaticData");
            foreach (ManagementObject obj in s1.Get())
            {
                using (obj)
                {
                    if (obj["DesignedCapacity"] != null)
                    {
                        double mwh = Convert.ToDouble(obj["DesignedCapacity"]);
                        if (mwh > 1000) designWh = mwh / 1000.0;
                        break;
                    }
                }
            }
        }
        catch { }

        try
        {
            using var s2 = new ManagementObjectSearcher(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity");
            foreach (ManagementObject obj in s2.Get())
            {
                using (obj)
                {
                    if (obj["FullChargedCapacity"] != null)
                    {
                        double mwh = Convert.ToDouble(obj["FullChargedCapacity"]);
                        if (mwh > 1000) fullWh = mwh / 1000.0;
                        break;
                    }
                }
            }
        }
        catch { }

        try
        {
            using var s3 = new ManagementObjectSearcher(@"root\WMI", "SELECT CycleCount FROM BatteryCycleCount");
            foreach (ManagementObject obj in s3.Get())
            {
                using (obj)
                {
                    if (obj["CycleCount"] != null)
                    {
                        cycles = Convert.ToInt32(obj["CycleCount"]);
                        break;
                    }
                }
            }
        }
        catch { }

        if (designWh <= 0)
            designWh = _telemetry.IsAyaneoDevice ? 50.25 : fullWh;

        double healthPct = designWh > 0 ? Math.Clamp(Math.Round((fullWh / designWh) * 100.0, 1), 10.0, 100.0) : 100.0;
        double wearPct = Math.Max(0.0, Math.Round(100.0 - healthPct, 1));
        string batStatus = healthPct >= 85
            ? LocalizationService.Pick("Good", "양호")
            : healthPct >= 70
                ? LocalizationService.Pick("Fair", "주의")
                : LocalizationService.Pick("Check Needed", "점검 필요");

        // NVMe / Physical Disk S.M.A.R.T (best-effort; WMI root\Microsoft\Windows\Storage)
        var diskSmarts = new List<(string Model, int? TempC, int? WearPct, string Status)>();
        try
        {
            using var pdSearcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT ObjectId, FriendlyName, HealthStatus FROM MSFT_PhysicalDisk");
            var relMap = new Dictionary<string, (int? Temp, int? Wear)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var relSearcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT ObjectId, Temperature, Wear FROM MSFT_StorageReliabilityCounter");
                foreach (ManagementObject rObj in relSearcher.Get())
                {
                    using (rObj)
                    {
                        string oid = rObj["ObjectId"]?.ToString() ?? string.Empty;
                        int? t = rObj["Temperature"] != null ? Convert.ToInt32(rObj["Temperature"]) : null;
                        int? w = rObj["Wear"] != null ? Convert.ToInt32(rObj["Wear"]) : null;
                        if (t is <= 0 or > 130) t = null;
                        if (w is < 0 or > 100) w = null; // not reported → garbage, not a wear percentage
                        if (!string.IsNullOrEmpty(oid)) relMap[oid] = (t, w);
                    }
                }
            }
            catch { }

            foreach (ManagementObject pd in pdSearcher.Get())
            {
                using (pd)
                {
                    string oid = pd["ObjectId"]?.ToString() ?? string.Empty;
                    string model = pd["FriendlyName"]?.ToString()?.Trim() ?? "NVMe SSD";
                    // MSFT_PhysicalDisk.HealthStatus: 0 Healthy, 1 Warning, 2 Unhealthy, 5 Unknown.
                    // "Unknown" (common on NVMe without vendor support) used to show as "위험".
                    int hs = pd["HealthStatus"] != null ? Convert.ToInt32(pd["HealthStatus"]) : 5;
                    string statusText = hs switch
                    {
                        0 => LocalizationService.Pick("Healthy", "정상"),
                        1 => LocalizationService.Pick("Warning", "주의"),
                        2 => LocalizationService.Pick("Unhealthy", "위험"),
                        _ => LocalizationService.Pick("Unknown", "알 수 없음")
                    };

                    int? temp = null;
                    int? wear = null;
                    foreach (var kv in relMap)
                    {
                        if (!string.IsNullOrEmpty(oid) && kv.Key.Contains(oid, StringComparison.OrdinalIgnoreCase))
                        {
                            temp = kv.Value.Temp;
                            wear = kv.Value.Wear;
                            break;
                        }
                    }
                    if (temp == null && relMap.Count == 1)
                    {
                        var first = relMap.Values.First();
                        temp = first.Temp;
                        wear = first.Wear;
                    }
                    diskSmarts.Add((model, temp, wear, statusText));
                }
            }
        }
        catch { }

        var drives = new List<DriveHealthInfo>();
        try
        {
            using var ldSearcher = new ManagementObjectSearcher("SELECT DeviceID, Size, FreeSpace, VolumeName FROM Win32_LogicalDisk WHERE DriveType=3");
            int idx = 0;
            foreach (ManagementObject ld in ldSearcher.Get())
            {
                using (ld)
                {
                    string letter = ld["DeviceID"]?.ToString() ?? "";
                    double totalBytes = ld["Size"] != null ? Convert.ToDouble(ld["Size"]) : 0;
                    double freeBytes = ld["FreeSpace"] != null ? Convert.ToDouble(ld["FreeSpace"]) : 0;
                    if (totalBytes <= 0) continue;
                    double totalGb = Math.Round(totalBytes / (1024.0 * 1024 * 1024), 1);
                    double freeGb = Math.Round(freeBytes / (1024.0 * 1024 * 1024), 1);
                    int usedPct = (int)Math.Clamp(Math.Round(((totalBytes - freeBytes) / totalBytes) * 100.0), 0, 100);
                    var smart = diskSmarts.Count > 0 ? diskSmarts[Math.Min(idx, diskSmarts.Count - 1)] : (Model: ld["VolumeName"]?.ToString() ?? LocalizationService.Pick("Local Disk", "로컬 디스크"), TempC: (int?)null, WearPct: (int?)null, Status: LocalizationService.Pick("Healthy", "정상"));
                    drives.Add(new DriveHealthInfo
                    {
                        DriveLetter = letter,
                        Model = string.IsNullOrWhiteSpace(smart.Model) ? "NVMe SSD" : smart.Model,
                        TotalGb = totalGb,
                        FreeGb = freeGb,
                        UsedPercent = usedPct,
                        TemperatureC = smart.TempC,
                        WearPercent = smart.WearPct,
                        HealthStatus = usedPct >= 92 ? LocalizationService.Pick("Low Space", "공간 부족 주의") : smart.Status,
                        SmartSupported = smart.TempC.HasValue || smart.WearPct.HasValue
                    });
                    idx++;
                }
            }
        }
        catch { }

        return new StorageBatteryHealthReport
        {
            BatteryDesignWh = Math.Round(designWh, 2),
            BatteryFullWh = Math.Round(fullWh, 2),
            BatteryHealthPercent = healthPct,
            BatteryWearPercent = wearPct,
            BatteryCycleCount = cycles,
            BatteryHealthStatus = batStatus,
            Drives = drives,
            ElevatedForSmart = _telemetry.IsElevated,
            CheckedAtIso = DateTime.UtcNow.ToString("O")
        };
    });
}

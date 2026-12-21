using System.Diagnostics;
using System.Management;
using EzgmHub.Models;
using EzgmHub.Native;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace EzgmHub.Services;

/// <summary>
/// Feature #3: Windows UMPC Wake-up Healer.
/// Restores fan auto before sleep and automatically recovers TDP/RGB/ChargeBypass/HID Controllers/Audio on resume.
/// </summary>
public sealed class WakeupHealerService : IDisposable
{
    private readonly ConfigService _config;
    private readonly HardwareTelemetryService _telemetry;
    private readonly AyaSenseAutoOptimizer _optimizer;
    private readonly AyaneoEcBridge _ec;
    private readonly List<WakeupHealEvent> _history = [];
    private readonly object _histLock = new();
    private int _batteryBeforeSuspend = -1;

    public event Action<string>? ToastRequested;

    public WakeupHealerService(
        ConfigService config,
        HardwareTelemetryService telemetry,
        AyaSenseAutoOptimizer optimizer,
        AyaneoEcBridge ec)
    {
        _config = config;
        _telemetry = telemetry;
        _optimizer = optimizer;
        _ec = ec;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public List<WakeupHealEvent> GetHistory()
    {
        lock (_histLock) { return _history.ToList(); }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _batteryBeforeSuspend = _telemetry.Latest.BatteryPercent;
            _ec.SetFanAuto();
            AppLogger.Info("WakeupHealer", "Suspend: fan handed back to EC.");
        }
        else if (e.Mode == PowerModes.Resume)
        {
            if (_config.Current.General.WakeupHealerEnabled)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(2500);
                        await HealNowAsync("절전 복귀");
                    }
                    catch (Exception ex) { AppLogger.Warn("WakeupHealer", $"Resume heal failed: {ex.Message}"); }
                });
            }
        }
    }


    private readonly SemaphoreSlim _healGate = new(1, 1);

    public async Task<WakeupHealEvent> HealNowAsync(string trigger = "수동 즉시 복구")
    {
        // A resume heal and a manual one (or two resume events) ran in parallel and restarted the same
        // controller devices twice; one heal at a time.
        await _healGate.WaitAsync();
        try { return await HealCoreAsync(trigger); }
        finally { _healGate.Release(); }
    }

    private async Task<WakeupHealEvent> HealCoreAsync(string trigger)
    {
        var actions = new List<string>();
        try
        {
            // 1. Re-apply TDP, Fan, ChargeBypass, and Joystick RGB (SMU & EC reset on sleep)
            _optimizer.ReapplyCurrentState();
            var ctrl = _config.Current.Controller;
            _ec.SetRgb(ctrl.RgbMode, ctrl.RgbColorHex, ctrl.RgbBrightness);
            // Only claim what was really re-applied: without RyzenAdj there is no TDP control at all.
            bool tdpOk = _telemetry.Latest.RyzenAdjReady;
            actions.Add(_ec.SimulationMode
                ? (tdpOk ? "TDP 재적용 (팬·RGB는 하드웨어 제어 꺼짐)" : "TDP·팬·RGB 하드웨어 제어 꺼짐 (재적용할 항목 없음)")
                : (tdpOk ? "TDP · 팬 · 충전 · RGB 재적용" : "팬 · 충전 · RGB 재적용 (TDP 제어 불가)"));

            // 2. Check XInput & PnP HID/Controller health
            bool xinputOk = XInputInterop.TryGetAnyState(out _, out _);
            if (!xinputOk && _telemetry.IsElevated)
            {
                int restarted = await RestartErrorPnpControllersAsync();
                if (restarted > 0)
                    actions.Add($"오류 상태 컨트롤러 장치 {restarted}개 재시작");
                else
                    actions.Add("컨트롤러 장치 점검 완료");
            }
            else
            {
                actions.Add(xinputOk ? "내장 컨트롤러 정상 응답" : "컨트롤러 대기 상태 (외부/비연결)");
            }

            // 3. Check Audio endpoint health
            bool audioOk = CheckAudioEndpoint();
            // USB / Bluetooth endpoints often come back several seconds after resume. Restarting Audiosrv at once
            // cut the running game's audio session (the game stayed silent until it was restarted).
            for (int i = 0; i < 8 && !audioOk && _telemetry.IsElevated; i++)
            {
                await Task.Delay(1000);
                audioOk = CheckAudioEndpoint();
            }
            if (!audioOk && _telemetry.IsElevated)
            {
                RestartAudioService();
                actions.Add(CheckAudioEndpoint() ? "Windows 오디오 서비스 복구" : "오디오 서비스를 다시 시작했지만 장치가 아직 없습니다");
            }
            else
            {
                // Without admin rights nothing was repaired; do not report a missing device as healthy.
                actions.Add(audioOk ? "오디오 장치 정상" : "오디오 장치 없음 (복구에는 관리자 권한 필요)");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("WakeupHealer", $"Heal warning: {ex.Message}");
            actions.Add($"일부 점검 건너뜀: {ex.Message}");
        }

        var ev = new WakeupHealEvent
        {
            TimestampIso = DateTime.UtcNow.ToString("O"),
            Trigger = trigger,
            Summary = string.Join(" · ", actions),
            ActionsTaken = actions
        };

        lock (_histLock)
        {
            _history.Insert(0, ev);
            if (_history.Count > 20) _history.RemoveAt(_history.Count - 1);
        }

        AppLogger.Info("WakeupHealer", $"Healed ({trigger}): {ev.Summary}");
        ToastRequested?.Invoke("하드웨어 상태 복구 완료");
        return ev;
    }

    private static async Task<int> RestartErrorPnpControllersAsync()
    {
        int count = 0;
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT PNPDeviceID, Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    string name = obj["Name"]?.ToString() ?? "";
                    string pnpId = obj["PNPDeviceID"]?.ToString() ?? "";
                    if (string.IsNullOrEmpty(pnpId)) continue;
                    if (name.Contains("Controller", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Xbox", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("HID", StringComparison.OrdinalIgnoreCase))
                    {
                        var psi = new ProcessStartInfo("pnputil", $"/restart-device \"{pnpId}\"")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false
                        };
                        using var p = Process.Start(psi);
                        if (p == null) continue;
                        // pnputil can hang on a wedged device; do not let one block the whole heal.
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        try { await p.WaitForExitAsync(cts.Token); }
                        catch (OperationCanceledException) { try { p.Kill(); } catch { } continue; }
                        if (p.ExitCode == 0) count++; // report only devices that really restarted

                    }
                }
            }
        }
        catch { }
        return count;
    }

    private static bool CheckAudioEndpoint()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return dev != null;
        }
        catch { return false; }
    }

    private static void RestartAudioService()
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c net stop Audiosrv /y && net start Audiosrv")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch { }
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }
}

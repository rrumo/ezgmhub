using System.Collections.Concurrent;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using EzgmHub.Models;
using EzgmHub.Native;
using NAudio.CoreAudioApi;
using Windows.Devices.Radios;

namespace EzgmHub.Services;

/// <summary>
/// Controls brightness, audio volume/mute (isolated on a dedicated STA COM thread to avoid
/// CoreAudio InvalidCastException on MTA ThreadPool threads), display resolution/Hz, radios, and power actions.
/// </summary>
public sealed class DisplayAudioService : IDisposable
{
    public Action? BeforeShutdownAction { get; set; }

    private readonly BlockingCollection<Action> _audioQueue = new(boundedCapacity: 16);
    private readonly Thread _audioThread;
    private MMDeviceEnumerator? _audioEnum;
    private volatile bool _disposed;

    public DisplayAudioService()
    {
        _audioThread = new Thread(AudioWorkerLoop)
        {
            IsBackground = true,
            Name = "EzgmHub_AudioSTA"
        };
        _audioThread.SetApartmentState(ApartmentState.STA);
        _audioThread.Start();
    }

    private void AudioWorkerLoop()
    {
        try
        {
            // Create on demand inside each request so a failed COM activation cannot kill the consumer.
            foreach (var work in _audioQueue.GetConsumingEnumerable())
            {
                try { work(); } catch { }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("DisplayAudio", $"Audio STA worker init failed: {ex.Message}");
        }
        finally
        {
            try { _audioEnum?.Dispose(); } catch { }
            _audioEnum = null;
        }
    }

    private T RunAudio<T>(Func<MMDeviceEnumerator, T> fn, T fallback, int timeoutMs = 1200)
    {
        if (_disposed) return fallback;
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (!_audioQueue.TryAdd(() =>
            {
                // Discard expired work instead of applying stale volume changes after an endpoint stall.
                if (tcs.Task.IsCompleted) return;
                try
                {
                    if (_audioEnum == null)
                    {
                        try { _audioEnum = new MMDeviceEnumerator(); }
                        catch { tcs.TrySetResult(fallback); return; }
                    }
                    tcs.TrySetResult(fn(_audioEnum));
                }
                catch (COMException)
                {
                    // Audio endpoint or service restarted: recreate enumerator once and retry.
                    try
                    {
                        var stale = _audioEnum;
                        _audioEnum = null;
                        stale?.Dispose();
                        _audioEnum = new MMDeviceEnumerator();
                        if (!tcs.Task.IsCompleted) tcs.TrySetResult(fn(_audioEnum));
                    }
                    catch
                    {
                        tcs.TrySetResult(fallback);
                    }
                }
                catch
                {
                    tcs.TrySetResult(fallback);
                }
            })) return fallback;
            if (!tcs.Task.Wait(timeoutMs)) tcs.TrySetResult(fallback);
            return tcs.Task.Result;
        }
        catch
        {
            return fallback;
        }
    }

    // WMI, endpoint activation and display enumeration can all block the caller.
    public Task<DisplayAudioState> GetStateAsync() =>
        System.Windows.Application.Current?.Dispatcher.CheckAccess() == true
            ? Task.Run(ReadStateAsync) : ReadStateAsync();

    private async Task<DisplayAudioState> ReadStateAsync()
    {
        var state = new DisplayAudioState();

        var (bri, briOk) = GetBrightness();
        state.Brightness = bri;
        state.BrightnessSupported = briOk;

        var (vol, muted) = GetVolume();
        state.Volume = vol;
        state.Muted = muted;

        var (curRes, curHz, resList, hzList) = GetDisplayModes();
        state.CurrentResolution = curRes;
        state.CurrentRefreshRate = curHz;
        state.AvailableResolutions = resList;
        state.AvailableRefreshRates = hzList;

        try
        {
            var radios = await Radio.GetRadiosAsync();
            foreach (var r in radios)
            {
                if (r.Kind == RadioKind.WiFi)
                {
                    state.WifiAvailable = true;
                    state.WifiEnabled = r.State == RadioState.On;
                }
                else if (r.Kind == RadioKind.Bluetooth)
                {
                    state.BluetoothAvailable = true;
                    state.BluetoothEnabled = r.State == RadioState.On;
                }
            }
        }
        catch { }

        return state;
    }

    public (int Brightness, bool Supported) GetBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    if (obj["CurrentBrightness"] != null)
                        return (Convert.ToInt32(obj["CurrentBrightness"]), true);
                }
            }
        }
        catch { }
        return (70, false);
    }

    public bool SetBrightness(int level)
    {
        int clamped = Math.Clamp(level, 5, 100);
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    obj.InvokeMethod("WmiSetBrightness", [1, (byte)clamped]);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("DisplayAudio", $"SetBrightness failed: {ex.Message}");
        }
        return false;
    }

    public (int Volume, bool Muted) GetVolume() => RunAudio(en =>
    {
        using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        int vol = (int)Math.Round(dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
        return (Math.Clamp(vol, 0, 100), dev.AudioEndpointVolume.Mute);
    }, (50, false));

    public bool SetVolume(int percent) => RunAudio(en =>
    {
        using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        dev.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(percent, 0, 100) / 100f;
        return true;
    }, false);

    public bool SetMute(bool muted) => RunAudio(en =>
    {
        using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        dev.AudioEndpointVolume.Mute = muted;
        return true;
    }, false);

    private readonly object _modeCacheLock = new();
    private string? _modeCacheRes;
    private long _modeCacheTick = long.MinValue / 2;
    private List<string> _modeCacheResSorted = [];
    private HashSet<string> _modeCacheResSet = [];
    private List<int> _modeCacheHz = [];

    public (string CurrentRes, int CurrentHz, List<string> Resolutions, List<int> RefreshRates) GetDisplayModes(int maxResolutions = 8)
    {
        var resSet = new HashSet<string>();
        var hzSet = new HashSet<int>();
        string curRes = "1920x1080";
        int curHz = 60;
        List<string>? sorted = null;

        try
        {
            var cur = new Win32Interop.DEVMODE { dmSize = (ushort)Marshal.SizeOf<Win32Interop.DEVMODE>() };
            if (Win32Interop.EnumDisplaySettingsEx(null, Win32Interop.ENUM_CURRENT_SETTINGS, ref cur, 0))
            {
                curRes = $"{cur.dmPelsWidth}x{cur.dmPelsHeight}";
                curHz = (int)cur.dmDisplayFrequency;
            }

            lock (_modeCacheLock)
            {
                if (_modeCacheRes == curRes && (Environment.TickCount64 - _modeCacheTick) < 60_000L)
                {
                    sorted = _modeCacheResSorted;
                    resSet = _modeCacheResSet;
                    hzSet = [.. _modeCacheHz];
                }
            }

            if (sorted == null)
            {
                var dm = new Win32Interop.DEVMODE { dmSize = (ushort)Marshal.SizeOf<Win32Interop.DEVMODE>() };
                int idx = 0;
                while (Win32Interop.EnumDisplaySettingsEx(null, idx++, ref dm, 0))
                {
                    if (dm.dmBitsPerPel == 32 && dm.dmPelsWidth >= 640)
                    {
                        string r = $"{dm.dmPelsWidth}x{dm.dmPelsHeight}";
                        resSet.Add(r);
                        if (r == curRes && dm.dmDisplayFrequency >= 30)
                            hzSet.Add((int)dm.dmDisplayFrequency);
                    }
                }
                sorted = resSet
                    .OrderByDescending(r => long.Parse(r.Split('x')[0]) * long.Parse(r.Split('x')[1]))
                    .ToList();
                if (resSet.Count > 0)
                {
                    lock (_modeCacheLock)
                    {
                        _modeCacheRes = curRes;
                        _modeCacheTick = Environment.TickCount64;
                        _modeCacheResSorted = sorted;
                        _modeCacheResSet = resSet;
                        _modeCacheHz = [.. hzSet];
                    }
                }
            }
        }
        catch { }

        var resList = (sorted ?? []).Take(Math.Max(1, maxResolutions)).ToList();
        if (!resList.Contains(curRes) && resSet.Contains(curRes)) resList.Add(curRes);
        var hzList = hzSet.OrderBy(h => h).ToList();
        if (hzList.Count == 0) hzList.Add(curHz);

        return (curRes, curHz, resList, hzList);
    }

    public bool SetDisplayMode(int width, int height, int refreshRate = 0, bool persist = true)
    {
        if (width <= 0 || height <= 0 || refreshRate < 0) return false;
        try
        {
            var cur = new Win32Interop.DEVMODE { dmSize = (ushort)Marshal.SizeOf<Win32Interop.DEVMODE>() };
            if (!Win32Interop.EnumDisplaySettingsEx(null, Win32Interop.ENUM_CURRENT_SETTINGS, ref cur, 0))
                return false;

            // Match an exact driver-advertised DEVMODE (preserves orientation/fixed-output flags on portrait-native panels like AYANEO 2).
            Win32Interop.DEVMODE best = cur;
            bool matchedExact = false;
            var probe = new Win32Interop.DEVMODE { dmSize = (ushort)Marshal.SizeOf<Win32Interop.DEVMODE>() };
            int idx = 0;
            while (Win32Interop.EnumDisplaySettingsEx(null, idx++, ref probe, 0))
            {
                if (probe.dmBitsPerPel != 32 || probe.dmPelsWidth != (uint)width || probe.dmPelsHeight != (uint)height)
                    continue;
                if (refreshRate > 0 && probe.dmDisplayFrequency == (uint)refreshRate)
                {
                    best = probe;
                    matchedExact = true;
                    break;
                }
                if (!matchedExact && refreshRate == 0 && probe.dmDisplayFrequency == cur.dmDisplayFrequency)
                {
                    best = probe;
                    matchedExact = true;
                }
                else if (!matchedExact)
                {
                    best = probe;
                }
            }

            if (!matchedExact)
            {
                best.dmPelsWidth = (uint)width;
                best.dmPelsHeight = (uint)height;
                best.dmFields = 0x00080000 | 0x00100000;
                if (refreshRate > 0)
                {
                    best.dmDisplayFrequency = (uint)refreshRate;
                    best.dmFields |= 0x00400000;
                }
            }

            int res = Win32Interop.ChangeDisplaySettingsEx(null, ref best, IntPtr.Zero, persist ? (uint)Win32Interop.CDS_UPDATEREGISTRY : 0u, IntPtr.Zero);
            lock (_modeCacheLock) _modeCacheRes = null;
            if (res != Win32Interop.DISP_CHANGE_SUCCESSFUL)
                AppLogger.Warn("DisplayAudio", $"SetDisplayMode({width}x{height}@{refreshRate}) returned {res}");
            return res == Win32Interop.DISP_CHANGE_SUCCESSFUL;
        }
        catch (Exception ex)
        {
            AppLogger.Error("DisplayAudio", "SetDisplayMode failed", ex);
            return false;
        }
    }

    public async Task<bool> ToggleRadioAsync(RadioKind kind, bool enable)
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed) return false;
            var radios = await Radio.GetRadiosAsync();
            foreach (var r in radios.Where(x => x.Kind == kind))
            {
                var status = await r.SetStateAsync(enable ? RadioState.On : RadioState.Off);
                return status == RadioAccessStatus.Allowed;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("DisplayAudio", $"ToggleRadio({kind}) failed: {ex.Message}");
        }
        return false;
    }

    public int TrimBackgroundRam()
    {
        int trimmed = 0;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == Environment.ProcessId || p.ProcessName.Equals("ezgmhub", StringComparison.OrdinalIgnoreCase)) continue;
                if (Win32Interop.EmptyWorkingSet(p.Handle)) trimmed++;
            }
            catch { }
            finally { p.Dispose(); }
        }
        return trimmed;
    }

    public bool ExecutePowerAction(string action)
    {
        static bool Launch(ProcessStartInfo psi)
        {
            using var p = Process.Start(psi);
            return true;
        }

        try
        {
            switch (action)
            {
                case "sleep":
                    return Win32Interop.SetSuspendState(false, false, false);
                case "hibernate":
                    return Win32Interop.SetSuspendState(true, false, false);
                case "reboot":
                    try { BeforeShutdownAction?.Invoke(); } catch { }
                    return Launch(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
                case "shutdown":
                    try { BeforeShutdownAction?.Invoke(); } catch { }
                    return Launch(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
                case "taskmgr":
                    return Launch(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
                case "desktop":
                    return ToggleDesktopSafe();
                case "display_settings":
                    return Launch(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true });
                case "bluetooth_settings":
                    return Launch(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
                case "wifi_settings":
                    return Launch(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true });
                default:
                    AppLogger.Warn("DisplayAudio", $"Unknown power action '{action}'");
                    return false;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("DisplayAudio", $"Power action '{action}' failed: {ex.Message}");
            return false;
        }
    }

    private static bool ToggleDesktopSafe()
    {
        try
        {
            // Shell.Application IShellDispatch4.ToggleDesktop() works reliably on an STA thread
            // regardless of WH_KEYBOARD_LL hooks, elevated privileges, or held Win modifier keys.
            bool ok = false;
            var t = new Thread(() =>
            {
                object? shell = null;
                try
                {
                    var shellType = Type.GetTypeFromProgID("Shell.Application");
                    if (shellType != null)
                    {
                        shell = Activator.CreateInstance(shellType);
                        shellType.InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
                        ok = true;
                    }
                }
                catch { }
                finally
                {
                    if (shell != null)
                    {
                        try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); } catch { }
                    }
                }
            }) { IsBackground = true, Name = "EzgmHub_ToggleDesktop" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(1200);
            if (ok) return true;
        }
        catch { }

        Win32Interop.SendKeyCombo(0x5B, 0x44);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _audioQueue.CompleteAdding(); } catch { }
        try { _audioThread.Join(500); } catch { }
        try { _audioQueue.Dispose(); } catch { }
    }
}

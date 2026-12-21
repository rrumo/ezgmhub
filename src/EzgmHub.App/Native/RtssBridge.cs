using System.Runtime.InteropServices;
using EzgmHub.Services;
using Microsoft.Win32;

namespace EzgmHub.Native;

/// <summary>
/// Sets RivaTuner Statistics Server's frame limiter through RTSSHooks64.dll, the same exports
/// HandheldCompanion uses. Works only while RTSS is installed and running.
/// </summary>
public static class RtssBridge
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private delegate bool ProfileFn(string profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private delegate bool PropertyFn(string name, IntPtr value, uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void UpdateFn();

    private static IntPtr _lib;
    private static ProfileFn? _load, _save;
    private static PropertyFn? _set;
    private static UpdateFn? _update;
    private static int _lastLimit = -1;

    public static string? InstallDir()
    {
        foreach (var key in new[] { @"SOFTWARE\WOW6432Node\Unwinder\RTSS", @"SOFTWARE\Unwinder\RTSS" })
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            if (k?.GetValue("InstallDir") is string dir && Directory.Exists(dir)) return dir;
        }
        var guess = @"C:\Program Files (x86)\RivaTuner Statistics Server";
        return Directory.Exists(guess) ? guess : null;
    }

    public static bool IsInstalled
    {
        get
        {
            try { return InstallDir() != null; }
            catch { return false; }
        }
    }

    public static bool IsRunning
    {
        get
        {
            var procs = System.Diagnostics.Process.GetProcessesByName("RTSS");
            foreach (var p in procs) p.Dispose(); // each Process holds a handle until disposed
            return procs.Length > 0;
        }
    }

    private static readonly object _sync = new();

    private static bool EnsureLoaded()
    {
        if (_lib != IntPtr.Zero) return _load != null && _save != null && _set != null && _update != null;
        var dir = InstallDir();
        if (dir == null) return false;
        var path = Path.Combine(dir, "RTSSHooks64.dll");
        if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out _lib)) return false;
        T? Get<T>(string n) where T : Delegate =>
            NativeLibrary.TryGetExport(_lib, n, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;
        _load = Get<ProfileFn>("LoadProfile");
        _save = Get<ProfileFn>("SaveProfile");
        _set = Get<PropertyFn>("SetProfileProperty");
        _update = Get<UpdateFn>("UpdateProfiles");
        return _load != null && _save != null && _set != null && _update != null;
    }

    /// <summary>Sets the global frame limit (0 = unlimited). Returns false when RTSS is unavailable.</summary>
    public static bool SetFrameLimit(int fps)
    {
        fps = Math.Clamp(fps, 0, 500);
        // Checked before the cache: "already at 40" while RTSS is closed made callers believe a cap was active.
        if (!IsRunning)
        {
            _lastLimit = -1; // RTSS restarted later re-reads its profile; do not trust what we sent before
            return false;
        }
        lock (_sync) // called from the optimizer tick and from the quick menu at the same time
        {
            if (fps == _lastLimit) return true;
            if (!EnsureLoaded()) return false;
            try
            {
                IntPtr buf = Marshal.AllocHGlobal(4);
                try
                {
                    Marshal.WriteInt32(buf, fps);
                    _load!("");
                    _set!("FramerateLimit", buf, 4);
                    _save!("");
                    _update!();
                }
                finally { Marshal.FreeHGlobal(buf); }
                _lastLimit = fps;
                AppLogger.Info("RTSS", $"Frame limit set to {fps}");
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("RTSS", $"SetFrameLimit failed: {ex.Message}");
                return false;
            }
        }
    }
}

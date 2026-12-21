using System.Runtime.InteropServices;
using System.Text;
using EzgmHub.Services;
using Microsoft.Win32.SafeHandles;

namespace EzgmHub.Native;

/// <summary>
/// Minimal PawnIO client. One instance = one handle = one loaded module (PawnIO allows a single module per handle).
/// Modules used:
///  - LpcIO.bin      : Super I/O slots (0x2E/0x2F, 0x4E/0x4F). Port access is only allowed after ioctl_select_slot.
///  - LpcACPIEC.bin  : ACPI embedded controller ports 0x62/0x66 (ioctl_pio_read / ioctl_pio_write).
/// Function names and IOCTL layout match LibreHardwareMonitorLib 0.9.6 (which ships the same signed modules).
/// </summary>
public sealed class PawnIoDriver : IDisposable
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 1;
    private const uint FILE_SHARE_WRITE = 2;
    private const uint OPEN_EXISTING = 3;
    private const int FN_NAME_LENGTH = 32;

    // CTL_CODE(41394, 0x821/0x841, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private const uint IOCTL_PIO_LOAD_BINARY = 0xA1B22084;
    private const uint IOCTL_PIO_EXECUTE_FN = 0xA1B22104;

    private SafeFileHandle? _handle;
    private bool _loaded;

    public string ModuleName { get; }
    public bool IsDriverPresent { get; private set; }
    public bool IsReady => _handle is { IsInvalid: false, IsClosed: false } && _loaded;
    public int LastError { get; private set; }

    public PawnIoDriver(string moduleFileName)
    {
        ModuleName = moduleFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        byte[] lpInBuffer, int nInBufferSize,
        byte[]? lpOutBuffer, int nOutBufferSize,
        out int lpBytesReturned, IntPtr lpOverlapped);

    public static bool IsInstalled()
    {
        try
        {
            using var h = Open();
            return !h.IsInvalid;
        }
        catch { return false; }
    }

    private static SafeFileHandle Open()
    {
        // LHM opens the GLOBALROOT path; the \\.\PawnIO symlink exists on older setups.
        var h = CreateFileW(@"\\?\GLOBALROOT\Device\PawnIO", GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        h.Dispose();
        return CreateFileW(@"\\.\PawnIO", GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
    }

    public bool TryInitialize(string baseDir)
    {
        try
        {
            _handle = Open();
            if (_handle.IsInvalid)
            {
                LastError = Marshal.GetLastWin32Error();
                IsDriverPresent = false;
                return false;
            }

            IsDriverPresent = true;
            var binPath = Path.Combine(baseDir, "native", "PawnIo", ModuleName);
            if (!File.Exists(binPath))
            {
                AppLogger.Warn("PawnIO", $"Missing module {binPath}");
                return false;
            }

            var binBytes = File.ReadAllBytes(binPath);
            if (DeviceIoControl(_handle, IOCTL_PIO_LOAD_BINARY, binBytes, binBytes.Length, null, 0, out _, IntPtr.Zero))
            {
                _loaded = true;
                AppLogger.Info("PawnIO", $"{ModuleName} loaded.");
                return true;
            }

            LastError = Marshal.GetLastWin32Error();
            AppLogger.Warn("PawnIO", $"Failed to load {ModuleName} (err={LastError})");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("PawnIO", $"{ModuleName} init error: {ex.Message}");
            return false;
        }
    }

    /// <summary>Executes a module function. Returns false (and sets LastError) if the module rejected the call.</summary>
    public bool Execute(string fnName, ReadOnlySpan<long> args, Span<long> results)
    {
        if (!IsReady || _handle == null) return false;

        var inBuf = new byte[FN_NAME_LENGTH + args.Length * sizeof(long)];
        var nameBytes = Encoding.ASCII.GetBytes(fnName);
        Array.Copy(nameBytes, inBuf, Math.Min(nameBytes.Length, FN_NAME_LENGTH - 1));
        for (int i = 0; i < args.Length; i++)
            BitConverter.TryWriteBytes(inBuf.AsSpan(FN_NAME_LENGTH + i * sizeof(long), sizeof(long)), args[i]);

        byte[]? outBuf = results.Length > 0 ? new byte[results.Length * sizeof(long)] : null;
        if (!DeviceIoControl(_handle, IOCTL_PIO_EXECUTE_FN, inBuf, inBuf.Length, outBuf, outBuf?.Length ?? 0, out int ret, IntPtr.Zero))
        {
            LastError = Marshal.GetLastWin32Error();
            return false;
        }

        if (outBuf != null)
        {
            int count = Math.Min(results.Length, ret / sizeof(long));
            for (int i = 0; i < count; i++)
                results[i] = BitConverter.ToInt64(outBuf, i * sizeof(long));
        }
        return true;
    }

    public bool Execute(string fnName, params long[] args) => Execute(fnName, args, Span<long>.Empty);

    public void Dispose()
    {
        _loaded = false;
        _handle?.Dispose();
        _handle = null;
    }
}

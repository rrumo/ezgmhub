using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using EzgmHub.Services;

namespace EzgmHub.Native;

/// <summary>
/// TDP control for Ryzen APUs (AYANEO 2 = Ryzen 7 6800U, Rembrandt).
///
/// Primary path: the PawnIO driver with the signed RyzenSMU.bin module (the same driver the EC code already uses).
/// We talk to the MP1 SMU mailbox through the module's range-checked ioctl_read/write_smu_register, exactly as
/// ryzenadj's smu_service_req does through WinRing0. Fallback: native\libryzenadj.dll — but that build imports
/// WinRing0x64.dll, which is not shipped and is blocked by Windows 11's vulnerable-driver list, so on most machines
/// it never loaded and "TDP 제어" stayed on a warning even with PawnIO installed and admin rights.
///
/// Intentionally omits GPU clock locking on the PawnIO path (message ids differ per firmware) and never sends
/// set_gfx_clk (AYASpace's S3/reboot lock bug).
/// </summary>
public sealed class RyzenAdjBridge : IDisposable
{
    private readonly object _lock = new();

    // ── PawnIO backend ────────────────────────────────────────────────
    private PawnIoDriver? _smu;
    // MP1 mailbox, Renoir-family layout (Renoir / Lucienne / Cezanne / Rembrandt / Mendocino / Phoenix / Hawk Point).
    private const long Mp1Msg = 0x3B10528, Mp1Rsp = 0x3B10578, Mp1Args = 0x3B10998;
    private const uint MsgStapm = 0x14, MsgFast = 0x15, MsgSlow = 0x16, MsgTctl = 0x19;
    private const uint PsmuStapm = 0x31;
    private bool _pmTableReady;
    private long _pmTableVer;

    // ── libryzenadj backend (legacy) ──────────────────────────────────
    private IntPtr _dllHandle = IntPtr.Zero;
    private IntPtr _ryHandle = IntPtr.Zero;
    private delegate IntPtr InitDelegate();
    private delegate void CleanupDelegate(IntPtr ry);
    private delegate int RefreshDelegate(IntPtr ry);
    private delegate int SetUintDelegate(IntPtr ry, uint value);
    private delegate float GetFloatDelegate(IntPtr ry);
    private InitDelegate? _init;
    private CleanupDelegate? _cleanup;
    private RefreshDelegate? _refresh;
    private SetUintDelegate? _setStapmLimit, _setFastLimit, _setSlowLimit, _setTctlTemp, _setMaxGfxClk;
    private GetFloatDelegate? _getStapmValue, _getSocketPower, _getTctlValue, _getGfxClk, _getGfxTemp;

    public bool IsReady { get; private set; }
    /// <summary>"PawnIO" | "ryzenadj" | "" — shown by the readiness check.</summary>
    public string Backend { get; private set; } = "";
    /// <summary>Why TDP control is not available (Korean, user-facing).</summary>
    public string StatusNote { get; private set; } = "";
    /// <summary>Last limit the SMU accepted, read back from the PM table when possible (0 = not read).</summary>
    public double VerifiedStapmWatts { get; private set; }
    public double LastTargetTdp { get; private set; } = 15;
    public int LastGpuCapMhz { get; private set; }
    public bool? LastApplyOk { get; private set; }

    public bool TryInitialize(bool isAmdApu, bool isElevated)
    {
        lock (_lock)
        {
            if (IsReady) return true;
            if (!isAmdApu) { StatusNote = "AMD APU가 아님"; return false; }
            if (!isElevated) { StatusNote = "관리자 권한이 필요합니다"; return false; }

            if (!IsSupportedApu(out string apu))
                AppLogger.Warn("RyzenAdj", $"CPU {apu} is not in the PawnIO SMU table; trying libryzenadj only");
            else if (TryInitPawnIo(apu))
                return true;

            if (TryInitLibRyzenAdj()) return true;
            if (string.IsNullOrEmpty(StatusNote))
                StatusNote = PawnIoDriver.IsInstalled()
                    ? "PawnIO는 있지만 SMU 모듈을 불러오지 못했습니다 — 재부팅 후 다시 확인하세요"
                    : "PawnIO 드라이버를 설치하면 TDP를 바꿀 수 있습니다";
            return false;
        }
    }

    /// <summary>Family/model from CPUID: only APUs whose MP1 mailbox is at the Renoir-family address.</summary>
    private static bool IsSupportedApu(out string desc)
    {
        desc = "?";
        try
        {
            if (!X86Base.IsSupported) return false;
            var (eax, _, _, _) = X86Base.CpuId(1, 0);
            int baseFam = (eax >> 8) & 0xF;
            int fam = baseFam == 0xF ? baseFam + ((eax >> 20) & 0xFF) : baseFam;
            int model = ((eax >> 4) & 0xF) | (baseFam == 0xF ? ((eax >> 12) & 0xF0) : 0);
            desc = $"family 0x{fam:X2} model 0x{model:X2}";
            return (fam, model) switch
            {
                (0x17, 0x60 or 0x68) => true,                          // Renoir, Lucienne
                (0x17, 0xA0) => true,                                  // Mendocino
                (0x19, 0x44 or 0x50) => true,                          // Rembrandt (6800U), Cezanne
                (0x19, 0x74 or 0x75 or 0x78 or 0x7C) => true,          // Phoenix, Phoenix2, Hawk Point
                _ => false
            };
        }
        catch { return false; }
    }

    private bool TryInitPawnIo(string apu)
    {
        try
        {
            var drv = new PawnIoDriver("RyzenSMU.bin");
            if (!drv.TryInitialize(AppContext.BaseDirectory))
            {
                StatusNote = drv.IsDriverPresent
                    ? $"PawnIO SMU 모듈을 불러오지 못했습니다 (오류 {drv.LastError})"
                    : "PawnIO 드라이버를 설치하면 TDP를 바꿀 수 있습니다";
                drv.Dispose();
                return false;
            }
            _smu = drv;
            // Prove the mailbox answers before claiming readiness: read the response register (non-zero = idle).
            if (!ReadReg(Mp1Rsp, out uint rsp) || rsp == 0)
            {
                AppLogger.Warn("RyzenAdj", $"PawnIO SMU mailbox not idle (rsp={rsp}, err={_smu.LastError})");
                StatusNote = "SMU가 응답하지 않습니다 — 재부팅 후 다시 확인하세요";
                _smu.Dispose(); _smu = null;
                return false;
            }
            Span<long> v = stackalloc long[2];
            _pmTableReady = _smu.Execute("ioctl_resolve_pm_table", ReadOnlySpan<long>.Empty, v) && v[1] != 0;
            _pmTableVer = _pmTableReady ? v[0] : 0;
            Backend = "PawnIO";
            StatusNote = "";
            IsReady = true;
            AppLogger.Info("RyzenAdj", $"TDP via PawnIO RyzenSMU ({apu}, pm table {(_pmTableReady ? $"v0x{v[0]:X}" : "unavailable")})");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RyzenAdj", $"PawnIO SMU init failed: {ex.Message}");
            _smu?.Dispose(); _smu = null;
            return false;
        }
    }

    private bool ReadReg(long addr, out uint value)
    {
        value = 0;
        if (_smu == null) return false;
        Span<long> o = stackalloc long[1];
        if (!_smu.Execute("ioctl_read_smu_register", [addr], o)) return false;
        value = (uint)o[0];
        return true;
    }

    private bool WriteReg(long addr, uint value) => _smu != null && _smu.Execute("ioctl_write_smu_register", [addr, value], Span<long>.Empty);

    /// <summary>ryzenadj's smu_service_req on the MP1 mailbox. Returns the SMU status (1 = OK, 0 = timeout/failure).</summary>
    private uint SendMp1(uint msg, uint arg)
    {
        uint rsp = 0;
        for (int i = 0; i < 8000 && ReadReg(Mp1Rsp, out rsp) && rsp == 0; i++) { }
        if (rsp == 0) return 0;
        if (!WriteReg(Mp1Rsp, 0)) return 0;
        for (int i = 0; i < 6; i++) if (!WriteReg(Mp1Args + 4 * i, i == 0 ? arg : 0u)) return 0;
        if (!WriteReg(Mp1Msg, msg)) return 0;
        rsp = 0;
        for (int i = 0; i < 8000 && ReadReg(Mp1Rsp, out rsp) && rsp == 0; i++) { }
        return rsp;
    }

    private bool SendPsmu(uint msg, uint arg)
    {
        if (_smu == null) return false;
        Span<long> o = stackalloc long[6];
        return _smu.Execute("ioctl_send_smu_command", [msg, arg, 0, 0, 0, 0, 0], o);
    }

    private bool TryInitLibRyzenAdj()
    {
        try
        {
            var dllPath = Path.Combine(AppContext.BaseDirectory, "native", "libryzenadj.dll");
            if (!File.Exists(dllPath) || !NativeLibrary.TryLoad(dllPath, out _dllHandle))
            {
                AppLogger.Info("RyzenAdj", "libryzenadj.dll not usable (needs WinRing0, which Windows 11 blocks)");
                return false;
            }
            _init = GetFn<InitDelegate>("init_ryzenadj");
            _cleanup = GetFn<CleanupDelegate>("cleanup_ryzenadj");
            _refresh = GetFn<RefreshDelegate>("refresh_table");
            _setStapmLimit = GetFn<SetUintDelegate>("set_stapm_limit");
            _setFastLimit = GetFn<SetUintDelegate>("set_fast_limit");
            _setSlowLimit = GetFn<SetUintDelegate>("set_slow_limit");
            _setTctlTemp = GetFn<SetUintDelegate>("set_tctl_temp");
            _setMaxGfxClk = GetFn<SetUintDelegate>("set_max_gfxclk_freq");
            _getStapmValue = GetFn<GetFloatDelegate>("get_stapm_value");
            _getSocketPower = GetFn<GetFloatDelegate>("get_socket_power");
            _getTctlValue = GetFn<GetFloatDelegate>("get_tctl_temp_value");
            _getGfxClk = GetFn<GetFloatDelegate>("get_gfx_clk");
            _getGfxTemp = GetFn<GetFloatDelegate>("get_gfx_temp");
            if (_init == null || _refresh == null) return false;
            _ryHandle = _init();
            if (_ryHandle == IntPtr.Zero)
            {
                AppLogger.Warn("RyzenAdj", "init_ryzenadj returned null");
                return false;
            }
            Backend = "ryzenadj";
            StatusNote = "";
            IsReady = true;
            AppLogger.Info("RyzenAdj", "libryzenadj.dll initialized");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RyzenAdj", $"libryzenadj init exception: {ex.Message}");
            return false;
        }
    }

    public bool ApplyTdp(int watts, int thermalCapC = 85)
    {
        int clamped = Math.Clamp(watts, 5, 33);
        LastTargetTdp = clamped;
        if (!IsReady) return false;

        lock (_lock)
        {
            if (!IsReady) return false;
            uint stapmMw = (uint)(clamped * 1000);
            uint slowMw = (uint)(Math.Min(35, clamped + 2) * 1000);
            uint fastMw = (uint)(Math.Min(38, clamped + 5) * 1000);
            uint tctl = (uint)Math.Clamp(thermalCapC, 65, 95);
            try
            {
                bool ok;
                if (_smu != null)
                {
                    uint r1 = SendMp1(MsgStapm, stapmMw);
                    if (r1 != 1) { AppLogger.Info("RyzenAdj", $"MP1 STAPM rc=0x{r1:X}, retry with PSMU"); r1 = SendPsmu(PsmuStapm, stapmMw) ? 1u : r1; }
                    uint r2 = SendMp1(MsgFast, fastMw);
                    uint r3 = SendMp1(MsgSlow, slowMw);
                    SendMp1(MsgTctl, tctl);
                    ok = r1 == 1 && r2 == 1 && r3 == 1;
                    if (!ok) AppLogger.Warn("RyzenAdj", $"ApplyTdp({clamped} W) via PawnIO: stapm=0x{r1:X} fast=0x{r2:X} slow=0x{r3:X}");
                }
                else
                {
                    int rc = 0;
                    if (_setStapmLimit != null) rc |= _setStapmLimit(_ryHandle, stapmMw);
                    if (_setSlowLimit != null) rc |= _setSlowLimit(_ryHandle, slowMw);
                    if (_setFastLimit != null) rc |= _setFastLimit(_ryHandle, fastMw);
                    _setTctlTemp?.Invoke(_ryHandle, tctl);
                    ok = rc == 0;
                    if (!ok) AppLogger.Warn("RyzenAdj", $"ApplyTdp({clamped} W) rejected by SMU (rc={rc})");
                }
                LastApplyOk = ok;
                return ok;
            }
            catch (Exception ex)
            {
                AppLogger.Error("RyzenAdj", "ApplyTdp failed", ex);
                LastApplyOk = false;
                return false;
            }
        }
    }

    /// <summary>Caps the iGPU clock (0 = restore the 6800U's 2200 MHz default). libryzenadj only.</summary>
    public bool SetGpuClockCap(int mhz)
    {
        int target = mhz <= 0 ? 2200 : Math.Clamp(mhz, 400, 2200);
        if (target == LastGpuCapMhz) return true;
        if (!IsReady || _ryHandle == IntPtr.Zero || _setMaxGfxClk == null) return false;
        lock (_lock)
        {
            if (!IsReady || _ryHandle == IntPtr.Zero) return false;
            try
            {
                bool ok = _setMaxGfxClk(_ryHandle, (uint)target) == 0;
                if (ok) LastGpuCapMhz = target;
                return ok;
            }
            catch { return false; }
        }
    }

    public bool SupportsGpuClockCap => _ryHandle != IntPtr.Zero && _setMaxGfxClk != null;

    public (double PowerWatts, double CpuTempC, double GpuTempC, int GpuClockMhz) ReadTelemetry()
    {
        if (!IsReady) return (LastTargetTdp, 0, 0, 0);
        lock (_lock)
        {
            if (!IsReady) return (LastTargetTdp, 0, 0, 0);
            try
            {
                if (_smu != null) return ReadPmTable();

                if (_refresh == null || _refresh(_ryHandle) != 0) return (LastTargetTdp, 0, 0, 0);
                // get_core_temp(ry, core) needs a core index; Tctl is the value the EC and AYASpace use.
                float pwr = Finite(_getSocketPower?.Invoke(_ryHandle)) ?? Finite(_getStapmValue?.Invoke(_ryHandle)) ?? (float)LastTargetTdp;
                float cTemp = Finite(_getTctlValue?.Invoke(_ryHandle)) ?? 0;
                float gTemp = Finite(_getGfxTemp?.Invoke(_ryHandle)) ?? cTemp;
                float gClk = Finite(_getGfxClk?.Invoke(_ryHandle)) ?? 0;
                if (cTemp is < 1 or > 125) cTemp = 0;
                return (Math.Round(Math.Max(0, pwr), 1), Math.Round(Math.Max(0, cTemp), 1), Math.Round(Math.Max(0, gTemp), 1), (int)Math.Max(0, gClk));
            }
            catch
            {
                return (LastTargetTdp, 0, 0, 0);
            }
        }
    }

    /// <summary>
    /// Renoir-family PM tables start with the same float header:
    /// [0] STAPM limit, [1] STAPM value, [2] fast limit, [3] fast value, … [16] Tctl limit, [17] Tctl value.
    /// Values outside sane ranges are discarded rather than shown.
    /// </summary>
    private (double, double, double, int) ReadPmTable()
    {
        if (!_pmTableReady || _smu == null) return (LastTargetTdp, 0, 0, 0);
        if (!_smu.Execute("ioctl_update_pm_table", ReadOnlySpan<long>.Empty, Span<long>.Empty)) return (LastTargetTdp, 0, 0, 0);
        bool isRembrandt = _pmTableVer is 0x450004 or 0x450005;
        var q = new long[isRembrandt ? 54 : 12];
        if (!_smu.Execute("ioctl_read_pm_table", ReadOnlySpan<long>.Empty, q)) return (LastTargetTdp, 0, 0, 0);
        float F(int idx)
        {
            long word = q[idx / 2];
            int bits = (int)(idx % 2 == 0 ? word & 0xFFFFFFFF : (word >> 32) & 0xFFFFFFFF);
            return BitConverter.Int32BitsToSingle(bits);
        }
        float stapmLimit = F(0), stapmVal = F(1), fastVal = F(3), tctl = F(17);
        if (float.IsFinite(stapmLimit) && stapmLimit is > 3 and < 60) VerifiedStapmWatts = Math.Round(stapmLimit, 1);
        double pwr = float.IsFinite(fastVal) && fastVal is > 0.3f and < 80 ? fastVal
                   : float.IsFinite(stapmVal) && stapmVal is > 0.3f and < 80 ? stapmVal : LastTargetTdp;
        double t = float.IsFinite(tctl) && tctl is > 15 and < 115 ? tctl : 0;
        double gTemp = t > 0 ? Math.Round(Math.Max(30, t - 2), 1) : 0;
        int gClk = 0;
        if (isRembrandt)
        {
            // Verified on AYANEO 2 (Ryzen 7 6800U, PM table v0x450005): [21] = GFX temp, [96] = GFX clock MHz.
            float gt = F(21);
            if (float.IsFinite(gt) && gt is > 15 and < 115) gTemp = Math.Round(gt, 1);
            float gc = F(96);
            if (float.IsFinite(gc) && gc is >= 100 and <= 3200) gClk = (int)Math.Round(gc);
        }
        return (Math.Round(pwr, 1), Math.Round(t, 1), gTemp, gClk);
    }

    public float[] DumpPmTableFloats(int floatCount = 160)
    {
        if (!IsReady || !_pmTableReady || _smu == null) return Array.Empty<float>();
        lock (_lock)
        {
            if (!IsReady || !_pmTableReady || _smu == null) return Array.Empty<float>();
            try
            {
                if (!_smu.Execute("ioctl_update_pm_table", ReadOnlySpan<long>.Empty, Span<long>.Empty))
                    return Array.Empty<float>();
                int qwords = (Math.Clamp(floatCount, 2, 512) + 1) / 2;
                var q = new long[qwords];
                if (!_smu.Execute("ioctl_read_pm_table", ReadOnlySpan<long>.Empty, q))
                    return Array.Empty<float>();
                var arr = new float[qwords * 2];
                for (int i = 0; i < arr.Length; i++)
                {
                    long word = q[i / 2];
                    int bits = (int)(i % 2 == 0 ? word & 0xFFFFFFFF : (word >> 32) & 0xFFFFFFFF);
                    float f = BitConverter.Int32BitsToSingle(bits);
                    arr[i] = float.IsFinite(f) ? f : float.NaN;
                }
                return arr;
            }
            catch { return Array.Empty<float>(); }
        }
    }

    private static float? Finite(float? v) => v is { } f && float.IsFinite(f) ? f : null;

    private T? GetFn<T>(string name) where T : Delegate
    {
        if (_dllHandle != IntPtr.Zero && NativeLibrary.TryGetExport(_dllHandle, name, out var ptr))
            return Marshal.GetDelegateForFunctionPointer<T>(ptr);
        return null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            IsReady = false;
            try { _smu?.Dispose(); } catch { }
            _smu = null;
            try { if (_ryHandle != IntPtr.Zero) _cleanup?.Invoke(_ryHandle); } catch { }
            _ryHandle = IntPtr.Zero;
            if (_dllHandle != IntPtr.Zero)
            {
                NativeLibrary.Free(_dllHandle);
                _dllHandle = IntPtr.Zero;
            }
        }
    }
}

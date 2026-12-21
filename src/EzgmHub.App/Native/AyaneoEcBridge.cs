using System.Runtime.InteropServices;
using EzgmHub.Services;

namespace EzgmHub.Native;

/// <summary>
/// AYANEO 2 / GEEK embedded-controller bridge, ported from HandheldCompanion (AYANEODeviceCEc + IDevice).
///
/// Two separate paths exist on this EC:
///  1. ITE "I2EC" indirect access through the Super I/O config port pair 0x4E/0x4F
///     (enter IT87 config, then index 0x2E/0x2F → 0x11 hi, 0x10 lo, 0x12 data).
///     Used for fan control: 0x44A (0 = EC auto, 1 = software), 0x44B (duty 0..100).
///  2. Standard ACPI EC ports 0x62 (data) / 0x66 (command/status).
///     Used for the stick RGB rings (0x6D group, 0xB1 cmd, 0xB2 arg, 0xBF control) and charge bypass (0x1E).
///
/// v2.1 wrote RGB to made-up indirect addresses and never selected the PawnIO LpcIO slot, so the module
/// rejected every port write. That is why RGB and fan control did nothing.
/// </summary>
public sealed class AyaneoEcBridge : IDisposable
{
    private const ushort SIO_INDEX = 0x4E;
    private const ushort SIO_DATA = 0x4F;
    private const int LPC_SLOT_4E = 1; // LpcIO module: slot 0 = 0x2E, slot 1 = 0x4E

    private const ushort EC_DATA = 0x62;
    private const ushort EC_CMD = 0x66;
    private const byte EC_CMD_READ = 0x80;
    private const byte EC_CMD_WRITE = 0x81;
    private const byte EC_STATUS_OBF = 0x01;
    private const byte EC_STATUS_IBF = 0x02;

    private const ushort REG_FAN_MODE = 0x44A;
    private const ushort REG_FAN_DUTY = 0x44B;
    private const ushort REG_FAN_SPEED_READ = 0x1809;
    private const byte ACPI_CHARGE = 0x1E;
    private const byte ACPI_LED_GROUP = 0x6D;
    private const byte ACPI_LED_CMD = 0xB1;
    private const byte ACPI_LED_ARG = 0xB2;
    private const byte ACPI_LED_CTRL = 0xBF;

    private const byte LED_STICK_LEFT = 1;
    private const byte LED_STICK_RIGHT = 2;
    private const byte LED_STICK_BOTH = 3;
    private const byte LED_AYA = 4;

    private readonly object _ioLock = new();
    private readonly PawnIoDriver _lpc = new("LpcIO.bin");
    private readonly PawnIoDriver _acpi = new("LpcACPIEC.bin");
    private Mutex? _isaMutex;
    private Mutex? _ecMutex;
    private CancellationTokenSource? _rgbCts;
    private bool _rgbHeld;

    public bool HardwareWriteAllowed { get; private set; }
    public bool SimulationMode => !HardwareWriteAllowed;
    public bool PawnIoDriverPresent => _lpc.IsDriverPresent || _acpi.IsDriverPresent;
    public bool PawnIoReady => _lpc.IsReady;
    public bool AcpiEcReady => _acpi.IsReady;

    /// <summary>null = never tested, true = fan register read back what we wrote, false = EC ignored the write.</summary>
    public bool? FanWriteVerified { get; private set; }
    public bool? RgbWriteOk { get; private set; }
    public string StatusNote { get; private set; } = "Not initialized";

    public string LastFanMode { get; private set; } = "auto";
    public int LastFanPercent { get; private set; }
    public bool LastChargeBypass { get; private set; }
    public string LastRgbMode { get; private set; } = "solid";
    public string LastRgbHex { get; private set; } = "#FFFFFF";
    public int LastRgbBrightness { get; private set; } = 80;

    public void Initialize(bool isAyaneoDevice, bool isElevated, bool forceHardwareMode)
    {
        var baseDir = AppContext.BaseDirectory;
        if (isElevated)
        {
            _lpc.TryInitialize(baseDir);
            _acpi.TryInitialize(baseDir);
            _isaMutex = TryOpenMutex(@"Global\Access_ISABUS.HTP.Method");
            _ecMutex = TryOpenMutex(@"Global\Access_EC");
        }

        bool ioReady = _lpc.IsReady;
        HardwareWriteAllowed = (isAyaneoDevice || forceHardwareMode) && isElevated && ioReady;

        StatusNote = !isAyaneoDevice && !forceHardwareMode
            ? LocalizationService.Pick("EC control disabled (non-AYANEO device)", "AYANEO 기기가 아니므로 EC 제어 비활성")
            : !isElevated
                ? LocalizationService.Pick("Run as Administrator to enable Fan & RGB control", "관리자 권한으로 실행해야 팬·RGB 제어 가능")
                : !PawnIoDriverPresent
                    ? LocalizationService.Pick("PawnIO driver not installed", "PawnIO 드라이버가 설치되어 있지 않음")
                    : !ioReady
                        ? LocalizationService.Pick($"PawnIO module load failed (err {_lpc.LastError})", $"PawnIO 모듈 로드 실패 (오류 {_lpc.LastError})")
                        : LocalizationService.Pick("Hardware control ready", "하드웨어 제어 준비됨");

        AppLogger.Info("EcBridge",
            $"Init: isAyaneo={isAyaneoDevice}, elevated={isElevated}, lpc={_lpc.IsReady}, acpiEc={_acpi.IsReady}, hwWrite={HardwareWriteAllowed}");

        if (HardwareWriteAllowed)
        {
            if (TryReadIndirect(REG_FAN_MODE, out byte mode))
            {
                LastFanMode = mode == 0 ? "auto" : "manual";
                if (mode != 0 && TryReadIndirect(REG_FAN_DUTY, out byte duty)) LastFanPercent = duty;
                AppLogger.Info("EcBridge", $"Fan register probe: mode=0x{mode:X2}");
            }
            else
            {
                StatusNote = LocalizationService.Pick("EC did not respond (port read failed)", "EC 응답 없음 (포트 읽기 실패)");
            }
        }
    }

    private static Mutex? TryOpenMutex(string name)
    {
        try { return new Mutex(false, name); }
        catch (Exception ex)
        {
            AppLogger.Warn("EcBridge", $"Mutex {name} unavailable: {ex.Message}");
            return null;
        }
    }

    /// <summary>Read-only register snapshot + optional non-destructive fan write check for hardware diagnostics.</summary>
    public object ProbeDiagnostics(bool testFanWrite = false)
    {
        if (!HardwareWriteAllowed) return new { hardwareWriteAllowed = false };
        bool gotMode = TryReadIndirect(REG_FAN_MODE, out byte mode);
        bool gotDuty = TryReadIndirect(REG_FAN_DUTY, out byte duty);
        bool gotSpeed = TryReadIndirect(REG_FAN_SPEED_READ, out byte speed1809);
        bool gotCharge = AcpiEcRead(ACPI_CHARGE, out byte chargeReg);

        bool? writeRoundTrip = null;
        if (testFanWrite && gotMode)
        {
            byte origMode = mode;
            byte origDuty = duty;
            bool wOk = SetFanManual(35);
            writeRoundTrip = wOk && FanWriteVerified == true;
            if (origMode == 0) SetFanAuto();
            else SetFanManual(origDuty);
        }

        return new
        {
            hardwareWriteAllowed = true,
            fanModeReg = gotMode ? $"0x{mode:X2}" : "err",
            fanDutyReg = gotDuty ? (int?)duty : null,
            fanSpeed1809 = gotSpeed ? (int?)speed1809 : null,
            acpiChargeReg = gotCharge ? $"0x{chargeReg:X2}" : "err",
            fanWriteRoundTrip = writeRoundTrip,
            fanWriteVerified = FanWriteVerified
        };
    }

    // ───────────────────────────── Fan ─────────────────────────────

    /// <summary>False when the port writes failed, so the caller retries instead of caching the state.</summary>
    public bool SetFanAuto()
    {
        LastFanMode = "auto";
        if (!HardwareWriteAllowed) return true;
        bool ok = WriteIndirect(REG_FAN_MODE, 0x00);
        FanWriteVerified = ok && TryReadIndirect(REG_FAN_MODE, out byte back) && back == 0x00;
        return ok;
    }

    /// <summary>Software fan duty, 0..100 (the AYANEO 2 EC takes percent directly, FanValueMax = 100).</summary>
    public bool SetFanManual(int percent)
    {
        int pct = Math.Clamp(percent, 0, 100);
        LastFanMode = "manual";
        LastFanPercent = pct;
        if (!HardwareWriteAllowed) return true;
        bool ok = WriteIndirect(REG_FAN_MODE, 0x01) & WriteIndirect(REG_FAN_DUTY, (byte)pct);
        FanWriteVerified = ok
            && TryReadIndirect(REG_FAN_MODE, out byte m) && m == 0x01
            && TryReadIndirect(REG_FAN_DUTY, out byte d) && d == pct;
        if (FanWriteVerified == false)
            AppLogger.Warn("EcBridge", $"Fan write did not read back (wanted {pct}%).");
        return ok;
    }

    /// <summary>Returns the duty the EC currently holds when in software mode, or -1 when the EC curve is in charge.</summary>
    public int ReadFanDuty()
    {
        if (!HardwareWriteAllowed) return LastFanMode == "manual" ? LastFanPercent : -1;
        if (TryReadIndirect(REG_FAN_MODE, out byte mode))
        {
            if (mode == 0) { LastFanMode = "auto"; return -1; }
            if (TryReadIndirect(REG_FAN_DUTY, out byte duty))
            {
                LastFanMode = "manual";
                LastFanPercent = duty;
                return duty;
            }
        }
        return LastFanMode == "manual" ? LastFanPercent : -1;
    }

    // ─────────────────────────── Charging ───────────────────────────

    /// <summary>False when the EC write failed (busy EC, another tool holding the EC mutex), so callers can retry.</summary>
    public bool SetChargeBypass(bool enable)
    {
        LastChargeBypass = enable;
        if (!HardwareWriteAllowed) return true;
        return AcpiEcWrite(ACPI_CHARGE, enable ? (byte)0x55 : (byte)0xAA);
    }

    // ───────────────────────────── RGB ─────────────────────────────

    public void SetRgb(string mode, string hexColor, int brightness)
    {
        mode ??= "solid";
        hexColor ??= "#FFFFFF";
        LastRgbMode = mode;
        LastRgbHex = hexColor;
        LastRgbBrightness = Math.Clamp(brightness, 0, 100);

        CancellationToken ct;
        long seq;
        lock (_rgbSync)
        {
            _rgbCts?.Cancel();
            _rgbCts?.Dispose();
            _rgbCts = new CancellationTokenSource();
            ct = _rgbCts.Token;
            // Every change gets a number; queued writes that are no longer the latest are skipped. Dragging the
            // brightness slider queued many Task.Runs that could finish out of order and leave an old colour.
            seq = ++_rgbSeq;
        }

        if (!HardwareWriteAllowed) return;
        var (r, g, b) = ParseHexColor(hexColor);
        int bright = LastRgbBrightness;

        if (mode == "off" || bright == 0)
        {
            Task.Run(() => RgbApply(on: false, 0, 0, 0, 0, confirm: true, seq));
            return;
        }

        if (mode is "breathe" or "rainbow")
        {
            _ = Task.Run(async () =>
            {
                RgbApply(on: true, r, g, b, bright, confirm: true, seq);
                double phase = 0;
                while (!ct.IsCancellationRequested)
                {
                    if (mode == "breathe")
                    {
                        int level = (int)Math.Round(bright * (0.15 + 0.85 * (Math.Sin(phase) + 1) / 2));
                        RgbColors(r, g, b, level, confirm: false, ct);
                        phase += 0.35;
                    }
                    else
                    {
                        var (rr, rg, rb) = HsvToRgb(phase % 360.0, 1.0, 1.0);
                        RgbColors(rr, rg, rb, bright, confirm: false, ct);
                        phase += 9;
                    }
                    try { await Task.Delay(120, ct); } catch { break; }
                }
            }, ct);
            return;
        }

        Task.Run(() => RgbApply(on: true, r, g, b, bright, confirm: true, seq));
    }

    private readonly object _rgbSync = new();
    private long _rgbSeq;
    private volatile bool _disposed;

    private void RgbApply(bool on, byte r, byte g, byte b, int brightness, bool confirm, long seq)
    {
        try
        {
            lock (_ioLock)
            {
                if (_disposed || seq != Interlocked.Read(ref _rgbSeq)) return; // superseded by a newer SetRgb
                if (!_rgbHeld)
                {
                    AcpiEcWrite(ACPI_LED_CTRL, 0xFE); // take LED control from the EC (AYASpace / HC "hold")
                    _rgbHeld = true;
                }
                byte globalCmd = on ? (byte)0x80 : (byte)0xC0;
                bool ok = RgbI2cWrite(LED_STICK_BOTH, 0x02, globalCmd, confirm);
                RgbI2cWrite(LED_AYA, 0x02, globalCmd, confirm);
                if (on) ok &= RgbColorsLocked(r, g, b, brightness, confirm);
                RgbWriteOk = ok;
            }
        }
        catch (Exception ex)
        {
            RgbWriteOk = false;
            AppLogger.Warn("EcBridge", $"RGB apply failed: {ex.Message}");
        }
    }

    private void RgbColors(byte r, byte g, byte b, int brightness, bool confirm, CancellationToken ct)
    {
        // One frame is 27 EC transactions with a 5 ms sleep each (~150 ms). Holding the I/O lock for the whole
        // frame starved fan / charge writes and the telemetry fan read, so the lock is taken per zone.
        for (int zone = 1; zone <= 5; zone++)
        {
            lock (_ioLock)
            {
                // Checked inside the lock: an animation frame queued behind a new solid colour must not overwrite it.
                if (_disposed || ct.IsCancellationRequested) return;
                if (zone <= 4)
                {
                    RgbSetZone(LED_STICK_LEFT, zone, r, g, b, brightness, confirm);
                    RgbSetZone(LED_STICK_RIGHT, zone, r, g, b, brightness, confirm);
                }
                else RgbSetZone(LED_AYA, 4, b, r, g, brightness, confirm); // B, R, G order, as in RgbColorsLocked
            }
        }
    }

    private bool RgbColorsLocked(byte r, byte g, byte b, int brightness, bool confirm)
    {
        bool ok = true;
        for (int zone = 1; zone <= 4; zone++)
        {
            ok &= RgbSetZone(LED_STICK_LEFT, zone, r, g, b, brightness, confirm);
            ok &= RgbSetZone(LED_STICK_RIGHT, zone, r, g, b, brightness, confirm);
        }
        // AYA logo LED takes B, R, G order (HC CEcRgb_SetColorAya). Harmless on units without it.
        RgbSetZone(LED_AYA, 4, b, r, g, brightness, confirm);
        return ok;
    }

    private bool RgbSetZone(byte group, int zone, byte r, byte g, byte b, int brightness, bool confirm)
    {
        byte zb = (byte)(zone * 3);
        return RgbI2cWrite(group, zb, Scale(r, brightness), confirm)
             & RgbI2cWrite(group, (byte)(zb + 1), Scale(g, brightness), confirm)
             & RgbI2cWrite(group, (byte)(zb + 2), Scale(b, brightness), confirm);
    }

    private static byte Scale(byte c, int brightness) => (byte)(c / 255f * 192f / 100f * brightness);

    private bool RgbI2cWrite(byte group, byte command, byte argument, bool confirm)
    {
        bool ok = RgbRawWrite(group, command, argument);
        if (confirm) RgbRawWrite(LED_STICK_BOTH, 0x00, 0x00);
        return ok;
    }

    private bool RgbRawWrite(byte group, byte command, byte argument)
    {
        bool ok = AcpiEcWrite(ACPI_LED_GROUP, group)
               && AcpiEcWrite(ACPI_LED_CMD, command)
               && AcpiEcWrite(ACPI_LED_ARG, argument)
               && AcpiEcWrite(ACPI_LED_CTRL, 0x10);
        Thread.Sleep(5); // AYASpace timing
        AcpiEcWrite(ACPI_LED_CTRL, 0xFE);
        return ok;
    }

    // ─────────────────────── ITE indirect (fan) ───────────────────────

    private bool WriteIndirect(ushort address, byte value)
    {
        lock (_ioLock)
        {
            if (!Acquire(_isaMutex)) return false;
            try
            {
                bool ok = SioEnter();
                ok &= SioWrite(0x2E, 0x11) && SioWrite(0x2F, (byte)(address >> 8));
                ok &= SioWrite(0x2E, 0x10) && SioWrite(0x2F, (byte)(address & 0xFF));
                ok &= SioWrite(0x2E, 0x12) && SioWrite(0x2F, value);
                return ok;
            }
            finally { Release(_isaMutex); }
        }
    }

    private bool TryReadIndirect(ushort address, out byte value)
    {
        value = 0;
        lock (_ioLock)
        {
            if (!Acquire(_isaMutex)) return false;
            try
            {
                if (!SioEnter()) return false;
                if (!(SioWrite(0x2E, 0x11) && SioWrite(0x2F, (byte)(address >> 8)))) return false;
                if (!(SioWrite(0x2E, 0x10) && SioWrite(0x2F, (byte)(address & 0xFF)))) return false;
                if (!SioWrite(0x2E, 0x12)) return false;
                return SioPortIn(SIO_INDEX, 0x2F, out value);
            }
            finally { Release(_isaMutex); }
        }
    }

    /// <summary>IT87 config entry for the secondary (0x4E) Super I/O. LHM leaves it entered (IT87Exit is a no-op for 0x4E).</summary>
    private bool SioEnter() =>
        PortOut(SIO_INDEX, 0x87) && PortOut(SIO_INDEX, 0x01) && PortOut(SIO_INDEX, 0x55) && PortOut(SIO_INDEX, 0xAA);

    private bool SioWrite(byte index, byte value) => PortOut(SIO_INDEX, index) && PortOut(SIO_DATA, value);

    private bool SioPortIn(ushort indexPort, byte index, out byte value)
    {
        value = 0;
        return PortOut(indexPort, index) && PortIn(SIO_DATA, out value);
    }

    // ─────────────────────── ACPI EC (RGB, charge) ───────────────────────

    private bool AcpiEcWrite(byte register, byte value)
    {
        lock (_ioLock)
        {
            if (!Acquire(_ecMutex)) return false;
            try
            {
                return EcWaitInputEmpty() && PortOut(EC_CMD, EC_CMD_WRITE)
                    && EcWaitInputEmpty() && PortOut(EC_DATA, register)
                    && EcWaitInputEmpty() && PortOut(EC_DATA, value)
                    && EcWaitInputEmpty();
            }
            finally { Release(_ecMutex); }
        }
    }

    public bool AcpiEcRead(byte register, out byte value)
    {
        value = 0;
        if (!HardwareWriteAllowed) return false;
        lock (_ioLock)
        {
            if (!Acquire(_ecMutex)) return false;
            try
            {
                if (!(EcWaitInputEmpty() && PortOut(EC_CMD, EC_CMD_READ))) return false;
                if (!(EcWaitInputEmpty() && PortOut(EC_DATA, register))) return false;
                if (!EcWaitOutputFull()) return false;
                return PortIn(EC_DATA, out value);
            }
            finally { Release(_ecMutex); }
        }
    }

    private bool EcWaitInputEmpty()
    {
        // Bound kernel IOCTL polls to <= 10 fast checks before yielding so we never saturate CPU or starve _ioLock.
        for (int i = 0; i < 10; i++)
        {
            if (PortIn(EC_CMD, out byte st) && (st & EC_STATUS_IBF) == 0) return true;
            Thread.SpinWait(64);
        }
        for (int i = 0; i < 40; i++)
        {
            if (PortIn(EC_CMD, out byte st) && (st & EC_STATUS_IBF) == 0) return true;
            Thread.Sleep(1);
        }
        return false;
    }

    private bool EcWaitOutputFull()
    {
        for (int i = 0; i < 10; i++)
        {
            if (PortIn(EC_CMD, out byte st) && (st & EC_STATUS_OBF) != 0) return true;
            Thread.SpinWait(64);
        }
        for (int i = 0; i < 40; i++)
        {
            if (PortIn(EC_CMD, out byte st) && (st & EC_STATUS_OBF) != 0) return true;
            Thread.Sleep(1);
        }
        return false;
    }

    // ─────────────────────────── Port I/O ───────────────────────────

    private bool PortOut(ushort port, byte val)
    {
        if (port is EC_DATA or EC_CMD)
            return _acpi.IsReady && _acpi.Execute("ioctl_pio_write", port, val);
        return _lpc.IsReady && _lpc.Execute("ioctl_select_slot", LPC_SLOT_4E) && _lpc.Execute("ioctl_pio_outb", port, val);
    }

    private bool PortIn(ushort port, out byte val)
    {
        val = 0;
        Span<long> result = stackalloc long[1];
        if (port is EC_DATA or EC_CMD)
        {
            if (!_acpi.IsReady || !_acpi.Execute("ioctl_pio_read", [port], result)) return false;
            val = (byte)(result[0] & 0xFF);
            return true;
        }
        if (!_lpc.IsReady || !_lpc.Execute("ioctl_select_slot", LPC_SLOT_4E) || !_lpc.Execute("ioctl_pio_inb", [port], result))
            return false;
        val = (byte)(result[0] & 0xFF);
        return true;
    }

    private static bool Acquire(Mutex? m)
    {
        if (m == null) return true;
        try { return m.WaitOne(250); }
        catch (AbandonedMutexException) { return true; }
    }

    private static void Release(Mutex? m)
    {
        try { m?.ReleaseMutex(); } catch { }
    }

    private static (byte R, byte G, byte B) ParseHexColor(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 6 &&
            byte.TryParse(hex[..2], System.Globalization.NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(hex[2..4], System.Globalization.NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(hex[4..6], System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return (r, g, b);
        }
        return (255, 255, 255);
    }

    private static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return ((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    public void Dispose()
    {
        try
        {
            lock (_rgbSync)
            {
                _rgbCts?.Cancel();
                _rgbCts?.Dispose();
                _rgbCts = null;
            }
            if (HardwareWriteAllowed)
            {
                SetFanAuto();
                if (_rgbHeld) lock (_ioLock) AcpiEcWrite(ACPI_LED_CTRL, 0x00); // hand LEDs back to the EC
            }
        }
        catch { }

        // Tear the drivers down under the I/O lock: an RGB animation frame or the telemetry fan read could
        // otherwise still be inside DeviceIoControl / Out32 on a handle or DLL that is being freed.
        lock (_ioLock)
        {
            _disposed = true;
            HardwareWriteAllowed = false;
            _lpc.Dispose();
            _acpi.Dispose();
            _isaMutex?.Dispose();
            _ecMutex?.Dispose();
            _isaMutex = _ecMutex = null;
        }
    }
}

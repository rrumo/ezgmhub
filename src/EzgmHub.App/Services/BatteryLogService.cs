using System.Text.Json;

namespace EzgmHub.Services;

/// <summary>Keeps two days of one-minute battery samples so the UI can draw a drain graph.</summary>
public sealed class BatteryLogService : IDisposable
{
    public sealed record Sample(long T, int Pct, double W, bool Ac, string Game);

    private readonly HardwareTelemetryService _telemetry;
    private readonly string _path;
    private readonly object _lock = new();
    private List<Sample> _samples = [];
    private System.Threading.Timer? _timer;
    private int _sinceSave;

    public BatteryLogService(ConfigService config, HardwareTelemetryService telemetry)
    {
        _telemetry = telemetry;
        _path = Path.Combine(config.DataDirectory, "battery_log.json");
        try
        {
            if (File.Exists(_path))
                _samples = JsonSerializer.Deserialize<List<Sample>>(File.ReadAllText(_path)) ?? [];
        }
        catch { _samples = []; }
    }

    public Func<string>? CurrentGameProvider { get; set; }

    public void Start()
    {
        if (_telemetry.HasBattery)
            _timer ??= new System.Threading.Timer(_ => Record(), null, 15_000, 60_000);
    }

    private void Record()
    {
        try
        {
            var s = _telemetry.Latest;
            if (s.RamTotalMb == 0) return;
            double w = s.IsPluggedIn ? -s.ChargeRateWatts : s.DischargeRateWatts;
            var sample = new Sample(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), s.BatteryPercent, Math.Round(w, 1), s.IsPluggedIn, CurrentGameProvider?.Invoke() ?? "");
            lock (_lock)
            {
                _samples.Add(sample);
                long cutoff = DateTimeOffset.UtcNow.AddHours(-48).ToUnixTimeSeconds();
                if (_samples.Count > 0 && _samples[0].T < cutoff) _samples.RemoveAll(x => x.T < cutoff);
                if (++_sinceSave >= 10) Save();
            }
        }
        catch { }
    }

    private void Save()
    {
        try
        {
            ConfigService.WriteAtomic(_path, JsonSerializer.Serialize(_samples));
            _sinceSave = 0;
        }
        catch { }
    }

    public List<Sample> GetHistory(int hours)
    {
        long cutoff = DateTimeOffset.UtcNow.AddHours(-Math.Clamp(hours, 1, 48)).ToUnixTimeSeconds();
        lock (_lock) return _samples.Where(x => x.T >= cutoff).ToList();
    }

    public void Dispose()
    {
        _timer?.Dispose();
        lock (_lock) { if (_sinceSave > 0) Save(); }
    }
}

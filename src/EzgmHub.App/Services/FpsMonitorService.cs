using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace EzgmHub.Services;

/// <summary>
/// Measures the frame rate of any process without injecting into it, by counting present calls from the
/// DXGI / D3D9 ETW providers (the same event source PresentMon uses). Needs admin; without it, or if the
/// session cannot start, <see cref="IsRunning"/> stays false and callers fall back to RTSS.
/// </summary>
public sealed class FpsMonitorService : IDisposable
{
    private const string SessionName = "EzgmHub-FrameCounter";
    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const int DxgiPresentStart = 42;
    private const int DxgiPresentMpoStart = 55;
    private const int D3D9PresentStart = 1;

    private sealed class Track
    {
        public readonly long[] Stamps = new long[512]; // Stopwatch ticks of recent presents
        public int Head;
        public int Count;
        public long Last;
    }

    private readonly ConcurrentDictionary<int, Track> _tracks = new();
    private TraceEventSession? _session;
    private Thread? _thread;

    public bool IsRunning { get; private set; }
    public string Status { get; private set; } = "꺼짐";

    public void Start(bool elevated)
    {
        if (IsRunning) return;
        if (!elevated)
        {
            Status = "관리자 권한이 필요합니다";
            return;
        }
        try
        {
            // A crashed previous run can leave the session alive; take it over.
            if (TraceEventSession.GetActiveSessionNames().Contains(SessionName))
            {
                using var stale = new TraceEventSession(SessionName);
                stale.Stop(true);
            }
            _session = new TraceEventSession(SessionName) { StopOnDispose = true, BufferSizeMB = 8 };
            _session.EnableProvider(DxgiProvider, TraceEventLevel.Informational);
            _session.EnableProvider(D3D9Provider, TraceEventLevel.Informational);
            _session.Source.AllEvents += OnEvent;
            _thread = new Thread(() =>
            {
                try { _session.Source.Process(); }
                catch (Exception ex) { AppLogger.Warn("Fps", $"ETW processing stopped: {ex.Message}"); }
                IsRunning = false;
                // Status kept saying "작동 중" after the session died (another tool took it over, buffer loss).
                if (!_disposing) Status = "중지됨";
            })
            { IsBackground = true, Name = "EzgmHub_FPS", Priority = ThreadPriority.BelowNormal };
            // Set before the thread starts: a session that died at once set false first and was then
            // overwritten with true here, so the optimizer kept reporting a dead ETW source as running.
            IsRunning = true;
            Status = "작동 중";
            _thread.Start();
            AppLogger.Info("Fps", "ETW frame counter started.");
        }
        catch (Exception ex)
        {
            IsRunning = false;
            Status = "시작하지 못함";
            AppLogger.Warn("Fps", $"ETW session failed: {ex.Message}");
            _session?.Dispose();
            _session = null;
        }
    }

    private void OnEvent(TraceEvent e)
    {
        int id = (int)e.ID;
        bool present =
            (e.ProviderGuid == DxgiProvider && (id == DxgiPresentStart || id == DxgiPresentMpoStart)) ||
            (e.ProviderGuid == D3D9Provider && id == D3D9PresentStart);
        if (!present || e.ProcessID <= 0) return;

        var t = _tracks.GetOrAdd(e.ProcessID, _ => new Track());
        long now = Stopwatch.GetTimestamp();
        lock (t)
        {
            t.Stamps[t.Head] = now;
            t.Head = (t.Head + 1) % t.Stamps.Length;
            if (t.Count < t.Stamps.Length) t.Count++;
            t.Last = now;
        }
    }

    /// <summary>Average FPS and 1% low over the last <paramref name="windowSec"/> seconds; zeros when idle.</summary>
    public (int Fps, int Low1) Read(int pid, double windowSec = 2.0)
    {
        if (!_tracks.TryGetValue(pid, out var t)) return (0, 0);
        long now = Stopwatch.GetTimestamp();
        long freq = Stopwatch.Frequency;
        long from = now - (long)(windowSec * freq);
        Span<double> deltas = stackalloc double[t.Stamps.Length];
        int frames = 0;
        long first = 0, prev = 0;
        lock (t)
        {
            if (now - t.Last > freq) return (0, 0); // nothing presented for a second: paused or minimized
            for (int i = 0; i < t.Count; i++)
            {
                long s = t.Stamps[(t.Head - t.Count + i + t.Stamps.Length) % t.Stamps.Length];
                if (s < from) continue;
                if (frames == 0) first = s;
                else deltas[frames - 1] = (s - prev) * 1000.0 / freq;
                prev = s;
                frames++;
            }
        }
        if (frames < 3) return (0, 0);
        double span = (prev - first) / (double)freq;
        int fps = (int)Math.Round((frames - 1) / Math.Max(0.001, span));
        deltas = deltas[..(frames - 1)];
        deltas.Sort();
        double worst = deltas[Math.Clamp((int)(deltas.Length * 0.99), 0, deltas.Length - 1)];
        int low = worst > 0 ? (int)Math.Round(1000.0 / worst) : fps;
        return (Math.Clamp(fps, 0, 1000), Math.Clamp(low, 0, 1000));
    }

    /// <summary>Drops processes that stopped presenting so the dictionary stays small.</summary>
    public void Prune()
    {
        long cutoff = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 30;
        foreach (var kv in _tracks)
            if (kv.Value.Last < cutoff) _tracks.TryRemove(kv.Key, out _);
    }

    private volatile bool _disposing;

    public void Dispose()
    {
        _disposing = true;
        try { _session?.Dispose(); } catch { }
        _session = null;
        IsRunning = false;
        Status = "꺼짐";
    }
}

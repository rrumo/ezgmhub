using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using EzgmHub.Native;

namespace EzgmHub.Services;

public sealed class UpscalerService : IDisposable
{
    private readonly ConfigService _config;
    private readonly HardwareTelemetryService _telemetry;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private CancellationTokenSource? _cts;
    private string _lastScaledProcess = string.Empty;

    public string MagpieInstallDir => Path.Combine(AppContext.BaseDirectory, "tools", "Magpie");
    public Func<string, bool?>? PerGameAutoUpscaleProvider { get; set; }
    public event Action<string>? ToastRequested;

    public UpscalerService(ConfigService config, HardwareTelemetryService telemetry)
    {
        _config = config;
        _telemetry = telemetry;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ezgmhub/1.0");
    }

    public string? FindMagpieExe()
    {
        var custom = _config.Current.Upscaler.MagpiePath;
        if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom)) return custom;

        var bundled = Path.Combine(MagpieInstallDir, "Magpie.exe");
        if (File.Exists(bundled)) return bundled;

        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Magpie", "Magpie.exe");
        return File.Exists(common) ? common : null;
    }

    public bool IsMagpieInstalled => FindMagpieExe() != null;

    public void StartWatcher()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => WatchLoopAsync(_cts.Token));
    }

    private async Task WatchLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (proc, _, isFs, w, h) = Win32Interop.GetForegroundAppInfo();
                bool effectiveAuto = PerGameAutoUpscaleProvider?.Invoke(proc) ?? _config.Current.Upscaler.AutoUpscaleEnabled;
                if (effectiveAuto && IsMagpieInstalled)
                {
                    var screen = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

                    bool isWindowedGame = !string.IsNullOrEmpty(proc) &&
                                          !isFs &&
                                          w >= 640 && h >= 400 &&
                                          w < screen.Width * 0.94 &&
                                          h < screen.Height * 0.94 &&
                                          !IsSystemOrBrowser(proc);

                    if (isWindowedGame && !_lastScaledProcess.Equals(proc, StringComparison.OrdinalIgnoreCase))
                    {
                        await Task.Delay(2000, ct);
                        var (proc2, _, isFs2, w2, _) = Win32Interop.GetForegroundAppInfo();
                        if (proc2 == proc && !isFs2 && w2 == w && EnsureMagpieRunning(out bool justStarted))
                        {
                            // A cold Magpie needs a moment to register its hotkey, and its window can take the
                            // foreground: the combo then went to Magpie (or nowhere) instead of the game.
                            await Task.Delay(justStarted ? 2500 : 600, ct);
                            var (proc3, _, isFs3, _, _) = Win32Interop.GetForegroundAppInfo();
                            if (proc3 == proc && !isFs3)
                            {
                                // Default Magpie scale hotkey: Win + Shift + A
                                Win32Interop.SendKeyCombo(0x5B, 0x10, 0x41);
                                _lastScaledProcess = proc;
                                // Magpie scales with the mode chosen in Magpie itself; we only press its hotkey,
                                // so do not claim a specific filter (it said "FSR" whatever was configured).
                                ToastRequested?.Invoke($"자동 업스케일링 적용 ({proc})");
                            }
                        }
                    }
                    else if (!isWindowedGame && !string.IsNullOrEmpty(proc) && proc != _lastScaledProcess && !proc.Equals("Magpie", StringComparison.OrdinalIgnoreCase))
                    {
                        _lastScaledProcess = string.Empty;
                    }
                }
            }
            catch { }

            try { await Task.Delay(3000, ct); } catch { break; }
        }
    }

    public void TriggerNow()
    {
        if (!IsMagpieInstalled)
        {
            ToastRequested?.Invoke("Magpie 미설치 — 도구 센터에서 1클릭 설치하세요");
            return;
        }
        if (!EnsureMagpieRunning(out bool justStarted))
        {
            ToastRequested?.Invoke("Magpie를 실행하지 못했습니다");
            return;
        }
        if (justStarted)
        {
            // The first press after boot sent the hotkey before Magpie had registered it: nothing happened.
            _ = Task.Run(async () =>
            {
                await Task.Delay(2500);
                Win32Interop.SendKeyCombo(0x5B, 0x10, 0x41);
            });
        }
        else Win32Interop.SendKeyCombo(0x5B, 0x10, 0x41);
        ToastRequested?.Invoke("업스케일링 전환 (Magpie)");
    }

    private bool EnsureMagpieRunning(out bool justStarted)
    {
        justStarted = false;
        var exe = FindMagpieExe();
        if (exe == null) return false;
        var running = Process.GetProcessesByName("Magpie");
        foreach (var p in running) p.Dispose(); // every call leaked one handle per Magpie process
        if (running.Length > 0) return true;
        try
        {
            using var started = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized });
            justStarted = true;
            return true;
        }
        catch (Exception ex)
        {
            // TriggerNow runs from button handlers; an exception here used to escape to the caller.
            AppLogger.Warn("Upscaler", $"Starting Magpie failed: {ex.Message}");
            return false;
        }
    }

    public async Task<(bool Ok, string Message)> InstallMagpieFromGitHubAsync()
    {
        try
        {
            var json = await _http.GetStringAsync("https://api.github.com/repos/Blinue/Magpie/releases/latest");
            using var doc = JsonDocument.Parse(json);
            string? zipUrl = null;
            string tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (doc.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith("x64.zip", StringComparison.OrdinalIgnoreCase) && !name.Contains("symbols", StringComparison.OrdinalIgnoreCase))
                    {
                        zipUrl = a.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(zipUrl))
                return (false, "Magpie x64 릴리스 파일을 찾지 못했습니다.");

            var tmpZip = Path.Combine(Path.GetTempPath(), "magpie_latest.zip");
            // GetByteArrayAsync ran under the client's 30 s timeout for the whole body, so the ~6 MB zip always
            // failed on slow handheld Wi-Fi. Only the headers use that timeout now; the body gets 10 minutes.
            using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
            using (var resp = await _http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? -1;
                await using (var src = await resp.Content.ReadAsStreamAsync(cts.Token))
                await using (var dst = File.Create(tmpZip))
                    await src.CopyToAsync(dst, cts.Token);
                if (total > 0 && new FileInfo(tmpZip).Length != total)
                    return (false, "Magpie 파일을 끝까지 받지 못했습니다.");
            }

            Directory.CreateDirectory(MagpieInstallDir);
            ZipFile.ExtractToDirectory(tmpZip, MagpieInstallDir, overwriteFiles: true);
            try { File.Delete(tmpZip); } catch { }

            // Some releases put everything in a sub-folder; point at wherever Magpie.exe really landed.
            var exe = Directory.GetFiles(MagpieInstallDir, "Magpie.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exe == null) return (false, "압축은 풀었지만 Magpie.exe를 찾지 못했습니다.");
            _config.Update(c => c.Upscaler.MagpiePath = exe);
            return (true, $"Magpie {tag} 설치 완료");
        }
        catch (Exception ex)
        {
            return (false, $"설치 실패: {ex.Message}");
        }
    }

    private static bool IsSystemOrBrowser(string proc) =>
        proc.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
        proc.Equals("ezgmhub", StringComparison.OrdinalIgnoreCase) ||
        proc.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
        proc.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
        proc.Equals("firefox", StringComparison.OrdinalIgnoreCase) ||
        proc.Equals("Code", StringComparison.OrdinalIgnoreCase) ||
        proc.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        _http.Dispose();
        _cts?.Cancel();
        _cts?.Dispose();
    }
}

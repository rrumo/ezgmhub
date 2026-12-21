using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using EzgmHub.Models;
using EzgmHub.Native;
using Microsoft.Win32;

namespace EzgmHub.Services;

public sealed class ToolsAndUpdateService : IDisposable
{
    public static readonly string AppVersion = ResolveAppVersion();

    private static string ResolveAppVersion()
    {
        var asm = typeof(ToolsAndUpdateService).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
        return asm.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private readonly HardwareTelemetryService _telemetry;
    private readonly RecorderMediaService _recorder;
    private readonly UpscalerService _upscaler;
    private readonly HttpClient _api = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly HttpClient _download = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>(toolId, percent 0..100 or -1 for indeterminate, message)</summary>
    public event Action<string, int, string>? InstallProgress;

    public ToolsAndUpdateService(
        HardwareTelemetryService telemetry,
        RecorderMediaService recorder,
        UpscalerService upscaler)
    {
        _telemetry = telemetry;
        _recorder = recorder;
        _upscaler = upscaler;
        foreach (var c in new[] { _api, _download })
        {
            c.DefaultRequestHeaders.UserAgent.ParseAdd("ezgmhub/" + AppVersion);
        }
        _api.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public List<ToolStatusItem> ScanTools()
    {
        bool pawnSvc = ServiceExists("PawnIO");
        bool pawnReady = _telemetry.Latest.PawnIoReady;
        bool pawnPresent = pawnReady || pawnSvc || PawnIoDriver.IsInstalled();
        bool vigem = ServiceExists("ViGEmBus");
        bool rtss = CheckRegistryExists(@"SOFTWARE\WOW6432Node\Unwinder\RTSS") || CheckRegistryExists(@"SOFTWARE\Unwinder\RTSS");
        string? magpie = _upscaler.FindMagpieExe();

        return
        [
            new()
            {
                Id = "pawnio",
                Name = "PawnIO",
                Category = LocalizationService.Pick("Hardware", "하드웨어"),
                Description = LocalizationService.Pick("Signed driver for Fan · RGB · Charge · TDP control", "팬 · RGB · 충전 · TDP 제어용 서명 드라이버"),
                Installed = pawnPresent,
                InstalledVersion = pawnReady
                    ? LocalizationService.Pick("Active", "작동 중")
                    : pawnPresent
                        ? LocalizationService.Pick("Installed · Restart may be required", "설치됨 · 재시작 필요할 수 있음")
                        : LocalizationService.Pick("Not installed", "없음"),
                InstallMethod = "github",
                SourceUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest",
                StatusNote = (_telemetry.IsAyaneoDevice || _telemetry.IsAmdApu)
                    ? LocalizationService.Pick("Required for Ryzen TDP / AYANEO EC control", "Ryzen TDP / AYANEO EC 제어에 필요")
                    : LocalizationService.Pick("Optional on standard PCs", "일반 PC에서는 선택 사항")
            },
            new()
            {
                Id = "ffmpeg",
                Name = "FFmpeg",
                Category = LocalizationService.Pick("Capture", "녹화"),
                Description = LocalizationService.Pick("Required for screen recording and instant replay", "화면 녹화와 리플레이 저장에 필요"),
                Installed = !string.IsNullOrEmpty(_recorder.FfmpegPath),
                InstalledVersion = !string.IsNullOrEmpty(_recorder.FfmpegPath)
                    ? LocalizationService.Pick("Installed", "설치됨")
                    : LocalizationService.Pick("Not installed", "없음"),
                InstallMethod = "download",
                SourceUrl = "https://github.com/GyanD/codexffmpeg/releases/latest",
                StatusNote = _recorder.FfmpegPath ?? LocalizationService.Pick("Installs into the app tools folder (~120MB)", "앱 폴더의 tools에 받아 설치합니다 (약 120MB)")
            },
            new()
            {
                Id = "magpie",
                Name = "Magpie",
                Category = LocalizationService.Pick("Upscale", "화질"),
                Description = LocalizationService.Pick("Upscale windowed games to fullscreen with FSR/NIS/Anime4K", "창 모드 게임을 FSR 등으로 전체화면 업스케일"),
                Installed = magpie != null,
                InstalledVersion = magpie != null ? LocalizationService.Pick("Installed", "설치됨") : LocalizationService.Pick("Not installed", "없음"),
                InstallMethod = "github",
                SourceUrl = "https://github.com/Blinue/Magpie/releases/latest",
                StatusNote = magpie ?? ""
            },
            new()
            {
                Id = "vigembus",
                Name = "ViGEmBus",
                Category = LocalizationService.Pick("Controller", "컨트롤러"),
                Description = LocalizationService.Pick("Virtual Xbox/DualShock controller driver (optional)", "가상 Xbox/DualShock 패드 드라이버 (선택)"),
                Installed = vigem,
                InstalledVersion = vigem ? LocalizationService.Pick("Installed", "설치됨") : LocalizationService.Pick("Not installed", "없음"),
                InstallMethod = "github",
                SourceUrl = "https://github.com/nefarius/ViGEmBus/releases/latest",
                StatusNote = LocalizationService.Pick("Optional", "선택")
            },
            new()
            {
                Id = "rtss",
                Name = "RivaTuner (RTSS)",
                Category = "FPS",
                Description = LocalizationService.Pick("In-game FPS limiter & target-FPS auto TDP support", "게임 FPS 제한 · 목표 FPS 자동 TDP에 사용"),
                Installed = rtss,
                InstalledVersion = rtss ? LocalizationService.Pick("Installed", "설치됨") : LocalizationService.Pick("Not installed", "없음"),
                InstallMethod = "manual",
                SourceUrl = "https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download/",
                StatusNote = LocalizationService.Pick("Optional · Download from official site", "선택 · 공식 사이트에서 직접 설치")
            }
        ];
    }

    public async Task<(bool Ok, string Message)> InstallToolAsync(string toolId)
    {
        try
        {
            switch (toolId)
            {
                case "magpie":
                    Report(toolId, -1, "Magpie 받는 중");
                    return await _upscaler.InstallMagpieFromGitHubAsync();

                case "pawnio":
                    return await DownloadAndRunInstallerAsync(toolId, "namazso/PawnIO.Setup",
                        n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
                        "PawnIO 설치 창을 열었습니다. 설치 후 ezgmhub를 다시 시작하세요.");

                case "vigembus":
                    // The only release asset is "ViGEmBus_1.22.0_x64_x86_arm64.exe" — v2.1 skipped anything
                    // containing "arm64" and therefore never found an installer.
                    return await DownloadAndRunInstallerAsync(toolId, "nefarius/ViGEmBus",
                        n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && n.Contains("x64", StringComparison.OrdinalIgnoreCase),
                        "ViGEmBus 설치 창을 열었습니다.");

                case "ffmpeg":
                    return await InstallFfmpegAsync();

                default:
                    var tool = ScanTools().FirstOrDefault(t => t.Id == toolId);
                    if (tool == null) return (false, "알 수 없는 도구");
                    using (Process.Start(new ProcessStartInfo(tool.SourceUrl) { UseShellExecute = true })) { }
                    return (true, "다운로드 페이지를 열었습니다.");
            }
        }
        catch (HttpRequestException ex)
        {
            return (false, $"인터넷 연결을 확인하세요 ({ex.StatusCode?.ToString() ?? ex.Message})");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Tools", $"Install {toolId} failed", ex);
            return (false, $"설치 실패: {ex.Message}");
        }
        finally
        {
            Report(toolId, 100, "");
        }
    }

    // ───────────────────────────── FFmpeg ─────────────────────────────

    private async Task<(bool Ok, string Message)> InstallFfmpegAsync()
    {
        _recorder.DetectFfmpeg();
        if (!string.IsNullOrEmpty(_recorder.FfmpegPath))
            return (true, $"이미 설치되어 있습니다 ({_recorder.FfmpegPath})");

        string? direct = null;
        try
        {
            direct = await DownloadFfmpegZipAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Tools", $"FFmpeg direct download failed, trying winget: {ex.Message}");
        }

        if (direct == null)
        {
            var (wingetOk, wingetMsg) = await RunWingetInstallAsync("ffmpeg", "Gyan.FFmpeg");
            if (!wingetOk) return (false, wingetMsg);
        }

        _recorder.DetectFfmpeg();
        return string.IsNullOrEmpty(_recorder.FfmpegPath)
            ? (false, "설치는 끝났지만 ffmpeg.exe를 찾지 못했습니다. ezgmhub를 다시 시작해 보세요.")
            : (true, "FFmpeg 설치 완료");
    }

    private async Task<string?> DownloadFfmpegZipAsync()
    {
        Report("ffmpeg", -1, "최신 버전 확인 중");
        var url = await FindReleaseAssetAsync("GyanD/codexffmpeg",
            n => n.EndsWith("essentials_build.zip", StringComparison.OrdinalIgnoreCase));
        if (url == null) throw new InvalidOperationException("release asset not found");

        var targetDir = RecorderMediaService.PreferredToolsDirectory();
        Directory.CreateDirectory(targetDir);
        var zipPath = Path.Combine(Path.GetTempPath(), "ezgmhub_ffmpeg.zip");
        await DownloadWithProgressAsync("ffmpeg", url, zipPath, "FFmpeg 받는 중");

        Report("ffmpeg", -1, "압축 푸는 중");
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe" })
            {
                var entry = zip.Entries.FirstOrDefault(e =>
                    e.FullName.EndsWith("/bin/" + name, StringComparison.OrdinalIgnoreCase));
                if (entry == null) throw new InvalidOperationException($"{name} missing in archive");
                entry.ExtractToFile(Path.Combine(targetDir, name), overwrite: true);
            }
        }
        try { File.Delete(zipPath); } catch { }
        AppLogger.Info("Tools", $"FFmpeg extracted to {targetDir}");
        return targetDir;
    }

    private async Task<(bool Ok, string Message)> RunWingetInstallAsync(string toolId, string id)
    {
        Report(toolId, -1, "winget으로 설치 중");
        var psi = new ProcessStartInfo("winget",
            $"install --id {id} -e --source winget --accept-package-agreements --accept-source-agreements --disable-interactivity --silent")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        Process? started;
        try { started = Process.Start(psi); }
        catch (Exception ex) { return (false, $"winget을 실행할 수 없습니다 ({ex.Message}). Microsoft Store에서 '앱 설치 관리자'를 업데이트하세요."); }
        if (started == null) return (false, "winget을 실행할 수 없습니다.");
        using var p = started;

        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        // winget can sit on a hidden prompt (source agreement, store outage); never leave the install spinning forever.
        using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
        {
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return (false, "winget이 10분 안에 끝나지 않아 중단했습니다.");
            }
        }
        int code = p.ExitCode;
        string log = (await stdout + "\n" + await stderr).Trim();
        AppLogger.Info("Tools", $"winget {id} exit=0x{code:X8}\n{log}");

        // 0x8A15002B = no applicable upgrade (already current), 0x8A150061 = already installed.
        if (code == 0 || code == unchecked((int)0x8A15002B) || code == unchecked((int)0x8A150061))
            return (true, "winget 설치 완료");

        string lastLine = log.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "";
        return (false, $"winget 실패 (0x{code:X8}) {lastLine}");
    }

    // ───────────────────────────── GitHub ─────────────────────────────

    private async Task<(bool Ok, string Message)> DownloadAndRunInstallerAsync(
        string toolId, string repo, Func<string, bool> assetFilter, string successMsg)
    {
        Report(toolId, -1, "최신 버전 확인 중");
        var url = await FindReleaseAssetAsync(repo, assetFilter);
        if (string.IsNullOrEmpty(url))
            return (false, $"{repo} 최신 릴리스에서 설치 파일을 찾지 못했습니다.");

        var fileName = Path.GetFileName(new Uri(url).LocalPath);
        var outExe = Path.Combine(Path.GetTempPath(), $"ezgmhub_{Guid.NewGuid():N}_" + fileName);
        await DownloadWithProgressAsync(toolId, url, outExe, "설치 파일 받는 중");
        using (Process.Start(new ProcessStartInfo(outExe) { UseShellExecute = true })) { }
        return (true, successMsg);
    }

    private async Task<string?> FindReleaseAssetAsync(string repo, Func<string, bool> filter)
    {
        var json = await _api.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest");
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("assets", out var assets)) return null;
        foreach (var a in assets.EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (filter(name)) return a.GetProperty("browser_download_url").GetString();
        }
        return null;
    }

    private async Task DownloadWithProgressAsync(string toolId, string url, string path, string label)
    {
        // _download has no client timeout (big files); a stalled connection must still end at some point.
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        using var resp = await _download.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? -1;
        long done = 0;
        await using (var src = await resp.Content.ReadAsStreamAsync(cts.Token))
        await using (var dst = File.Create(path))
        {
            var buf = new byte[1 << 16];
            int lastPct = -2;
            int read;
            while ((read = await src.ReadAsync(buf, cts.Token)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, read), cts.Token);
                done += read;
                int pct = total > 0 ? (int)(done * 100 / total) : -1;
                if (pct != lastPct)
                {
                    lastPct = pct;
                    Report(toolId, pct, total > 0 ? $"{label} {done / 1048576}/{total / 1048576}MB" : $"{label} {done / 1048576}MB");
                }
            }
        }
        // A dropped connection ends the stream early without an error; do not run / unzip a truncated file.
        if (total > 0 && done != total)
        {
            try { File.Delete(path); } catch { }
            throw new IOException($"다운로드가 중간에 끊겼습니다 ({done / 1048576}/{total / 1048576}MB)");
        }
    }

    public async Task<object> CheckUpdatesAsync()
    {
        string? magpieLatest = null;
        string? pawnIoLatest = null;
        try { magpieLatest = await GetLatestGitHubTagAsync("Blinue/Magpie"); } catch { }
        try { pawnIoLatest = await GetLatestGitHubTagAsync("namazso/PawnIO.Setup"); } catch { }

        return new
        {
            appVersion = AppVersion,
            deviceModel = _telemetry.DeviceModel,
            gpuName = _telemetry.GpuName,
            gpuDriverVersion = _telemetry.GpuDriverVersion,
            amdDriverUrl = "https://www.amd.com/en/support/downloads/drivers.html/processors/ryzen/ryzen-6000-series/amd-ryzen-7-6800u.html",
            pawnIoLatest = pawnIoLatest ?? "확인 실패",
            magpieLatest = magpieLatest ?? "확인 실패"
        };
    }

    private async Task<string?> GetLatestGitHubTagAsync(string repo)
    {
        var json = await _api.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest");
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null;
    }

    private void Report(string toolId, int pct, string msg) => InstallProgress?.Invoke(toolId, pct, msg);

    private static bool CheckRegistryExists(string subKey)
    {
        using var k = Registry.LocalMachine.OpenSubKey(subKey);
        return k != null;
    }

    private static bool ServiceExists(string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
            return key != null;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        _api.Dispose();
        _download.Dispose();
    }
}

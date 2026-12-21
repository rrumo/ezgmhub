using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace EzgmHub.Services;

/// <summary>Cache cleanup, settings backup/restore and self-update.</summary>
public sealed class MaintenanceService : IDisposable
{
    private readonly ConfigService _config;
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public event Action<int, string>? UpdateProgress;

    public MaintenanceService(ConfigService config)
    {
        _config = config;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ezgmhub/" + ToolsAndUpdateService.AppVersion);
    }

    // ───────────────────────────── cleanup ─────────────────────────────

    private sealed record Target(string Id, string Label, string Note, string[] Dirs, TimeSpan MinAge = default);

    /// <summary>Whether a cache file may be deleted: in %TEMP% only once it has been left alone for a while.</summary>
    internal static bool Cleanable(FileInfo f, TimeSpan minAge) => minAge == default || DateTime.UtcNow - f.LastWriteTimeUtc >= minAge;

    private static IEnumerable<Target> Targets()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // other programs keep live work in %TEMP% (installers, editors, autosaves): only files untouched for a day go
        yield return new("temp", "임시 파일", "하루 넘게 쓰지 않은 임시 파일", [Path.GetTempPath()], TimeSpan.FromHours(24));
        yield return new("dx", "DirectX 셰이더 캐시", "지우면 게임 첫 실행에 잠깐 끊길 수 있습니다", [Path.Combine(local, "D3DSCache")]);
        yield return new("amd", "AMD 셰이더 캐시", "드라이버 업데이트 뒤 지우면 좋습니다",
            new[] { "DxCache", "DxcCache", "VkCache", "GLCache" }.Select(d => Path.Combine(local, "AMD", d)).ToArray());
        yield return new("nvidia", "NVIDIA 셰이더 캐시", "", [Path.Combine(local, "NVIDIA", "DXCache"), Path.Combine(local, "NVIDIA", "GLCache")]);
        if (GameLibraryService.SteamLibraryCacheDir is { } c)
            yield return new("steamshader", "Steam 셰이더 캐시", "게임마다 다시 만들어집니다",
                [Path.Combine(Path.GetFullPath(Path.Combine(c, "..", "..")), "steamapps", "shadercache")]);
        yield return new("crash", "오류 보고서 · 덤프", "", [Path.Combine(local, "CrashDumps"), Path.Combine(local, "Microsoft", "Windows", "WER", "ReportArchive")]);
    }

    public async Task<object> ScanCleanupAsync() => await Task.Run(() =>
        Targets()
            .Select(t => new { id = t.Id, label = t.Label, note = t.Note, bytes = t.Dirs.Sum(d => DirSize(d, t.MinAge)) })
            .Where(x => x.bytes > 0)
            .ToList());

    public async Task<object> RunCleanupAsync(string[] ids) => await Task.Run(() =>
    {
        long freed = 0;
        int skipped = 0;
        // Our own temp folder holds the live replay ring and in-progress recordings; leave it alone.
        string ownTemp = Path.Combine(Path.GetTempPath(), "ezgmhub") + Path.DirectorySeparatorChar;
        foreach (var t in Targets().Where(t => ids.Contains(t.Id)))
        {
            foreach (var dir in t.Dirs.Where(Directory.Exists))
            {
                foreach (var f in SafeFiles(dir))
                {
                    if (f.FullName.StartsWith(ownTemp, StringComparison.OrdinalIgnoreCase) || !Cleanable(f, t.MinAge)) continue;
                    try { long len = f.Length; f.Delete(); freed += len; }
                    catch { skipped++; } // in use: leave it
                }
                foreach (var d in SafeDirs(dir).OrderByDescending(d => d.FullName.Length))
                {
                    if ((d.FullName + Path.DirectorySeparatorChar).StartsWith(ownTemp, StringComparison.OrdinalIgnoreCase)) continue;
                    try { if (!d.EnumerateFileSystemInfos().Any()) d.Delete(); } catch { }
                }
            }
        }
        AppLogger.Info("Cleanup", $"Freed {freed / 1048576}MB, skipped {skipped} files in use");
        return new { freedBytes = freed, skipped };
    });

    private static IEnumerable<FileInfo> SafeFiles(string dir)
    {
        // Streaming keeps large shader/temp scans from retaining every FileInfo until completion.
        IEnumerator<FileInfo> files;
        try
        {
            files = new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }).GetEnumerator();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        using (files)
        {
            while (true)
            {
                bool more;
                try { more = files.MoveNext(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
                if (!more) yield break;
                yield return files.Current;
            }
        }
    }

    private static IEnumerable<DirectoryInfo> SafeDirs(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).EnumerateDirectories("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).ToList();
        }
        catch { return []; }
    }

    private static long DirSize(string dir, TimeSpan minAge) =>
        Directory.Exists(dir) ? SafeFiles(dir).Sum(f => { try { return Cleanable(f, minAge) ? f.Length : 0L; } catch { return 0L; } }) : 0;

    // ───────────────────────────── backup ─────────────────────────────

    private string[] BackupFiles() => ["config.json", "game_cache.json", "play_history.json", "battery_log.json"];

    public string? Backup(string path)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            _config.Flush(); // config writes are debounced; back up the current settings
            // Finish the central directory before replacing an existing backup.
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                foreach (var f in BackupFiles())
                {
                    var full = Path.Combine(_config.DataDirectory, f);
                    if (f == "config.json" || File.Exists(full)) zip.CreateEntryFromFile(full, f);
                }
                var art = GameLibraryService.ArtDirectory;
                if (Directory.Exists(art))
                    foreach (var f in Directory.EnumerateFiles(art))
                        if (ArtExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                            zip.CreateEntryFromFile(f, "art/" + Path.GetFileName(f));
            }
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception ex)
        {
            try { File.Delete(temp); } catch { }
            AppLogger.Error("Backup", "Backup failed", ex);
            return null;
        }
    }

    private static readonly string[] ArtExts = [".png", ".jpg", ".jpeg", ".webp"];

    /// <summary>Where a restore waits until the next start, so nothing still running can overwrite it.</summary>
    public static string PendingRestoreDir(string dataDir) => Path.Combine(dataDir, "restore_pending");

    /// <summary>
    /// Validates a backup zip and stages it. The files are swapped in by <see cref="ApplyPendingRestore"/>
    /// on the next launch, before any service has loaded (and could later re-save) the current data.
    /// Only the known data files and art images are taken from the zip.
    /// </summary>
    public (bool Ok, string Message) Restore(string path)
    {
        var stage = PendingRestoreDir(_config.DataDirectory);
        var temp = stage + "." + Guid.NewGuid().ToString("N");
        try
        {
            if (Directory.Exists(stage)) return (false, "이미 복원을 예약했습니다. 먼저 앱을 다시 시작하세요");
            using var zip = ZipFile.OpenRead(path);
            if (zip.GetEntry("config.json") == null) return (false, "ezgmhub Backup 파일이 아닙니다");
            Directory.CreateDirectory(temp);
            var allowed = BackupFiles();
            int n = 0;
            foreach (var e in zip.Entries)
            {
                if (e.FullName.EndsWith('/')) continue;
                string name = Path.GetFileName(e.FullName);
                if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                string? dest = null;
                if (e.FullName.StartsWith("art/", StringComparison.OrdinalIgnoreCase) && ArtExts.Contains(Path.GetExtension(name).ToLowerInvariant()))
                    dest = Path.Combine(temp, "art", name);
                else if (allowed.Contains(e.FullName, StringComparer.OrdinalIgnoreCase))
                    dest = Path.Combine(temp, name);
                if (dest == null) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, overwrite: false);
                if (dest.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    using var stream = File.OpenRead(dest);
                    using var json = JsonDocument.Parse(stream);
                    if (json.RootElement.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
                        throw new InvalidDataException(name);
                    if (name.Equals("config.json", StringComparison.OrdinalIgnoreCase))
                    {
                        var cfg = json.RootElement.Deserialize<Models.AppConfig>(ConfigService.JsonOptions);
                        if (cfg == null || cfg.ConfigVersion > Models.AppConfig.CurrentVersion)
                            throw new InvalidDataException(name);
                        cfg.Migrate();
                    }
                }
                n++;
            }
            var safety = Path.Combine(_config.DataDirectory, $"before_restore_{DateTime.Now:yyyyMMdd_HHmmss_fff}.zip");
            if (Backup(safety) == null) return (false, "현재 설정을 백업하지 못해 복원을 취소했습니다");
            Directory.Move(temp, stage);
            return (true, $"백업에서 {n}개 파일을 가져왔습니다. 다시 시작하면서 적용합니다");
        }
        catch (Exception ex)
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            return (false, $"복원하지 못했습니다 ({ex.Message})");
        }
    }

    /// <summary>Called at startup before ConfigService loads: moves a staged restore into place.</summary>
    public static void ApplyPendingRestore(string dataDir, string artDir)
    {
        var stage = PendingRestoreDir(dataDir);
        if (!Directory.Exists(stage)) return;
        try
        {
            // The instance that staged the restore may still be shutting down (and flushing its own copies).
            using (var me = System.Diagnostics.Process.GetCurrentProcess())
                if (me.ProcessName.StartsWith("ezgmhub", StringComparison.OrdinalIgnoreCase))
                foreach (var other in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
                    using (other) { if (other.Id != me.Id) try { other.WaitForExit(8000); } catch { } }
            foreach (var f in Directory.GetFiles(stage))
                File.Copy(f, Path.Combine(dataDir, Path.GetFileName(f)), overwrite: true);
            var art = Path.Combine(stage, "art");
            if (Directory.Exists(art))
            {
                Directory.CreateDirectory(artDir);
                foreach (var f in Directory.GetFiles(art))
                    File.Copy(f, Path.Combine(artDir, Path.GetFileName(f)), overwrite: true);
            }
            Directory.Delete(stage, true);
            AppLogger.Info("Backup", "Pending restore applied");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Backup", "Applying pending restore failed", ex);
        }
    }

    // ───────────────────────────── update ─────────────────────────────

    public async Task<object> CheckUpdateAsync()
    {
        var repo = _config.Current.Integrations.UpdateRepo.Trim();
        if (repo.Length == 0 || !repo.Contains('/')) return new { configured = false };
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            // The client has no timeout (it also downloads updates); a check must not hang the settings page.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var resp = await _http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return new { configured = true, error = $"저장소를 읽지 못했습니다 ({(int)resp.StatusCode})" };
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
            string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            string? asset = doc.RootElement.GetProperty("assets").EnumerateArray()
                .Select(a => a.GetProperty("browser_download_url").GetString())
                .FirstOrDefault(u => u != null && u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            bool newer = Version.TryParse(tag.TrimStart('v', 'V'), out var latest) &&
                         Version.TryParse(ToolsAndUpdateService.AppVersion, out var cur) && latest > cur;
            return new { configured = true, latest = tag, current = ToolsAndUpdateService.AppVersion, newer, asset };
        }
        catch (Exception ex)
        {
            return new { configured = true, error = $"업데이트를 확인하지 못했습니다 ({ex.Message})" };
        }
    }

    /// <summary>Downloads (or takes) a release zip, stages it and hands over to a small script that swaps files after exit.</summary>
    public async Task<(bool Ok, string Message)> ApplyUpdateAsync(string? url, string? localZip)
    {
        try
        {
            var stage = Path.Combine(Path.GetTempPath(), "ezgmhub_update", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            string zipPath = localZip ?? Path.Combine(stage, "update.zip");
            if (localZip == null)
            {
                if (string.IsNullOrEmpty(url)) return (false, "받을 파일이 없습니다");
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(20));
                using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? -1;
                long done = 0;
                await using (var src = await resp.Content.ReadAsStreamAsync(cts.Token))
                await using (var dst = File.Create(zipPath))
                {
                    var buf = new byte[1 << 16];
                    int read, last = -1;
                    while ((read = await src.ReadAsync(buf, cts.Token)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, read), cts.Token);
                        done += read;
                        int pct = total > 0 ? (int)(done * 100 / total) : -1;
                        if (pct != last) { last = pct; UpdateProgress?.Invoke(pct, $"받는 중 {done / 1048576}MB"); }
                    }
                }
                // A dropped connection just ends the stream; never install from a truncated zip.
                if (total > 0 && done != total) return (false, "업데이트 파일을 끝까지 받지 못했습니다");
            }
            var extract = Path.Combine(stage, "files");
            ZipFile.ExtractToDirectory(zipPath, extract, overwriteFiles: true);
            var exe = Directory.GetFiles(extract, "EzgmHub.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exe == null) return (false, "압축 파일 안에 EzgmHub.exe가 없습니다");
            string srcDir = Path.GetDirectoryName(exe)!;
            string appDir = AppContext.BaseDirectory.TrimEnd('\\');
            int pid = Environment.ProcessId;
            string script = Path.Combine(stage, "apply.cmd");
            string assetsSrc = Path.Combine(srcDir, "wwwroot", "assets");
            string assetsDst = Path.Combine(appDir, "wwwroot", "assets");
            string mirrorAssets = Directory.Exists(assetsSrc)
                ? $"robocopy \"{assetsSrc}\" \"{assetsDst}\" /MIR /R:3 /W:1 /NFL /NDL /NJH /NJS >nul\r\n"
                : "";
            File.WriteAllText(script,
                "@echo off\r\n" +
                // the script is written as UTF-8: without this a Korean folder name (바탕 화면) was garbled and the update vanished
                "chcp 65001 >nul\r\n" +
                "set /a tries=0\r\n" +
                ":wait\r\n" +
                "set /a tries+=1\r\n" +
                $"if %tries% GEQ 30 goto copy\r\n" +
                $"tasklist /FI \"PID eq {pid}\" /FO CSV /NH | findstr /C:\",\\\"{pid}\\\",\" >nul && (timeout /t 1 /nobreak >nul & goto wait)\r\n" +
                ":copy\r\n" +
                $"robocopy \"{srcDir}\" \"{appDir}\" /E /R:3 /W:1 /NFL /NDL /NJH /NJS /XD tools >nul\r\n" +
                "if errorlevel 8 exit /b 1\r\n" +
                mirrorAssets +
                "if errorlevel 8 exit /b 1\r\n" +
                $"start \"\" \"{Path.Combine(appDir, "EzgmHub.exe")}\"\r\n" +
                "del /q \"%~dp0update.zip\" >nul 2>&1\r\n" +
                $"rd /s /q \"{extract}\" >nul 2>&1\r\n");
            using (Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false })) { }
            return (true, "업데이트를 적용하려고 ezgmhub를 다시 시작합니다");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Update", "Apply failed", ex);
            return (false, $"업데이트하지 못했습니다 ({ex.Message})");
        }
    }

    public void Dispose() => _http.Dispose();
}

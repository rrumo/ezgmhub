using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using EzgmHub.Models;
using Microsoft.Win32;

namespace EzgmHub.Services;

/// <summary>Other launchers, custom art, logos, install sizes, achievements and the new-install watcher.</summary>
public sealed partial class GameLibraryService
{
    private readonly ConcurrentDictionary<string, long> _sizeCache = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>pid → (process name when cached, matched game id or null). The name guards against pid reuse.</summary>
    private readonly ConcurrentDictionary<int, (string Name, string? Id)> _pidMatch = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private System.Threading.Timer? _watchDebounce;
    private readonly object _watchLock = new();
    private volatile bool _extrasDisposed;
    private HashSet<string> _knownIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised with the titles of games that appeared since the last scan.</summary>
    public event Action<List<GameEntry>>? NewGamesInstalled;

    public static string ArtDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ezgmhub", "art");

    // ───────────────────────────── matching ─────────────────────────────

    /// <summary>
    /// Matches by process name first, then by the process image living inside a game's install folder.
    /// Many games run from a subfolder (Game\Binaries\Win64\...), which v2.1 never matched.
    /// </summary>
    public GameEntry? MatchProcess(string processName, int pid)
    {
        var byName = MatchProcess(processName);
        // Generic exe names ("Launcher", "Game", "start_protected_game") are shared by several installed games;
        // the first one by name got the other's learned TDP, frame cap and play time. Decide by image path then.
        bool shared = false;
        if (byName != null && pid > 0)
            lock (_lock) shared = _games.Count(g => string.Equals(g.ProcessName, processName, StringComparison.OrdinalIgnoreCase)) > 1;
        if ((byName != null && !shared) || pid <= 0) return byName;
        // Windows reuses pids: a cached answer only counts for the same process name, otherwise an unrelated
        // app that inherited a game's pid was treated as that game (TDP, frame cap, play time).
        if (_pidMatch.TryGetValue(pid, out var cached) && string.Equals(cached.Name, processName, StringComparison.OrdinalIgnoreCase))
        {
            if (cached.Id == null) return byName;
            lock (_lock) return _games.FirstOrDefault(g => g.Id == cached.Id) ?? byName;
        }
        // MainModule needs PROCESS_VM_READ, which an elevated or anti-cheat protected game denies: such a game
        // (e.g. a UE "-Win64-Shipping" child of the launcher exe) was never recognised as its library entry, so it
        // got no learned profile and Home did not step aside. The image path needs only limited query rights.
        string? path = QueryImagePath(pid);
        GameEntry? hit = null;
        if (!string.IsNullOrEmpty(path))
        {
            lock (_lock)
            {
                hit = _games
                    .Where(g => !string.IsNullOrWhiteSpace(g.InstallDir) && g.InstallDir.Length > 3 &&
                                path.StartsWith(g.InstallDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(g => g.InstallDir.Length)
                    .FirstOrDefault();
            }
        }
        hit ??= byName;
        if (_pidMatch.Count > 256) _pidMatch.Clear();
        _pidMatch[pid] = (processName ?? "", hit?.Id);
        return hit;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private static string? QueryImagePath(int pid)
    {
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    // ───────────────────────────── other launchers ─────────────────────────────

    private List<GameEntry> ScanOtherLaunchers()
    {
        var list = new List<GameEntry>();
        try { list.AddRange(ScanGog()); } catch (Exception ex) { AppLogger.Warn("GameLibrary", $"GOG scan: {ex.Message}"); }
        try { list.AddRange(ScanUbisoft()); } catch (Exception ex) { AppLogger.Warn("GameLibrary", $"Ubisoft scan: {ex.Message}"); }
        try { list.AddRange(ScanUninstallPublishers()); } catch (Exception ex) { AppLogger.Warn("GameLibrary", $"EA/Battle.net scan: {ex.Message}"); }
        try { list.AddRange(ScanXbox()); } catch (Exception ex) { AppLogger.Warn("GameLibrary", $"Xbox scan: {ex.Message}"); }
        return list;
    }

    private static IEnumerable<GameEntry> ScanGog()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (root == null) yield break;
        foreach (var id in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(id);
            string name = k?.GetValue("gameName") as string ?? "";
            string exe = k?.GetValue("exe") as string ?? "";
            string dir = k?.GetValue("path") as string ?? "";
            if (name.Length == 0 || !File.Exists(exe)) continue;
            yield return NewEntry($"gog:{id}", "gog", name, exe, dir, exe);
        }
    }

    private static IEnumerable<GameEntry> ScanUbisoft()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (root == null) yield break;
        foreach (var id in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(id);
            string dir = (k?.GetValue("InstallDir") as string ?? "").Replace('/', '\\').TrimEnd('\\');
            if (dir.Length == 0 || !Directory.Exists(dir)) continue;
            string title = new DirectoryInfo(dir).Name;
            string? exe = FindPrimaryExe(dir);
            yield return NewEntry($"ubisoft:{id}", "ubisoft", title, exe ?? "", dir, $"uplay://launch/{id}/0");
        }
    }

    /// <summary>EA app and Battle.net games register normal uninstall entries with a known publisher.</summary>
    private static IEnumerable<GameEntry> ScanUninstallPublishers()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var root = Registry.LocalMachine.OpenSubKey(hive);
            if (root == null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(sub);
                string pub = k?.GetValue("Publisher") as string ?? "";
                string name = k?.GetValue("DisplayName") as string ?? "";
                string dir = (k?.GetValue("InstallLocation") as string ?? "").Trim('"').TrimEnd('\\');
                string source = pub.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase) ? "ea"
                    : pub.Contains("Blizzard", StringComparison.OrdinalIgnoreCase) ? "battlenet" : "";
                if (source.Length == 0 || name.Length == 0 || dir.Length == 0 || !Directory.Exists(dir)) continue;
                if (name.Contains("EA app", StringComparison.OrdinalIgnoreCase) || name.Contains("Battle.net", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(dir)) continue;
                string? exe = FindPrimaryExe(dir);
                if (exe == null) continue;
                yield return NewEntry($"{source}:{sub}", source, name, exe, dir, exe);
            }
        }
    }

    /// <summary>Game Pass / Microsoft Store games: packages that ship a MicrosoftGame.config.</summary>
    private static List<GameEntry> ScanXbox()
    {
        var list = new List<GameEntry>();
        var pm = new global::Windows.Management.Deployment.PackageManager();
        foreach (var pkg in pm.FindPackagesForUser(string.Empty))
        {
            try
            {
                if (pkg.IsFramework || pkg.IsResourcePackage) continue;
                string dir = pkg.InstalledPath;
                string cfg = Path.Combine(dir, "MicrosoftGame.config");
                if (!File.Exists(cfg)) continue;
                var doc = XDocument.Load(cfg);
                var exe = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Executable")?.Attribute("Name")?.Value ?? "";
                var title = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "ShellVisuals")?.Attribute("DefaultDisplayName")?.Value;
                if (string.IsNullOrWhiteSpace(title) || title.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) title = pkg.DisplayName;
                var entry = pkg.GetAppListEntries().FirstOrDefault();
                if (entry == null) continue;
                string exePath = exe.Length > 0 ? Path.Combine(dir, exe) : "";
                list.Add(NewEntry($"xbox:{pkg.Id.FamilyName}", "xbox", title!, exePath, dir, $"shell:AppsFolder\\{entry.AppUserModelId}"));
            }
            catch { }
        }
        return list;
    }

    private static GameEntry NewEntry(string id, string source, string title, string exe, string dir, string launch) => new()
    {
        Id = id,
        Source = source,
        Title = title,
        OriginalTitle = title,
        ExePath = exe,
        InstallDir = dir,
        ProcessName = exe.Length > 0 ? Path.GetFileNameWithoutExtension(exe) : "",
        LaunchUri = launch,
    };

    // ───────────────────────────── custom art & logos ─────────────────────────────

    private void ApplyCustomArt(GameEntry g, GameProfile? prof)
    {
        if (prof == null) return;
        if (!string.IsNullOrEmpty(prof.CustomCoverUrl)) g.CoverUrl = prof.CustomCoverUrl;
        if (!string.IsNullOrEmpty(prof.CustomHeroUrl)) g.HeroUrl = prof.CustomHeroUrl;
        if (!string.IsNullOrEmpty(prof.CustomLogoUrl)) g.LogoUrl = prof.CustomLogoUrl;
    }

    /// <summary>Copies a picked image into the app's art folder and returns its served URL.</summary>
    public static string ImportArtFile(string file)
    {
        Directory.CreateDirectory(ArtDirectory);
        using var source = File.OpenRead(file);
        string hash = Convert.ToHexString(SHA1.HashData(source))[..16].ToLowerInvariant();
        string name = hash + Path.GetExtension(file).ToLowerInvariant();
        var dest = Path.Combine(ArtDirectory, name);
        if (!Path.GetFullPath(file).Equals(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            File.Copy(file, dest, overwrite: true);
        return "https://art.local/" + name;
    }

    /// <summary>SteamGridDB candidates (needs the user's free API key). kind: cover | hero | logo.</summary>
    public async Task<List<string>> SearchGridDbAsync(string gameId, string kind, string apiKey)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(apiKey)) return result;
        GameEntry? g;
        lock (_lock) g = _games.FirstOrDefault(x => x.Id == gameId);
        if (g == null) return result;

        using var req = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        req.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey.Trim());
        string? steamId = g.Source is "steam" ? g.AppId : g.SteamArtId;
        string scope;
        if (!string.IsNullOrEmpty(steamId)) scope = $"steam/{steamId}";
        else
        {
            var s = await req.GetStringAsync($"https://www.steamgriddb.com/api/v2/search/autocomplete/{Uri.EscapeDataString(g.OriginalTitle.Length > 0 ? g.OriginalTitle : g.Title)}");
            using var sd = JsonDocument.Parse(s);
            var first = sd.RootElement.GetProperty("data").EnumerateArray().FirstOrDefault();
            if (first.ValueKind != JsonValueKind.Object) return result;
            scope = $"game/{first.GetProperty("id").GetInt64()}";
        }
        string path = kind switch
        {
            "hero" => $"heroes/{scope}",
            "logo" => $"logos/{scope}",
            _ => $"grids/{scope}?dimensions=600x900",
        };
        var json = await req.GetStringAsync($"https://www.steamgriddb.com/api/v2/{path}");
        using var doc = JsonDocument.Parse(json);
        foreach (var item in doc.RootElement.GetProperty("data").EnumerateArray().Take(24))
            if (item.TryGetProperty("url", out var u) && u.GetString() is { } url) result.Add(url);
        return result;
    }

    private static string? FindLocalLogo(string appId) => LocalLogoMemo.GetOrAdd(appId, FindLocalLogoUncached);

    private static string? FindLocalLogoUncached(string appId)
    {
        var cache = SteamLibraryCacheDir;
        if (cache == null) return null;
        try
        {
            var dir = Path.Combine(cache, appId);
            if (Directory.Exists(dir))
            {
                var hit = Directory.EnumerateFiles(dir, "logo.png", SearchOption.AllDirectories).FirstOrDefault();
                if (hit != null) return ToLocalUrl(cache, hit);
            }
            var flat = Path.Combine(cache, $"{appId}_logo.png");
            return File.Exists(flat) ? ToLocalUrl(cache, flat) : null;
        }
        catch { return null; }
    }

    // ───────────────────────────── sizes ─────────────────────────────

    private void FillSizes(List<GameEntry> games)
    {
        foreach (var g in games)
        {
            if (g.SizeBytes > 0) continue;
            if (!string.IsNullOrWhiteSpace(g.InstallDir) && _sizeCache.TryGetValue(g.InstallDir, out long cached)) g.SizeBytes = cached;
        }
        var missing = games.Where(g => g.SizeBytes == 0 && Directory.Exists(g.InstallDir)).Select(g => g.InstallDir).Distinct().ToList();
        if (missing.Count == 0) return;
        _ = Task.Run(() =>
        {
            foreach (var dir in missing)
            {
                try
                {
                    long total = 0;
                    var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts)) total += f.Length;
                    _sizeCache[dir] = total;
                }
                catch { }
            }
            lock (_lock)
            {
                // InstallDir is "" for store links and can be null from an old cache; TryGetValue(null) threw
                // here and the size update (and its UI refresh) never happened.
                foreach (var g in _games)
                    if (g.SizeBytes == 0 && !string.IsNullOrEmpty(g.InstallDir) && _sizeCache.TryGetValue(g.InstallDir, out long s)) g.SizeBytes = s;
            }
            try { SizesUpdated?.Invoke(); }
            catch (Exception ex) { AppLogger.Warn("GameLibrary", $"SizesUpdated handler failed: {ex.Message}"); }
        });
    }

    public event Action? SizesUpdated;

    /// <summary>Opens the right uninstaller for a game (Steam/Epic dialogs, otherwise its folder).</summary>
    public bool Uninstall(string gameId)
    {
        GameEntry? g;
        lock (_lock) g = _games.FirstOrDefault(x => x.Id == gameId);
        if (g == null) return false;
        string target = g.Source switch
        {
            "steam" => $"steam://uninstall/{g.AppId}",
            "epic" => "com.epicgames.launcher://store/library",
            "xbox" => "ms-settings:appsfeatures",
            _ => ""
        };
        try
        {
            if (target.Length == 0) return OpenInstallFolder(gameId);
            using var p = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("GameLibrary", $"Uninstall launcher failed for {gameId}: {ex.Message}");
            return false;
        }
    }

    // ───────────────────────────── achievements ─────────────────────────────

    public sealed class AchievementInfo
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Icon { get; set; } = "";
        public bool Unlocked { get; set; }
        public string UnlockedUtc { get; set; } = "";
        /// <summary>Share of all Steam players who have it (0 when unknown).</summary>
        public double Percent { get; set; }
        public string ApiName { get; set; } = "";
    }

    public sealed class AchievementSummary
    {
        public bool Available { get; set; }
        /// <summary>False when only Steam's list is shown (game played outside Steam, or a private profile).</summary>
        public bool ProgressKnown { get; set; } = true;
        public string Note { get; set; } = "";
        public string Message { get; set; } = "";
        public int Unlocked { get; set; }
        public int Total { get; set; }
        public List<AchievementInfo> Items { get; set; } = [];
    }

    private readonly ConcurrentDictionary<string, (DateTime At, AchievementSummary Data)> _achCache = new();

    private static string? CurrentSteamId64()
    {
        try
        {
            var root = ReadSteamRootForAch();
            if (root == null) return null;
            var vdf = File.ReadAllText(Path.Combine(root, "config", "loginusers.vdf"));
            var m = Regex.Match(vdf, @"""(\d{17})""\s*\{[^}]*?""MostRecent""\s*""1""", RegexOptions.Singleline);
            if (m.Success) return m.Groups[1].Value;
            m = Regex.Match(vdf, @"""(\d{17})""");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch { return null; }
    }

    private static string? ReadSteamRootForAch() => SteamLibraryCacheDir is { } c ? Path.GetFullPath(Path.Combine(c, "..", "..")) : null;

    /// <summary>
    /// Achievements for a game. Progress comes from the signed-in user's public Steam profile; when that has none
    /// (Epic / Xbox / folder games matched to a Steam app, or a private profile) Steam's own list is shown with the
    /// share of players who have each one.
    /// </summary>
    public async Task<AchievementSummary> GetAchievementsAsync(string gameId)
    {
        GameEntry? g;
        lock (_lock) g = _games.FirstOrDefault(x => x.Id == gameId);
        string? appId = g == null ? null : g.Source == "steam" ? g.AppId : ArtIdFor(g);
        if (string.IsNullOrEmpty(appId)) return new AchievementSummary { Message = "Steam에서 같은 게임을 찾지 못해 업적을 볼 수 없습니다" };
        if (_achCache.TryGetValue(appId, out var c) && (DateTime.UtcNow - c.At).TotalMinutes < 30) return c.Data;

        var global = await ReadSteamAchievementListAsync(appId);
        var sum = await ReadProfileAchievementsAsync(appId);
        if (sum.Available)
        {
            var pct = global.ToDictionary(a => a.ApiName, a => a.Percent, StringComparer.OrdinalIgnoreCase);
            foreach (var a in sum.Items) if (pct.TryGetValue(a.ApiName, out var p)) a.Percent = p;
        }
        else if (global.Count > 0)
        {
            string why = g!.Source == "steam" && sum.Message.Length > 0 ? sum.Message : "Steam 밖에서 실행한 게임이라 내 진행도는 알 수 없습니다";
            sum = new AchievementSummary
            {
                Available = true, ProgressKnown = false, Total = global.Count, Items = global,
                Note = $"{why}. Steam의 업적 목록과 전체 플레이어 달성률을 보여 줍니다.",
            };
        }
        if (sum.Available || global.Count > 0) _achCache[appId] = (DateTime.UtcNow, sum); // never cache an offline miss
        return sum;
    }

    private async Task<AchievementSummary> ReadProfileAchievementsAsync(string appId)
    {
        var sid = CurrentSteamId64();
        if (sid == null) return new AchievementSummary { Message = "Steam에 로그인한 계정을 찾지 못했습니다" };
        var sum = new AchievementSummary();
        try
        {
            var xml = await _http.GetStringAsync($"https://steamcommunity.com/profiles/{sid}/stats/{appId}/achievements/?xml=1&l=koreana");
            var doc = XDocument.Parse(xml);
            var err = doc.Root?.Element("error")?.Value;
            if (err != null || doc.Root?.Name.LocalName != "playerstats")
            {
                sum.Message = err?.Contains("private", StringComparison.OrdinalIgnoreCase) == true || doc.Root?.Name.LocalName != "playerstats"
                    ? "Steam 프로필의 게임 세부 정보가 비공개라 업적을 읽을 수 없습니다"
                    : "이 게임에는 업적이 없습니다";
                return sum;
            }
            foreach (var a in doc.Descendants("achievement"))
            {
                bool done = a.Attribute("closed")?.Value == "1";
                long.TryParse(a.Element("unlockTimestamp")?.Value, out long ts);
                sum.Items.Add(new AchievementInfo
                {
                    ApiName = a.Element("apiname")?.Value ?? "",
                    Name = a.Element("name")?.Value ?? "",
                    Description = a.Element("description")?.Value ?? "",
                    Icon = (done ? a.Element("iconClosed") : a.Element("iconOpen"))?.Value ?? "",
                    Unlocked = done,
                    UnlockedUtc = ts > 0 ? DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime.ToString("O") : "",
                });
            }
            sum.Total = sum.Items.Count;
            sum.Unlocked = sum.Items.Count(i => i.Unlocked);
            sum.Available = sum.Total > 0;
            if (!sum.Available) sum.Message = "이 게임에는 업적이 없습니다";
            sum.Items = sum.Items.OrderByDescending(i => i.Unlocked).ThenByDescending(i => i.UnlockedUtc).ToList();
        }
        catch (Exception ex)
        {
            sum.Message = $"업적을 불러오지 못했습니다 ({ex.Message})";
        }
        return sum;
    }

    /// <summary>Steam's public achievement list (Korean names, icons, share of players), no account or API key needed.</summary>
    private async Task<List<AchievementInfo>> ReadSteamAchievementListAsync(string appId)
    {
        var list = new List<AchievementInfo>();
        try
        {
            var json = await _http.GetStringAsync($"https://api.steampowered.com/IPlayerService/GetGameAchievements/v1/?appid={appId}&language=koreana");
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("response", out var resp) || !resp.TryGetProperty("achievements", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var a in arr.EnumerateArray())
            {
                string S(string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                bool hidden = a.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.True;
                double.TryParse(S("player_percent_unlocked"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pct);
                string icon = S("icon");
                list.Add(new AchievementInfo
                {
                    ApiName = S("internal_name"),
                    Name = S("localized_name"),
                    Description = hidden ? "" : S("localized_desc"),
                    Icon = icon.Length > 0 ? $"https://cdn.fastly.steamstatic.com/steamcommunity/public/images/apps/{appId}/{icon}" : "",
                    Percent = pct,
                });
            }
        }
        catch (Exception ex) { AppLogger.Warn("GameLibrary", $"Achievement list for {appId} failed: {ex.Message}"); }
        return list.OrderByDescending(a => a.Percent).ToList();
    }

    // ───────────────────────────── new installs ─────────────────────────────

    public void StartInstallWatcher()
    {
        var dirs = new List<string>();
        if (SteamLibraryCacheDir is { } cache)
        {
            var steamRoot = Path.GetFullPath(Path.Combine(cache, "..", ".."));
            dirs.Add(Path.Combine(steamRoot, "steamapps"));
            var libVdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (File.Exists(libVdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(libVdf), @"""path""\s+""([^""]+)"""))
                    dirs.Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps"));
        }
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests"));
        foreach (var d in dirs.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
        {
            try
            {
                var w = new FileSystemWatcher(d) { IncludeSubdirectories = false, EnableRaisingEvents = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
                w.Created += (_, _) => Debounce();
                w.Renamed += (_, _) => Debounce();
                w.Deleted += (_, _) => Debounce();
                _watchers.Add(w);
            }
            catch { }
        }
        lock (_lock) _knownIds = _games.Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _watchDirs = dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _watchSig = ManifestSignature();
    }

    private List<string> _watchDirs = [];
    private string _watchSig = "";

    /// <summary>Names of the install manifests (Steam appmanifest_*.acf, Epic *.item) in the watched folders.</summary>
    private string ManifestSignature()
    {
        var names = new List<string>();
        foreach (var d in _watchDirs)
        {
            try
            {
                names.AddRange(Directory.EnumerateFiles(d, "appmanifest_*.acf").Select(f => Path.GetFileName(f) ?? ""));
                names.AddRange(Directory.EnumerateFiles(d, "*.item").Select(f => Path.GetFileName(f) ?? ""));
            }
            catch { }
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join("|", names);
    }

    private void Debounce()
    {
        // Watcher events arrive on several pool threads at once; unsynchronised swaps leaked timers and
        // started overlapping rescans. Re-arm one timer instead.
        lock (_watchLock)
        {
            if (_extrasDisposed) return;
            if (_watchDebounce != null)
            {
                _watchDebounce.Change(6000, Timeout.Infinite);
                return;
            }
            _watchDebounce = new System.Threading.Timer(async _ =>
            {
                try
                {
                    if (_extrasDisposed) return;
                    // Steam rewrites manifests and libraryfolders.vdf (temp file + rename) when a game starts and
                    // while it updates in the background; each rewrite ran a full rescan with art lookups and
                    // install-folder crawls right as the game was loading. Rescan only when installs changed.
                    string sig = ManifestSignature();
                    if (sig == _watchSig) return;
                    _watchSig = sig;
                    var before = _knownIds;
                    var games = await ScanAllAsync(true);
                    var fresh = games.Where(g => !before.Contains(g.Id)).ToList();
                    _knownIds = games.Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (fresh.Count > 0) NewGamesInstalled?.Invoke(fresh);
                    else GamesChanged?.Invoke(games);
                }
                catch (Exception ex) { AppLogger.Warn("GameLibrary", $"Watcher rescan failed: {ex.Message}"); }
            }, null, 6000, Timeout.Infinite);
        }
    }

    public event Action<List<GameEntry>>? GamesChanged;

    // ───────────────────────────── Korean patch detection ─────────────────────────────

    private static readonly string[] PatchMarkers =
    [
        "korean", "한글", "한국어", "hangul", "XUnity.AutoTranslator", "ko_KR", "ko-KR", "patch_kr", "kr_patch",
        "_kor.", "kor_", "korpatch", "kpatch", "UnityKorean", "lang_ko", "language_ko", "Translation\\ko"
    ];

    private static bool HasOfficialKoreanResources(string dir)
    {
        try
        {
            foreach (var loc in Directory.EnumerateDirectories(dir, "Localization", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).Take(4))
                if (Directory.EnumerateDirectories(loc, "ko*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }).Any())
                    return true;
        }
        catch { }
        return false;
    }

    private void DisposeExtras()
    {
        lock (_watchLock)
        {
            _extrasDisposed = true;
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
            _watchDebounce?.Dispose();
            _watchDebounce = null;
        }
    }

    private static string Sha(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..12];
}

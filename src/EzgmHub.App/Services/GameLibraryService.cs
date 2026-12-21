using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using EzgmHub.Models;
using Microsoft.Win32;

namespace EzgmHub.Services;

public sealed partial class GameLibraryService : IDisposable
{
    private readonly ConfigService _config;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly SemaphoreSlim _scanSem = new(1, 1);
    private readonly string _cachePath;
    private readonly object _lock = new();
    private List<GameEntry> _games = [];
    private Dictionary<string, SteamMetaCache> _metaCache = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, SteamArtSet> _art = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _titleToSteamId = new(StringComparer.OrdinalIgnoreCase); // "" = searched, no match
    private const string SteamCdn = "https://shared.fastly.steamstatic.com/store_item_assets/";
    private static readonly string? SteamRoot = ReadSteamRoot();
    public static string? SteamLibraryCacheDir =>
        SteamRoot != null && Directory.Exists(Path.Combine(SteamRoot, "appcache", "librarycache"))
            ? Path.Combine(SteamRoot, "appcache", "librarycache") : null;
    private readonly ConcurrentDictionary<string, (string Status, string Note)> _patchCache = new(StringComparer.OrdinalIgnoreCase);


    private static readonly Dictionary<string, (double Main, double Complete)> CuratedHltbByAppId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1113000"] = (69, 138),   // Persona 4 Golden
        ["1687950"] = (101, 145),  // Persona 5 Royal
        ["2161700"] = (65, 92),    // Persona 3 Reload
        ["2679460"] = (65, 108),   // Metaphor: ReFantazio
        ["787480"] = (60, 82),     // Phoenix Wright: Ace Attorney Trilogy
        ["1778820"] = (55, 76),    // Apollo Justice: Ace Attorney Trilogy
        ["1158850"] = (38, 49),    // The Great Ace Attorney Chronicles
        ["413410"] = (24, 52),     // Danganronpa: Trigger Happy Havoc
        ["413420"] = (32, 68),     // Danganronpa 2
        ["567640"] = (36, 85),     // Danganronpa V3
        ["1462040"] = (37, 87),    // Final Fantasy VII Remake Intergrade
        ["2909400"] = (48, 125),   // Final Fantasy VII Rebirth
        ["359870"] = (46, 118),    // FFX / X-2 HD Remaster
        ["2515020"] = (37, 77),    // Final Fantasy XVI
        ["1295510"] = (56, 114),   // Dragon Quest XI S
        ["1971650"] = (55, 102),   // Octopath Traveler II
        ["1245620"] = (60, 135),   // Elden Ring
        ["1086940"] = (68, 162),   // Baldur's Gate 3
        ["1091500"] = (25, 104),   // Cyberpunk 2077
        ["367520"] = (27, 64),     // Hollow Knight
        ["1145360"] = (22, 95),    // Hades
        ["413150"] = (53, 166),    // Stardew Valley
        ["1868140"] = (24, 42),    // Dave the Diver
        ["2379780"] = (7, 130),    // Balatro
        ["504230"] = (8, 38),      // Celeste
        ["391540"] = (7, 21),      // Undertale
        ["292030"] = (51, 173),    // The Witcher 3
        ["582010"] = (48, 420),    // Monster Hunter: World
        ["1446780"] = (24, 165),   // Monster Hunter Rise
        ["1604030"] = (18, 48),    // V Rising
        ["2138330"] = (50, 95),    // Like a Dragon: Infinite Wealth
        ["1235140"] = (45, 98),    // Yakuza: Like a Dragon
        ["538680"] = (58, 92),     // Trails of Cold Steel
        ["2138610"] = (62, 95),    // Trails through Daybreak
    };

    private static readonly (string Keyword, double Main, double Complete)[] CuratedHltbByKeyword =
    [
        ("페르소나 4", 69, 138), ("persona 4", 69, 138),
        ("페르소나 5", 101, 145), ("persona 5", 101, 145),
        ("페르소나 3", 65, 92), ("persona 3", 65, 92),
        ("메타포", 65, 108), ("metaphor", 65, 108),
        ("역전재판", 55, 76), ("ace attorney", 55, 76),
        ("단간론파", 30, 65), ("danganronpa", 30, 65),
        ("레이튼", 18, 34), ("layton", 18, 34),
        ("파이널 판타지", 42, 96), ("final fantasy", 42, 96),
        ("젤다", 48, 120), ("zelda", 48, 120),
        ("옥토패스", 55, 100), ("octopath", 55, 100),
        ("영웅전설", 58, 92), ("궤적", 58, 92), ("trails", 58, 92),
        ("드래곤 퀘스트", 55, 110), ("dragon quest", 55, 110),
        ("용과 같이", 45, 95), ("yakuza", 45, 95),
        ("엘든 링", 60, 135), ("elden ring", 60, 135),
        ("할로우 나이트", 27, 64), ("hollow knight", 27, 64),
        ("하데스", 22, 95), ("hades", 22, 95),
        ("스타듀 밸리", 53, 166), ("stardew", 53, 166),
        ("발라트로", 7, 130), ("balatro", 7, 130),
        ("데이브 더 다이버", 24, 42), ("dave the diver", 24, 42),
    ];

    private sealed class SteamMetaCache
    {
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Genres { get; set; } = string.Empty;
        public string Developer { get; set; } = string.Empty;
        public string ReleaseDate { get; set; } = string.Empty;
        public string HeaderUrl { get; set; } = string.Empty;
        public bool OfficialKorean { get; set; }
    }

    public GameLibraryService(ConfigService config)
    {
        _config = config;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ezgmhub/" + ToolsAndUpdateService.AppVersion);
        _cachePath = Path.Combine(config.DataDirectory, "game_cache.json");
        LoadCache();
    }

    private void LoadCache()
    {
        try
        {
            if (File.Exists(_cachePath))
            {
                using var stream = File.OpenRead(_cachePath);
                var doc = JsonSerializer.Deserialize<GameCacheFile>(stream, ConfigService.JsonOptions);
                if (doc != null)
                {
                    // A null element (truncated write) threw in ApplyArt below and emptied the whole library.
                    _games = (doc.Games ?? []).Where(g => g != null && !string.IsNullOrEmpty(g.Id)).ToList();
                    _metaCache = new(doc.SteamMeta ?? [], StringComparer.OrdinalIgnoreCase);
                    _art = new(doc.SteamArt ?? [], StringComparer.OrdinalIgnoreCase);
                    _titleToSteamId = new(doc.TitleMatches ?? [], StringComparer.OrdinalIgnoreCase);
                    // v2.1 cached plain CDN paths that 404 for newer games; rebuild from what we know now.
                    foreach (var g in _games) ApplyArt(g);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("GameLibrary", $"LoadCache failed: {ex.Message}");
        }
    }

    private void SaveCache()
    {
        try
        {
            var doc = new GameCacheFile { Games = _games, SteamMeta = _metaCache, SteamArt = _art, TitleMatches = _titleToSteamId };
            ConfigService.WriteAtomic(_cachePath, stream => JsonSerializer.Serialize(stream, doc, ConfigService.CompactJsonOptions));
        }
        catch (Exception ex) { AppLogger.Warn("GameLibrary", $"SaveCache failed: {ex.Message}"); }
    }

    private sealed class GameCacheFile
    {
        public List<GameEntry> Games { get; set; } = [];
        public Dictionary<string, SteamMetaCache> SteamMeta { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, SteamArtSet> SteamArt { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> TitleMatches { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class SteamArtSet
    {
        public string Cover { get; set; } = string.Empty;
        public string Hero { get; set; } = string.Empty;
        public string Header { get; set; } = string.Empty;
        public string Capsule { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string FetchedUtc { get; set; } = string.Empty;
        /// <summary>Bump when the asset preference changes so cached entries are fetched again.</summary>
        public int Schema { get; set; }
    }

    private const int ArtSchema = 2; // 2 = prefer 1x capsule / hero

    public List<GameEntry> GetGames()
    {
        lock (_lock)
        {
            foreach (var g in _games)
            {
                if (_config.Current.PerGameProfiles.TryGetValue(g.Id, out var prof))
                {
                    g.PlayTimeSeconds = prof.PlayTimeSeconds;
                    g.LastPlayedUtc = prof.LastPlayedUtc;
                    EnrichDerivedFields(g, prof);
                }
                else
                {
                    EnrichDerivedFields(g, null);
                }
                ApplyArt(g);
                ApplyCustomArt(g, prof);
                if (string.IsNullOrEmpty(g.CoverUrl)) g.IconUrl = IconArtFor(g);
                // the store name is kept apart so clearing a rename brings it back
                if (g.StoreTitle.Length == 0) g.StoreTitle = g.Title;
                var custom = prof?.CustomTitle;
                g.Title = string.IsNullOrWhiteSpace(custom) ? g.StoreTitle : custom.Trim();
            }
            return _games
                .OrderByDescending(g => _config.Current.PerGameProfiles.TryGetValue(g.Id, out var p) && p.Pinned)
                .ThenByDescending(g => g.LastPlayedUtc ?? "")
                .ThenBy(g => g.Title)
                .ToList();
        }
    }

    // "" = no icon could be read; kept so a missing file is not probed on every library refresh
    private readonly ConcurrentDictionary<string, string> _iconArt = new(StringComparer.OrdinalIgnoreCase);

    private string IconArtFor(GameEntry g)
    {
        string from = g.LaunchUri.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase) ? g.LaunchUri : g.ExePath;
        if (string.IsNullOrEmpty(from)) return "";
        return _iconArt.GetOrAdd(from, path =>
        {
            Directory.CreateDirectory(ArtDirectory);
            string name = "icon_" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..16] + ".png";
            string file = Path.Combine(ArtDirectory, name);
            return File.Exists(file) || Native.ShellIcon.SavePng(path, file) ? "https://art.local/" + name : "";
        });
    }

    public static (string Filter, string Reason) RecommendUpscaleFilter(string title, string originalTitle, string genres)
    {
        string text = $"{title} {originalTitle} {genres}".ToLowerInvariant();
        if (text.Contains("pixel") || text.Contains("도트") || text.Contains("픽셀") ||
            text.Contains("stardew") || text.Contains("celeste") || text.Contains("undertale") ||
            text.Contains("terraria") || text.Contains("balatro") || text.Contains("vampire survivors") ||
            text.Contains("octopath") || text.Contains("옥토패스") || text.Contains("레트로") || text.Contains("retro"))
        {
            return ("Nearest", "픽셀·도트 아트의 선명한 경계 유지");
        }
        if (text.Contains("persona") || text.Contains("페르소나") ||
            text.Contains("ace attorney") || text.Contains("역전재판") ||
            text.Contains("danganronpa") || text.Contains("단간론파") ||
            text.Contains("metaphor") || text.Contains("메타포") ||
            text.Contains("trails") || text.Contains("영웅전설") || text.Contains("궤적") ||
            text.Contains("visual novel") || text.Contains("비주얼") ||
            text.Contains("anime") || text.Contains("애니") ||
            text.Contains("jrpg") || text.Contains("hollow knight") || text.Contains("hades") ||
            text.Contains("레이튼") || text.Contains("추리") || text.Contains("어드벤처"))
        {
            return ("Anime4K", "2D 일러스트·애니풍 윤곽선과 대사 가독성 향상");
        }
        return ("FSR", "3D 게임 720p→1200p 프레임 확보 및 샤프닝");
    }

    public static (double? Main, double? Complete) LookupHltb(string? appId, string title, string originalTitle, GameProfile? prof)
    {
        if (prof?.HltbMainHours.HasValue == true)
            return (prof.HltbMainHours, prof.HltbCompleteHours ?? prof.HltbMainHours);
        if (!string.IsNullOrWhiteSpace(appId) && CuratedHltbByAppId.TryGetValue(appId, out var h1))
            return (h1.Main, h1.Complete);
        string combined = $"{title} {originalTitle}".ToLowerInvariant();
        foreach (var (kw, m, c) in CuratedHltbByKeyword)
        {
            if (combined.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return (m, c);
        }
        return (null, null);
    }

    private void EnrichDerivedFields(GameEntry g, GameProfile? prof)
    {
        if (string.IsNullOrWhiteSpace(g.InstallDir) && !string.IsNullOrWhiteSpace(g.ExePath))
            g.InstallDir = Path.GetDirectoryName(g.ExePath) ?? string.Empty;

        var (hltbMain, hltbComp) = LookupHltb(g.AppId, g.Title, g.OriginalTitle, prof);
        g.HltbMainHours = hltbMain;
        g.HltbCompleteHours = hltbComp;

        var (recFilter, recReason) = RecommendUpscaleFilter(g.Title, g.OriginalTitle, g.Genres);
        g.RecommendedFilter = !string.IsNullOrWhiteSpace(prof?.RecommendedUpscaleFilter) ? prof.RecommendedUpscaleFilter! : recFilter;
        g.RecommendedFilterReason = recReason;

        if (!string.IsNullOrWhiteSpace(g.AppId) && _metaCache.TryGetValue(g.AppId, out var meta) && meta.OfficialKorean)
        {
            g.KoreanPatchStatus = "official";
            g.KoreanPatchNote = "Steam 공식 한국어 지원";
        }
        else if (g.KoreanPatchStatus == "unknown" || string.IsNullOrEmpty(g.KoreanPatchStatus))
        {
            if (!string.IsNullOrWhiteSpace(g.InstallDir) && _patchCache.TryGetValue(g.InstallDir, out var cachedPatch))
            {
                g.KoreanPatchStatus = cachedPatch.Status;
                g.KoreanPatchNote = cachedPatch.Note;
            }
            else
            {
                var (st, note) = DetectLocalKoreanPatch(g.InstallDir);
                g.KoreanPatchStatus = st;
                g.KoreanPatchNote = note;
                if (!string.IsNullOrWhiteSpace(g.InstallDir))
                    _patchCache[g.InstallDir] = (st, note);
            }
        }
    }

    private static (string Status, string Note) DetectLocalKoreanPatch(string installDir)
    {
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            return ("none", "공식/패치 미감지");
        try
        {
            var hits = Directory.EnumerateFileSystemEntries(installDir, "*", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .ToList();

            foreach (var sub in Directory.GetDirectories(installDir).Take(12))
            {
                hits.AddRange(Directory.EnumerateFileSystemEntries(sub, "*", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Take(25)!);
            }

            foreach (var name in hits)
            {
                if (PatchMarkers.Any(m => name!.Contains(m, StringComparison.OrdinalIgnoreCase)))
                    return ("user_patch", $"한글 패치 파일 있음 ({name})");
            }
            if (HasOfficialKoreanResources(installDir))
                return ("official", "게임 폴더에 한국어 리소스 있음");
        }
        catch { }
        return ("none", "공식/패치 미감지");
    }

    public bool OpenInstallFolder(string gameId)
    {
        GameEntry? game;
        lock (_lock) { game = _games.FirstOrDefault(g => g.Id == gameId); }
        if (game == null) return false;
        string dir = !string.IsNullOrWhiteSpace(game.InstallDir)
            ? game.InstallDir
            : (!string.IsNullOrWhiteSpace(game.ExePath) ? Path.GetDirectoryName(game.ExePath) ?? "" : "");
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    public GameEntry? MatchProcess(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return null;
        lock (_lock)
        {
            return _games.FirstOrDefault(g =>
                !string.IsNullOrEmpty(g.ProcessName) &&
                g.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase));
        }
    }

    public async Task<List<GameEntry>> ScanAllAsync(bool enrichKoreanMetadata = true)
    {
        await _scanSem.WaitAsync();
        try
        {
            _patchCache.Clear();
            LocalArtMemo.Clear();
            LocalLogoMemo.Clear();
            List<GameEntry> customGames;
            lock (_lock)
            {
                customGames = _games.Where(g => g.Source == "custom").ToList();
            }

            var discovered = new List<GameEntry>();
            discovered.AddRange(ScanSteamGames());
            discovered.AddRange(ScanEpicGames());
            if (enrichKoreanMetadata) discovered.AddRange(ScanOtherLaunchers()); // Xbox scan is slower; skip on the fast first pass
            else
            {
                List<GameEntry> previous;
                lock (_lock) previous = _games.Where(g => g.Source is "gog" or "ubisoft" or "ea" or "battlenet" or "xbox").ToList();
                discovered.AddRange(previous);
            }

            foreach (var cg in customGames)
            {
                if (!discovered.Any(d => d.Id == cg.Id))
                    discovered.Add(cg);
            }

            foreach (var g in discovered) ApplyArt(g);
            if (enrichKoreanMetadata)
            {
                try { await ResolveArtAsync(discovered); }
                catch (Exception ex) { AppLogger.Warn("GameLibrary", $"Art resolve failed: {ex.Message}"); }

                // Epic / Xbox / folder games matched to a Steam app by title get its Korean blurb too (they used to show none).
                foreach (var g in discovered)
                {
                    if (await DescriptionForAsync(g) is not { } cached) continue;
                    // a store or folder name is the user's own; only Steam games take Steam's (Korean) name
                    ApplySteamMeta(g, cached, keepTitle: g.Source != "steam");
                }
            }

            discovered = discovered.GroupBy(g => g.Id).Select(x => x.First()).ToList();
            lock (_lock)
            {
                _games = discovered;
                SaveCache();
            }
            _pidMatch.Clear(); // install folders may have changed; cached "no match" answers are stale
            FillSizes(discovered);
            return GetGames();
        }
        finally
        {
            _scanSem.Release();
        }
    }

    private List<GameEntry> ScanSteamGames()
    {
        var list = new List<GameEntry>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steamPath = key?.GetValue("SteamPath")?.ToString()?.Replace('/', '\\');
            if (string.IsNullOrEmpty(steamPath) || !Directory.Exists(steamPath)) return list;

            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
            var libVdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(libVdf))
            {
                var txt = File.ReadAllText(libVdf);
                foreach (Match m in Regex.Matches(txt, @"""path""\s+""([^""]+)"""))
                {
                    var p = m.Groups[1].Value.Replace(@"\\", @"\");
                    if (Directory.Exists(p)) libraries.Add(p);
                }
            }

            foreach (var lib in libraries)
            {
                var appsDir = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(appsDir)) continue;
                foreach (var acf in Directory.GetFiles(appsDir, "appmanifest_*.acf"))
                {
                    try
                    {
                        var content = File.ReadAllText(acf);
                        var appId = Regex.Match(content, @"""appid""\s+""(\d+)""").Groups[1].Value;
                        var name = Regex.Match(content, @"""name""\s+""([^""]+)""").Groups[1].Value;
                        var installDir = Regex.Match(content, @"""installdir""\s+""([^""]+)""").Groups[1].Value;
                        long.TryParse(Regex.Match(content, @"""SizeOnDisk""\s+""(\d+)""").Groups[1].Value, out long sizeOnDisk);
                        if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(name)) continue;
                        if (appId == "228980") continue; // Steamworks Common Redistributables

                        var fullDir = Path.Combine(appsDir, "common", installDir);
                        var exe = FindPrimaryExe(fullDir);
                        list.Add(new GameEntry
                        {
                            Id = $"steam:{appId}",
                            Source = "steam",
                            AppId = appId,
                            Title = name,
                            OriginalTitle = name,
                            ExePath = exe ?? string.Empty,
                            InstallDir = Directory.Exists(fullDir) ? fullDir : (exe != null ? Path.GetDirectoryName(exe) ?? string.Empty : string.Empty),
                            ProcessName = exe != null ? Path.GetFileNameWithoutExtension(exe) : string.Empty,
                            LaunchUri = $"steam://rungameid/{appId}",
                            SizeBytes = sizeOnDisk
                        });
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("GameLibrary", $"Steam scan error: {ex.Message}");
        }
        return list;
    }

    private List<GameEntry> ScanEpicGames()
    {
        var list = new List<GameEntry>();
        try
        {
            var manifestDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(manifestDir)) return list;

            foreach (var file in Directory.GetFiles(manifestDir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var root = doc.RootElement;
                    string name = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() ?? "" : "";
                    string appName = root.TryGetProperty("AppName", out var an) ? an.GetString() ?? "" : "";
                    string loc = root.TryGetProperty("InstallLocation", out var il) ? il.GetString() ?? "" : "";
                    string exeRel = root.TryGetProperty("LaunchExecutable", out var le) ? le.GetString() ?? "" : "";
                    if (string.IsNullOrEmpty(name)) continue;

                    string fullExe = !string.IsNullOrEmpty(loc) && !string.IsNullOrEmpty(exeRel)
                        ? Path.Combine(loc, exeRel)
                        : string.Empty;

                    list.Add(new GameEntry
                    {
                        Id = $"epic:{appName}",
                        Source = "epic",
                        AppId = appName,
                        Title = name,
                        OriginalTitle = name,
                        ExePath = fullExe,
                        InstallDir = Directory.Exists(loc) ? loc : string.Empty,
                        ProcessName = !string.IsNullOrEmpty(fullExe) ? Path.GetFileNameWithoutExtension(fullExe) : string.Empty,
                        LaunchUri = $"com.epicgames.launcher://apps/{appName}?action=launch&silent=true"
                    });
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    public async Task<List<GameEntry>> SearchKoreanCatalogAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var results = await QuerySteamStoreSearchAsync(query);

        // Steam storesearch does not index Hangul terms directly; translate Korean title -> English and re-query with l=korean&cc=KR
        if (results.Count == 0 && Regex.IsMatch(query, @"[\uAC00-\uD7AF]"))
        {
            var enQuery = await TranslateQueryToEnglishAsync(query);
            if (!string.IsNullOrWhiteSpace(enQuery) && !enQuery.Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                results = await QuerySteamStoreSearchAsync(enQuery);
            }
        }
        return results;
    }

    private async Task<List<GameEntry>> QuerySteamStoreSearchAsync(string term)
    {
        var results = new List<GameEntry>();
        try
        {
            var steamLang = LocalizationService.Pick("english&cc=US", "korean&cc=KR");
            var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(term)}&l={steamLang}";
            var json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items)) return results;

            foreach (var item in items.EnumerateArray().Take(12))
            {
                int id = item.TryGetProperty("id", out var idEl) ? idEl.GetInt32() : 0;
                string name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                string tinyImg = item.TryGetProperty("tiny_image", out var iEl) ? iEl.GetString() ?? "" : "";
                if (id <= 0 || string.IsNullOrEmpty(name)) continue;

                var hit = new GameEntry
                {
                    Id = $"steam:{id}",
                    Source = "steam_search",
                    AppId = id.ToString(),
                    Title = name,
                    OriginalTitle = name
                };
                ApplyArt(hit);
                if (!string.IsNullOrEmpty(tinyImg)) hit.HeaderUrl = tinyImg; // always valid, unlike guessed paths
                results.Add(hit);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("GameLibrary", $"Korean catalog search failed: {ex.Message}");
        }
        return results;
    }

    private async Task<string?> TranslateQueryToEnglishAsync(string koQuery)
    {
        try
        {
            var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=ko&tl=en&dt=t&q={Uri.EscapeDataString(koQuery)}";
            var json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var sb = new System.Text.StringBuilder();
            foreach (var seg in doc.RootElement[0].EnumerateArray())
            {
                if (seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                    sb.Append(seg[0].GetString());
            }
            return sb.ToString().Trim();
        }
        catch
        {
            return null;
        }
    }

    private async Task<SteamMetaCache?> FetchSteamKoreanMetaAsync(string appId)
    {
        try
        {
            var steamLang = LocalizationService.Pick("english&cc=US", "korean&cc=KR");
            var url = $"https://store.steampowered.com/api/appdetails?appids={appId}&l={steamLang}";
            var json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty(appId, out var appObj)) return null;
            if (!appObj.TryGetProperty("success", out var okEl) || !okEl.GetBoolean()) return null;
            if (!appObj.TryGetProperty("data", out var data)) return null;

            var genres = new List<string>();
            if (data.TryGetProperty("genres", out var gArr))
            {
                foreach (var g in gArr.EnumerateArray())
                    if (g.TryGetProperty("description", out var desc))
                        genres.Add(desc.GetString() ?? "");
            }

            var devs = new List<string>();
            if (data.TryGetProperty("developers", out var dArr))
            {
                foreach (var d in dArr.EnumerateArray())
                    devs.Add(d.GetString() ?? "");
            }

            string release = "";
            if (data.TryGetProperty("release_date", out var rd) && rd.TryGetProperty("date", out var dStr))
                release = dStr.GetString() ?? "";

            string langs = data.TryGetProperty("supported_languages", out var sl) ? sl.GetString() ?? "" : "";
            bool hasKorean = langs.Contains("한국어", StringComparison.OrdinalIgnoreCase) ||
                             langs.Contains("Korean", StringComparison.OrdinalIgnoreCase);

            return new SteamMetaCache
            {
                Title = data.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                Description = data.TryGetProperty("short_description", out var sd) ? sd.GetString() ?? "" : "",
                Genres = string.Join(" · ", genres.Where(x => !string.IsNullOrWhiteSpace(x))),
                Developer = string.Join(", ", devs.Where(x => !string.IsNullOrWhiteSpace(x))),
                ReleaseDate = release,
                HeaderUrl = data.TryGetProperty("header_image", out var hi) ? hi.GetString() ?? "" : "",
                OfficialKorean = hasKorean
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Steam's Korean store info for an app id, from the cache or fetched once and cached.</summary>
    private async Task<SteamMetaCache?> SteamMetaForAsync(string? appId)
    {
        if (string.IsNullOrEmpty(appId)) return null;
        lock (_lock) if (_metaCache.TryGetValue(appId, out var hit)) return hit;
        var fetched = await FetchSteamKoreanMetaAsync(appId);
        if (fetched != null) lock (_lock) _metaCache[appId] = fetched;
        return fetched;
    }

    /// <summary>Steam's info for the matched app; for games Steam does not sell, the Korean Wikipedia summary.</summary>
    private async Task<SteamMetaCache?> DescriptionForAsync(GameEntry g)
    {
        if (await SteamMetaForAsync(ArtIdFor(g)) is { } steam) return steam;
        if (g.Source is "steam" or "steam_search" || ArtIdFor(g) != null) return null;
        string name = (g.StoreTitle.Length > 0 ? g.StoreTitle : g.Title).Trim();
        if (name.Length < 2) return null;
        string key = "wiki:" + name;
        lock (_lock) if (_metaCache.TryGetValue(key, out var hit)) return hit.Description.Length > 0 ? hit : null;
        try
        {
            using var res = await _http.GetAsync($"https://ko.wikipedia.org/api/rest_v1/page/summary/{Uri.EscapeDataString(name.Replace(' ', '_'))}");
            var meta = new SteamMetaCache();
            if (res.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                string S(string k) => doc.RootElement.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                // only a page that says it is a game: "Control" or "Inside" are ordinary words too
                string text = S("extract");
                if (S("type") == "standard" && text.Contains("게임")) meta.Description = text.Length > 400 ? text[..400] + "…" : text;
            }
            else if (res.StatusCode != System.Net.HttpStatusCode.NotFound) return null; // server trouble: try again later
            lock (_lock) _metaCache[key] = meta;
            return meta.Description.Length > 0 ? meta : null;
        }
        catch { return null; }
    }

    private static void ApplySteamMeta(GameEntry g, SteamMetaCache m, bool keepTitle = false)
    {
        if (!keepTitle && !string.IsNullOrWhiteSpace(m.Title)) { g.Title = m.Title; g.StoreTitle = ""; }
        if (!string.IsNullOrWhiteSpace(m.Description)) g.Description = m.Description;
        if (!string.IsNullOrWhiteSpace(m.Genres)) g.Genres = m.Genres;
        if (!string.IsNullOrWhiteSpace(m.Developer)) g.Developer = m.Developer;
        if (!string.IsNullOrWhiteSpace(m.ReleaseDate)) g.ReleaseDate = m.ReleaseDate;
    }

    public async Task<GameEntry> AddCustomGameAsync(string exePath, string? customTitle = null, string? steamAppIdForArt = null)
    {
        // The id is pasted into Steam API URLs / JSON as a number; anything else broke the art request for every game.
        steamAppIdForArt = steamAppIdForArt?.Trim();
        if (string.IsNullOrEmpty(steamAppIdForArt) || !steamAppIdForArt.All(char.IsAsciiDigit)) steamAppIdForArt = null;
        string title = !string.IsNullOrWhiteSpace(customTitle)
            ? customTitle
            : Path.GetFileNameWithoutExtension(exePath);

        var entry = new GameEntry
        {
            Id = $"custom:{exePath.ToLowerInvariant()}",
            Source = "custom",
            AppId = steamAppIdForArt,
            Title = title,
            OriginalTitle = title,
            ExePath = exePath,
            InstallDir = Path.GetDirectoryName(exePath) ?? string.Empty,
            ProcessName = Path.GetFileNameWithoutExtension(exePath),
            LaunchUri = exePath
        };

        if (!string.IsNullOrWhiteSpace(steamAppIdForArt))
        {
            entry.SteamArtId = steamAppIdForArt;
            var meta = await FetchSteamKoreanMetaAsync(steamAppIdForArt);
            if (meta != null) ApplySteamMeta(entry, meta);
        }
        try { await ResolveArtAsync([entry]); }
        catch { ApplyArt(entry); }
        // no id given: describe it from the Steam app matched for art, or from Wikipedia
        if (string.IsNullOrWhiteSpace(steamAppIdForArt) && await DescriptionForAsync(entry) is { } matched)
            ApplySteamMeta(entry, matched, keepTitle: true);

        lock (_lock)
        {
            _games.RemoveAll(g => g.Id == entry.Id);
            _games.Add(entry);
            SaveCache();
        }
        _pidMatch.Clear(); // a running process may now belong to this game
        return entry;
    }

    public void RemoveGame(string gameId)
    {
        lock (_lock)
        {
            _games.RemoveAll(g => g.Id == gameId);
            SaveCache();
        }
        _pidMatch.Clear();
    }

    public async Task<List<GameEntry>> AddDroppedFilesAsync(IEnumerable<string> rawPaths)
    {
        var added = new List<GameEntry>();
        foreach (var raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw)) continue;
            string resolved = ResolveShortcutIfLnk(raw);
            if (!resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(resolved)) continue;

            string rawName = Path.GetFileNameWithoutExtension(resolved);
            string cleanName = Regex.Replace(rawName, @"[_\-.]+", " ").Trim();
            string? matchedTitle = null;
            string? matchedAppId = null;

            try
            {
                var hits = await SearchKoreanCatalogAsync(cleanName);
                var top = hits.FirstOrDefault();
                if (top != null)
                {
                    matchedTitle = top.Title;
                    matchedAppId = top.AppId;
                }
            }
            catch { }

            var entry = await AddCustomGameAsync(resolved, matchedTitle ?? cleanName, matchedAppId);
            EnrichDerivedFields(entry, null);
            added.Add(entry);
        }
        return added;
    }

    private static string ResolveShortcutIfLnk(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
        try
        {
            var (target, _) = ReadShortcut(path);
            return !string.IsNullOrWhiteSpace(target) ? target : path;
        }
        catch { return path; }
    }

    private static bool TryFocusRunning(GameEntry game)
    {
        if (string.IsNullOrWhiteSpace(game.ProcessName)) return false;
        var procs = Process.GetProcessesByName(game.ProcessName);
        try
        {
            foreach (var p in procs)
            {
                // Same name is not enough ("Launcher", "Game"): the image must be this entry's.
                string? img = QueryImagePath(p.Id);
                if (string.IsNullOrEmpty(img)) continue;
                bool ours = !string.IsNullOrWhiteSpace(game.InstallDir) && game.InstallDir.Length > 3
                    ? img.StartsWith(game.InstallDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
                    : string.Equals(img, game.ExePath, StringComparison.OrdinalIgnoreCase);
                if (!ours) continue;
                IntPtr h = Native.Win32Interop.FindMainWindow(p.Id);
                if (h == IntPtr.Zero) continue;
                if (Native.Win32Interop.IsIconic(h)) Native.Win32Interop.ShowWindow(h, 9); // SW_RESTORE
                Native.Win32Interop.ForceForeground(h);
                AppLogger.Info("GameLibrary", $"LaunchGame: {game.Id} already running, brought to front");
                return true;
            }
        }
        finally { foreach (var p in procs) p.Dispose(); }
        return false;
    }

    public bool LaunchGame(string gameId)
    {
        GameEntry? game;
        lock (_lock) { game = _games.FirstOrDefault(g => g.Id == gameId); }
        if (game == null) return false;

        try
        {
            // Pressing the tile of a game that is still running (back from Home) started a second copy of games
            // launched by exe; bring the running one to the front instead.
            if (TryFocusRunning(game)) return true;

            _config.Current.PerGameProfiles.TryGetValue(gameId, out var existingProf);
            string args = existingProf?.LaunchArgs?.Trim() ?? string.Empty;
            if (existingProf?.ForceBorderlessWindowed == true &&
                !args.Contains("-windowed", StringComparison.OrdinalIgnoreCase) &&
                !args.Contains("-popupwindow", StringComparison.OrdinalIgnoreCase))
            {
                args = string.IsNullOrEmpty(args) ? "-windowed -noborder" : $"{args} -windowed -noborder";
            }

            if (existingProf != null && !string.IsNullOrWhiteSpace(existingProf.RecommendedUpscaleFilter))
            {
                _config.Update(c => c.Upscaler.Filter = existingProf.RecommendedUpscaleFilter!);
            }

            // Process objects hold a handle to the game until disposed; we never use them after the launch.
            if (!string.IsNullOrEmpty(game.LaunchUri) && game.LaunchUri.StartsWith("steam://rungameid/", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args) && !string.IsNullOrWhiteSpace(game.AppId))
            {
                string steamArgsUri = $"steam://run/{game.AppId}//{Uri.EscapeDataString(args)}";
                using var p = Process.Start(new ProcessStartInfo(steamArgsUri) { UseShellExecute = true });
            }
            else if (!string.IsNullOrEmpty(game.LaunchUri) && !game.LaunchUri.Equals(game.ExePath, StringComparison.OrdinalIgnoreCase))
            {
                using var p = Process.Start(new ProcessStartInfo(game.LaunchUri) { UseShellExecute = true });
            }
            else
            {
                string exe = !string.IsNullOrEmpty(game.ExePath) ? game.ExePath : game.LaunchUri;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                {
                    AppLogger.Warn("GameLibrary", $"LaunchGame: executable missing for {gameId} ({exe})");
                    return false;
                }
                using var p = Process.Start(new ProcessStartInfo(exe)
                {
                    Arguments = args,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty,
                    UseShellExecute = true
                });
            }

            _config.Update(c =>
            {
                if (!c.PerGameProfiles.TryGetValue(gameId, out var prof))
                {
                    prof = new GameProfile();
                    c.PerGameProfiles[gameId] = prof;
                }
                prof.LastPlayedUtc = DateTime.UtcNow.ToString("O");
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("GameLibrary", $"LaunchGame failed for {gameId}", ex);
            return false;
        }
    }


    // ───────────────────────────── Cover art ─────────────────────────────
    //
    // Since 2024 Steam serves art for newer games from hashed paths
    // (steam/apps/<id>/<sha1>/library_600x900.jpg); the plain path 404s, which is why covers went missing.
    // Order of preference: Steam client's local library cache → IStoreBrowseService asset paths → plain CDN path.

    private static string? ReadSteamRoot()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var p = key?.GetValue("SteamPath")?.ToString()?.Replace('/', '\\');
            return !string.IsNullOrEmpty(p) && Directory.Exists(p) ? p : null;
        }
        catch { return null; }
    }

    private static string? ArtIdFor(GameEntry g)
    {
        if (!string.IsNullOrEmpty(g.SteamArtId)) return g.SteamArtId;
        if (g.Source is "steam" or "steam_search" && !string.IsNullOrEmpty(g.AppId)) return g.AppId;
        if (g.Source == "custom" && g.AppId != null && g.AppId.All(char.IsDigit) && g.AppId.Length > 0) return g.AppId;
        return null;
    }

    private void ApplyArt(GameEntry g)
    {
        var id = ArtIdFor(g);
        if (id == null) return;
        var local = FindLocalArt(id);
        _art.TryGetValue(id, out var remote);
        string Plain(string file) => $"{SteamCdn}steam/apps/{id}/{file}";
        string Pick(string? a, string? b, string c) => !string.IsNullOrEmpty(a) ? a : !string.IsNullOrEmpty(b) ? b : c;
        g.CoverUrl = Pick(local.Cover, remote?.Cover, Plain("library_600x900.jpg"));
        g.HeroUrl = Pick(local.Hero, remote?.Hero, Plain("library_hero.jpg"));
        g.HeaderUrl = Pick(local.Header, remote?.Header, Plain("header.jpg"));
        g.LogoUrl = FindLocalLogo(id) ?? Plain("logo.png");
    }

    private static readonly ConcurrentDictionary<string, (string? Cover, string? Hero, string? Header)> LocalArtMemo = new();
    private static readonly ConcurrentDictionary<string, string?> LocalLogoMemo = new();

    private static (string? Cover, string? Hero, string? Header) FindLocalArt(string appId) =>
        LocalArtMemo.GetOrAdd(appId, FindLocalArtUncached);

    private static (string? Cover, string? Hero, string? Header) FindLocalArtUncached(string appId)
    {
        var cache = SteamLibraryCacheDir;
        if (cache == null) return (null, null, null);
        try
        {
            string? Find(params string[] names)
            {
                // New client: librarycache/<id>/[<hash>/]name.jpg ; old client: librarycache/<id>_name.jpg
                var dir = Path.Combine(cache, appId);
                if (Directory.Exists(dir))
                {
                    foreach (var n in names)
                    {
                        var hit = Directory.EnumerateFiles(dir, n, SearchOption.AllDirectories).FirstOrDefault();
                        if (hit != null) return ToLocalUrl(cache, hit);
                    }
                }
                foreach (var n in names)
                {
                    var flat = Path.Combine(cache, $"{appId}_{n}");
                    if (File.Exists(flat)) return ToLocalUrl(cache, flat);
                }
                return null;
            }
            return (Find("library_600x900.jpg", "library_capsule.jpg"), Find("library_hero.jpg"), Find("header.jpg"));
        }
        catch { return (null, null, null); }
    }

    private static string ToLocalUrl(string root, string file)
    {
        var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
        return "https://steamcache.local/" + string.Join('/', rel.Split('/').Select(Uri.EscapeDataString));
    }

    private async Task ResolveArtAsync(List<GameEntry> games)
    {
        // 1) Games from any other launcher (Epic, Xbox, Battle.net, EA, Ubisoft, GOG, added by hand): find the Steam
        //    app with the same title so they get art, a description and achievements too.
        foreach (var g in games.Where(g => ArtIdFor(g) == null && g.Source is not ("steam" or "steam_search")))
        {
            string key = NormalizeTitle(g.OriginalTitle.Length > 0 ? g.OriginalTitle : g.Title);
            if (key.Length < 2) continue;
            string? sid;
            lock (_lock) _titleToSteamId.TryGetValue(key, out sid);
            if (sid == null)
            {
                var found = await MatchSteamIdByTitleAsync(g.OriginalTitle.Length > 0 ? g.OriginalTitle : g.Title);
                if (found == null) continue; // search failed: ask again next time
                sid = found;
                lock (_lock) _titleToSteamId[key] = sid;
            }
            if (sid.Length > 0) g.SteamArtId = sid;
        }

        // 2) Ask Steam for the real (hashed) asset paths, 40 apps per request, refreshed every 14 days.
        var need = games.Select(ArtIdFor).OfType<string>().Distinct()
            .Where(id =>
            {
                lock (_lock)
                {
                    return !_art.TryGetValue(id, out var a) || a.Schema != ArtSchema ||
                           !DateTime.TryParse(a.FetchedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ||
                           (DateTime.UtcNow - t).TotalDays > 14;
                }
            })
            .ToList();

        foreach (var chunk in need.Chunk(40))
        {
            var ids = string.Join(",", chunk.Select(i => $"{{\"appid\":{i}}}"));
            var sLang = LocalizationService.Pick("english", "koreana");
            var sCc = LocalizationService.Pick("US", "KR");
            var input = $"{{\"ids\":[{ids}],\"context\":{{\"language\":\"{sLang}\",\"country_code\":\"{sCc}\"}},\"data_request\":{{\"include_assets\":true}}}}";
            var url = "https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(input);
            string json;
            try { json = await _http.GetStringAsync(url); }
            catch (Exception ex)
            {
                AppLogger.Warn("GameLibrary", $"GetItems failed: {ex.Message}");
                break;
            }

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("response", out var resp) || !resp.TryGetProperty("store_items", out var items)) continue;
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("appid", out var idEl)) continue;
                string id = idEl.GetInt64().ToString();
                var set = new SteamArtSet { FetchedUtc = DateTime.UtcNow.ToString("O"), Schema = ArtSchema };
                if (item.TryGetProperty("name", out var nm)) set.Name = nm.GetString() ?? "";
                if (item.TryGetProperty("assets", out var assets) &&
                    assets.TryGetProperty("asset_url_format", out var fmtEl))
                {
                    string fmt = fmtEl.GetString() ?? "";
                    string? Asset(params string[] keys)
                    {
                        foreach (var k in keys)
                            if (assets.TryGetProperty(k, out var v) && v.GetString() is { Length: > 0 } f)
                                return SteamCdn + fmt.Replace("${FILENAME}", f);
                        return null;
                    }
                    set.Cover = Asset("library_capsule", "library_capsule_2x") ?? ""; // 1x: 600x900 is plenty for a tile and decodes 4x smaller
                    set.Hero = Asset("library_hero", "library_hero_2x", "page_background") ?? "";
                    set.Header = Asset("header", "header_2x", "main_capsule") ?? "";
                    set.Capsule = Asset("main_capsule", "header") ?? "";
                    // Some apps have no library capsule; the header still beats a blank tile.
                    if (set.Cover.Length == 0) set.Cover = set.Capsule.Length > 0 ? set.Capsule : set.Header;
                    if (set.Hero.Length == 0) set.Hero = set.Capsule;
                }
                lock (_lock) _art[id] = set;
            }
        }

        foreach (var g in games) ApplyArt(g);
    }

    private async Task<string?> MatchSteamIdByTitleAsync(string title)
    {
        try
        {
            var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(title)}&l=english&cc=US";
            var json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items)) return "";
            string want = NormalizeTitle(title);
            string? loose = null;
            foreach (var item in items.EnumerateArray())
            {
                string name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                string id = item.TryGetProperty("id", out var i) ? i.GetInt64().ToString() : "";
                if (id.Length == 0) continue;
                string norm = NormalizeTitle(name);
                if (norm == want) return id;
                if (loose == null && want.Length >= 5 && (norm.StartsWith(want) || want.StartsWith(norm))) loose = id;
            }
            return loose ?? ""; // "" = searched, no such game; null = the search itself failed
        }
        catch { return null; }
    }

    private static string NormalizeTitle(string t) =>
        Regex.Replace(t.ToLowerInvariant().Replace("&", "and"), @"[^\p{L}\p{Nd}]+", "");

    private static string? FindPrimaryExe(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        try
        {
            var exes = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                .Where(f => !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase) &&
                            !Path.GetFileName(f).Contains("crash", StringComparison.OrdinalIgnoreCase) &&
                            !Path.GetFileName(f).Contains("redist", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => new FileInfo(f).Length)
                .ToList();
            return exes.FirstOrDefault();
        }
        catch { return null; }
    }

    public void Dispose()
    {
        DisposeExtras();
        _http.Dispose();
        _scanSem.Dispose();
    }
}

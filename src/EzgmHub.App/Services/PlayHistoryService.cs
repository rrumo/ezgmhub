using System.Text.Json;
using System.Text.RegularExpressions;
using EzgmHub.Models;
using Microsoft.Win32;

namespace EzgmHub.Services;

/// <summary>
/// Feature #6: Tracks real per-day & per-game play time, streak days, and generates Console Play Recap stats.
/// Also imports existing Steam localconfig playtime on scan.
/// </summary>
public sealed class PlayHistoryService : IDisposable
{
    private readonly ConfigService _config;
    private readonly GameLibraryService _library;
    private readonly HardwareTelemetryService _telemetry;
    private readonly string _historyPath;
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;

    private HistoryFile _data = new();

    private sealed class HistoryFile
    {
        public Dictionary<string, int> DailyMinutes { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> GameMinutes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public PlayHistoryService(ConfigService config, GameLibraryService library, HardwareTelemetryService telemetry)
    {
        _config = config;
        _library = library;
        _telemetry = telemetry;
        _historyPath = Path.Combine(config.DataDirectory, "play_history.json");
        Load();
        // Reads (often multi-MB) localconfig.vdf files and saves with fsync: off the startup path.
        _ = Task.Run(ImportSteamLocalPlaytimes);
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => TrackLoopAsync(_cts.Token));
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_historyPath))
            {
                var parsed = JsonSerializer.Deserialize<HistoryFile>(File.ReadAllText(_historyPath), ConfigService.JsonOptions);
                if (parsed != null)
                {
                    parsed.DailyMinutes ??= [];
                    parsed.GameMinutes = new(parsed.GameMinutes ?? [], StringComparer.OrdinalIgnoreCase);
                    _data = parsed;
                }
            }
        }
        catch { }
    }

    private void Save()
    {
        try
        {
            ConfigService.WriteAtomic(_historyPath, JsonSerializer.Serialize(_data, ConfigService.JsonOptions));
        }
        catch (Exception ex) { AppLogger.Warn("PlayHistory", $"Save failed: {ex.Message}"); }
    }

    public void RecordMinutes(string gameId, int minutes, string? dateKey = null)
    {
        if (minutes <= 0) return;
        string day = dateKey ?? DateTime.Now.ToString("yyyy-MM-dd");
        lock (_lock)
        {
            _data.DailyMinutes[day] = _data.DailyMinutes.GetValueOrDefault(day) + minutes;
            if (!string.IsNullOrWhiteSpace(gameId))
                _data.GameMinutes[gameId] = _data.GameMinutes.GetValueOrDefault(gameId) + minutes;
            Save();
        }
    }

    public PlayStatsSummary GetSummary(List<GameEntry> games)
    {
        lock (_lock)
        {
            var today = DateTime.Today;
            var daily7 = new List<PlayDayRecord>(7);
            int total7 = 0;
            for (int i = 6; i >= 0; i--)
            {
                var d = today.AddDays(-i);
                string key = d.ToString("yyyy-MM-dd");
                int mins = _data.DailyMinutes.GetValueOrDefault(key);
                total7 += mins;
                daily7.Add(new PlayDayRecord
                {
                    DateKey = key,
                    Label = d.ToString("MM/dd"),
                    Minutes = mins
                });
            }

            // Compute streak
            int streak = 0;
            for (int i = 0; i < 365; i++)
            {
                string key = today.AddDays(-i).ToString("yyyy-MM-dd");
                if (_data.DailyMinutes.GetValueOrDefault(key) > 0) streak++;
                else if (i > 0) break;
            }

            // Merge tracked minutes + Steam/profile playTimeSeconds
            var mergedGames = new List<TopPlayedGameItem>();
            var genreWeights = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var g in games)
            {
                int histMins = _data.GameMinutes.GetValueOrDefault(g.Id);
                int profMins = (int)(g.PlayTimeSeconds / 60);
                int mins = Math.Max(histMins, profMins);
                if (mins > 0)
                {
                    mergedGames.Add(new TopPlayedGameItem
                    {
                        Id = g.Id,
                        Title = g.Title,
                        CoverUrl = !string.IsNullOrEmpty(g.CoverUrl) ? g.CoverUrl : g.HeaderUrl,
                        Genres = g.Genres,
                        Minutes = mins
                    });

                    if (!string.IsNullOrWhiteSpace(g.Genres))
                    {
                        foreach (var part in g.Genres.Split('·', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                            genreWeights[part] = genreWeights.GetValueOrDefault(part) + mins;
                    }
                }
            }

            var top5 = mergedGames.OrderByDescending(x => x.Minutes).Take(5).ToList();
            int totalAll = Math.Max(_data.DailyMinutes.Values.Sum(), mergedGames.Sum(x => x.Minutes));
            string favGenre = genreWeights.Count > 0
                ? genreWeights.OrderByDescending(kv => kv.Value).First().Key
                : "아직 집계 중";

            return new PlayStatsSummary
            {
                TotalMinutesAllTime = totalAll,
                TotalMinutes7Days = total7,
                StreakDays = streak,
                FavoriteGenre = favGenre,
                MostPlayedTitle = top5.FirstOrDefault()?.Title ?? "아직 플레이 기록 없음",
                Daily7Days = daily7,
                TopGames = top5
            };
        }
    }

    private async Task TrackLoopAsync(CancellationToken ct)
    {
        int secAcc = 0;
        string? lastGameId = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Read the foreground now: the telemetry snapshot can be 5 s old while everything is hidden, and pairing
                // a stale process name with the current pid kept counting a game that had already closed.
                var (fgName, fgPid) = Native.Win32Interop.GetForegroundProcess();
                var matched = fgPid > 0 && fgPid != Environment.ProcessId ? _library.MatchProcess(fgName, fgPid) : null;
                if (matched != null)
                {
                    if (lastGameId != matched.Id)
                    {
                        lastGameId = matched.Id;
                        secAcc = 0;
                    }
                    secAcc += 5;
                    if (secAcc >= 60)
                    {
                        secAcc -= 60;
                        RecordMinutes(matched.Id, 1);
                        _config.Update(c =>
                        {
                            if (!c.PerGameProfiles.TryGetValue(matched.Id, out var prof))
                            {
                                prof = new GameProfile();
                                c.PerGameProfiles[matched.Id] = prof;
                            }
                            prof.PlayTimeSeconds += 60;
                            prof.LastPlayedUtc = DateTime.UtcNow.ToString("O");
                        });
                    }
                }
            }
            catch { }

            try { await Task.Delay(5000, ct); } catch { break; }
        }
    }

    private void ImportSteamLocalPlaytimes()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steamPath = key?.GetValue("SteamPath")?.ToString()?.Replace('/', '\\');
            if (string.IsNullOrEmpty(steamPath)) return;

            var userDataDir = Path.Combine(steamPath, "userdata");
            if (!Directory.Exists(userDataDir)) return;

            // Steam keeps it at userdata\<account>\config\localconfig.vdf; the recursive search walked every
            // per-game remote/screenshot folder under userdata.
            bool changed = false;
            foreach (var userDir in Directory.EnumerateDirectories(userDataDir))
            {
                var cfgFile = Path.Combine(userDir, "config", "localconfig.vdf");
                if (!File.Exists(cfgFile)) continue;
                var txt = File.ReadAllText(cfgFile);
                foreach (Match m in Regex.Matches(txt, @"""(\d+)""\s*\{[^{}]*?""Playtime""\s+""(\d+)""", RegexOptions.Singleline))
                {
                    if (int.TryParse(m.Groups[2].Value, out int mins) && mins > 0)
                    {
                        string gid = $"steam:{m.Groups[1].Value}";
                        lock (_lock)
                        {
                            if (_data.GameMinutes.GetValueOrDefault(gid) < mins)
                            {
                                _data.GameMinutes[gid] = mins;
                                changed = true;
                            }
                        }
                    }
                }
            }
            if (changed) { lock (_lock) Save(); }
        }
        catch { }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}

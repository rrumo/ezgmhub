using System.Text.Json;
using EzgmHub.Models;

namespace EzgmHub.Services;

public sealed class ConfigService : IDisposable
{
    private readonly object _lock = new();
    public string DataDirectory { get; }
    public string ConfigPath { get; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    internal static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public AppConfig Current { get; private set; }
    public event Action<AppConfig>? ConfigChanged;

    public ConfigService()
    {
        DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ezgmhub");
        Directory.CreateDirectory(DataDirectory);
        MigrationService.EnsureMigrated(DataDirectory);
        ConfigPath = Path.Combine(DataDirectory, "config.json");
        Current = LoadOrCreate();
        LocalizationService.Apply(Current.General.Language);
        _saveTimer = new System.Threading.Timer(_ => FlushCore(), null, Timeout.Infinite, Timeout.Infinite);
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    private const int SaveDebounceMs = 400;
    private const int SaveMaxDelayMs = 2000;
    private readonly System.Threading.Timer _saveTimer;
    private readonly object _writeLock = new();
    private bool _dirty;
    private long _dirtySinceTick;
    private int _disposed;

    private void ScheduleSave()
    {
        long now = Environment.TickCount64;
        if (!_dirty) { _dirty = true; _dirtySinceTick = now; }
        int due = (now - _dirtySinceTick) >= SaveMaxDelayMs - SaveDebounceMs ? 0 : SaveDebounceMs;
        try { _saveTimer.Change(due, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    public void Flush() => FlushCore();

    private void FlushCore()
    {
        lock (_writeLock)
        {
            string json;
            lock (_lock)
            {
                if (!_dirty) return;
                _dirty = false;
                try { json = JsonSerializer.Serialize(Current, JsonOptions); }
                catch (Exception ex) { AppLogger.Error("Config", "Failed to serialize config", ex); return; }
            }
            try
            {
                Directory.CreateDirectory(DataDirectory);
                WriteAtomic(ConfigPath, json, BackupPath);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Config", "Failed to save config.json", ex);
                lock (_lock)
                {
                    if (!_dirty) { _dirty = true; _dirtySinceTick = Environment.TickCount64; }
                    try { _saveTimer.Change(SaveMaxDelayMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
                }
            }
        }
    }

    private void OnProcessExit(object? sender, EventArgs e) => Flush();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        Flush();
        try { _saveTimer.Dispose(); } catch { }
    }

    private string BackupPath => ConfigPath + ".bak";

    private AppConfig LoadOrCreate()
    {
        foreach (var path in new[] { ConfigPath, BackupPath })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var json = File.ReadAllText(path);
                var parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (parsed == null) continue;
                int before = parsed.ConfigVersion;
                parsed.Migrate();
                if (before != parsed.ConfigVersion)
                {
                    File.Copy(path, ConfigPath + $".v{before}.bak", overwrite: true);
                    SaveInternal(parsed, keepBackup: path != ConfigPath);
                    AppLogger.Info("Config", $"Migrated config v{before} -> v{parsed.ConfigVersion}");
                }
                else if (path != ConfigPath)
                {
                    SaveInternal(parsed, keepBackup: path != ConfigPath);
                    AppLogger.Warn("Config", "config.json was unreadable; restored the last good copy");
                }
                return parsed;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Config", $"Failed to load {Path.GetFileName(path)}", ex);
                if (path == ConfigPath)
                {
                    try { File.Copy(ConfigPath, ConfigPath + $".corrupt_{DateTime.Now:yyyyMMdd_HHmmss}", overwrite: true); } catch { }
                }
            }
        }

        AppLogger.Info("Config", "Creating fresh config.json with defaults");
        var cfg = new AppConfig();
        cfg.Migrate();
        SaveInternal(cfg);
        return cfg;
    }

    private readonly object _notifyLock = new();
    private long _version, _lastNotified;

    public AppConfig Update(Action<AppConfig> mutator)
    {
        AppConfig snapshot;
        long seq;
        string lang;
        lock (_lock)
        {
            mutator(Current);
            lang = Current.General.Language;
            ScheduleSave();
            snapshot = Clone(Current);
            seq = ++_version;
        }
        LocalizationService.Apply(lang);
        Notify(snapshot, seq);
        return snapshot;
    }

    private void Notify(AppConfig snapshot, long seq)
    {
        lock (_notifyLock)
        {
            if (seq < _lastNotified) return;
            _lastNotified = seq;
            try { ConfigChanged?.Invoke(snapshot); }
            catch (Exception ex) { AppLogger.Warn("Config", $"ConfigChanged handler failed: {ex.Message}"); }
        }
    }

    public AppConfig Replace(AppConfig updated)
    {
        AppConfig snapshot;
        long seq;
        string lang;
        lock (_lock)
        {
            updated.Migrate();
            Current = updated;
            if (Current.SidebarWidgets.Count == 0)
                Current.SidebarWidgets = AppConfig.DefaultWidgets();
            lang = Current.General.Language;
            ScheduleSave();
            snapshot = Clone(Current);
            seq = ++_version;
        }
        LocalizationService.Apply(lang);
        Notify(snapshot, seq);
        return snapshot;
    }

    public AppConfig GetSnapshot()
    {
        lock (_lock)
        {
            return Clone(Current);
        }
    }

    private void SaveInternal(AppConfig cfg, bool keepBackup = false)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            WriteAtomic(ConfigPath, JsonSerializer.Serialize(cfg, JsonOptions), keepBackup ? null : BackupPath);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Config", "Failed to save config.json", ex);
        }
    }

    public static void WriteAtomic(string path, string contents, string? backupPath = null) =>
        WriteAtomic(path, stream =>
        {
            using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true);
            writer.Write(contents);
        }, backupPath);

    internal static void WriteAtomic(string path, Action<Stream> write, string? backupPath = null)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(fs);
                fs.Flush(flushToDisk: true);
            }
            if (backupPath != null && File.Exists(path))
            {
                try
                {
                    File.Replace(tmp, path, backupPath, ignoreMetadataErrors: true);
                    return;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static AppConfig Clone(AppConfig cfg)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(cfg, CompactJsonOptions);
        var copy = JsonSerializer.Deserialize<AppConfig>(json, CompactJsonOptions) ?? new AppConfig();
        copy.PerGameProfiles = new Dictionary<string, GameProfile>(copy.PerGameProfiles, StringComparer.OrdinalIgnoreCase);
        copy.Controller.ButtonMappings = new Dictionary<string, string>(copy.Controller.ButtonMappings, StringComparer.OrdinalIgnoreCase);
        copy.Recorder.Hotkeys = new Dictionary<string, string>(copy.Recorder.Hotkeys, StringComparer.OrdinalIgnoreCase);
        return copy;
    }
}

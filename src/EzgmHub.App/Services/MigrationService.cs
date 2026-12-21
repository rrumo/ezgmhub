using System.Text.Json;
using System.Text.Json.Nodes;

namespace EzgmHub.Services;

/// <summary>
/// Safe, atomic 1-time user data import from legacy %LOCALAPPDATA%\AYANova to %LOCALAPPDATA%\ezgmhub.
/// Never modifies or deletes the legacy folder so the user always keeps an intact rollback copy.
/// </summary>
public static class MigrationService
{
    public const string MarkerFileName = ".migrated_from_ayanova";

    public static void EnsureMigrated(string targetDir)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            string targetConfig = Path.Combine(targetDir, "config.json");
            string markerPath = Path.Combine(targetDir, MarkerFileName);
            if (File.Exists(targetConfig) || File.Exists(markerPath))
                return;

            string legacyDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AYANova");
            if (!Directory.Exists(legacyDir) || !File.Exists(Path.Combine(legacyDir, "config.json")))
                return;

            string staging = targetDir + ".migrate_tmp";
            if (Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); } catch { }
            }
            Directory.CreateDirectory(staging);

            // Whitelist only user data files; skip WebView2Cache, logs, qa, crashdumps, lock files.
            string[] dataFiles = ["config.json", "play_history.json", "battery_log.json", "game_cache.json"];
            foreach (var name in dataFiles)
            {
                string src = Path.Combine(legacyDir, name);
                if (!File.Exists(src)) continue;
                try
                {
                    if (name == "config.json")
                    {
                        string sanitized = SanitizeLegacyConfigJson(File.ReadAllText(src));
                        File.WriteAllText(Path.Combine(staging, name), sanitized, new System.Text.UTF8Encoding(false));
                    }
                    else
                    {
                        File.Copy(src, Path.Combine(staging, name), overwrite: true);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("Migration", $"Skipped {name}: {ex.Message}");
                }
            }

            // Copy cached custom game artwork if present.
            string legacyArt = Path.Combine(legacyDir, "art");
            if (Directory.Exists(legacyArt))
            {
                string stageArt = Path.Combine(staging, "art");
                Directory.CreateDirectory(stageArt);
                foreach (var file in Directory.EnumerateFiles(legacyArt))
                {
                    try { File.Copy(file, Path.Combine(stageArt, Path.GetFileName(file)), overwrite: true); }
                    catch { }
                }
            }

            // Promote staged files into targetDir without touching legacyDir.
            foreach (var file in Directory.EnumerateFiles(staging))
            {
                string dest = Path.Combine(targetDir, Path.GetFileName(file));
                if (!File.Exists(dest))
                    File.Move(file, dest, overwrite: false);
            }
            string stagedArtDir = Path.Combine(staging, "art");
            if (Directory.Exists(stagedArtDir))
            {
                string targetArt = Path.Combine(targetDir, "art");
                Directory.CreateDirectory(targetArt);
                foreach (var file in Directory.EnumerateFiles(stagedArtDir))
                {
                    string dest = Path.Combine(targetArt, Path.GetFileName(file));
                    if (!File.Exists(dest))
                        File.Move(file, dest, overwrite: false);
                }
            }

            File.WriteAllText(markerPath, $"migratedUtc={DateTime.UtcNow:O}\nsource={legacyDir}\n");
            try { Directory.Delete(staging, recursive: true); } catch { }
            AppLogger.Info("Migration", $"Imported legacy user data from {legacyDir} -> {targetDir}");
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Migration", $"Legacy import skipped: {ex.Message}");
        }
    }

    private static string SanitizeLegacyConfigJson(string raw)
    {
        try
        {
            var node = JsonNode.Parse(raw);
            if (node is not JsonObject root) return raw;

            if (root["theme"] is JsonObject theme)
            {
                theme["activeTheme"] = "mono";
                string? scheme = theme["colorScheme"]?.GetValue<string>();
                if (scheme is not ("dark" or "light" or "auto"))
                    theme["colorScheme"] = "dark";
                string? dock = theme["quickMenuDock"]?.GetValue<string>();
                if (dock is not ("auto" or "right" or "bottom"))
                    theme["quickMenuDock"] = "auto";
            }

            // Keep custom feeds and explicitly disabled updates intact.
            if (root["integrations"] is JsonObject integrations &&
                string.Equals(integrations["updateRepo"]?.GetValue<string>(), "rrumo/AYANova", StringComparison.OrdinalIgnoreCase))
                integrations["updateRepo"] = "rrumo/ezgmhub";

            if (root["general"] is JsonObject general)
            {
                if (general["language"] == null)
                    general["language"] = "auto";
            }

            if (root["recorder"] is JsonObject rec)
            {
                string? saveDir = rec["saveDirectory"]?.GetValue<string>();
                string legacyVideos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "AYANova");
                if (string.IsNullOrWhiteSpace(saveDir) || string.Equals(saveDir, legacyVideos, StringComparison.OrdinalIgnoreCase))
                    rec["saveDirectory"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ezgmhub");
            }

            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch
        {
            return raw;
        }
    }
}

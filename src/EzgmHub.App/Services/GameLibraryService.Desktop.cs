using System.Diagnostics;
using System.Text.RegularExpressions;
using EzgmHub.Models;

namespace EzgmHub.Services;

/// <summary>
/// Finds games sitting on the desktop (shortcuts, Steam/Epic .url links, portable game folders) and tells them
/// apart from ordinary apps by looking for engine and SDK fingerprints next to the executable.
/// </summary>
public sealed partial class GameLibraryService
{
    public sealed record DesktopCandidate(string Path, string Title, string Target, string Args, int Score, string Reason, bool Confident, bool AlreadyAdded);

    // Exact executable names of everyday apps and launchers, and name prefixes of installers / helpers.
    internal static readonly HashSet<string> NotGameNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "whale", "opera", "brave", "discord", "kakaotalk", "telegram", "slack", "zoom", "teams", "notepad",
        "code", "explorer", "cmd", "powershell", "obs64", "obs32", "spotify", "photoshop", "acrobat", "winword", "excel", "powerpnt", "hwp",
        "bandizip", "steam", "epicgameslauncher", "eadesktop", "origin", "ubisoftconnect", "upc", "battle.net", "galaxyclient", "playnite",
        "ezgmhub", "ayanova", "ayaspace", "rtss", "msiafterburner", "magpie", "handheldcompanion", "gamebar",
        "chatgpt", "claude", "codex", "cursor", "antigravity", "notion", "obsidian", "figma", "line", "everything", "windowsterminal",
        "wezterm-gui", "devenv", "idea64", "pycharm64", "hwpx", "onenote", "outlook", "ms-teams", "potplayermini64", "potplayer64", "kmplayer",
        "gom", "nvcontainer", "systemsettings", "snippingtool", "photos", "mspaint", "calculatorapp", "pptx", "capcut", "premiere", "resolve",
    };
    private static readonly string[] NotGamePrefixes =
        ["unins", "uninstall", "setup", "install", "updater", "update", "patcher", "crashreport", "crashhandler", "unitycrashhandler", "vc_redist", "redist", "dxsetup"];

    private static readonly string[] EmulatorNames =
        ["retroarch", "dolphin", "pcsx2", "yuzu", "ryujinx", "suyu", "citra", "lime3ds", "cemu", "duckstation", "ppsspp", "rpcs3", "xemu", "melonds", "mgba", "snes9x", "mesen", "vita3k", "xenia", "redream", "flycast"];

    private static IEnumerable<string> DesktopFolders()
    {
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive", "Desktop"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive", "바탕 화면"),
        };
        return dirs.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Scores how much a folder looks like an installed game (0 = not at all).</summary>
    private static (int Score, string Reason) GameFingerprint(string exe)
    {
        int score = 0;
        var why = new List<string>();
        string name = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
        string dir = Path.GetDirectoryName(exe) ?? "";
        if (NotGameNames.Contains(name) || NotGamePrefixes.Any(p => name.StartsWith(p))) return (-10, "일반 프로그램");
        if (EmulatorNames.Any(e => name.Contains(e))) { score += 6; why.Add("에뮬레이터"); }

        bool Has(string file) => File.Exists(Path.Combine(dir, file));
        bool HasDir(string sub) => Directory.Exists(Path.Combine(dir, sub));
        try
        {
            if (Has("UnityPlayer.dll") || Directory.EnumerateDirectories(dir, "*_Data").Any()) { score += 6; why.Add("Unity"); }
            if (HasDir("Engine") || Directory.EnumerateFiles(dir, "*.pak", SearchOption.TopDirectoryOnly).Any()
                || dir.Contains(@"\Binaries\Win64", StringComparison.OrdinalIgnoreCase)) { score += 6; why.Add("Unreal"); }
            if (Has("steam_api64.dll") || Has("steam_api.dll")) { score += 5; why.Add("Steam SDK"); }
            if (Has("EOSSDK-Win64-Shipping.dll")) { score += 4; why.Add("Epic SDK"); }
            if (Has("Game.ini") && Directory.EnumerateFiles(dir, "RGSS*.dll").Any()) { score += 6; why.Add("RPG Maker"); }
            if (HasDir("www") && (Has("nw.dll") || Has("package.json"))) { score += 5; why.Add("RPG Maker MV/MZ"); }
            if (HasDir("renpy") || HasDir("lib\\py3-windows-x86_64")) { score += 6; why.Add("Ren'Py"); }
            if (Has("data.win") || Has("options.ini") && Has("audiogroup1.dat")) { score += 6; why.Add("GameMaker"); }
            if (Directory.EnumerateFiles(dir, "*.pck").Any()) { score += 4; why.Add("Godot"); }
            if (HasDir("MonoBleedingEdge")) { score += 3; why.Add("Mono"); }
            if (Directory.EnumerateFiles(dir, "bink*.dll").Any()) { score += 3; why.Add("Bink"); }
            if (Directory.EnumerateFiles(dir, "fmod*.dll").Any()) { score += 3; why.Add("FMOD"); }
            if (Has("xinput1_3.dll") || Has("XInput9_1_0.dll")) { score += 2; why.Add("XInput"); }
            if (Has("d3d11.dll") || Has("dxgi.dll")) { score += 2; why.Add("그래픽 래퍼"); }
            if (Directory.EnumerateFiles(dir, "PhysX*.dll").Any()) { score += 2; why.Add("PhysX"); }
        }
        catch { }

        try
        {
            var vi = FileVersionInfo.GetVersionInfo(exe);
            string company = (vi.CompanyName ?? "").ToLowerInvariant();
            if (company.Contains("microsoft") || company.Contains("google") || company.Contains("adobe") || company.Contains("kakao") || company.Contains("naver"))
                score -= 5;
            if ((vi.FileDescription ?? "").Contains("game", StringComparison.OrdinalIgnoreCase)) { score += 1; }
        }
        catch { }
        return (score, string.Join(" · ", why));
    }

    private static (string Target, string Args) ReadShortcut(string lnk)
    {
        object? shell = null, sc = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return ("", "");
            shell = Activator.CreateInstance(shellType)!;
            sc = ((dynamic)shell).CreateShortcut(lnk);
            dynamic d = sc!;
            return ((d.TargetPath as string) ?? "", (d.Arguments as string) ?? "");
        }
        catch { return ("", ""); }
        finally
        {
            // The desktop scan opens one per shortcut on every start; release the COM objects right away.
            if (sc != null && System.Runtime.InteropServices.Marshal.IsComObject(sc)) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sc);
            if (shell != null && System.Runtime.InteropServices.Marshal.IsComObject(shell)) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }

    /// <summary>Everything on the desktop that looks like a game, best matches first.</summary>
    public List<DesktopCandidate> FindDesktopGames(IEnumerable<string>? folders = null)
    {
        var found = new Dictionary<string, DesktopCandidate>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> haveExe, haveApp, haveUri;
        lock (_lock)
        {
            haveExe = new(_games.Where(g => !string.IsNullOrEmpty(g.ExePath)).Select(g => g.ExePath), StringComparer.OrdinalIgnoreCase);
            haveApp = new(_games.Where(g => !string.IsNullOrEmpty(g.AppId)).Select(g => g.AppId!), StringComparer.OrdinalIgnoreCase);
            haveUri = new(_games.Where(g => !string.IsNullOrEmpty(g.LaunchUri)).Select(g => g.LaunchUri), StringComparer.OrdinalIgnoreCase);
        }
        var ignored = new HashSet<string>(_config.Current.Library.IgnoredPaths ?? [], StringComparer.OrdinalIgnoreCase);

        void Consider(string file, string title)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            string target = file, args = "";
            if (ext == ".url")
            {
                string url = "";
                try { url = File.ReadLines(file).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))?[4..].Trim() ?? ""; } catch { }
                var steam = Regex.Match(url, @"^steam://rungameid/(\d+)");
                bool epic = url.StartsWith("com.epicgames.launcher://apps/", StringComparison.OrdinalIgnoreCase);
                if (!steam.Success && !epic) return;
                // Epic links have no app id to compare; without the launch-URI check they counted as new on every
                // start and were re-added (with a "found games" toast) each time.
                bool have = (steam.Success && haveApp.Contains(steam.Groups[1].Value)) || haveUri.Contains(url);
                found[url] = new DesktopCandidate(file, title, url, "", 10, steam.Success ? "Steam 바로가기" : "Epic 바로가기", true, have || ignored.Contains(url));
                return;
            }
            if (ext == ".lnk") (target, args) = ReadShortcut(file);
            if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target)) return;
            if (found.ContainsKey(target)) return;
            var (score, reason) = GameFingerprint(target);
            if (score < 2) return;
            found[target] = new DesktopCandidate(file, title, target, args, score, reason, score >= 5, haveExe.Contains(target) || ignored.Contains(target));
        }

        // A picked folder like D:\ holds folders we may not read (System Volume Information): skip those, not the whole scan.
        var skipLocked = new EnumerationOptions { IgnoreInaccessible = true };
        foreach (var desk in folders ?? DesktopFolders())
        {
            // an exe sitting right in a picked game folder is named after the folder ("Hades"), not the file ("Hades.exe" / "game")
            string rootName = folders != null ? Path.GetFileName(desk.TrimEnd('\\', '/')) : "";
            try
            {
                foreach (var f in Directory.EnumerateFiles(desk, "*", skipLocked))
                    if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".url", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        Consider(f, f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && rootName.Length > 0 ? rootName : Path.GetFileNameWithoutExtension(f));
                // Portable games are often a folder dropped on the desktop: look one level in (and one more for "Game/Bin" layouts).
                foreach (var sub in Directory.EnumerateDirectories(desk, "*", skipLocked))
                {
                    try
                    {
                        foreach (var f in Directory.EnumerateFiles(sub, "*.exe", skipLocked).Take(40))
                            Consider(f, Path.GetFileName(sub));
                        foreach (var sub2 in Directory.EnumerateDirectories(sub, "*", skipLocked).Take(20))
                            foreach (var f in Directory.EnumerateFiles(sub2, "*.exe", skipLocked).Take(20))
                                Consider(f, Path.GetFileName(sub));
                    }
                    catch (Exception ex) { AppLogger.Warn("Library", $"Scan of {sub} failed: {ex.Message}"); }
                }
            }
            catch (Exception ex) { AppLogger.Warn("Library", $"Desktop scan of {desk} failed: {ex.Message}"); }
        }

        // One entry per game folder: keep the best-scoring executable there.
        return found.Values
            .GroupBy(c => c.Target.StartsWith("steam://") || c.Target.Contains("://") ? c.Target : Path.GetDirectoryName(c.Target) ?? c.Target, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(c => c.Score).ThenBy(c => c.Target.Length).First())
            .OrderByDescending(c => c.Score)
            .ToList();
    }

    /// <summary>Adds desktop games. Store links are adopted only if that store's scan already knows the game.</summary>
    public async Task<List<GameEntry>> AddDesktopGamesAsync(IEnumerable<DesktopCandidate> picks)
    {
        var added = new List<GameEntry>();
        foreach (var c in picks)
        {
            if (c.Target.Contains("://"))
            {
                // A Steam/Epic link to a game that is not installed through the scanned library still launches through the store.
                var id = $"custom:{c.Target.ToLowerInvariant()}";
                var appId = Regex.Match(c.Target, @"rungameid/(\d+)") is { Success: true } m ? m.Groups[1].Value : null;
                var entry = new GameEntry
                {
                    Id = id, Source = "custom", AppId = appId, SteamArtId = appId, Title = c.Title, OriginalTitle = c.Title,
                    LaunchUri = c.Target, ProcessName = "", InstallDir = "",
                };
                if (appId != null) { var meta = await FetchSteamKoreanMetaAsync(appId); if (meta != null) ApplySteamMeta(entry, meta); }
                try { await ResolveArtAsync([entry]); } catch { ApplyArt(entry); }
                lock (_lock) { _games.RemoveAll(g => g.Id == id); _games.Add(entry); SaveCache(); }
                added.Add(entry);
                continue;
            }

            string clean = Regex.Replace(c.Title, @"[_\-.]+", " ").Trim();
            string? matchedTitle = null, matchedApp = null;
            try
            {
                var hit = (await SearchKoreanCatalogAsync(clean)).FirstOrDefault();
                // Only trust the store match when the names really agree; otherwise keep the desktop name.
                static string N(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9가-힣]", "");
                // "".Contains("") is true: a title made only of other scripts (e.g. Japanese) matched anything.
                string nc = N(clean), no = hit != null ? N(hit.OriginalTitle) : "", nt = hit != null ? N(hit.Title) : "";
                if (hit != null && nc.Length > 0 &&
                    ((no.Length > 0 && (no.Contains(nc) || nc.Contains(no))) || (nt.Length > 0 && nt.Contains(nc))))
                {
                    matchedTitle = hit.Title;
                    matchedApp = hit.AppId;
                }
            }
            catch { }
            var e = await AddCustomGameAsync(c.Target, matchedTitle ?? clean, matchedApp);
            if (!string.IsNullOrWhiteSpace(c.Args))
                _config.Update(cfg =>
                {
                    if (!cfg.PerGameProfiles.TryGetValue(e.Id, out var p)) cfg.PerGameProfiles[e.Id] = p = new GameProfile();
                    if (string.IsNullOrWhiteSpace(p.LaunchArgs)) p.LaunchArgs = c.Args;
                });
            EnrichDerivedFields(e, null);
            added.Add(e);
        }
        return added;
    }

    /// <summary>Remembers a removed custom game so the desktop scan does not bring it back.</summary>
    public void ForgetDesktopGame(GameEntry g)
    {
        string key = !string.IsNullOrEmpty(g.ExePath) ? g.ExePath : g.LaunchUri;
        if (string.IsNullOrEmpty(key)) return;
        _config.Update(c =>
        {
            c.Library.IgnoredPaths ??= [];
            if (!c.Library.IgnoredPaths.Contains(key, StringComparer.OrdinalIgnoreCase)) c.Library.IgnoredPaths.Add(key);
        });
    }
}

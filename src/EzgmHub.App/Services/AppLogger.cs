using System.Text;

namespace EzgmHub.Services;

public static class AppLogger
{
    private static readonly object Sync = new();
    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ezgmhub", "logs");

    public static string CurrentLogPath
    {
        get
        {
            Directory.CreateDirectory(LogDir);
            return Path.Combine(LogDir, $"ezgmhub_{DateTime.Now:yyyyMMdd}.log");
        }
    }

    public static void Info(string area, string message) => Write("INFO", area, message);
    public static void Warn(string area, string message) => Write("WARN", area, message);
    public static void Error(string area, string message, Exception? ex = null)
        => Write("ERR ", area, ex == null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string area, string message)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(LogDir);
                var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] [{area}] {message}{Environment.NewLine}";
                File.AppendAllText(CurrentLogPath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Never throw from logger
        }
    }
}

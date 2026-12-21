using System.Globalization;

namespace EzgmHub.Services;

/// <summary>
/// Centralized EN / KO localization for native shell surfaces (tray menu, native toasts, diagnostics,
/// tool metadata, optimizer status, and healer reports). Always stays in sync with config.general.language.
/// </summary>
public static class LocalizationService
{
    private static volatile string _setting = "auto";
    private static volatile string _resolved = DetectOsLanguage();

    public static event Action<string>? LanguageChanged;

    public static string Setting => _setting;
    public static string ResolvedLanguage => _resolved;
    public static bool IsKorean => _resolved == "ko";

    public static string DetectOsLanguage()
    {
        try
        {
            var name = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return string.Equals(name, "ko", StringComparison.OrdinalIgnoreCase) ? "ko" : "en";
        }
        catch
        {
            return "en";
        }
    }

    public static string Resolve(string? setting) => setting switch
    {
        "ko" => "ko",
        "en" => "en",
        _ => DetectOsLanguage()
    };

    public static void Apply(string? setting)
    {
        string norm = setting is "ko" or "en" ? setting : "auto";
        string next = Resolve(norm);
        bool changed = _setting != norm || _resolved != next;
        _setting = norm;
        _resolved = next;
        if (changed)
            LanguageChanged?.Invoke(next);
    }

    /// <summary>Inline bilingual selector — keeps native strings zero-allocation and always in sync.</summary>
    public static string Pick(string en, string ko) => IsKorean ? ko : en;
}

using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EzgmHub.Services;

/// <summary>
/// Home screen widgets: weather (Open-Meteo, no key; only the city name the user typed is sent)
/// and the next event from an iCal link (Google/Outlook "secret address in iCal format").
/// </summary>
public sealed class WidgetsService : IDisposable
{
    private readonly ConfigService _config;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
    // Publish the cache key, timestamp and payload together across concurrent requests.
    private sealed record CacheEntry(string Key, DateTime At, object? Data);
    private volatile CacheEntry? _weather;
    private volatile CacheEntry? _calendar;

    public WidgetsService(ConfigService config)
    {
        _config = config;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ezgmhub/" + ToolsAndUpdateService.AppVersion);
    }

    public async Task<object> GetAsync()
    {
        var w = _config.Current.Widgets;
        object? weather = null, calendar = null;
        if (w.WeatherEnabled && !string.IsNullOrWhiteSpace(w.WeatherCity))
        {
            try { weather = await GetWeatherAsync(w.WeatherCity.Trim()); }
            catch (Exception ex) { weather = new { error = $"날씨를 불러오지 못했습니다 ({ex.Message})" }; }
        }
        if (w.CalendarEnabled && !string.IsNullOrWhiteSpace(w.IcalUrl))
        {
            try { calendar = await GetNextEventAsync(w.IcalUrl.Trim()); }
            catch (Exception ex) { calendar = new { error = $"일정을 불러오지 못했습니다 ({ex.Message})" }; }
        }
        return new { weather, calendar };
    }

    private async Task<object?> GetWeatherAsync(string city)
    {
        var cachedWeather = _weather;
        if (cachedWeather != null && cachedWeather.Key == city && (DateTime.UtcNow - cachedWeather.At).TotalMinutes < 30) return cachedWeather.Data;
        var geo = await _http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1&language=ko");
        using var g = JsonDocument.Parse(geo);
        if (!g.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
            return new { error = $"‘{city}’ 위치를 찾지 못했습니다" };
        var r0 = results[0];
        double lat = r0.GetProperty("latitude").GetDouble(), lon = r0.GetProperty("longitude").GetDouble();
        string place = r0.GetProperty("name").GetString() ?? city;
        var url = string.Format(CultureInfo.InvariantCulture,
            "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=temperature_2m,weather_code,is_day&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1", lat, lon);
        using var f = JsonDocument.Parse(await _http.GetStringAsync(url));
        var cur = f.RootElement.GetProperty("current");
        var daily = f.RootElement.GetProperty("daily");
        int code = cur.GetProperty("weather_code").GetInt32();
        var data = new
        {
            place,
            temp = Math.Round(cur.GetProperty("temperature_2m").GetDouble()),
            max = Math.Round(daily.GetProperty("temperature_2m_max")[0].GetDouble()),
            min = Math.Round(daily.GetProperty("temperature_2m_min")[0].GetDouble()),
            code,
            isDay = cur.GetProperty("is_day").GetInt32() == 1,
            text = Describe(code),
        };
        _weather = new(city, DateTime.UtcNow, data);
        return data;
    }

    private static string Describe(int code) => code switch
    {
        0 => "맑음",
        1 or 2 => "구름 조금",
        3 => "흐림",
        45 or 48 => "안개",
        >= 51 and <= 57 => "이슬비",
        >= 61 and <= 67 => "비",
        >= 71 and <= 77 => "눈",
        >= 80 and <= 82 => "소나기",
        85 or 86 => "눈보라",
        >= 95 => "뇌우",
        _ => "날씨"
    };

    private async Task<object?> GetNextEventAsync(string url)
    {
        var cached = _calendar;
        if (cached != null && cached.Key == url && (DateTime.UtcNow - cached.At).TotalMinutes < 15) return cached.Data;
        string cacheKey = url;
        // Cache under the URL as typed: storing the rewritten https:// form meant webcal links never hit the cache.
        if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[9..];
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return new { error = "iCal 주소는 https:// 또는 webcal:// 로 시작해야 합니다" };
        var ics = await _http.GetStringAsync(url).ConfigureAwait(false);
        ics = Regex.Replace(ics, @"\r?\n[ \t]", ""); // unfold continued lines
        DateTime now = DateTime.Now;
        (DateTime Start, string Summary, bool AllDay)? best = null;
        // MatchCollection retains all past events. Keep only the current event and the best candidate.
        for (var ev = Regex.Match(ics, @"BEGIN:VEVENT(.*?)END:VEVENT", RegexOptions.Singleline | RegexOptions.NonBacktracking);
             ev.Success; ev = ev.NextMatch())
        {
            var body = ev.Groups[1].Value;
            var dt = Regex.Match(body, @"DTSTART(?<p>[^:\r\n]*):(?<v>[0-9TZ]+)");
            if (!dt.Success) continue;
            string v = dt.Groups["v"].Value;
            bool allDay = v.Length == 8;
            DateTime start;
            if (allDay)
            {
                if (!DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out start)) continue;
            }
            else
            {
                bool utc = v.EndsWith('Z');
                if (!DateTime.TryParseExact(v.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out start)) continue;
                if (utc) start = DateTime.SpecifyKind(start, DateTimeKind.Utc).ToLocalTime();
            }
            // All-day events start at midnight: compare dates, or today's all-day event vanished at 00:30.
            if ((allDay ? start.Date < now.Date : start < now.AddMinutes(-30)) || start > now.AddDays(14)) continue;
            string summary = Regex.Match(body, @"SUMMARY[^:\r\n]*:(.*)").Groups[1].Value.Trim().Replace("\\,", ",");
            if (best == null || start < best.Value.Start) best = (start, summary, allDay);
        }
        object? data = best == null ? new { none = true } : new
        {
            title = best.Value.Summary,
            startIso = best.Value.Start.ToString("O"),
            allDay = best.Value.AllDay,
        };
        _calendar = new(cacheKey, DateTime.UtcNow, data);
        return data;
    }

    public void Dispose() => _http.Dispose();
}

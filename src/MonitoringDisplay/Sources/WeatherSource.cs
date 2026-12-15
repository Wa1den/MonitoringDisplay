using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MonitoringDisplay.Sources;

/// <summary>The weather now; the description is a key of the strings, put into words in the program's language when shown.</summary>
public sealed record Weather(double Temp, double Feels, string TextKey, int Code, string Icon, bool IsDay)
{
    public string Text => TextKey.Length > 0 ? MonitoringDisplay.Text.Loc.T(TextKey) : MonitoringDisplay.Text.Loc.T("weather.code", Code);
}

/// <summary>A place from the directory: name, region and country in one line.</summary>
public sealed record Place(string Title, double Lat, double Lon);

/// <summary>
/// Weather from Open-Meteo, as in MiniDisplay: no key, no account. The city is resolved to
/// coordinates once, after that a refresh is one request.
/// </summary>
public sealed class WeatherSource
{
    const string GeocodeUrl = "https://geocoding-api.open-meteo.com/v1/search";
    const string ForecastUrl = "https://api.open-meteo.com/v1/forecast";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static readonly Dictionary<int, (string Text, string Icon)> Wmo = new()
    {
        [0] = ("weather.clear", "clear"), [1] = ("weather.mostlyclear", "partly"), [2] = ("weather.partly", "partly"),
        [3] = ("weather.overcast", "cloudy"), [45] = ("weather.fog", "fog"), [48] = ("weather.rime", "fog"),
        [51] = ("weather.drizzle", "rain"), [53] = ("weather.drizzle", "rain"), [55] = ("weather.drizzle", "rain"),
        [56] = ("weather.freezingdrizzle", "rain"), [57] = ("weather.freezingdrizzle", "rain"),
        [61] = ("weather.lightrain", "rain"), [63] = ("weather.rain", "rain"), [65] = ("weather.heavyrain", "rain"),
        [66] = ("weather.freezingrain", "rain"), [67] = ("weather.freezingrain", "rain"),
        [71] = ("weather.lightsnow", "snow"), [73] = ("weather.snow", "snow"), [75] = ("weather.heavysnow", "snow"), [77] = ("weather.grains", "snow"),
        [80] = ("weather.showers", "rain"), [81] = ("weather.showers", "rain"), [82] = ("weather.heavyshowers", "rain"),
        [85] = ("weather.snowshowers", "snow"), [86] = ("weather.snowshowers", "snow"),
        [95] = ("weather.storm", "storm"), [96] = ("weather.storm", "storm"), [99] = ("weather.storm", "storm"),
    };

    readonly string _city;
    (double Lat, double Lon)? _coords;

    /// <summary>The place the weather is for, to check the right one was found.</summary>
    public string ResolvedName { get; private set; }

    /// <summary>A city picked from the search has its coordinates; a bare name is looked up on the first request.</summary>
    public WeatherSource(string city, double? lat, double? lon)
    {
        _city = ResolvedName = city;
        if (lat is { } la && lon is { } lo) _coords = (la, lo);
    }

    public async Task<Weather> FetchAsync(CancellationToken token)
    {
        _coords ??= await GeocodeAsync(token);
        var (lat, lon) = _coords.Value;

        string url = $"{ForecastUrl}?latitude={Num(lat)}&longitude={Num(lon)}&timezone=auto" +
                     "&current=temperature_2m,apparent_temperature,weather_code,is_day";

        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, token));
        var current = doc.RootElement.GetProperty("current");
        int code = current.GetProperty("weather_code").GetInt32();
        var (text, icon) = Wmo.TryGetValue(code, out var known) ? known : ("", "cloudy");

        return new Weather(
            current.GetProperty("temperature_2m").GetDouble(),
            current.GetProperty("apparent_temperature").GetDouble(),
            text, code, icon,
            current.GetProperty("is_day").GetInt32() != 0);
    }

    async Task<(double, double)> GeocodeAsync(CancellationToken token)
    {
        var top = (await SearchAsync(_city, 1, token)).FirstOrDefault()
                  ?? throw new InvalidOperationException(MonitoringDisplay.Text.Loc.T("weather.notfound", _city));
        ResolvedName = top.Title;
        Log.Write("погода", $"{_city}: {top.Title}, {top.Lat}, {top.Lon}");
        return (top.Lat, top.Lon);
    }

    /// <summary>
    /// Places whose name starts like the query, the most populous first as the directory gives
    /// them. One letter finds nothing there, two only an exact name.
    /// </summary>
    public static async Task<IReadOnlyList<Place>> SearchAsync(string query, int count, CancellationToken token)
    {
        // название места приходит на языке программы, если справочник его знает
        string lang = MonitoringDisplay.Text.Loc.Language is "ru" or "en" ? "&language=" + MonitoringDisplay.Text.Loc.Language : "";
        string url = $"{GeocodeUrl}?name={Uri.EscapeDataString(query)}&count={count}{lang}";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, token));
        if (!doc.RootElement.TryGetProperty("results", out var results)) return Array.Empty<Place>();

        static string Str(JsonElement e, string key) => e.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
        return results.EnumerateArray().Select(r => new Place(
            string.Join(", ", new[] { Str(r, "name"), Str(r, "admin1"), Str(r, "country") }.Where(s => s.Length > 0).Distinct()),
            r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble())).ToList();
    }

    static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);
}

using System;
using System.Collections.Generic;
using System.Globalization;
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

    /// <summary>The place Open-Meteo found for the city, to check it found the right one.</summary>
    public string? ResolvedName { get; private set; }

    public WeatherSource(string city) => _city = city;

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
        // название места приходит на языке программы, если справочник его знает
        string lang = MonitoringDisplay.Text.Loc.Language is "ru" or "en" ? "&language=" + MonitoringDisplay.Text.Loc.Language : "";
        string url = $"{GeocodeUrl}?name={Uri.EscapeDataString(_city)}&count=1{lang}";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, token));
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
            throw new InvalidOperationException(MonitoringDisplay.Text.Loc.T("weather.notfound", _city));

        var top = results[0];
        string country = top.TryGetProperty("country", out var c) ? ", " + c.GetString() : "";
        ResolvedName = top.GetProperty("name").GetString() + country;
        Log.Write("погода", $"{_city}: {top.GetProperty("name").GetString()}, {top.GetProperty("latitude").GetDouble()}, {top.GetProperty("longitude").GetDouble()}");
        return (top.GetProperty("latitude").GetDouble(), top.GetProperty("longitude").GetDouble());
    }

    static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);
}

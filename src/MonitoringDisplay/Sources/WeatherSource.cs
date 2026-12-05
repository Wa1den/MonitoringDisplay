using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MonitoringDisplay.Sources;

public sealed record Weather(double Temp, double Feels, string Text, string Icon, bool IsDay);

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
        [0] = ("Clear", "clear"), [1] = ("Mostly clear", "partly"), [2] = ("Partly cloudy", "partly"),
        [3] = ("Overcast", "cloudy"), [45] = ("Fog", "fog"), [48] = ("Rime fog", "fog"),
        [51] = ("Drizzle", "rain"), [53] = ("Drizzle", "rain"), [55] = ("Drizzle", "rain"),
        [56] = ("Freezing drizzle", "rain"), [57] = ("Freezing drizzle", "rain"),
        [61] = ("Light rain", "rain"), [63] = ("Rain", "rain"), [65] = ("Heavy rain", "rain"),
        [66] = ("Freezing rain", "rain"), [67] = ("Freezing rain", "rain"),
        [71] = ("Light snow", "snow"), [73] = ("Snow", "snow"), [75] = ("Heavy snow", "snow"), [77] = ("Snow grains", "snow"),
        [80] = ("Showers", "rain"), [81] = ("Showers", "rain"), [82] = ("Heavy showers", "rain"),
        [85] = ("Snow showers", "snow"), [86] = ("Snow showers", "snow"),
        [95] = ("Thunderstorm", "storm"), [96] = ("Thunderstorm", "storm"), [99] = ("Thunderstorm", "storm"),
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
        var (text, icon) = Wmo.TryGetValue(code, out var known) ? known : ($"Code {code}", "cloudy");

        return new Weather(
            current.GetProperty("temperature_2m").GetDouble(),
            current.GetProperty("apparent_temperature").GetDouble(),
            text, icon,
            current.GetProperty("is_day").GetInt32() != 0);
    }

    async Task<(double, double)> GeocodeAsync(CancellationToken token)
    {
        string url = $"{GeocodeUrl}?name={Uri.EscapeDataString(_city)}&count=1";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, token));
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
            throw new InvalidOperationException("город не найден: " + _city);

        var top = results[0];
        string country = top.TryGetProperty("country", out var c) ? ", " + c.GetString() : "";
        ResolvedName = top.GetProperty("name").GetString() + country;
        Log.Write("погода", $"{_city}: {top.GetProperty("name").GetString()}, {top.GetProperty("latitude").GetDouble()}, {top.GetProperty("longitude").GetDouble()}");
        return (top.GetProperty("latitude").GetDouble(), top.GetProperty("longitude").GetDouble());
    }

    static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);
}

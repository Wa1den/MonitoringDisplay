using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MonitoringDisplay.Sources;

/// <summary>One hour of the forecast, by the clock of the place; <see cref="Rain"/> is the chance of precipitation, %.</summary>
public sealed record WeatherHour(DateTime Time, double Temp, string Icon, bool IsDay, int Rain);

/// <summary>One day of the forecast.</summary>
public sealed record WeatherDay(DateTime Date, double Min, double Max, string Icon, DateTime Sunrise, DateTime Sunset);

/// <summary>The weather now; the description is a key of the strings, put into words in the program's language when shown.</summary>
public sealed record Weather(double Temp, double Feels, string TextKey, int Code, string Icon, bool IsDay)
{
    public string Text => TextKey.Length > 0 ? MonitoringDisplay.Text.Loc.T(TextKey) : MonitoringDisplay.Text.Loc.T("weather.code", Code);

    /// <summary>Wind, m/s, and humidity, %.</summary>
    public double Wind { get; init; }
    public int Humidity { get; init; }

    public IReadOnlyList<WeatherHour> Hours { get; init; } = Array.Empty<WeatherHour>();
    public IReadOnlyList<WeatherDay> Days { get; init; } = Array.Empty<WeatherDay>();

    /// <summary>How far the clock of the place is from UTC: the city need not be in the zone of this computer.</summary>
    public TimeSpan Offset { get; init; }

    public DateTime PlaceNow => DateTime.UtcNow + Offset;

    /// <summary>The forecast from the current hour on; the hours move on between requests.</summary>
    public IEnumerable<WeatherHour> HoursAhead => Hours.Where(h => h.Time > PlaceNow.AddHours(-1));

    /// <summary>The forecast from today on.</summary>
    public IEnumerable<WeatherDay> DaysAhead => Days.Where(d => d.Date >= PlaceNow.Date);

    /// <summary>It rains or snows now, or the chance of it within three hours reaches <paramref name="chance"/>, %.</summary>
    public bool RainSoon(double chance) =>
        Icon is "rain" or "snow" or "storm" || HoursAhead.Take(4).Any(h => h.Rain >= chance);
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

    /// <summary>Where the place is; null until a bare name is looked up.</summary>
    public (double Lat, double Lon)? Coords => _coords;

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

        // восемь дней, чтобы и после полуночи, до следующего запроса, впереди была целая неделя
        string url = $"{ForecastUrl}?latitude={Num(lat)}&longitude={Num(lon)}&timezone=auto&forecast_days=8&wind_speed_unit=ms" +
                     "&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m,relative_humidity_2m" +
                     "&hourly=temperature_2m,weather_code,is_day,precipitation_probability" +
                     "&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset";

        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, token));
        var current = doc.RootElement.GetProperty("current");
        int code = current.GetProperty("weather_code").GetInt32();
        var (text, icon) = Wmo.TryGetValue(code, out var known) ? known : ("", "cloudy");

        return new Weather(
            current.GetProperty("temperature_2m").GetDouble(),
            current.GetProperty("apparent_temperature").GetDouble(),
            text, code, icon,
            current.GetProperty("is_day").GetInt32() != 0)
        {
            Wind = Value(current.GetProperty("wind_speed_10m")) ?? 0,
            Humidity = (int)Math.Round(Value(current.GetProperty("relative_humidity_2m")) ?? 0),
            Offset = TimeSpan.FromSeconds(doc.RootElement.GetProperty("utc_offset_seconds").GetInt32()),
            Hours = ReadHours(doc.RootElement.GetProperty("hourly")),
            Days = ReadDays(doc.RootElement.GetProperty("daily")),
        };
    }

    static string IconOf(double? code) => Wmo.TryGetValue((int)(code ?? -1), out var known) ? known.Icon : "cloudy";

    /// <summary>A number of the answer; a model without the value gives null.</summary>
    static double? Value(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : null;

    static List<WeatherHour> ReadHours(JsonElement e)
    {
        JsonElement time = e.GetProperty("time"), temp = e.GetProperty("temperature_2m"), code = e.GetProperty("weather_code"),
                    day = e.GetProperty("is_day"), rain = e.GetProperty("precipitation_probability");
        var list = new List<WeatherHour>();
        for (int i = 0; i < time.GetArrayLength(); i++)
            if (Value(temp[i]) is { } t)
                list.Add(new WeatherHour(Time(time[i]), t, IconOf(Value(code[i])), Value(day[i]) != 0, (int)(Value(rain[i]) ?? 0)));
        return list;
    }

    static List<WeatherDay> ReadDays(JsonElement e)
    {
        JsonElement time = e.GetProperty("time"), code = e.GetProperty("weather_code"), max = e.GetProperty("temperature_2m_max"),
                    min = e.GetProperty("temperature_2m_min"), rise = e.GetProperty("sunrise"), set = e.GetProperty("sunset");
        var list = new List<WeatherDay>();
        for (int i = 0; i < time.GetArrayLength(); i++)
            if (Value(min[i]) is { } lo && Value(max[i]) is { } hi)
                list.Add(new WeatherDay(Time(time[i]), lo, hi, IconOf(Value(code[i])), Time(rise[i]), Time(set[i])));
        return list;
    }

    static DateTime Time(JsonElement e) => DateTime.Parse(e.GetString()!, CultureInfo.InvariantCulture);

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

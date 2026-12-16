using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MonitoringDisplay.Plugins;

namespace MonitoringDisplay.AirQuality;

/// <summary>
/// An example plugin: a widget of all three sizes with data from the internet, and two grids
/// for a 21:9 screen.
///
/// The place is read from settings.json in the plugin's data folder: {"lat": 52.52, "lon": 13.41}.
/// </summary>
public sealed class AirQualityPlugin : IPanelPlugin
{
    readonly CancellationTokenSource _stop = new();
    readonly AirWidget _widget = new();
    IPluginContext? _context;

    bool Russian => _context?.Language == "ru";

    public int ApiVersion => PluginApi.Version;
    public string Id => "air-quality";
    public string Name => Russian ? "Качество воздуха" : "Air quality";
    public string Description => Russian ? "Виджет с данными Open-Meteo и сетки для экрана 21:9." : "A widget with Open-Meteo data and grids for a 21:9 screen.";

    public IReadOnlyList<IPanelWidget> Widgets => [_widget];

    static readonly GridPlace Small = new(PlaceSize.Small, 2), Large = new(PlaceSize.Large, 3), Extra = new(PlaceSize.ExtraLarge, 8);

    // сцена 2520×1080: восемь колонок, малое место две колонки, как в 16:9
    public IReadOnlyList<PluginGrid> Grids =>
    [
        new("wide", Russian ? "2 больших и малое, 4 малых" : "2 large and a small, 4 small", "21:9", 2520, 1080, 8, 2, [Large, Large, Small, Small, Small, Small, Small]),
        new("extra", Russian ? "Огромное, 4 малых" : "Extra large, 4 small", "21:9", 2520, 1080, 8, 2, [Extra, Small, Small, Small, Small])
    ];

    public void Start(IPluginContext context)
    {
        _context = _widget.Context = context;
        _ = Task.Run(LoopAsync);
    }

    /// <summary>Asks the service every 15 minutes; the widget keeps the last answer.</summary>
    async Task LoopAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        while (!_stop.IsCancellationRequested)
        {
            var wait = TimeSpan.FromMinutes(15);
            try { _widget.Values = await FetchAsync(http); }
            catch (Exception ex) when (!_stop.IsCancellationRequested)
            {
                _context!.Log(ex.Message);
                wait = TimeSpan.FromMinutes(1);
            }
            try { await Task.Delay(wait, _stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    async Task<Dictionary<string, object?>> FetchAsync(HttpClient http)
    {
        double lat = 52.52, lon = 13.41;
        string file = Path.Combine(_context!.DataFolder, "settings.json");
        if (File.Exists(file))
        {
            using var settings = JsonDocument.Parse(await File.ReadAllTextAsync(file, _stop.Token));
            lat = settings.RootElement.GetProperty("lat").GetDouble();
            lon = settings.RootElement.GetProperty("lon").GetDouble();
        }
        else await File.WriteAllTextAsync(file, "{\"lat\": 52.52, \"lon\": 13.41}", _stop.Token);

        string url = string.Create(CultureInfo.InvariantCulture,
            $"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={lat}&longitude={lon}&current=european_aqi,pm2_5,pm10,nitrogen_dioxide,ozone");
        using var answer = JsonDocument.Parse(await http.GetStringAsync(url, _stop.Token));
        var now = answer.RootElement.GetProperty("current");
        double? Get(string name) => now.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        // новый словарь вместо правки прежнего: программа читает его со своего потока
        return new()
        {
            ["aqi"] = Get("european_aqi"), ["pm25"] = Get("pm2_5"), ["pm10"] = Get("pm10"), ["no2"] = Get("nitrogen_dioxide"), ["o3"] = Get("ozone")
        };
    }

    public void Dispose() => _stop.Cancel();
}

sealed class AirWidget : IPanelWidget
{
    /// <summary>European index from which the widget comes forward over another one.</summary>
    const double Bad = 80;

    public IPluginContext? Context { get; set; }
    bool Russian => Context?.Language == "ru";

    public string Id => "air";
    public string Title => Russian ? "Качество воздуха" : "Air quality";
    public IReadOnlyList<PlaceSize> Sizes => [PlaceSize.Small, PlaceSize.Large, PlaceSize.ExtraLarge];
    public string Color => "#199e70";

    public string Condition => Russian ? "воздух грязный" : "the air is bad";
    public bool Active => Values.TryGetValue("aqi", out var v) && v is >= Bad;

    public IReadOnlyDictionary<string, object?> Values { get; set; } = new Dictionary<string, object?>();
    public IReadOnlyList<string> History => ["aqi"];

    public string Html(PlaceSize size)
    {
        string Row(string name, string key, int max) =>
            $"""<div class="row"><span>{name}</span><div class="bar"><i data-bar="{key}" data-max="{max}"></i></div><b data-v="{key}"></b></div>""";
        string rows = Row("PM2.5", "pm25", 75) + Row("PM10", "pm10", 150) + (size == PlaceSize.Small ? "" : Row("NO₂", "no2", 200) + Row("O₃", "o3", 240));
        string chart = size == PlaceSize.ExtraLarge ? """<div class="plot" data-chart="aqi" data-min="0" data-max="120" data-grid="0,40,80,120" data-axis></div>""" : "";
        return $"""
            <div class="hd"><span class="lbl">{(Russian ? "Воздух" : "Air")}</span><span class="r verdict"></span></div>
            <div class="air">
              <div class="gauge" data-gauge="aqi" data-min="0" data-max="120" data-warn="{Bad}"><div class="gv"><div class="n" data-v="aqi"></div></div></div>
              <div class="rows">{rows}</div>
              {chart}
            </div>
            """;
    }

    public string Css => """
        .air{flex:1;min-height:0;display:flex;align-items:center;gap:44px}
        .gauge{width:min(250px,60cqh);height:min(250px,60cqh);flex:none}
        .rows{flex:1 1 0;min-width:0;display:flex;flex-direction:column;gap:14px}
        .row{display:grid;grid-template-columns:110px minmax(0,1fr) 70px;align-items:center;gap:14px;font-size:34px;color:var(--t2)}
        .row .bar{height:10px;margin:0}
        .row b{text-align:right;font-weight:400;color:var(--t1)}
        .plot{flex:1.4 1 0;min-width:0;align-self:stretch}
        @container (max-width: 700px){
          .air{gap:24px}
          .row{grid-template-columns:minmax(0,1fr) auto;gap:4px 10px}
          .row .bar{grid-column:1/-1;grid-row:2}
        }
        @container (aspect-ratio < 1){
          .air{flex-direction:column;align-items:stretch}
          .gauge{align-self:center}
          .rows{flex:none}
        }
        """;

    // то, чего не умеют атрибуты: слово по числу
    public string Script
    {
        get
        {
            string words = Russian ? "'отлично','хорошо','средне','плохо','очень плохо'" : "'excellent','good','fair','poor','very poor'";
            return $"card.querySelector('.verdict').textContent = values.aqi == null ? '' : [{words}][Math.min(4, Math.floor(values.aqi / 20))];";
        }
    }
}

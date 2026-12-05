using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

using MonitoringDisplay.Sources;

namespace MonitoringDisplay;

/// <summary>Options from the command line.</summary>
public sealed record RunOptions(bool Sandbox, string? PanelDir, int ExitAfterSeconds, bool FakeGame);

/// <summary>
/// Collects the sources once a second and hands the page one message with everything on it.
///
/// History for the charts is kept here rather than in the page, so a page reload (tray menu,
/// a WebView2 crash) comes back with its ten minutes of charts instead of empty ones.
/// </summary>
public sealed class Host : IDisposable
{
    const int HistoryLength = 600;    // 10 минут по секунде
    const int FrameHistoryLength = 150;   // 30 секунд по 0,2 с

    static readonly string[] Charted = { "cpu.load", "gpu.load", "cpu.temp", "gpu.temp" };

    readonly RunOptions _options;
    readonly Config _config;
    readonly AidaSource _aida = new();
    readonly RtssSource _rtss = new();
    readonly DiskSource _disks;
    readonly PanelWindow _window;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly CancellationTokenSource _cancel = new();
    CancellationTokenSource? _weatherCancel;

    readonly Dictionary<string, Queue<double?>> _history = Charted.ToDictionary(k => k, _ => new Queue<double?>());
    // время кадра по приложению: после Alt+Tab график продолжается, на месте паузы — разрыв (null)
    readonly Dictionary<string, Queue<double?>> _frames = new();
    string? _lastGame;
    List<Disk> _diskList = new();
    DateTime _nextDisks;
    Weather? _weather;
    (string Cpu, string Gpu) _names = ("", "");
    MonitorInfo? _screen;
    DateTime _started = DateTime.Now;
    readonly Random _rnd = new();

    /// <summary>A sandbox run that has finished its time.</summary>
    public event Action? ExitRequested;

    /// <summary>
    /// The first start found a screen by itself; the window writes it into both copies of the
    /// settings, so moving a cable later does not pick another one.
    /// </summary>
    public event Action<MonitorInfo>? ScreenRemembered;

    // ---- для окна настроек ----

    /// <summary>The screen the settings point at, attached or not shown.</summary>
    public MonitorInfo? Screen => _screen;
    public bool PanelOnScreen => _screen != null && _config.PanelShown;
    public int AidaCount => _aida.Values.Count;
    public string? GameName { get; private set; }
    public string WeatherStatus { get; private set; } = "";

    /// <summary>AIDA64 disk temperature sensors: id and label, for the drive page.</summary>
    public IReadOnlyList<(string Id, string Label)> DiskSensorChoices() =>
        _aida.Values.Where(kv => System.Text.RegularExpressions.Regex.IsMatch(kv.Key, @"^THDD\d+$"))
             .OrderBy(kv => int.Parse(kv.Key[4..]))
             .Select(kv => (kv.Key, kv.Value.Label)).ToList();

    /// <summary>The sensor each drive letter got, after the automatic matching and the overrides.</summary>
    public IReadOnlyList<Disk> DiskList => _diskList;

    /// <summary>Re-reads drives on the next tick: the set of letters or the sensors changed.</summary>
    public void RefreshDisks()
    {
        _disks.Rematch();
        _nextDisks = DateTime.MinValue;
    }

    public void ReloadPage() => _window.Reload();

    public Host(RunOptions options, Config config)
    {
        _options = options;
        _config = config;
        _disks = new DiskSource(_config);

        _window = new PanelWindow(options.Sandbox, options.PanelDir);
        _window.Message += OnPageMessage;

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
    }

    public void Start()
    {
        Log.Write("запуск", $"версия {typeof(Host).Assembly.GetName().Version}, настройки {Config.Folder}");

        Task.Run(() =>
        {
            _names = HardwareNames.Read();
            _disks.Discover();
            Log.Write("железо", $"CPU «{_names.Cpu}», GPU «{_names.Gpu}»");
        });

        ApplyScreen();
        _timer.Tick += (_, _) => Tick();
        _timer.Start();

        RestartWeather();
        if (_options.Sandbox) _ = SandboxLoop(_cancel.Token);
    }

    /// <summary>Starts the weather anew for the city in the settings; an empty city hides it.</summary>
    public void RestartWeather()
    {
        _weatherCancel?.Cancel();
        _weather = null;
        WeatherStatus = _config.WeatherCity.Length == 0 ? "город не задан" : "запрос…";
        if (_config.WeatherCity.Length == 0) return;

        _weatherCancel = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
        _ = WeatherLoop(_config.WeatherCity, _weatherCancel.Token);
    }

    void OnDisplaysChanged(object? sender, EventArgs e) =>
        _window.Dispatcher.BeginInvoke(() =>
        {
            Log.Write("экран", "конфигурация экранов изменилась");
            ApplyScreen();
        });

    /// <summary>Finds the screen from the settings and puts the panel there, or hides it.</summary>
    public void ApplyScreen()
    {
        var monitors = Native.Monitors();
        var found = Native.FindScreen(monitors, _config.ScreenModel, _config.ScreenDevice);

        // первый запуск: найденный экран записывается сразу, чтобы перестановка кабеля его не сменила
        if (found != null && _config.ScreenModel.Length == 0 && _config.ScreenDevice.Length == 0)
            ScreenRemembered?.Invoke(found);

        if (found?.DeviceName != _screen?.DeviceName || found?.Model != _screen?.Model)
            Log.Write("экран", found != null ? "панель на " + found.DisplayName : "сохранённого экрана нет среди подключённых, панель скрыта");
        _screen = found;
        _window.MoveTo(_config.PanelShown ? _screen : null);
    }

    void OnPageMessage(string text)
    {
        if (text != "ready") return;
        _window.MarkReady();

        var snapshot = new Dictionary<string, object?>
        {
            ["hist"] = _history.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()),
        };
        _window.Post(JsonSerializer.Serialize(snapshot));
        Tick();
    }

    void Tick()
    {
        _aida.Refresh();
        var a = _aida;
        var s = new Dictionary<string, object?>();

        s["cpu.name"] = _names.Cpu;
        s["gpu.name"] = _names.Gpu;

        s["cpu.load"] = a.Num("SCPUUTI");
        s["cpu.clock"] = a.Num("SCPUCLK") / 1000;
        s["cpu.power"] = a.Num("PCPUPKG");
        s["cpu.fan"] = a.Num("FCPU");
        s["cpu.temp"] = a.Num("TCPU");
        s["cpu.ccd"] = a.Num("TCCD1");

        s["gpu.load"] = a.Num("SGPU1UTI");
        s["gpu.clock"] = a.Num("SGPU1CLK") / 1000;
        s["gpu.power"] = a.Num("PGPU1");
        s["gpu.fan"] = a.Num("FGPU1");
        s["gpu.temp"] = a.Num("TGPU1");
        s["gpu.hot"] = a.Num("TGPU1HOT");

        double? ramUsed = a.Num("SUSEDMEM"), ramFree = a.Num("SFREEMEM");
        s["ram.used"] = ramUsed / 1024;
        s["ram.total"] = ramUsed + ramFree is double rt ? Math.Round(rt / 1024) : null;
        s["dimm"] = a.Values.Where(kv => kv.Key.StartsWith("TDIMM")).OrderBy(kv => kv.Key).Select(kv => kv.Value.Number).ToArray();

        double? vramUsed = a.Num("SUSEDVMEM"), vramFree = a.Num("SFREEVMEM");
        s["vram.used"] = vramUsed / 1024;
        s["vram.total"] = vramUsed + vramFree is double vt ? Math.Round(vt / 1024) : null;
        s["vram.temp"] = a.Num("TGPU1MEM");
        s["vram.volt"] = a.Num("VGPU1");

        if (DateTime.UtcNow >= _nextDisks)
        {
            _nextDisks = DateTime.UtcNow.AddSeconds(10);
            _diskList = _disks.Read(a);
        }
        s["disks"] = _diskList.Select(d => new { l = d.Letter, free = d.FreeGb, total = d.TotalGb, temp = d.Sensor != null ? a.Num(d.Sensor) : null }).ToArray();

        s["weather"] = _weather == null ? null : new { temp = _weather.Temp, feels = _weather.Feels, text = _weather.Text, icon = _weather.Icon, day = _weather.IsDay };

        // источники, у которых пока нет обратной стороны: панель показывает заготовки
        s["claude"] = null;
        s["bats"] = null;

        var game = _options.FakeGame ? FakeGame() : _rtss.Take();
        double?[] frames = Array.Empty<double?>();
        if (game is { } g)
        {
            if (!_frames.TryGetValue(g.Name, out var q)) _frames[g.Name] = q = new Queue<double?>();
            if (_lastGame != g.Name && q.Count > 0) q.Enqueue(null);
            foreach (var f in g.FrameTimes) q.Enqueue(f);
            while (q.Count > FrameHistoryLength) q.Dequeue();
            frames = q.ToArray();

            s["game"] = new
            {
                name = g.Name,
                min = (int)(DateTime.UtcNow - g.Since).TotalMinutes,
                fps = g.Fps,
                low = g.Low1 > 0 ? g.Low1 : (double?)null,
                ft = g.Fps > 0 ? 1000 / g.Fps : (double?)null
            };
            s["fps"] = g.Fps;
        }
        else
        {
            s["game"] = null;
        }
        _lastGame = game?.Name;
        GameName = game?.Name;
        s["scene"] = game != null ? "game" : "idle";

        var add = new Dictionary<string, double?>();
        foreach (var key in Charted)
        {
            var v = s[key] as double?;
            var q = _history[key];
            q.Enqueue(v);
            while (q.Count > HistoryLength) q.Dequeue();
            add[key] = v;
        }
        _window.Post(JsonSerializer.Serialize(new Dictionary<string, object?> { ["s"] = s, ["add"] = add, ["ft"] = frames }));
    }

    (string Name, DateTime Since, double Fps, double Low1, double[] FrameTimes)? FakeGame()
    {
        double fps = 141 + (_rnd.NextDouble() * 2 - 1) * 10;
        var frames = Enumerable.Range(0, 5).Select(_ =>
        {
            double ft = 1000 / fps * (1 + (_rnd.NextDouble() * 2 - 1) * .08);
            if (_rnd.NextDouble() < .03) ft *= 2 + _rnd.NextDouble() * 2.5;
            return ft;
        }).ToArray();
        return ("demo", _started.ToUniversalTime(), fps, fps * .74, frames);
    }

    async Task WeatherLoop(string city, CancellationToken token)
    {
        var source = new WeatherSource(city);
        while (!token.IsCancellationRequested)
        {
            var wait = TimeSpan.FromMinutes(10);
            try
            {
                var w = await source.FetchAsync(token);
                if (token.IsCancellationRequested) return;
                _weather = w;
                WeatherStatus = $"{source.ResolvedName}: {w.Temp:0}°, {w.Text}, {DateTime.Now:HH:mm}";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Write("погода", ex.Message);
                WeatherStatus = ex.Message;
                wait = TimeSpan.FromMinutes(2);
            }
            try { await Task.Delay(wait, token); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Sandbox runs write the page to panel.png every 5 s and may end on their own.</summary>
    async Task SandboxLoop(CancellationToken token)
    {
        var start = DateTime.UtcNow;
        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(5000, token); } catch (OperationCanceledException) { return; }
            try { await _window.SnapshotAsync(Path.Combine(Config.Folder, "panel.png")); }
            catch (Exception ex) { Log.Write("песочница", "снимок: " + ex.Message); }
            if (_options.ExitAfterSeconds > 0 && DateTime.UtcNow - start >= TimeSpan.FromSeconds(_options.ExitAfterSeconds))
                ExitRequested?.Invoke();
        }
    }

    public void Dispose()
    {
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        _cancel.Cancel();
        _timer.Stop();
        _rtss.Dispose();
        _window.Close();
    }
}

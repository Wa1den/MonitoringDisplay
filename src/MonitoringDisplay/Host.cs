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
    readonly Tray _tray;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly CancellationTokenSource _cancel = new();

    readonly Dictionary<string, Queue<double?>> _history = Charted.ToDictionary(k => k, _ => new Queue<double?>());
    readonly Queue<double> _frames = new();
    List<Disk> _diskList = new();
    DateTime _nextDisks;
    Weather? _weather;
    (string Cpu, string Gpu) _names = ("", "");
    MonitorInfo? _screen;
    DateTime _started = DateTime.Now;
    readonly Random _rnd = new();

    public event Action? ExitRequested;

    public Host(RunOptions options)
    {
        _options = options;
        _config = Config.Load();
        _disks = new DiskSource(_config);

        _window = new PanelWindow(options.Sandbox, options.PanelDir);
        _window.Message += OnPageMessage;

        _tray = new Tray();
        _tray.Screens = () => (Native.Monitors(), _screen);
        _tray.ScreenChosen += m =>
        {
            _config.ScreenModel = m.Model;
            _config.ScreenDevice = m.DeviceName;
            _config.Save();
            Log.Write("экран", "выбран " + m.DisplayName);
            ApplyScreen();
        };
        _tray.ReloadRequested += () => _window.Reload();
        _tray.ExitRequested += () => ExitRequested?.Invoke();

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

        if (_config.WeatherCity.Length > 0) _ = WeatherLoop(_cancel.Token);
        if (_options.Sandbox) _ = SandboxLoop(_cancel.Token);
    }

    void OnDisplaysChanged(object? sender, EventArgs e) =>
        _window.Dispatcher.BeginInvoke(() =>
        {
            Log.Write("экран", "конфигурация экранов изменилась");
            ApplyScreen();
        });

    void ApplyScreen()
    {
        var monitors = Native.Monitors();
        _screen = Native.FindScreen(monitors, _config.ScreenModel, _config.ScreenDevice);

        // первый запуск: найденный экран записывается сразу, чтобы перестановка кабеля его не сменила
        if (_screen != null && _config.ScreenModel.Length == 0 && _config.ScreenDevice.Length == 0 && !_options.Sandbox)
        {
            _config.ScreenModel = _screen.Model;
            _config.ScreenDevice = _screen.DeviceName;
            _config.Save();
        }

        Log.Write("экран", _screen != null ? "панель на " + _screen.DisplayName : "сохранённого экрана нет среди подключённых, панель скрыта");
        _window.MoveTo(_screen);
    }

    void OnPageMessage(string text)
    {
        if (text != "ready") return;
        _window.MarkReady();

        var snapshot = new Dictionary<string, object?>
        {
            ["hist"] = _history.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()),
            ["ft"] = _frames.ToArray(),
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
        double[] newFrames = Array.Empty<double>();
        if (game is { } g)
        {
            newFrames = g.FrameTimes;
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
            _frames.Clear();
        }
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
        foreach (var f in newFrames)
        {
            _frames.Enqueue(f);
            while (_frames.Count > FrameHistoryLength) _frames.Dequeue();
        }

        _window.Post(JsonSerializer.Serialize(new Dictionary<string, object?> { ["s"] = s, ["add"] = add, ["ft"] = newFrames }));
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

    async Task WeatherLoop(CancellationToken token)
    {
        var source = new WeatherSource(_config.WeatherCity);
        while (!token.IsCancellationRequested)
        {
            var wait = TimeSpan.FromMinutes(10);
            try
            {
                _weather = await source.FetchAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Write("погода", ex.Message);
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
        _tray.Dispose();
        _window.Close();
    }
}

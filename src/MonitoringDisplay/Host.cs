using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

using MonitoringDisplay.Sources;
using MonitoringDisplay.Text;

namespace MonitoringDisplay;

/// <summary>Options from the command line.</summary>
public sealed record RunOptions(bool Sandbox, string? PanelDir, int ExitAfterSeconds, bool FakeGame, int KillBrowserAfterSeconds = 0, bool FakeBatteries = false, bool FakeMedia = false,
                                (int W, int H)? PanelSize = null, bool FakeProcs = false);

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
    const int FpsHistoryLength = 300;     // 5 минут по секунде

    static readonly string[] Charted = { "cpu.load", "gpu.load", "cpu.temp", "gpu.temp", "net.down", "net.up", "ram.pct", "vram.pct", "ram.temp", "vram.temp" };

    readonly RunOptions _options;
    readonly Config _config;
    readonly AidaSource _aida = new();
    readonly RtssSource _rtss = new();
    string? _gameKey;   // список игр в окне, с которым RTSS получил его последний раз
    readonly MediaSource _media;
    readonly PingSource _ping;
    readonly DeviceBatterySource _devices = new();

    /// <summary>When a device of a plugin last gave a charge; from its first second, so the header does not flicker at launch.</summary>
    readonly Dictionary<string, DateTime> _chargeSeen = new();
    static readonly TimeSpan AbsentAfter = TimeSpan.FromSeconds(10);
    readonly ClaudeSource _claude;
    readonly ProcessSource _procs;
    readonly LayoutRules _rules;

    /// <summary>The id of the layout on the panel now, chosen by the conditions.</summary>
    public string ActiveLayout { get; private set; } = Layouts.Main;
    readonly AudioSource _audio = new();
    readonly Spectrum _spectrum = new(EqBands);
    readonly DispatcherTimer _eqTimer = new() { Interval = TimeSpan.FromMilliseconds(1000.0 / EqFps) };
    readonly HashSet<PanelView> _eqWanted = new();
    bool _eqShown;

    /// <summary>Bands of the equalizer and how often they go to the page.</summary>
    const int EqBands = 28, EqFps = 30;
    DateTime _netBusySince = DateTime.MinValue, _netBusyUntil = DateTime.MinValue;
    DateTime _cpuBusySince = DateTime.MinValue, _cpuBusyUntil = DateTime.MinValue;

    /// <summary>The track for the window's status readout.</summary>
    public Track? Track => _media.Current;
    readonly DiskSource _disks;
    readonly DiskActivity _diskActivity = new();
    readonly PanelWindow _window;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly CancellationTokenSource _cancel = new();
    CancellationTokenSource? _weatherCancel;

    readonly Dictionary<string, Queue<double?>> _history = Charted.ToDictionary(k => k, _ => new Queue<double?>());
    // время кадра по приложению: после Alt+Tab график продолжается, на месте паузы — разрыв (null)
    readonly Dictionary<string, Queue<double?>> _frames = new();
    readonly Dictionary<string, Queue<double?>> _fpsHistory = new();
    readonly Dictionary<string, long> _fpsCount = new();   // сколько точек FPS игры записано всего

    /// <summary>
    /// How many chart points have been recorded since start. The page groups points for smoothing
    /// by this absolute number, so a group keeps its members as the window slides and a point
    /// once drawn keeps its value; grouped from the end of the window instead, every group
    /// changed members each second and the whole line reshaped (the user's report of 05.12.2026).
    /// </summary>
    long _samples;
    string? _lastGame;
    List<Disk> _diskList = new();
    DateTime _nextDisks;
    Weather? _weather;
    (string Cpu, string[] Gpus) _names = ("", Array.Empty<string>());
    readonly WindowsStats _win = new();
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

    /// <summary>
    /// Proportions of the panel's screen: what «auto» picks the aspect by. A sandbox panel of a
    /// given size has the proportions of that size.
    /// </summary>
    public double ScreenRatio => _options.Sandbox && _options.PanelSize is { } size ? (double)size.W / size.H
                               : _screen is { Height: > 0 } m ? (double)m.Width / m.Height : 16.0 / 9;

    /// <summary>The aspect the panel is laid out in now: the chosen one, or by the panel's screen.</summary>
    public Aspect Aspect => Layouts.Resolve(_config.PanelAspect, ScreenRatio);

    /// <summary>
    /// Proportions of the panel as it stands, for the canvas: the window's own when the panel is
    /// up, else those it would get.
    /// </summary>
    public double PanelRatio => _window.Ratio ?? (_config.PanelFullscreen ? ScreenRatio : Aspect.Ratio);

    /// <summary>The panel changed size or proportions: the canvas follows.</summary>
    public event Action? PanelResized;
    public bool PanelOnScreen => _screen != null && _config.PanelShown;

    /// <summary>The panel's window, for the settings window to stay above it on the same screen.</summary>
    public IntPtr PanelHandle => _window.Handle;
    public int AidaCount => _aida.Values.Count;
    public IReadOnlyDictionary<string, AidaValue> AidaValues => _aida.Values;

    /// <summary>The model of AIDA64's adapter n, by the order of Windows adapters with discrete ones first.</summary>
    public string GpuName(int n) => n >= 1 && n <= _names.Gpus.Length ? _names.Gpus[n - 1] : "";

    /// <summary>The adapter the network speed was counted on at the last second.</summary>
    public string? NetAdapterName => _win.NetName;

    /// <summary>
    /// What a widget's page lacks: values AIDA64 does not publish under the chosen ids (load and
    /// memory never, Windows gives them), drives without a temperature sensor, no adapter for
    /// the network, RTSS not running for the game.
    /// </summary>
    public IReadOnlyList<string> Missing(string widget)
    {
        var v = _aida.Values;
        var list = new List<string>();
        foreach (var value in Sensors.Needed(_config, widget))
        {
            bool has = value switch
            {
                "cpu.load" or "ram.used" => true,
                "dimm" => v.Keys.Any(k => k.StartsWith("TDIMM")),
                _ => v.ContainsKey(Sensors.Id(_config, value))
            };
            if (!has) list.Add(value);
        }
        if (widget == "disks")
            foreach (var d in _diskList)
                if (d.Sensor == null || !v.ContainsKey(d.Sensor)) list.Add("disk:" + d.Letter);
        if (widget == "net" && _win.NetName == null) list.Add("net.adapter");
        if (widget == "fps" && !RtssRunning()) list.Add("rtss");
        return list;
    }

    static bool RtssRunning()
    {
        try { using var _ = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read); return true; }
        catch { return false; }
    }
    public string? GameName { get; private set; }

    /// <summary>The weather for the window, in the program's language at the moment it is asked.</summary>
    public string WeatherStatus =>
        _config.WeatherCity.Length == 0 ? Loc.T("weather.nocity")
        : _weatherError != null ? _weatherError
        : _weather == null ? Loc.T("weather.query")
        : Loc.T("weather.status", _weatherPlace, _weather.Temp.ToString("0"), _weather.Text, _weatherTime.ToString("HH:mm"));

    string? _weatherError;
    string _weatherPlace = "";
    DateTime _weatherTime;

    public PluginHost Plugins { get; }

    /// <summary>Devices of the running plugins with their charge, for the header page.</summary>
    public IReadOnlyList<PluginHost.Device> PluginDevices { get; private set; } = [];

    /// <summary>The set of running plugins or the language changed: every copy of the page gets their cards anew.</summary>
    public void PluginsChanged()
    {
        Plugins.Apply(_config.Plugins, _config.PluginOptions);
        PluginDevices = Plugins.Devices();
        foreach (var v in _views) if (v.Ready && v.IsVisible) v.Post(JsonSerializer.Serialize(new { X = Plugins.ForPage() }));
        _window.Place();
        Resend();
    }

    /// <summary>Devices whose charge Windows reports, for the header page.</summary>
    public IReadOnlyList<DeviceBattery> DeviceBatteries => _devices.Devices;

    /// <summary>Claude sessions and limits, for the Claude page.</summary>
    public IReadOnlyList<ClaudeSession> ClaudeSessions => _claude.Sessions;
    public (ClaudeLimit? FiveHour, ClaudeLimit? Week) ClaudeLimits => (_claude.FiveHour, _claude.Week);

    /// <summary>Takes the finished sessions off the card; the window has just stored the moment.</summary>
    public void ClearClaude() => _claude.Clear();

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

    /// <summary>The windowed panel was dragged to a new offset from its screen's corner.</summary>
    public event Action<int, int>? PanelMoved;

    /// <summary>
    /// The windowed panel can be dragged with the mouse: the page shows a frame with a hint and
    /// reports a press, and the window starts the system move. Not saved: it is switched on for
    /// one arrangement and off again.
    /// </summary>
    public bool MoveMode
    {
        get => _moveMode;
        set { _moveMode = value; Resend(); }
    }
    bool _moveMode;

    /// <summary>The size, place or z-order of the panel changed in the settings.</summary>
    public void PlacePanel() => _window.Place();

    public void ReloadPage()
    {
        foreach (var v in _views) v.Reload();
    }

    // ---- холст ----

    /// <summary>The id of the layout the canvas shows.</summary>
    public string PreviewScreen { get; private set; } = Layouts.Main;
    public int PreviewSelected { get; private set; } = -1;

    /// <summary>The canvas shows the conditional widgets as if their conditions held, to see how they look.</summary>
    public bool PreviewTriggers { get; private set; }
    public bool PreviewNumbers { get; private set; }

    /// <summary>A card clicked on the canvas: its place on the screen the canvas shows.</summary>
    public event Action<int>? SlotClicked;

    public void SetPreview(string screen, int selected, bool triggers, bool numbers)
    {
        PreviewScreen = screen;
        PreviewSelected = selected;
        PreviewTriggers = triggers;
        PreviewNumbers = numbers;
        Resend();
    }

    /// <summary>The layout changed in the window: every copy of the page rebuilds it now, not on the next second.</summary>
    public void LayoutChanged() => Resend();

    /// <summary>The page shown in the settings window; its messages and data go through the same path as the panel's.</summary>
    public PanelView CreatePreview()
    {
        var view = new PanelView(preview: true, devTools: _options.Sandbox || _options.PanelDir != null, _options.PanelDir, _options.Sandbox);
        AddView(view);
        return view;
    }

    /// <summary>The canvas was created anew after its browser died: the window puts it in place of the old one.</summary>
    public event Action<PanelView>? PreviewRecreated;

    bool _recreating;
    readonly Queue<DateTime> _recreated = new();

    /// <summary>
    /// The browser behind the page is gone. Both copies share it, so both report: they are
    /// created anew once, 2 s later, each with a new browser; the history comes back with their
    /// "ready". Five recreations in ten minutes stop the attempts, so a browser that dies on
    /// every start does not spin the program; the journal says so.
    /// </summary>
    void OnBrowserLost(PanelView _)
    {
        if (_recreating) return;
        var now = DateTime.UtcNow;
        while (_recreated.Count > 0 && now - _recreated.Peek() > TimeSpan.FromMinutes(10)) _recreated.Dequeue();
        if (_recreated.Count >= 5)
        {
            Log.Write("панель", "браузер WebView2 падает снова и снова, панель больше не пересоздаётся до перезапуска программы");
            return;
        }
        _recreating = true;
        _recreated.Enqueue(now);

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _recreating = false;
            RecreateViews();
        };
        timer.Start();
    }

    bool _releasedPreview;

    /// <summary>
    /// Lets go of both copies of the page before an update hands over. The new copy uses the
    /// same WebView2 data folder, and while this copy's browser lives the new one attaches to
    /// it and loses its page when this process leaves (the same trap as sandbox runs sharing
    /// a folder, CLAUDE.md). So the browser has to be gone, not only the controls.
    /// </summary>
    public async Task ReleaseViewsAsync()
    {
        _window.MoveTo(null);
        uint pid = 0;
        try { pid = _window.View.CoreWebView2?.BrowserProcessId ?? 0; } catch { }

        _releasedPreview = _views.Any(v => v.IsPreview);
        foreach (var v in _views)
        {
            v.Message -= OnPageMessage;
            v.BrowserLost -= OnBrowserLost;
            _eqWanted.Remove(v);
            try { v.Dispose(); } catch (Exception ex) { Log.Write("обновление", "страница не закрылась: " + ex.Message); }
        }
        _views.Clear();
        _window.Content = null;

        if (pid == 0) return;
        try
        {
            using var browser = System.Diagnostics.Process.GetProcessById((int)pid);
            if (!await Task.Run(() => browser.WaitForExit(5000)))
                Log.Write("обновление", "браузер WebView2 не завершился за 5 с");
        }
        catch (ArgumentException) { }   // уже вышел
    }

    /// <summary>The update did not go through: the page comes back as after a browser crash.</summary>
    public void RestoreViews()
    {
        RecreateViews(_releasedPreview);
        ApplyScreen();
    }

    void RecreateViews() => RecreateViews(_views.Any(v => v.IsPreview));

    void RecreateViews(bool hadPreview)
    {
        foreach (var old in _views)
        {
            old.Message -= OnPageMessage;
            old.BrowserLost -= OnBrowserLost;
            _eqWanted.Remove(old);
        }
        var oldPreviews = _views.Where(v => v.IsPreview).ToList();
        _views.Clear();

        AddView(_window.RecreateView());
        if (hadPreview)
        {
            var preview = CreatePreview();
            PreviewRecreated?.Invoke(preview);
        }
        foreach (var old in oldPreviews)
            try { old.Dispose(); } catch (Exception ex) { Log.Write("панель", "прежний холст не закрылся: " + ex.Message); }
        Log.Write("панель", "страница создана заново");
    }

    readonly List<PanelView> _views = new();
    Dictionary<string, object?>? _last;

    void AddView(PanelView view)
    {
        view.Message += OnPageMessage;
        view.BrowserLost += OnBrowserLost;
        view.IsVisibleChanged += (_, e) =>
        {
            // Скрытая копия страницы (холст в свёрнутом окне, панель без экрана) данных не
            // получает и усыпляется, а показанная получает историю и значения заново.
            if ((bool)e.NewValue)
            {
                view.Resume();
                Catchup(view);
            }
            else
            {
                WantEqualizer(view, false);
                _ = view.SuspendAsync();
            }
        };
        _views.Add(view);
    }

    /// <summary>Everything a copy of the page needs at once: the chart history and the last values.</summary>
    void Catchup(PanelView view)
    {
        if (!view.Ready) return;
        view.Post(JsonSerializer.Serialize(new { T = PanelStrings() }));
        view.Post(JsonSerializer.Serialize(new { X = Plugins.ForPage() }));
        var snapshot = new Dictionary<string, object?>
        {
            ["hist"] = _history.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()),
        };
        view.Post(JsonSerializer.Serialize(snapshot));
        if (_last != null) Send(view, _last, null);
    }

    public Host(RunOptions options, Config config, PluginHost plugins)
    {
        Plugins = plugins;
        _options = options;
        _config = config;
        _disks = new DiskSource(_config);

        _media = new MediaSource(() => WidgetOptions.Hold(_config), options.FakeMedia ? DemoCover.Png() : null);
        PanelView.Covers = _media.Cover;
        _ping = new PingSource(() => _config.PingHost);
        _claude = new ClaudeSource(options.Sandbox ? Path.Combine(Config.Folder, "usage.json") : null,
                                    () => _config.ClaudeKeepMinutes, () => _config.ClaudeClearedAt, () => _config.ClaudeIdleHours);
        _procs = new ProcessSource(() => _config.ProcsGroupWebView, options.FakeProcs);
        PanelView.Icons = _procs.Icon;
        _rules = new LayoutRules(_procs.Running, plugins.Holds);
        _window = new PanelWindow(config, options.Sandbox, options.PanelDir, options.Sandbox ? options.PanelSize : null, () => Aspect.Ratio);
        _window.Placed += () => PanelResized?.Invoke();
        _window.Moved += (x, y) => PanelMoved?.Invoke(x, y);
        AddView(_window.View);
        _eqTimer.Tick += (_, _) => EqTick();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
    }

    /// <summary>When a usage window resets, for the card: "01:12" within a day, "Tue 23:02" later, the day in the panel's language.</summary>
    string? ResetText(ClaudeLimit? limit)
    {
        if (limit?.ResetsAt is not { } at) return null;
        var local = at.ToLocalTime();
        return at - DateTimeOffset.Now < TimeSpan.FromHours(24)
            ? local.ToString("HH:mm")
            : local.ToString("ddd HH:mm", PanelCulture());
    }

    System.Globalization.CultureInfo PanelCulture()
    {
        try { return System.Globalization.CultureInfo.GetCultureInfo(PanelStrings().GetValueOrDefault("locale", "en-GB")); }
        catch (System.Globalization.CultureNotFoundException) { return System.Globalization.CultureInfo.GetCultureInfo("en-GB"); }
    }

    string _panelStringsFor = "";
    Dictionary<string, string> _panelStrings = new();

    /// <summary>
    /// The page's strings in the panel's language, read again only when a language changes. The
    /// date goes in the program's language, like the weather (the user's decision), so the
    /// dictionary carries that language's locale as "datelocale". The canvas tooltips ("tip.*")
    /// are read in the settings window, so they too come in the program's language.
    /// </summary>
    Dictionary<string, string> PanelStrings()
    {
        string key = _config.PanelLanguage + "|" + _config.Language;
        if (_panelStringsFor != key)
        {
            _panelStrings = new Dictionary<string, string>(Loc.PanelStrings(_config.PanelLanguage))
            {
                ["datelocale"] = Loc.PanelStrings(_config.Language).GetValueOrDefault("locale", "en-GB")
            };
            // подсказки холста видны в окне настроек, поэтому они на языке программы
            var own = Loc.Table(_config.Language);
            foreach (var kv in own.Where(kv => kv.Key.StartsWith("tip.")))
                _panelStrings[kv.Key] = kv.Value;
            // карточка погоды вся на языке программы, как описание погоды: иначе в ней смешались бы два языка
            foreach (var kv in own.Where(kv => kv.Key.StartsWith("panel.wx.")))
                _panelStrings[kv.Key[6..]] = kv.Value;
            _panelStringsFor = key;
        }
        return _panelStrings;
    }

    /// <summary>A language changed: every copy of the page gets its strings and redraws now.</summary>
    public void PanelLanguageChanged()
    {
        foreach (var v in _views) if (v.Ready && v.IsVisible) v.Post(JsonSerializer.Serialize(new { T = PanelStrings() }));
        Resend();
    }

    /// <summary>
    /// The condition of the network widget: traffic above the threshold for 3 s in a row, held
    /// 10 s after it drops, so a single burst or a short gap in a download does not swap cards.
    /// </summary>
    /// <summary>
    /// The condition of the process top: processor load above the threshold for the set
    /// seconds in a row, held 15 s after it drops, so the top stays while the user reads it.
    /// </summary>
    bool CpuBusy(double? load)
    {
        var now = DateTime.UtcNow;
        if (load > _config.ProcsTriggerLoad)
        {
            if (_cpuBusySince == DateTime.MinValue) _cpuBusySince = now;
            if (now - _cpuBusySince >= TimeSpan.FromSeconds(_config.ProcsTriggerSeconds)) _cpuBusyUntil = now.AddSeconds(15);
        }
        else
        {
            _cpuBusySince = DateTime.MinValue;
        }
        return now < _cpuBusyUntil;
    }

    bool NetBusy(double? downKb, double? upKb)
    {
        var now = DateTime.UtcNow;
        double mb = ((downKb ?? 0) + (upKb ?? 0)) / 1024;
        if (mb > _config.NetTriggerMBps)
        {
            if (_netBusySince == DateTime.MinValue) _netBusySince = now;
            if (now - _netBusySince >= TimeSpan.FromSeconds(3)) _netBusyUntil = now.AddSeconds(10);
        }
        else
        {
            _netBusySince = DateTime.MinValue;
        }
        return now < _netBusyUntil;
    }

    DateTime _diskBusySince = DateTime.MinValue, _diskBusyUntil = DateTime.MinValue;

    /// <summary>
    /// The condition of the drives widget: the busiest of the drives shown at or above the
    /// threshold for 3 s in a row, held 10 s after it drops, as with the network. In a small
    /// place the page also wants the card set to show the load.
    /// </summary>
    bool DisksBusy(double active)
    {
        var now = DateTime.UtcNow;
        if (active >= _config.DisksTriggerLoad)
        {
            if (_diskBusySince == DateTime.MinValue) _diskBusySince = now;
            if (now - _diskBusySince >= TimeSpan.FromSeconds(3)) _diskBusyUntil = now.AddSeconds(10);
        }
        else
        {
            _diskBusySince = DateTime.MinValue;
        }
        return now < _diskBusyUntil;
    }

    int? _updatedFrom;

    /// <summary>
    /// Called once the settings window is up. A panel that is off or whose screen is gone never
    /// loads its page, so after an update the window's start is the report instead.
    /// </summary>
    public void WindowUp()
    {
        if (_updatedFrom is int oldPid && !_window.IsVisible)
        {
            _updatedFrom = null;
            Updater.ReportIn(oldPid);
        }
    }

    public void Start()
    {
        Log.Write("запуск", $"версия {typeof(Host).Assembly.GetName().Version}, настройки {Config.Folder}");
        _updatedFrom = Updater.StartedBy();
        Updater.Tidy(_updatedFrom);

        Task.Run(() =>
        {
            _names = HardwareNames.Read();
            _disks.Discover();
            Log.Write("железо", $"CPU «{_names.Cpu}», GPU «{string.Join("», «", _names.Gpus)}»");
        });

        ApplyScreen();
        _timer.Tick += (_, _) => Tick();
        _timer.Start();

        RestartWeather();
        _ = DeviceBatteryLoop(_cancel.Token);
        if (_options.Sandbox) _ = SandboxLoop(_cancel.Token);
    }

    /// <summary>Starts the weather anew for the city in the settings; an empty city hides it.</summary>
    public void RestartWeather()
    {
        _weatherCancel?.Cancel();
        _weather = null;
        _weatherError = null;
        Plugins.Place = null;
        if (_config.WeatherCity.Length == 0) return;

        _weatherCancel = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
        var source = new WeatherSource(_config.WeatherCity, _config.WeatherLat, _config.WeatherLon);
        SharePlace(source);
        _ = WeatherLoop(source, _weatherCancel.Token);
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

    void OnPageMessage(PanelView view, string text)
    {
        if (text == "ready")
        {
            // Запуск после обновления: прежняя копия ждёт, пока панель не покажется, и только
            // тогда уходит. Отчёт по странице, а не по окну: без браузера панель была бы чёрной.
            if (!view.IsPreview && _updatedFrom is int oldPid)
            {
                _updatedFrom = null;
                Updater.ReportIn(oldPid);
            }
            Catchup(view);
            return;
        }

        // щелчок по карточке на холсте: {"slot":2}; нужен ли странице спектр: {"eq":true}
        if (text.StartsWith("{"))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (view.IsPreview && doc.RootElement.TryGetProperty("slot", out var slot)) SlotClicked?.Invoke(slot.GetInt32());
                if (doc.RootElement.TryGetProperty("eq", out var eq)) WantEqualizer(view, eq.GetBoolean());
                if (doc.RootElement.TryGetProperty("plugin", out var broken) && doc.RootElement.TryGetProperty("error", out var error))
                    Plugins.PageError(broken.GetString() ?? "", error.GetString() ?? "");
                if (!view.IsPreview && _moveMode && doc.RootElement.TryGetProperty("drag", out _)) _window.BeginDrag();
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        }
    }

    /// <summary>The last values again, without new chart points: the layout or the canvas view changed.</summary>
    void Resend()
    {
        if (_last == null) return;
        _last["scene"] = PickLayout();   // правка условий видна сразу, а не со следующей секунды
        foreach (var v in _views) Send(v, _last, null);
    }

    string PickLayout()
    {
        string id = _rules.Pick(_config, GameName != null);
        if (id != ActiveLayout) Log.Write("раскладка", Layouts.VariantTitle(_config, id));
        return ActiveLayout = id;
    }

    /// <summary>
    /// One message to one copy of the page. The canvas copy also gets which screen to show,
    /// the selected place and whether to show conditional widgets.
    /// </summary>
    void Send(PanelView view, Dictionary<string, object?> s, Dictionary<string, object?>? extra)
    {
        if (!view.IsVisible) return;
        var aspect = Aspect;
        var msg = new Dictionary<string, object?>
        {
            ["s"] = s,
            ["L"] = _config.PanelVariants.Select(l => l.Id).ToDictionary(sc => sc, sc => Layouts.Slots(_config, aspect, sc).Select(x => new { m = x.Main, t = x.Triggers }).ToArray()),
            ["G"] = new
            {
                zoom = Math.Clamp(_config.PanelZoom, 50, 120),
                header = aspect.Header,
                hd = new
                {
                    date = _config.HeaderDate, wx = _config.HeaderWeather, text = _config.HeaderWeatherText,
                    bats = _config.HeaderCharge, clock = _config.HeaderClock, height = Layouts.HeaderHeight(_config, aspect.Header)
                },
                screens = _config.PanelVariants.Select(l => l.Id).ToDictionary(sc => sc, sc => Layouts.PageGrid(aspect, Layouts.GridFor(_config, aspect, sc))),
            },
            ["W"] = WidgetOptions.ForPage(_config),
        };
        if (extra != null) foreach (var (k, v) in extra) msg[k] = v;
        msg["FX"] = new { glow = _config.Glow, spot = WidgetOptions.Spot(_config), eq = WidgetOptions.Equalizer(_config) };
        if (view.IsPreview) msg["P"] = new { screen = PreviewScreen, sel = PreviewSelected, force = PreviewTriggers, nums = PreviewNumbers };
        else msg["MV"] = _moveMode && !_config.PanelFullscreen;
        view.Post(JsonSerializer.Serialize(msg));
    }

    void Tick()
    {
        _window.KeepAboveTaskbar();
        _aida.Refresh();
        var a = _aida;
        var s = new Dictionary<string, object?>();

        // значения карточек по датчикам из настроек (Sensors); без AIDA64 загрузку и память даёт Windows
        double? N(string value) => a.Num(Sensors.Id(_config, value));
        double? winLoad = _win.CpuLoad();   // каждую секунду, иначе разность времён набегала бы за паузу

        s["cpu.name"] = _names.Cpu;
        s["gpu.name"] = GpuName(_config.GpuIndex);

        s["cpu.load"] = N("cpu.load") ?? winLoad;
        s["cpu.clock"] = N("cpu.clock") / 1000;
        s["cpu.power"] = N("cpu.power");
        s["cpu.fan"] = N("cpu.fan");
        s["cpu.temp"] = N("cpu.temp");
        s["cpu.ccd"] = N("cpu.ccd");

        s["gpu.load"] = N("gpu.load");
        s["gpu.clock"] = N("gpu.clock") / 1000;
        s["gpu.power"] = N("gpu.power");
        s["gpu.fan"] = N("gpu.fan");
        s["gpu.temp"] = N("gpu.temp");
        s["gpu.hot"] = N("gpu.hot");

        double? ramUsed = N("ram.used"), ramFree = N("ram.free");
        if ((ramUsed == null || ramFree == null) && _win.Memory() is { } mem) (ramUsed, ramFree) = (mem.Used, mem.Total - mem.Used);
        s["ram.used"] = ramUsed / 1024;
        s["ram.total"] = ramUsed + ramFree is double rt ? Math.Round(rt / 1024) : null;
        s["ram.pct"] = ramUsed + ramFree is double all && all > 0 ? ramUsed / all * 100 : null;   // график большой карточки памяти
        var dimm = a.Values.Where(kv => kv.Key.StartsWith("TDIMM")).OrderBy(kv => kv.Key).Select(kv => kv.Value.Number).ToArray();
        s["dimm"] = dimm;
        // средняя по модулям — для графика температуры памяти
        var dimmTemps = dimm.OfType<double>().ToArray();
        s["ram.temp"] = dimmTemps.Length > 0 ? dimmTemps.Average() : (double?)null;

        double? vramUsed = N("vram.used"), vramFree = N("vram.free");
        s["vram.used"] = vramUsed / 1024;
        s["vram.total"] = vramUsed + vramFree is double vt ? Math.Round(vt / 1024) : null;
        s["vram.pct"] = vramUsed + vramFree is double vall && vall > 0 ? vramUsed / vall * 100 : null;
        s["vram.temp"] = N("vram.temp");
        s["vram.volt"] = N("vram.volt");

        // сеть: Windows по выбранному адаптеру, КБ/с
        var (down, up) = _win.Net(_config.NetAdapter);
        s["net.down"] = down;
        s["net.up"] = up;
        s["net.ping"] = _ping.Ms;
        s["net.pinging"] = _config.PingHost.Trim().Length > 0;

        if (DateTime.UtcNow >= _nextDisks)
        {
            _nextDisks = DateTime.UtcNow.AddSeconds(10);
            _diskList = _disks.Read(a);
        }
        var diskLoad = _diskActivity.Read(_diskList.Select(d => d.Letter).Distinct());
        s["disks"] = _diskList.Select(d => (Disk: d, Load: diskLoad.GetValueOrDefault(d.Letter))).Select(x => new
        {
            l = x.Disk.Letter, free = x.Disk.FreeGb, total = x.Disk.TotalGb, temp = x.Disk.Sensor != null ? a.Num(x.Disk.Sensor) : null,
            r = x.Load?.Read, w = x.Load?.Write, a = x.Load?.Active
        }).ToArray();

        s["weather"] = _weather == null ? null : PageWeather(_weather);
        s["weather.nocity"] = _config.WeatherCity.Length == 0;

        // Claude: сессии из ~/.claude/sessions, лимиты из файла мода
        _claude.Refresh();
        s["claude"] = new
        {
            h5 = _claude.FiveHour?.Percent,
            wk = _claude.Week?.Percent,
            h5reset = ResetText(_claude.FiveHour),
            wkreset = ResetText(_claude.Week),
            sessions = _claude.Sessions.Take(5).Select(x => new { name = x.Name, state = x.State, min = (int)(DateTime.UtcNow - x.Since).TotalMinutes }).ToArray(),
            count = _claude.Sessions.Count
        };
        // Заряд в шапке: устройства плагинов, без данных прочерком; затем подключённые устройства,
        // о которых знает Windows. Скрытых в настройках нет.
        PluginDevices = Plugins.Devices();
        var now = DateTime.UtcNow;
        var bats = new List<object>();
        foreach (var d in PluginDevices)
        {
            if (d.Charge != null || !_chargeSeen.ContainsKey(d.Id)) _chargeSeen[d.Id] = now;
            if (_config.HiddenBatteries.Contains(d.Id)) continue;
            if (d.Charge != null || !_config.HideAbsentBatteries || now - _chargeSeen[d.Id] < AbsentAfter)
                bats.Add(new { k = d.Kind, p = d.Charge?.Percent, c = d.Charge?.Charging == true });
        }
        foreach (var d in _devices.Devices)
            if (d.Connected && !_config.HiddenBatteries.Contains(d.Id)) bats.Add(new { k = d.Kind, p = (int?)d.Percent, c = d.Charging });
        if (_options.FakeBatteries)
            bats = [new { k = "headset", p = (int?)64, c = false }, new { k = "mouse", p = (int?)12, c = false }, new { k = "gamepad", p = (int?)85, c = true }];
        s["bats"] = bats;
        s["batLow"] = Math.Clamp(_config.BatteryLow, 5, 50);

        var track = _media.Current;
        s["media"] = track == null ? null : new
        {
            app = track.App, title = track.Title, artist = track.Artist, album = track.Album,
            pos = track.Position, dur = track.Duration, playing = track.Playing, cover = track.CoverKey, color = track.CoverColor
        };

        // топ процессов: по десять программ по загрузке и по памяти, сколько строк показать, решает страница
        _procs.Poll();
        static object Rows(IReadOnlyList<ProcApp> list) => list.Select(a => new { n = a.Name, i = a.Icon, c = a.Cpu, m = a.MemoryMb }).ToList();
        s["procs"] = new { cpu = Rows(_procs.ByCpu), mem = Rows(_procs.ByMemory) };

        // условия виджетов «по условию»; у Claude источника пока нет
        var active = new Dictionary<string, bool>
        {
            ["player"] = _media.Active, ["claude"] = _claude.Active, ["net"] = NetBusy(down, up),
            ["disks"] = DisksBusy(diskLoad.Values.Select(d => d.Active).DefaultIfEmpty().Max()),
            ["procs"] = CpuBusy(s["cpu.load"] as double?), ["weather"] = _weather?.RainSoon(_config.WeatherTriggerChance) == true
        };
        s["active"] = active;

        // значения виджетов плагинов лежат под их именами, числа для графиков копятся вместе с остальными
        var pluginSeries = new Dictionary<string, double?>();
        foreach (var w in Plugins.Widgets)
            PluginHost.Safe(w.Entry, () =>
            {
                var values = w.Source.Values;
                // сериализация здесь, а не вместе со всем сообщением: значение, которого JSON не
                // принимает, остановило бы всю панель
                s[w.Id] = JsonSerializer.SerializeToElement(values.ToDictionary(v => v.Key, v => v.Value is double d && !double.IsFinite(d) ? null : v.Value));
                active[w.Id] = w.Source.Active;
                foreach (var key in w.Source.History)
                    pluginSeries[w.Id + "." + key] = values.TryGetValue(key, out var v) && v is IConvertible n and not string and not bool
                        && Convert.ToDouble(n, System.Globalization.CultureInfo.InvariantCulture) is var number && double.IsFinite(number) ? number : null;
                return true;
            }, false);

        string gameKey = string.Join("|", _config.GameApps.Select(a => a.Path));
        if (gameKey != _gameKey)
        {
            _gameKey = gameKey;
            _rtss.GamePaths = new HashSet<string>(_config.GameApps.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);
        }
        var game = _options.FakeGame ? FakeGame() : _rtss.Take();
        double?[] frames = Array.Empty<double?>(), fpsHistory = Array.Empty<double?>();
        if (game is { } g)
        {
            if (!_frames.TryGetValue(g.Name, out var q)) _frames[g.Name] = q = new Queue<double?>();
            if (_lastGame != g.Name && q.Count > 0) q.Enqueue(null);
            foreach (var f in g.FrameTimes) q.Enqueue(f);
            while (q.Count > FrameHistoryLength) q.Dequeue();
            frames = q.ToArray();

            if (!_fpsHistory.TryGetValue(g.Name, out var fq)) _fpsHistory[g.Name] = fq = new Queue<double?>();
            if (_lastGame != g.Name && fq.Count > 0)
            {
                fq.Enqueue(null);   // разрыв тоже точка: счётчик идёт вместе с очередью
                _fpsCount[g.Name] = _fpsCount.GetValueOrDefault(g.Name) + 1;
            }
            fq.Enqueue(g.Fps);
            _fpsCount[g.Name] = _fpsCount.GetValueOrDefault(g.Name) + 1;
            s["fpsq"] = _fpsCount[g.Name];
            while (fq.Count > FpsHistoryLength) fq.Dequeue();
            fpsHistory = fq.ToArray();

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
        s["scene"] = PickLayout();

        var add = new Dictionary<string, double?>();
        foreach (var gone in _history.Keys.Where(k => !Charted.Contains(k) && !pluginSeries.ContainsKey(k)).ToList()) _history.Remove(gone);
        foreach (var key in Charted.Concat(pluginSeries.Keys))
        {
            var v = pluginSeries.TryGetValue(key, out var own) ? own : s[key] as double?;
            if (!_history.TryGetValue(key, out var q)) _history[key] = q = new Queue<double?>();
            q.Enqueue(v);
            while (q.Count > HistoryLength) q.Dequeue();
            add[key] = v;
        }
        // время кадра уходит целиком: оно своё у каждого приложения
        s["ft"] = frames;
        s["fpsh"] = fpsHistory;
        s["q"] = ++_samples;
        _last = s;
        var extra = new Dictionary<string, object?> { ["add"] = add };
        foreach (var v in _views) Send(v, s, extra);
    }

    /// <summary>
    /// A page shows the player card with the equalizer while music plays, or stopped showing
    /// it. Sound is captured and the spectrum sent only while at least one page wants it.
    /// </summary>
    void WantEqualizer(PanelView view, bool want)
    {
        if (want && view.IsVisible) _eqWanted.Add(view);
        else _eqWanted.Remove(view);

        if (_eqWanted.Count > 0 && !_eqTimer.IsEnabled) _eqTimer.Start();
    }

    /// <summary>
    /// One frame of the equalizer: band levels 0..100 to every page that wants them. After the
    /// sound stops the bars fall to zero and the frames stop until the next sound.
    /// </summary>
    void EqTick()
    {
        if (_eqWanted.Count == 0)
        {
            _eqTimer.Stop();
            return;
        }

        var levels = new int[EqBands];
        if (_options.FakeMedia)
        {
            // выдуманный трек: спектр тоже выдуманный, басы громче верхов, звук не снимается
            double t = Environment.TickCount64 / 1000.0;
            for (int i = 0; i < EqBands; i++)
                levels[i] = (int)Math.Round(Math.Clamp(88 - i * 2.2 + 14 * Math.Sin(t * 2.3 + i * .7) + _rnd.Next(-8, 9), 4, 100));
        }
        else
        {
            _audio.WantCapture();
            bool any = _spectrum.Update(_audio);
            if (!any && !_eqShown) return;   // тишина уже на странице: кадры не нужны
            _eqShown = any;
            for (int i = 0; i < EqBands; i++) levels[i] = (int)Math.Round(_spectrum.Levels[i] * 100);
        }
        string json = JsonSerializer.Serialize(new { eq = levels });
        foreach (var v in _eqWanted) v.Post(json);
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

    /// <summary>The weather for the page: now, the 24 hours ahead with the current one first, and the week.</summary>
    object PageWeather(Weather w)
    {
        var days = w.DaysAhead.Take(7).ToList();
        return new
        {
            temp = w.Temp, feels = w.Feels, text = w.Text, icon = w.Icon, day = w.IsDay,
            // в настройках город с областью и страной, в заголовке карточки хватает города
            city = _weatherPlace.Split(',')[0].Trim(), wind = Math.Round(w.Wind), hum = w.Humidity,
            rise = days.Count > 0 ? days[0].Sunrise.ToString("HH:mm") : null,
            set = days.Count > 0 ? days[0].Sunset.ToString("HH:mm") : null,
            hours = w.HoursAhead.Take(25).Select(h => new { h = h.Time.ToString("HH:mm"), t = h.Temp, i = h.Icon, d = h.IsDay, p = h.Rain }).ToArray(),
            days = days.Select(d => new { d = d.Date.ToString("yyyy-MM-dd"), lo = d.Min, hi = d.Max, i = d.Icon }).ToArray()
        };
    }

    /// <summary>Gives the plugins the city once its coordinates are known.</summary>
    void SharePlace(WeatherSource source)
    {
        if (source.Coords is { } at) Plugins.Place = new(source.ResolvedName, at.Lat, at.Lon);
    }

    async Task WeatherLoop(WeatherSource source, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var wait = TimeSpan.FromMinutes(10);
            try
            {
                var w = await source.FetchAsync(token);
                if (token.IsCancellationRequested) return;
                SharePlace(source);
                _weatherPlace = source.ResolvedName;
                _weather = w;
                _weatherError = null;
                _weatherTime = DateTime.Now;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Write("погода", ex.Message);
                _weatherError = ex.Message;
                wait = TimeSpan.FromMinutes(2);
            }
            try { await Task.Delay(wait, token); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Charge that Windows reports, read off the UI thread: walking the device tree takes a moment.</summary>
    async Task DeviceBatteryLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await Task.Run(_devices.Refresh);
            try { await Task.Delay(TimeSpan.FromSeconds(30), token); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Sandbox runs write the page to panel.png every 5 s and may end on their own.</summary>
    async Task SandboxLoop(CancellationToken token)
    {
        var start = DateTime.UtcNow;
        bool killed = false;
        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(5000, token); } catch (OperationCanceledException) { return; }
            // --kill-browser: проверка восстановления после падения браузера, как от хука RivaTuner
            if (!killed && _options.KillBrowserAfterSeconds > 0 && DateTime.UtcNow - start >= TimeSpan.FromSeconds(_options.KillBrowserAfterSeconds))
            {
                killed = true;
                try
                {
                    uint pid = _window.View.CoreWebView2?.BrowserProcessId ?? 0;
                    Log.Write("песочница", "процесс браузера " + pid + " завершается");
                    if (pid != 0) System.Diagnostics.Process.GetProcessById((int)pid).Kill();
                }
                catch (Exception ex) { Log.Write("песочница", "браузер не завершён: " + ex.Message); }
            }
            try
            {
                await _window.View.SnapshotAsync(Path.Combine(Config.Folder, "panel.png"));
                // холст окна настроек: снимок окна через WPF его не видит, WebView2 рисуется своим окном
                foreach (var v in _views.Where(v => v.IsPreview && v.IsVisible))
                    await v.SnapshotAsync(Path.Combine(Config.Folder, "canvas.png"));
            }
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
        _eqTimer.Stop();
        _audio.Dispose();
        _rtss.Dispose();
        _media.Dispose();
        _ping.Dispose();
        Plugins.Dispose();
        _window.Close();
    }
}

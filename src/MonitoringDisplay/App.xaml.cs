using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace MonitoringDisplay;

/// <summary>
/// Single instance, the journal, the .NET update watch and the host.
///
/// Arguments:
/// <c>--sandbox &lt;folder&gt;</c> settings and journal in that folder, own mutex, hidden window and
/// panel.png written every 5 s, so a test run disturbs neither the working copy nor the screen;
/// <c>--exit-after &lt;s&gt;</c> ends a sandbox run; <c>--panel-dir &lt;folder&gt;</c> reads the page from
/// disk; <c>--fake-game</c> feeds made-up game data to check the game layout; <c>--fake-batteries</c> puts made-up
/// charge levels in the header; <c>--fake-media</c> plays a made-up track with its own cover and
/// spectrum; <c>--page &lt;n&gt;</c>
/// opens the settings window on that section; <c>--place &lt;layout&gt;:&lt;n&gt;</c> opens the layout and
/// widget pages on that layout, main, game or an id from config.json, with that place selected; <c>--kill-browser &lt;s&gt;</c> kills the WebView2 browser
/// process after that many seconds, to check that the page comes back; <c>--panel-size &lt;w&gt;x&lt;h&gt;</c>
/// gives a sandbox panel that size in pixels, to see the other forms of the grid without such a screen;
/// <c>--after-update &lt;pid&gt;</c> marks the copy an update started, which reports in to that process
/// once its panel page has loaded. In a sandbox, <c>--update-api &lt;url&gt;</c> asks that address
/// instead of GitHub and <c>--install-update</c> installs what it finds without the window.
/// </summary>
public partial class App : Application
{
    Mutex? _single;
    Host? _host;
    RuntimeWatch? _runtime;

    protected override void OnStartup(StartupEventArgs e)
    {
        // --make-icon <файл>: значок программы и лист предпросмотра из того же рисунка, без запуска
        if (Arg(e.Args, "--make-icon") is string icon)
        {
            AppIcon.Write(Path.GetFullPath(icon));
            Shutdown();
            return;
        }

        string? sandbox = Arg(e.Args, "--sandbox");
        if (sandbox != null) Config.Folder = Path.GetFullPath(sandbox);

        Log.Start(Path.Combine(Config.Folder, "MonitoringDisplay.log"));
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Write("сбой", a.ExceptionObject?.ToString() ?? "");
        DispatcherUnhandledException += (_, a) => Log.Write("сбой", a.Exception.ToString());

        // у каждой песочницы свой мьютекс: снимки README снимаются в нескольких песочницах сразу,
        // иначе шесть проб по 11 минут шли бы час
        string mutex = sandbox == null ? @"Local\MonitoringDisplaySingleInstance"
                                       : @"Local\MonitoringDisplaySandbox-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(Config.Folder.ToLowerInvariant())))[..12];
        _single = new Mutex(true, mutex, out bool first);
        if (!first)
        {
            Log.Write("запуск", "уже запущена другая копия, эта выходит");
            Text.Loc.Configure(Path.Combine(Config.Folder, "lang"));
            Text.Loc.Load(Config.Load().Language);
            if (sandbox == null && !AskToOpen())
                MessageBox.Show(Text.Loc.T("app.running"), "MonitoringDisplay", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);

        // одна живая копия настроек на окно и на панель: правки применяются сразу
        var plugins = new PluginHost();
        var config = Config.Load(c =>
        {
            Text.Loc.Configure(Path.Combine(Config.Folder, "lang"));
            Text.Loc.Load(c.Language);
            PluginHost.Migrate(c);
            plugins.Scan();
            plugins.Apply(c.Plugins, c.PluginOptions);
        });
        config.Language = Text.Loc.Language;
        config.PanelLanguage = Text.Loc.Known(config.PanelLanguage, "en");

        var options = new RunOptions(
            sandbox != null,
            Arg(e.Args, "--panel-dir") is string dir ? Path.GetFullPath(dir) : null,
            int.TryParse(Arg(e.Args, "--exit-after"), out int s) ? s : 0,
            e.Args.Contains("--fake-game"),
            int.TryParse(Arg(e.Args, "--kill-browser"), out int kill) ? kill : 0,
            e.Args.Contains("--fake-batteries"),
            e.Args.Contains("--fake-media"),
            Arg(e.Args, "--panel-size")?.Split('x') is [var pw, var ph] && int.TryParse(pw, out int panelW) && int.TryParse(ph, out int panelH) ? (panelW, panelH) : null,
            e.Args.Contains("--fake-procs"));

        if (Arg(e.Args, "--place")?.Split(':') is [var placeScreen, var placeIndex] && int.TryParse(placeIndex, out int placeAt))
            MonitoringDisplay.MainWindow.StartPlace = (placeScreen, placeAt);

        _host = new Host(options, config, plugins);
        _window = new MainWindow(config, _host, options.Sandbox,
                                 int.TryParse(Arg(e.Args, "--page"), out int page) ? page : 0,
                                 RuntimeWatch.HasArg(RuntimeWatch.MinimizedArg));
        _window.ExitRequested += Quit;
        if (sandbox != null)
        {
            if (Arg(e.Args, Updater.ApiArg) is string api) UpdateCheck.Api = api;
            _window.InstallWithoutAsking = e.Args.Contains(Updater.InstallArg);
        }
        _window.HandOff = async minimized =>
        {
            // Новая копия считает себя второй, пока мьютекс существует, даже свободный: проверка
            // смотрит, создан ли он заново. Поэтому он не только отпускается, но и закрывается.
            _single!.ReleaseMutex();
            _single.Dispose();
            string? error = await Updater.HandOffAsync(Updater.PassOn(e.Args), minimized);
            if (error != null)
            {
                // новая копия снята или вышла сама; брошенный ею мьютекс захватывается всё равно
                _single = new Mutex(true, mutex, out bool mine);
                if (!mine)
                    try { _single.WaitOne(0); } catch (AbandonedMutexException) { }
            }
            return error;
        };
        _host.ExitRequested += () => _window.CloseForExit();
        _host.Start();
        _window.Show();
        if (sandbox == null) AnswerSecondStart();

        _runtime = new RuntimeWatch();
        _runtime.Replaced += (old, now) =>
        {
            Log.Write("запуск", $"рантайм {old} удалён обновлением, перезапуск на {now}");
            bool hidden = _window.OutOfSight;
            _window.CloseForExit();
            _single!.ReleaseMutex();
            _single.Dispose();
            var args = e.Args.Where(a => a != RuntimeWatch.MinimizedArg).Select(a => a.Contains(' ') ? "\"" + a + "\"" : a).ToList();
            if (hidden) args.Add(RuntimeWatch.MinimizedArg);
            if (RuntimeWatch.Launch(args.Count > 0 ? " " + string.Join(" ", args) : "")) RuntimeWatch.EndNow();
        };
    }

    const string OpenSignal = @"Local\MonitoringDisplayOpen";
    EventWaitHandle? _openSignal;

    /// <summary>
    /// A second start opens the window of the running copy. With the window in the tray and the
    /// panel over the only screen, taskbar included, nothing else on that screen leads to it.
    /// </summary>
    void AnswerSecondStart()
    {
        _openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSignal);
        ThreadPool.RegisterWaitForSingleObject(_openSignal, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!_quitting) _window?.ShowFromTray();
        }), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Asks the running copy to open its window; false when its version has no such signal (before 0.15.1).</summary>
    static bool AskToOpen()
    {
        if (!EventWaitHandle.TryOpenExisting(OpenSignal, out var signal)) return false;
        using (signal)
        {
            Native.AllowSetForegroundWindow(-1);   // вывести окно вперёд Windows разрешает только этой копии
            return signal.Set();
        }
    }

    MainWindow? _window;
    bool _quitting;

    void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        _host?.Dispose();
        Shutdown();
    }

    static string? Arg(string[] args, string name)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }
}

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
/// disk; <c>--fake-game</c> feeds made-up game data to check the game layout.
/// </summary>
public partial class App : Application
{
    Mutex? _single;
    Host? _host;
    RuntimeWatch? _runtime;

    protected override void OnStartup(StartupEventArgs e)
    {
        string? sandbox = Arg(e.Args, "--sandbox");
        if (sandbox != null) Config.Folder = Path.GetFullPath(sandbox);

        Log.Start(Path.Combine(Config.Folder, "MonitoringDisplay.log"));
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Write("сбой", a.ExceptionObject?.ToString() ?? "");
        DispatcherUnhandledException += (_, a) => Log.Write("сбой", a.Exception.ToString());

        _single = new Mutex(true, sandbox == null ? @"Local\MonitoringDisplaySingleInstance" : @"Local\MonitoringDisplaySandbox", out bool first);
        if (!first)
        {
            if (sandbox == null)
                MessageBox.Show("MonitoringDisplay уже запущен.", "MonitoringDisplay", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);

        var options = new RunOptions(
            sandbox != null,
            Arg(e.Args, "--panel-dir") is string dir ? Path.GetFullPath(dir) : null,
            int.TryParse(Arg(e.Args, "--exit-after"), out int s) ? s : 0,
            e.Args.Contains("--fake-game"));

        _host = new Host(options);
        _host.ExitRequested += Quit;
        _host.Start();

        _runtime = new RuntimeWatch();
        _runtime.Replaced += (old, now) =>
        {
            Log.Write("запуск", $"рантайм {old} удалён обновлением, перезапуск на {now}");
            _host.Dispose();
            _single.ReleaseMutex();
            _single.Dispose();
            string args = string.Join(" ", e.Args.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));
            if (RuntimeWatch.Launch(args.Length > 0 ? " " + args : "")) RuntimeWatch.EndNow();
        };
    }

    void Quit()
    {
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

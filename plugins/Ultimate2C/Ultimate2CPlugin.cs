using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MonitoringDisplay.Plugins;

namespace MonitoringDisplay.Ultimate2C;

/// <summary>
/// Charge of the 8BitDo Ultimate 2C Wireless gamepad through its 2.4 GHz dongle.
///
/// The stock firmware does not report it over 2.4 GHz: the gamepad and the dongle have to be
/// flashed with the patched one. Windows sees a wired Xbox 360 controller and knows no charge.
/// </summary>
public sealed class Ultimate2CPlugin : IPanelPlugin
{
    IPluginContext? _context;
    Gamepad? _gamepad;

    bool Russian => _context?.Language == "ru";

    public int ApiVersion => PluginApi.Version;
    public string Id => "ultimate-2c";
    public string Name => "8BitDo Ultimate 2C";
    public string Description => Russian ? "Заряд геймпада Ultimate 2C Wireless через донгл 2.4 ГГц. Нужны изменённые прошивки геймпада и донгла, с заводскими заряд не читается."
                                         : "Charge of the Ultimate 2C Wireless gamepad through its 2.4 GHz dongle. Requires patched firmware in the gamepad and the dongle: the stock one does not report the charge.";

    public IReadOnlyList<IChargeDevice> Devices => _gamepad == null ? [] : [_gamepad];

    public void Start(IPluginContext context)
    {
        _context = context;
        _gamepad = new Gamepad(() => Russian ? "Геймпад (8BitDo Ultimate 2C)" : "Gamepad (8BitDo Ultimate 2C)", context.Log);
    }

    public void Dispose()
    {
        _gamepad?.Dispose();
        _gamepad = null;
    }
}

/// <summary>
/// The gamepad as a device of the panel. A loop of its own watches the USB device and asks for
/// the charge; <see cref="Charge"/> hands out the last answer between the requests.
/// </summary>
sealed class Gamepad : IChargeDevice, IDisposable
{
    /// <summary>How often to look whether the dongle is there: when the gamepad turns off, the dongle comes back under another PID.</summary>
    static readonly TimeSpan Watch = TimeSpan.FromSeconds(2);

    static readonly TimeSpan Period = TimeSpan.FromMinutes(1);

    /// <summary>After a failure or a zero, which the dongle answers until the gamepad has sent its charge.</summary>
    static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);

    /// <summary>Failures in a row after which the last charge is dropped.</summary>
    const int Failures = 3;

    readonly Func<string> _name;
    readonly Action<string> _log;
    readonly CancellationTokenSource _cancel = new();

    // ссылка меняется целиком: Charge? из двух полей поток окна мог бы прочесть наполовину
    volatile object? _charge;
    string _logged = "";

    public Gamepad(Func<string> name, Action<string> log)
    {
        _name = name;
        _log = log;
        var token = _cancel.Token;
        Task.Run(() => LoopAsync(token));
    }

    public string Id => "gamepad";
    public string Name => _name();
    public ChargeKind Kind => ChargeKind.Gamepad;
    public Charge? Charge => _charge as Charge?;

    async Task LoopAsync(CancellationToken token)
    {
        long next = 0;
        int failed = 0;
        try
        {
            for (; ; await Task.Delay(Watch, token))
            {
                try
                {
                    var paths = Dongle.Find();
                    if (paths.Count == 0)
                    {
                        Report(null, "геймпад не на связи");
                        next = 0;
                        failed = 0;
                        continue;
                    }
                    if (Environment.TickCount64 < next) continue;

                    next = Environment.TickCount64 + (long)Retry.TotalMilliseconds;
                    int? percent = await AskAsync(paths, token);
                    failed = 0;
                    if (percent == null) Report(null, "донгл с изменённой прошивкой не найден");
                    else if (percent is < 1 or > 100) Report(null, "геймпад ещё не прислал заряд");
                    else Report(new Charge(percent.Value, false), percent + " %");
                    if (percent is null or (>= 1 and <= 100)) next = Environment.TickCount64 + (long)Period.TotalMilliseconds;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    if (++failed >= Failures) Report(null, ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The percent from the first dongle with the patched firmware; null if there is none, e.g. the gamepad is on its cable.</summary>
    static async Task<int?> AskAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        Exception? error = null;
        foreach (var path in paths)
            try
            {
                using var dongle = Dongle.Open(path);
                if (dongle != null && await dongle.IsPatchedAsync(token)) return await dongle.ChargeAsync(token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested) { error = ex; }
        return error == null ? null : throw error;
    }

    void Report(Charge? charge, string state)
    {
        if (_cancel.IsCancellationRequested) return;
        _charge = charge;
        if (state == _logged) return;
        _logged = state;
        _log(state);
    }

    public void Dispose() => _cancel.Cancel();
}

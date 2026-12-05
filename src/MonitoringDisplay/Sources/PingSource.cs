using System;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace MonitoringDisplay.Sources;

/// <summary>
/// Round trip to an address the user chose, every 2 s, for the network card. Off while the
/// address is empty: pinging an outside server is a packet leaving the machine, so it is not
/// done unasked.
/// </summary>
public sealed class PingSource : IDisposable
{
    readonly Func<string> _host;
    readonly CancellationTokenSource _cancel = new();
    volatile int _ms = -1;
    string _logged = "";

    public PingSource(Func<string> host)
    {
        _host = host;
        _ = Loop(_cancel.Token);
    }

    /// <summary>The last round trip in ms, or null when the ping is off or got no answer.</summary>
    public int? Ms => _ms >= 0 ? _ms : null;

    async Task Loop(CancellationToken token)
    {
        using var ping = new Ping();
        while (!token.IsCancellationRequested)
        {
            string host = _host().Trim();
            if (host.Length == 0)
            {
                _ms = -1;
            }
            else
            {
                try
                {
                    var reply = await ping.SendPingAsync(host, 1000);
                    _ms = reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : -1;
                    if (reply.Status != IPStatus.Success && _logged != host + reply.Status)
                    {
                        _logged = host + reply.Status;
                        Log.Write("сеть", $"пинг {host}: {reply.Status}");
                    }
                }
                catch (Exception ex)
                {
                    _ms = -1;
                    if (_logged != host + ex.GetType().Name)
                    {
                        _logged = host + ex.GetType().Name;
                        Log.Write("сеть", $"пинг {host}: {ex.Message}");
                    }
                }
            }
            try { await Task.Delay(2000, token); } catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose() => _cancel.Cancel();
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace MonitoringDisplay.Sources;

/// <summary>A network adapter for the settings: Windows id and the name shown in Settings → Network.</summary>
public sealed record NetAdapter(string Id, string Name, string Description);

/// <summary>
/// What Windows tells without AIDA64: processor load, memory, and traffic per adapter.
///
/// Load and memory stand in for AIDA64 values that are missing, so the panel shows something on
/// a machine without it. Traffic always comes from here: AIDA64 publishes only its "NIC1", and
/// which adapter that is it does not say, while here the adapter is chosen by name.
/// </summary>
public sealed class WindowsStats
{
    [DllImport("kernel32.dll")]
    static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    long _idle, _kernel, _user;

    /// <summary>Processor load in percent since the previous call, once a second.</summary>
    public double? CpuLoad()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
        long di = idle - _idle, dt = kernel - _kernel + user - _user;   // время ядра включает простой
        bool first = _kernel == 0;
        (_idle, _kernel, _user) = (idle, kernel, user);
        if (first || dt <= 0) return null;
        return Math.Clamp(100.0 * (dt - di) / dt, 0, 100);
    }

    /// <summary>Used and total physical memory, in megabytes, as AIDA64 counts them.</summary>
    public (double Used, double Total)? Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return null;
        return ((m.ullTotalPhys - m.ullAvailPhys) / 1048576.0, m.ullTotalPhys / 1048576.0);
    }

    // ---- сеть ----------------------------------------------------------------

    string? _netId, _chosen;
    NetworkInterface? _nic;
    DateTime _repick;
    long _rx, _tx;
    DateTime _netTime;

    /// <summary>Adapters that carry traffic: up, not loopback and not a tunnel of the system.</summary>
    public static IReadOnlyList<NetAdapter> Adapters()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .OrderByDescending(n => n.OperationalStatus == OperationalStatus.Up)
                .ThenByDescending(HasGateway)
                .Select(n => new NetAdapter(n.Id, n.Name, n.Description))
                .ToList();
        }
        catch { return Array.Empty<NetAdapter>(); }
    }

    static bool HasGateway(NetworkInterface n)
    {
        try { return n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any)); }
        catch { return false; }
    }

    /// <summary>
    /// The adapter traffic is counted on: the chosen one if it is there, otherwise the one that
    /// leads to the internet — up, with a gateway, physical before virtual. A VPN adapter also
    /// has a gateway, but its traffic passes the physical one as well, so the physical one wins.
    /// </summary>
    public static NetworkInterface? Pick(string chosen)
    {
        try
        {
            var all = NetworkInterface.GetAllNetworkInterfaces();
            if (chosen.Length > 0 && all.FirstOrDefault(n => n.Id == chosen) is { } exact) return exact;
            return all.Where(n => n.OperationalStatus == OperationalStatus.Up
                                  && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                      .OrderByDescending(HasGateway)
                      .ThenByDescending(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)
                      .ThenByDescending(n => n.Speed)
                      .FirstOrDefault();
        }
        catch { return null; }
    }

    /// <summary>The adapter counted at the last read, for the network page.</summary>
    public string? NetName { get; private set; }

    /// <summary>Download and upload in KB/s since the previous call, as AIDA64 gave them.</summary>
    public (double? Down, double? Up) Net(string chosen)
    {
        // адаптер выбирается заново раз в 10 с или при смене выбора: перебор всех адаптеров
        // каждую секунду не нужен, а счётчики берутся у выбранного свежими
        if (chosen != _chosen || DateTime.UtcNow >= _repick)
        {
            _nic = Pick(chosen);
            _chosen = chosen;
            _repick = DateTime.UtcNow.AddSeconds(10);
        }
        var nic = _nic;
        NetName = nic?.Name;
        if (nic == null) { _netId = null; return (null, null); }

        IPInterfaceStatistics stats;
        try { stats = nic.GetIPStatistics(); }
        catch { return (null, null); }

        var now = DateTime.UtcNow;
        long rx = stats.BytesReceived, tx = stats.BytesSent;
        bool same = nic.Id == _netId;
        double seconds = (now - _netTime).TotalSeconds;
        var prev = (_rx, _tx);
        (_netId, _rx, _tx, _netTime) = (nic.Id, rx, tx, now);
        if (!same || seconds <= 0 || rx < prev._rx || tx < prev._tx) return (null, null);
        return ((rx - prev._rx) / 1024.0 / seconds, (tx - prev._tx) / 1024.0 / seconds);
    }
}

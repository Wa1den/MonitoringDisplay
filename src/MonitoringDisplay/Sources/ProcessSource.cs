using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace MonitoringDisplay.Sources;

/// <summary>A program in the top: every process of one executable summed, as on the Apps tab of Task Manager.</summary>
/// <param name="Icon">Key of its icon for https://panel.local/icon?k=…, null when there is none.</param>
/// <param name="Cpu">Processor load, percent of the whole processor, averaged over a few seconds.</param>
/// <param name="MemoryMb">Private working set, the "Memory" column of Task Manager.</param>
public sealed record ProcApp(string Name, string? Icon, double Cpu, double MemoryMb);

/// <summary>
/// The programs that load the processor or hold memory the most.
///
/// All processes come from one call of <c>NtQuerySystemInformation(SystemProcessInformation)</c>:
/// it needs no administrator rights, opens no process and takes 1–3 ms. <c>Process.GetProcesses()</c>
/// with <c>TotalProcessorTime</c> opens every process, throws on protected ones and on those run as
/// administrator, and leaves much garbage every second. A process is opened once, with the limited
/// right, only to learn its executable; one that refuses is counted under its image name.
/// </summary>
public sealed class ProcessSource
{
    const int SystemProcessInformation = 5;
    const uint StatusInfoLengthMismatch = 0xC0000004;
    const int Top = 10;

    // секунды усреднения загрузки: без него строки скачут каждую секунду
    const int CpuWindow = 4;

    byte[] _buffer = new byte[512 * 1024];
    readonly Stopwatch _clock = Stopwatch.StartNew();
    long _lastTicks;
    Dictionary<(long Pid, long Created), long> _lastTimes = new();

    // путь exe процесса по pid и времени создания: pid переиспользуется, а время — нет
    readonly Dictionary<(long Pid, long Created), string> _paths = new();
    readonly Dictionary<string, Queue<double>> _cpu = new();
    readonly Dictionary<string, string> _names = new();
    readonly Dictionary<string, string?> _iconKeys = new();
    readonly Dictionary<string, byte[]> _icons = new();
    List<string> _cpuOrder = new(), _memOrder = new();

    readonly IReadOnlyList<ProcApp>? _demo;

    /// <param name="demo">Made-up programs instead of the real ones, for README shots: real process names would show what the user runs.</param>
    public ProcessSource(bool demo = false)
    {
        if (demo)
            _demo = new ProcApp[]
            {
                new("Cyberpunk 2077", null, 38.4, 7240), new("Google Chrome", null, 9.6, 2150), new("OBS Studio", null, 6.2, 610),
                new("Visual Studio Code", null, 3.1, 980), new("Discord", null, 2.4, 540), new("Desktop Window Manager", null, 2.2, 160),
                new("Steam", null, 1.3, 420), new("Spotify", null, 1.1, 330), new("Telegram", null, 0.5, 280), new("Windows Explorer", null, 0.4, 190),
            };
    }

    public IReadOnlyList<ProcApp> ByCpu { get; private set; } = Array.Empty<ProcApp>();
    public IReadOnlyList<ProcApp> ByMemory { get; private set; } = Array.Empty<ProcApp>();

    /// <summary>The icon by its key, for https://panel.local/icon?k=…</summary>
    public (byte[] Data, string Mime)? Icon(string key) => _icons.TryGetValue(key, out var png) ? (png, "image/png") : null;

    public void Poll()
    {
        if (_demo != null)
        {
            ByCpu = _demo.OrderByDescending(a => a.Cpu).ToList();
            ByMemory = _demo.OrderByDescending(a => a.MemoryMb).ToList();
            return;
        }

        var procs = Read();
        if (procs == null) return;

        long now = _clock.ElapsedTicks;
        double elapsed100ns = (now - _lastTicks) * 1e7 / Stopwatch.Frequency;
        bool first = _lastTicks == 0;
        _lastTicks = now;

        var times = new Dictionary<(long, long), long>(procs.Count);
        var cpuNow = new Dictionary<string, double>();
        var mem = new Dictionary<string, double>();
        foreach (var p in procs)
        {
            var id = (p.Pid, p.Created);
            times[id] = p.Time;
            if (!_paths.TryGetValue(id, out var path)) _paths[id] = path = GameApps.PathOf((uint)p.Pid);
            string key = path.Length > 0 ? path.ToLowerInvariant() : "name:" + p.Image.ToLowerInvariant();
            if (!_names.ContainsKey(key)) _names[key] = path.Length > 0 ? GameApps.TitleOf(path) : Path.GetFileNameWithoutExtension(p.Image);

            // процесс, которого на прошлом проходе не было, загрузку покажет со следующего
            double load = !first && _lastTimes.TryGetValue(id, out long was) && elapsed100ns > 0
                ? (p.Time - was) / (elapsed100ns * Environment.ProcessorCount) * 100 : 0;
            cpuNow[key] = cpuNow.GetValueOrDefault(key) + Math.Max(0, load);
            mem[key] = mem.GetValueOrDefault(key) + p.PrivateBytes / 1048576.0;
        }
        _lastTimes = times;
        foreach (var gone in _paths.Keys.Where(id => !times.ContainsKey(id)).ToList()) _paths.Remove(gone);

        // окно усреднения: у программы, которой больше нет, история уходит
        foreach (var key in _cpu.Keys.Where(k => !cpuNow.ContainsKey(k)).ToList()) _cpu.Remove(key);
        foreach (var (key, value) in cpuNow)
        {
            if (!_cpu.TryGetValue(key, out var q)) _cpu[key] = q = new Queue<double>();
            q.Enqueue(value);
            while (q.Count > CpuWindow) q.Dequeue();
        }
        var cpu = _cpu.ToDictionary(kv => kv.Key, kv => kv.Value.Average());

        _cpuOrder = Rank(_cpuOrder, cpu, (above, below) => below > above * 1.15 + 0.3);
        _memOrder = Rank(_memOrder, mem, (above, below) => below > above * 1.05 + 20);

        ProcApp App(string key) => new(_names[key], IconKey(key), Math.Round(cpu.GetValueOrDefault(key), 1), Math.Round(mem.GetValueOrDefault(key)));
        ByCpu = _cpuOrder.Select(App).ToList();
        ByMemory = _memOrder.Select(App).ToList();
    }

    /// <summary>
    /// The top by a value with hysteresis: the previous order stays, and a program moves above
    /// its neighbour only when it is ahead by the margin <paramref name="overtakes"/> gives.
    /// Without it two programs at nearly the same load swap rows every second.
    /// </summary>
    static List<string> Rank(List<string> previous, Dictionary<string, double> values, Func<double, double, bool> overtakes)
    {
        var list = previous.Where(values.ContainsKey).ToList();
        list.AddRange(values.Where(kv => !list.Contains(kv.Key)).OrderByDescending(kv => kv.Value).Take(Top * 2).Select(kv => kv.Key));
        for (int i = 1; i < list.Count; i++)
            for (int j = i; j > 0 && overtakes(values[list[j - 1]], values[list[j]]); j--)
                (list[j - 1], list[j]) = (list[j], list[j - 1]);
        return list.Take(Top).ToList();
    }

    /// <summary>The icon of a program, taken from its exe the first time it reaches the top.</summary>
    string? IconKey(string key)
    {
        if (_iconKeys.TryGetValue(key, out var known)) return known;
        string? result = null;
        if (!key.StartsWith("name:") && Extract(key) is { } png)
        {
            result = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..12];
            _icons[result] = png;
        }
        return _iconKeys[key] = result;
    }

    static byte[]? Extract(string path)
    {
        // 64 px: на сцене строка около 44 px, а панель бывает и крупнее
        var icons = new IntPtr[1];
        var ids = new int[1];
        if (PrivateExtractIconsW(path, 0, 64, 64, icons, ids, 1, 0) != 1 || icons[0] == IntPtr.Zero) return null;
        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            DestroyIcon(icons[0]);
        }
    }

    readonly record struct Proc(long Pid, long Created, string Image, long Time, long PrivateBytes);

    /// <summary>
    /// Every process from the kernel. Offsets of <c>SYSTEM_PROCESS_INFORMATION</c> on x64: the
    /// next entry +0x00, private working set +0x08, create time +0x20, user and kernel time
    /// +0x28 and +0x30 (100 ns), image name +0x38 (UNICODE_STRING), pid +0x50.
    /// </summary>
    unsafe List<Proc>? Read()
    {
        uint status;
        while (true)
        {
            int needed;
            fixed (byte* p = _buffer)
                status = NtQuerySystemInformation(SystemProcessInformation, p, _buffer.Length, out needed);
            if (status != StatusInfoLengthMismatch) break;
            // запас: между вызовами процессов может стать больше
            _buffer = new byte[Math.Max(_buffer.Length * 2, needed + 65536)];
        }
        if (status != 0) return null;

        var list = new List<Proc>(400);
        fixed (byte* start = _buffer)
        {
            byte* p = start;
            while (true)
            {
                long pid = (long)*(IntPtr*)(p + 0x50);
                // pid 0 — «Бездействие системы»: его время не нагрузка
                if (pid != 0)
                {
                    ushort length = *(ushort*)(p + 0x38);
                    char* name = *(char**)(p + 0x40);
                    string image = name != null && length > 0 ? new string(name, 0, length / 2) : "System";
                    list.Add(new Proc(pid, *(long*)(p + 0x20), image, *(long*)(p + 0x28) + *(long*)(p + 0x30), *(long*)(p + 0x08)));
                }
                uint next = *(uint*)p;
                if (next == 0) break;
                p += next;
            }
        }
        return list;
    }

    [DllImport("ntdll.dll")]
    static extern unsafe uint NtQuerySystemInformation(int infoClass, byte* info, int length, out int returned);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, uint count, uint flags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;
using System.Threading;

namespace MonitoringDisplay.Sources;

/// <summary>
/// The running game, its frame rate and frame times, from RivaTuner Statistics Server.
///
/// AIDA64 passes on only the frame rate. The frame time comes from RTSS's own shared memory,
/// <c>RTSSSharedMemoryV2</c>: an array of entries, one per hooked process. Offsets inside an
/// entry were checked on RTSS 2.21 (header version 0x00020015, entry 12416 bytes): name at +4,
/// 260 bytes; time0 +268, time1 +272 (ms) and frames +276 of the last averaging period.
///
/// Those three and the frame time at +280 change once a second, at the end of the period:
/// polled every millisecond, they gave one frame time per second. Every frame goes into a
/// ring of 1024 frame times in µs at +924, and the count of frames written so far is at +920;
/// the newest is at (count − 1) mod 1024. Checked 05.12.2026 on a game at about 100 fps:
/// 31 frames in 0.3 s, exactly the slots between the two counts changed.
///
/// RTSS hooks every process that draws through Direct3D or OpenGL, browsers and Qt programs
/// included, so an entry alone does not make a game. A game is the foreground process when RTSS
/// counts frames for it and its window covers the whole screen or its executable is on the list
/// of games in a window: a 16:9 game on an ultrawide screen leaves bars at the sides (11.12.2026).
/// </summary>
public sealed class RtssSource : IDisposable
{
    const uint Signature = 0x52545353;   // 'RTSS'

    readonly object _gate = new();
    readonly Thread _thread;
    volatile bool _stop;

    /// <summary>
    /// What is kept per application, so Alt+Tab out and back continues the session: start time
    /// and the frames for 1% low. Forgotten after 10 minutes away, then it counts as a new session.
    /// </summary>
    sealed class Session
    {
        public DateTime Since;
        public DateTime LastSeen;
        public readonly Queue<double> Recent = new();   // кадры, около минуты на 300 fps
    }

    static readonly TimeSpan SessionKeep = TimeSpan.FromMinutes(10);

    // под замком
    string? _game;
    Session? _session;
    readonly Dictionary<string, Session> _sessions = new();
    double _fps;
    readonly List<double> _buckets = new();      // худший кадр за каждые 0,2 с, мс, ещё не отданные
    DateTime _lastSeen;

    /// <summary>Executables that count as games without covering the screen; replaced whole, read by the polling thread.</summary>
    public volatile HashSet<string> GamePaths = new(StringComparer.OrdinalIgnoreCase);

    public RtssSource()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "RTSS" };
        _thread.Start();
    }

    /// <summary>The game, or null; held 5 s after the game loses focus, so Alt+Tab does not flicker the layout.</summary>
    public (string Name, DateTime Since, double Fps, double Low1, double[] FrameTimes)? Take()
    {
        lock (_gate)
        {
            if (_game == null || _session == null) { _buckets.Clear(); return null; }

            double low = 0;
            if (_session.Recent.Count > 20)
            {
                var sorted = _session.Recent.OrderBy(x => x).ToArray();
                double p99 = sorted[(int)Math.Min(sorted.Length - 1, sorted.Length * 0.99)];
                low = p99 > 0 ? 1000 / p99 : 0;
            }
            var frames = _buckets.ToArray();
            _buckets.Clear();
            return (_game, _session.Since, _fps, low, frames);
        }
    }

    const int RingSize = 1024;
    const int RingOffset = 924;
    const int RingCount = 920;

    void Run()
    {
        try
        {
            while (!_stop)
            {
                bool gaming = Poll();
                // в игре 0,2 с: столько стоит точка на графике, а в кольце RTSS кадров на 4 с и больше
                Thread.Sleep(gaming ? 200 : 1000);
            }
        }
        catch (Exception ex)
        {
            Log.Write("rtss", "опрос остановлен: " + ex);
        }
    }

    MemoryMappedFile? _map;
    MemoryMappedViewAccessor? _view;
    uint _pid;
    long _entry = -1;
    uint _lastCount;
    DateTime _nextForegroundCheck;

    /// <summary>One look at RTSS; returns whether a game is being followed.</summary>
    bool Poll()
    {
        var now = DateTime.UtcNow;

        if (now >= _nextForegroundCheck)
        {
            _nextForegroundCheck = now.AddSeconds(1);
            FindGame(now);
        }

        if (_entry < 0 || _view == null)
        {
            lock (_gate)
                if (_game != null && now - _lastSeen > TimeSpan.FromSeconds(5)) _game = null;
            return false;
        }

        // новые кадры с прошлого прохода, из кольца
        uint count = _view.ReadUInt32(_entry + RingCount);
        uint fresh = count - _lastCount;
        if (count < _lastCount || fresh > RingSize) fresh = Math.Min(count, (uint)RingSize);   // счётчик сброшен или проход опоздал
        _lastCount = count;

        double worst = 0;
        var frames = new double[fresh];
        for (uint i = 0; i < fresh; i++)
        {
            uint slot = (count - fresh + i) % RingSize;
            double ms = _view.ReadUInt32(_entry + RingOffset + slot * 4) / 1000.0;
            frames[i] = ms;
            if (ms < 1000) worst = Math.Max(worst, ms);
        }

        uint t0 = _view.ReadUInt32(_entry + 268), t1 = _view.ReadUInt32(_entry + 272);
        uint periodFrames = _view.ReadUInt32(_entry + 276);
        lock (_gate)
        {
            if (t1 > t0) _fps = periodFrames * 1000.0 / (t1 - t0);
            if (worst > 0) _buckets.Add(worst);
            if (_buckets.Count > 300) _buckets.RemoveAt(0);
            if (_session != null)
            {
                foreach (var ms in frames)
                    if (ms > 0 && ms < 1000) _session.Recent.Enqueue(ms);
                while (_session.Recent.Count > 20000) _session.Recent.Dequeue();   // около минуты на 300 fps
            }
        }
        return true;
    }

    void FindGame(DateTime now)
    {
        var hwnd = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        bool game = Native.CoversScreen(hwnd);
        if (!game && pid != 0)
        {
            var listed = GamePaths;
            game = listed.Count > 0 && listed.Contains(GameApps.PathOf(pid));
        }

        if (!game || pid == 0 || !Open())
        {
            _entry = -1;
            return;
        }

        if (pid == _pid && _entry >= 0)
        {
            lock (_gate)
            {
                _lastSeen = now;
                if (_session != null) _session.LastSeen = now;
            }
            return;
        }

        // поиск записи этого процесса
        uint entrySize = _view!.ReadUInt32(8), arrOffset = _view.ReadUInt32(12), arrSize = _view.ReadUInt32(16);
        for (uint i = 0; i < arrSize; i++)
        {
            long at = arrOffset + (long)i * entrySize;
            if (at + RingOffset + RingSize * 4 > _view.Capacity) break;
            if (_view.ReadUInt32(at) != pid) continue;
            if (_view.ReadUInt32(at + 276) == 0) break;   // RTSS видит процесс, но кадров не считает

            var raw = new byte[260];
            _view.ReadArray(at + 4, raw, 0, raw.Length);
            string path = Encoding.ASCII.GetString(raw).Split('\0')[0];
            string name = Path.GetFileNameWithoutExtension(path);

            _pid = pid;
            _entry = at;
            _lastCount = _view.ReadUInt32(at + RingCount);   // кадры до этой минуты уже не новые
            lock (_gate)
            {
                if (_game != name)
                {
                    _buckets.Clear();
                    if (!_sessions.TryGetValue(name, out var s) || now - s.LastSeen > SessionKeep)
                        _sessions[name] = s = new Session { Since = now };
                    _session = s;
                }
                _game = name;
                _lastSeen = now;
                _session!.LastSeen = now;
            }
            Log.Write("rtss", $"игра: {name} (pid {pid})");
            return;
        }

        _entry = -1;
        _pid = 0;
    }

    bool Open()
    {
        if (_view != null)
        {
            if (_view.ReadUInt32(0) == Signature) return true;
            _view.Dispose(); _map?.Dispose(); _view = null; _map = null;   // RTSS перезапущен
        }
        try
        {
            _map = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.Read);
            _view = _map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (_view.ReadUInt32(0) == Signature) return true;
        }
        catch (FileNotFoundException)
        {
            // RTSS не запущен
        }
        catch (Exception ex)
        {
            Log.Write("rtss", ex.Message);
        }
        _view?.Dispose(); _map?.Dispose(); _view = null; _map = null;
        return false;
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(2000);
        _view?.Dispose();
        _map?.Dispose();
    }
}

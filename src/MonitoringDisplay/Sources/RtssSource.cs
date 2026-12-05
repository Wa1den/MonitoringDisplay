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
/// 260 bytes; time0 +268, time1 +272 (ms), frames +276, last frame time +280 (µs). A Qt window
/// at 60 fps read 16768 µs there.
///
/// RTSS hooks every process that draws through Direct3D or OpenGL, browsers and Qt programs
/// included, so an entry alone does not make a game. A game is the foreground process when its
/// window covers the whole screen and RTSS counts frames for it.
/// </summary>
public sealed class RtssSource : IDisposable
{
    const uint Signature = 0x52545353;   // 'RTSS'

    readonly object _gate = new();
    readonly Thread _thread;
    volatile bool _stop;

    // под замком
    string? _game;
    DateTime _since;
    double _fps;
    readonly List<double> _buckets = new();      // худший кадр за каждые 0,2 с, мс, ещё не отданные
    readonly Queue<double> _recent = new();      // кадры за последние 60 с, для 1 % low
    DateTime _lastSeen;

    public RtssSource()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "RTSS", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>The game, or null; held 5 s after the game loses focus, so Alt+Tab does not flicker the layout.</summary>
    public (string Name, DateTime Since, double Fps, double Low1, double[] FrameTimes)? Take()
    {
        lock (_gate)
        {
            if (_game == null) { _buckets.Clear(); return null; }

            double low = 0;
            if (_recent.Count > 20)
            {
                var sorted = _recent.OrderBy(x => x).ToArray();
                double p99 = sorted[(int)Math.Min(sorted.Length - 1, sorted.Length * 0.99)];
                low = p99 > 0 ? 1000 / p99 : 0;
            }
            var frames = _buckets.ToArray();
            _buckets.Clear();
            return (_game, _since, _fps, low, frames);
        }
    }

    void Run()
    {
        bool fast = false;
        try
        {
            while (!_stop)
            {
                bool gaming = Poll(fast);
                if (gaming != fast)
                {
                    fast = gaming;
                    // частый опрос нужен только в игре: кадры идут через 4–7 мс
                    if (fast) Native.timeBeginPeriod(1); else Native.timeEndPeriod(1);
                }
                Thread.Sleep(fast ? 1 : 1000);
            }
        }
        catch (Exception ex)
        {
            Log.Write("rtss", "опрос остановлен: " + ex);
        }
        finally
        {
            if (fast) Native.timeEndPeriod(1);
        }
    }

    MemoryMappedFile? _map;
    MemoryMappedViewAccessor? _view;
    uint _pid;
    long _entry = -1;
    uint _lastFrames;
    DateTime _bucketStart;
    double _bucketMax;
    DateTime _nextForegroundCheck;

    /// <summary>One look at RTSS; returns whether a game is being followed.</summary>
    bool Poll(bool fast)
    {
        var now = DateTime.UtcNow;

        // окно переднего плана проверяется раз в секунду, кадры — на каждом проходе
        if (!fast || now >= _nextForegroundCheck)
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

        uint frames = _view.ReadUInt32(_entry + 276);
        if (frames != _lastFrames)
        {
            _lastFrames = frames;
            double ms = _view.ReadUInt32(_entry + 280) / 1000.0;
            if (ms > 0 && ms < 1000)
            {
                _bucketMax = Math.Max(_bucketMax, ms);
                lock (_gate)
                {
                    _recent.Enqueue(ms);
                    while (_recent.Count > 20000) _recent.Dequeue();   // около минуты на 300 fps
                }
            }
        }

        if (now - _bucketStart >= TimeSpan.FromMilliseconds(200))
        {
            uint t0 = _view.ReadUInt32(_entry + 268), t1 = _view.ReadUInt32(_entry + 272);
            uint count = _view.ReadUInt32(_entry + 276);
            lock (_gate)
            {
                if (t1 > t0) _fps = count * 1000.0 / (t1 - t0);
                if (_bucketMax > 0) _buckets.Add(_bucketMax);
                if (_buckets.Count > 300) _buckets.RemoveAt(0);
            }
            _bucketStart = now;
            _bucketMax = 0;
        }
        return true;
    }

    void FindGame(DateTime now)
    {
        var hwnd = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        bool full = Native.CoversScreen(hwnd);

        if (!full || pid == 0 || !Open())
        {
            _entry = -1;
            return;
        }

        if (pid == _pid && _entry >= 0)
        {
            lock (_gate) _lastSeen = now;
            return;
        }

        // поиск записи этого процесса
        uint entrySize = _view!.ReadUInt32(8), arrOffset = _view.ReadUInt32(12), arrSize = _view.ReadUInt32(16);
        for (uint i = 0; i < arrSize; i++)
        {
            long at = arrOffset + (long)i * entrySize;
            if (at + 284 > _view.Capacity) break;
            if (_view.ReadUInt32(at) != pid) continue;
            if (_view.ReadUInt32(at + 276) == 0) break;   // RTSS видит процесс, но кадров не считает

            var raw = new byte[260];
            _view.ReadArray(at + 4, raw, 0, raw.Length);
            string path = Encoding.ASCII.GetString(raw).Split('\0')[0];
            string name = Path.GetFileNameWithoutExtension(path);

            _pid = pid;
            _entry = at;
            _lastFrames = _view.ReadUInt32(at + 276);
            lock (_gate)
            {
                if (_game != name) { _since = now; _recent.Clear(); _buckets.Clear(); }
                _game = name;
                _lastSeen = now;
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

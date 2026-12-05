using System;
using System.IO;
using System.IO.MemoryMappedFiles;

namespace MonitoringDisplay.Sources;

/// <summary>Charge of a wireless device: percent and whether it is on the cable.</summary>
public sealed record Battery(int Percent, bool Charging);

/// <summary>
/// The charge that HeadsetSwitch and MouseKeep hand out: a 32-byte block in session shared
/// memory, <c>Local\&lt;Program&gt;Battery</c>. The format and the reading order are in
/// Docs/Решения.md, «Передача заряда другим программам»:
///
/// 0 version (1), 4 write counter (odd while writing), 8 link (2 = connected), 12 percent
/// (0 = unknown), 16 cable (1 charging, 2 charged), 24 write time, Unix ms UTC (0 after exit).
///
/// The block is opened only if it exists and kept open; a block older than 5 s means the
/// program is not running, since the mapping outlives the writer while anyone holds it.
/// </summary>
public sealed class BatterySource : IDisposable
{
    const int Size = 32;
    static readonly TimeSpan Stale = TimeSpan.FromSeconds(5);

    readonly string _name;
    MemoryMappedFile? _map;
    MemoryMappedViewAccessor? _view;
    DateTime _nextOpen;
    bool? _logged;

    public BatterySource(string program) => _name = @"Local\" + program + "Battery";

    /// <summary>The device's charge, or null when the program is not running or the device is not connected.</summary>
    public Battery? Read()
    {
        if (_view == null && !Open()) return Report(null);

        // счётчик до и после: нечётный или изменившийся значит, что поля из разных записей
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint before = _view!.ReadUInt32(4);
            if ((before & 1) != 0) continue;

            int version = _view.ReadInt32(0);
            int link = _view.ReadInt32(8);
            int percent = _view.ReadInt32(12);
            int cable = _view.ReadInt32(16);
            long time = _view.ReadInt64(24);

            if (_view.ReadUInt32(4) != before) continue;

            if (version != 1 || link != 2 || percent <= 0 || time == 0) return Report(null);
            var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(time);
            if (age > Stale) return Report(null);

            return Report(new Battery(Math.Clamp(percent, 0, 100), cable is 1 or 2));
        }
        return null;   // запись шла все три раза подряд: следующая секунда прочтёт
    }

    bool Open()
    {
        // блока нет, пока программа ни разу не запускалась в этом сеансе; пробуем раз в 5 секунд
        if (DateTime.UtcNow < _nextOpen) return false;
        _nextOpen = DateTime.UtcNow.AddSeconds(5);
        try
        {
            _map = MemoryMappedFile.OpenExisting(_name, MemoryMappedFileRights.Read);
            _view = _map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log.Write("заряд", _name + ": " + ex.Message);
            return false;
        }
    }

    Battery? Report(Battery? b)
    {
        bool has = b != null;
        if (has != _logged)
        {
            _logged = has;
            Log.Write("заряд", has ? $"{_name}: {b!.Percent} %" : $"{_name}: нет данных");
        }
        return b;
    }

    public void Dispose()
    {
        _view?.Dispose();
        _map?.Dispose();
    }
}

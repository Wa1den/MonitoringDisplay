using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using MonitoringDisplay.Plugins;

namespace MonitoringDisplay.SharedCharge;

/// <summary>Charge of the headset and the mouse from HeadsetSwitch and MouseKeep, which share it while they run.</summary>
public sealed class SharedChargePlugin : IPanelPlugin
{
    IPluginContext? _context;
    SharedDevice[] _devices = [];

    bool Russian => _context?.Language == "ru";

    public int ApiVersion => PluginApi.Version;
    public string Id => "shared-charge";
    public string Name => Russian ? "HeadsetSwitch и MouseKeep" : "HeadsetSwitch and MouseKeep";
    public string Description => Russian ? "Заряд наушников и мыши из этих программ, пока они запущены. Нужна HeadsetSwitch 1.2.0 или новее."
                                         : "Charge of the headset and the mouse from these programs while they run. Requires HeadsetSwitch 1.2.0 or later.";

    public IReadOnlyList<IChargeDevice> Devices => _devices;

    public void Start(IPluginContext context)
    {
        _context = context;
        _devices =
        [
            new SharedDevice("headset", "HeadsetSwitch", ChargeKind.Headset, () => Russian ? "Наушники (HeadsetSwitch)" : "Headset (HeadsetSwitch)", context.Log),
            new SharedDevice("mouse", "MouseKeep", ChargeKind.Mouse, () => Russian ? "Мышь (MouseKeep)" : "Mouse (MouseKeep)", context.Log)
        ];
    }

    public void Dispose()
    {
        foreach (var d in _devices) d.Dispose();
        _devices = [];
    }
}

/// <summary>
/// The charge a program hands out: a 32-byte block in session shared memory,
/// <c>Local\&lt;Program&gt;Battery</c>.
///
/// 0 version (1), 4 write counter (odd while writing), 8 link (2 = connected), 12 percent
/// (0 = unknown), 16 cable (1 charging, 2 charged), 24 write time, Unix ms UTC (0 after exit).
///
/// The block is opened only if it exists and kept open; a block older than 5 s means the
/// program is not running, since the mapping outlives the writer while anyone holds it.
/// </summary>
sealed class SharedDevice(string id, string program, ChargeKind kind, Func<string> name, Action<string> log) : IChargeDevice, IDisposable
{
    const int Size = 32;
    static readonly TimeSpan Stale = TimeSpan.FromSeconds(5);

    readonly string _block = @"Local\" + program + "Battery";
    MemoryMappedFile? _map;
    MemoryMappedViewAccessor? _view;
    DateTime _nextOpen;
    bool? _logged;

    public string Id => id;
    public string Name => name();
    public ChargeKind Kind => kind;

    public Charge? Charge
    {
        get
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
                if (DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(time) > Stale) return Report(null);
                return Report(new Charge(Math.Min(percent, 100), cable is 1 or 2));
            }
            return null;   // запись шла все три раза подряд: следующая секунда прочтёт
        }
    }

    bool Open()
    {
        // блока нет, пока программа ни разу не запускалась в этом сеансе; пробуем раз в 5 секунд
        if (DateTime.UtcNow < _nextOpen) return false;
        _nextOpen = DateTime.UtcNow.AddSeconds(5);
        try
        {
            _map = MemoryMappedFile.OpenExisting(_block, MemoryMappedFileRights.Read);
            _view = _map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (Exception ex)
        {
            log(_block + ": " + ex.Message);
            return false;
        }
    }

    Charge? Report(Charge? c)
    {
        bool has = c != null;
        if (has != _logged)
        {
            _logged = has;
            log(has ? $"{_block}: {c!.Value.Percent} %" : $"{_block}: нет данных");
        }
        return c;
    }

    public void Dispose()
    {
        _view?.Dispose();
        _map?.Dispose();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace MonitoringDisplay.Sources;

/// <summary>A device whose charge Windows knows: id for the settings, name, kind for the icon.</summary>
public sealed record DeviceBattery(string Id, string Name, string Kind, int Percent, bool Charging, bool Connected);

/// <summary>
/// Charge that Windows itself reports, apart from HeadsetSwitch and MouseKeep:
///
/// * Bluetooth devices: the battery level Windows shows in Settings → Bluetooth lives in the
///   device node property {104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2, a byte 0..100. Bluetooth LE
///   mice and keyboards and hands-free headsets report it; wired devices and ones with their own
///   receiver usually do not. Whether the device is connected now is DEVPKEY_Device_IsConnected;
///   without it the device counts as connected.
/// * wireless game controllers through Windows.Gaming.Input;
/// * the laptop's own battery.
///
/// Device nodes are walked through cfgmgr32, which takes a few milliseconds for the whole tree,
/// and only every 30 s: charge changes slowly. Checked on 06.12.2026 only on a PC where no
/// device reports a level, so the list there is empty.
/// </summary>
public sealed class DeviceBatterySource
{
    static readonly TimeSpan Period = TimeSpan.FromSeconds(30);

    [StructLayout(LayoutKind.Sequential)]
    struct DEVPROPKEY { public Guid fmtid; public uint pid; }

    static DEVPROPKEY Key(string guid, uint pid) => new() { fmtid = new Guid(guid), pid = pid };

    static readonly DEVPROPKEY BatteryLevel = Key("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
    static readonly DEVPROPKEY FriendlyName = Key("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
    static readonly DEVPROPKEY DeviceDesc = Key("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
    static readonly DEVPROPKEY IsConnected = Key("83da6326-97a6-4088-9453-a1923f573b29", 15);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_List_SizeW(out int length, string? filter, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_ListW(string? filter, char[] buffer, int length, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint devInst, string id, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint type, byte[]? buffer, ref int size, int flags);

    const int CM_GETIDLIST_FILTER_PRESENT = 0x100;

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    DateTime _next;
    string _logged = "";

    /// <summary>Everything found at the last scan, connected or not.</summary>
    public IReadOnlyList<DeviceBattery> Devices { get; private set; } = Array.Empty<DeviceBattery>();

    /// <summary>Scans again when the period has passed; called from a worker thread.</summary>
    public void Refresh()
    {
        if (DateTime.UtcNow < _next) return;
        _next = DateTime.UtcNow + Period;

        var list = new List<DeviceBattery>();
        try { list.AddRange(DeviceNodes()); }
        catch (Exception ex) { Log.Write("заряд", "устройства Windows: " + ex.Message); }
        try { list.AddRange(Gamepads()); }
        catch (Exception ex) { Log.Write("заряд", "контроллеры: " + ex.Message); }
        if (Laptop() is { } laptop) list.Add(laptop);

        // одно устройство отдаёт заряд с нескольких узлов (громкая связь и LE): остаётся один
        Devices = list.GroupBy(d => d.Name).Select(g => g.OrderByDescending(d => d.Connected).First()).ToList();

        string summary = string.Join(", ", Devices.Select(d => $"{d.Name} {d.Percent} %" + (d.Connected ? "" : " (не подключено)")));
        if (summary != _logged)
        {
            _logged = summary;
            Log.Write("заряд", summary.Length > 0 ? "Windows: " + summary : "Windows не сообщает заряд ни одного устройства");
        }
    }

    static IEnumerable<DeviceBattery> DeviceNodes()
    {
        if (CM_Get_Device_ID_List_SizeW(out int length, null, CM_GETIDLIST_FILTER_PRESENT) != 0 || length == 0) yield break;
        var buffer = new char[length];
        if (CM_Get_Device_ID_ListW(null, buffer, length, CM_GETIDLIST_FILTER_PRESENT) != 0) yield break;

        foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CM_Locate_DevNodeW(out uint node, id, 0) != 0) continue;
            var level = Property(node, BatteryLevel);
            if (level is not { Length: >= 1 }) continue;

            string name = Str(Property(node, FriendlyName)) ?? Str(Property(node, DeviceDesc)) ?? id;
            var connected = Property(node, IsConnected);
            yield return new DeviceBattery(id, name, KindOf(name), Math.Clamp((int)level[0], 0, 100), false,
                                           connected is not { Length: >= 1 } || connected[0] != 0);
        }
    }

    static byte[]? Property(uint node, DEVPROPKEY key)
    {
        int size = 0;
        CM_Get_DevNode_PropertyW(node, ref key, out _, null, ref size, 0);
        if (size <= 0) return null;
        var data = new byte[size];
        return CM_Get_DevNode_PropertyW(node, ref key, out _, data, ref size, 0) == 0 ? data : null;
    }

    static string? Str(byte[]? data) =>
        data is { Length: > 2 } ? Encoding.Unicode.GetString(data).TrimEnd('\0') : null;

    static IEnumerable<DeviceBattery> Gamepads()
    {
        int n = 0;
        foreach (var pad in Windows.Gaming.Input.RawGameController.RawGameControllers)
        {
            n++;
            // Проводной контроллер и приёмник в режиме Xbox 360 заряда не знают, а Windows отдаёт
            // для них полный: 06.12.2026 приёмник 8BitDo (VID 2DC8) без включённого геймпада
            // показывался как «Xbox 360 Controller for Windows 100 %». Берутся только
            // беспроводные с батареей.
            if (!pad.IsWireless) continue;
            var report = pad.TryGetBatteryReport();
            if (report == null || report.Status == Windows.System.Power.BatteryStatus.NotPresent) continue;
            if (report?.RemainingCapacityInMilliwattHours is not int left || report.FullChargeCapacityInMilliwattHours is not int full || full <= 0)
                continue;
            string name = string.IsNullOrWhiteSpace(pad.DisplayName) ? "Controller " + n : pad.DisplayName;
            yield return new DeviceBattery("pad:" + pad.NonRoamableId, name, "gamepad", Math.Clamp(left * 100 / full, 0, 100),
                                           report.Status == Windows.System.Power.BatteryStatus.Charging, true);
        }
    }

    static DeviceBattery? Laptop()
    {
        if (!GetSystemPowerStatus(out var s)) return null;
        if ((s.BatteryFlag & 128) != 0 || s.BatteryFlag == 255 || s.BatteryLifePercent > 100) return null;   // батареи нет
        return new DeviceBattery("system", Text.Loc.T("bats.laptop"), "laptop", s.BatteryLifePercent, s.ACLineStatus == 1, true);
    }

    /// <summary>The icon by the device's name; Windows does not say what a Bluetooth device is in a form worth the trouble.</summary>
    static string KindOf(string name)
    {
        string n = name.ToLowerInvariant();
        bool Has(params string[] words) => words.Any(n.Contains);
        if (Has("mouse", "мыш", "trackball", "mx master", "mx anywhere")) return "mouse";
        if (Has("keyboard", "клав", "keys")) return "keyboard";
        if (Has("controller", "gamepad", "xbox", "dualsense", "dualshock", "joy-con", "геймпад")) return "gamepad";
        if (Has("headset", "headphone", "buds", "airpods", "наушн", "earbud", "wh-", "wf-", "hands-free")) return "headset";
        return "device";
    }
}

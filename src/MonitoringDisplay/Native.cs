using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace MonitoringDisplay;

/// <summary>An attached screen, in physical pixels.</summary>
public sealed class MonitorInfo
{
    public required string DeviceName { get; init; }   // \\.\DISPLAY8: меняется от перестановки кабеля
    public required IntPtr Handle { get; init; }
    public required int Left { get; init; }
    public required int Top { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required bool IsPrimary { get; init; }

    /// <summary>Model from EDID, when it could be read.</summary>
    public string Model { get; init; } = "";

    /// <summary>1-based, in enumeration order.</summary>
    public int Index { get; init; }

    public string DisplayName =>
        $"Экран {Index}" + (string.IsNullOrWhiteSpace(Model) ? "" : " — " + Model) + $" {Width}×{Height}" +
        (IsPrimary ? ", основной" : "");
}

/// <summary>Win32 calls the program needs; screen enumeration is the one from Rimlight.</summary>
public static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEXW
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevicesW(string? device, uint num, ref DISPLAY_DEVICE info, uint flags);

    delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW info);

    /// <summary>
    /// The model from EDID. EnumDisplayDevices itself only says "Generic PnP Monitor", so the
    /// name comes from the EDID blob the driver keeps in the registry for that monitor.
    /// </summary>
    static string MonitorModel(string deviceName)
    {
        try
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevicesW(deviceName, 0, ref dd, 1 /* EDD_GET_DEVICE_INTERFACE_NAME */)) return "";

            // \\?\DISPLAY#JRP7813#5&15ec5605&0&UID4352#{guid}
            var parts = dd.DeviceID.Split('#');
            if (parts.Length < 3) return "";

            using var reg = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
            if (reg?.GetValue("EDID") is not byte[] edid || edid.Length < 128) return "";

            // четыре дескриптора по 18 байт, имя модели в дескрипторе типа 0xFC
            for (int off = 54; off <= 108; off += 18)
            {
                if (edid[off] != 0 || edid[off + 1] != 0 || edid[off + 2] != 0 || edid[off + 3] != 0xFC) continue;
                var name = new StringBuilder();
                for (int i = off + 5; i < off + 18 && edid[i] != 0x0A; i++)
                    if (edid[i] >= 32 && edid[i] < 127) name.Append((char)edid[i]);
                return name.ToString().Trim();
            }
        }
        catch
        {
            // нет модели: экран останется с одним именем устройства
        }
        return "";
    }

    public static List<MonitorInfo> Monitors()
    {
        var result = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEXW { cbSize = Marshal.SizeOf<MONITORINFOEXW>() };
            if (GetMonitorInfoW(h, ref mi))
                result.Add(new MonitorInfo
                {
                    DeviceName = mi.szDevice,
                    Handle = h,
                    Left = mi.rcMonitor.Left,
                    Top = mi.rcMonitor.Top,
                    Width = mi.rcMonitor.Right - mi.rcMonitor.Left,
                    Height = mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                    IsPrimary = (mi.dwFlags & 1) != 0,
                    Model = MonitorModel(mi.szDevice),
                    Index = result.Count + 1
                });
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>
    /// The screen from the settings, matched by model first. With nothing saved, the smallest
    /// secondary screen: a status panel is the small one, not the one the work happens on.
    /// </summary>
    public static MonitorInfo? FindScreen(IReadOnlyList<MonitorInfo> monitors, string model, string device)
    {
        if (!string.IsNullOrWhiteSpace(model))
        {
            var same = monitors.Where(m => m.Model == model).ToList();
            if (same.Count == 1) return same[0];
            var exact = same.FirstOrDefault(m => m.DeviceName == device);
            if (exact != null) return exact;
        }

        var byName = monitors.FirstOrDefault(m => m.DeviceName == device && device.Length > 0);
        if (byName != null) return byName;

        if (model.Length == 0 && device.Length == 0)
            return monitors.Where(m => !m.IsPrimary).OrderBy(m => (long)m.Width * m.Height).FirstOrDefault()
                ?? monitors.FirstOrDefault();

        // сохранённого экрана нет среди подключённых: панель не показывается
        return null;
    }

    // ---- окна ----------------------------------------------------------------

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    /// <summary>Whether the window covers its whole screen: a fullscreen or borderless game.</summary>
    public static bool CoversScreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return false;
        var mi = new MONITORINFOEXW { cbSize = Marshal.SizeOf<MONITORINFOEXW>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref mi)) return false;
        var m = mi.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public const uint SWP_NOACTIVATE = 0x0010, SWP_NOZORDER = 0x0004;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    /// <summary>
    /// No activation and no Alt+Tab entry: the panel must never take the keyboard from a game.
    /// </summary>
    public static void MakeNonActivating(IntPtr hwnd)
    {
        const int GWL_EXSTYLE = -20;
        const long WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Hides the window the way other virtual desktops do, for sandbox runs.</summary>
    public static void Cloak(IntPtr hwnd)
    {
        int on = 1;
        DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref on, sizeof(int));
    }

    [DllImport("winmm.dll")]
    public static extern uint timeBeginPeriod(uint ms);

    [DllImport("winmm.dll")]
    public static extern uint timeEndPeriod(uint ms);
}

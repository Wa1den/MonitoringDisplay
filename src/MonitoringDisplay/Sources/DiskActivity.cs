using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MonitoringDisplay.Sources;

/// <summary>What a drive did since the previous read: MB/s read and written, and the share of time it was busy, %.</summary>
public sealed record DiskLoad(double Read, double Write, double Active);

/// <summary>
/// Reads and writes per drive letter from the counters of the volume (IOCTL_DISK_PERFORMANCE),
/// the ones behind the "LogicalDisk" performance counters. The volume is opened without any
/// access rights, which needs no administrator; four drives take 0.1 ms (measured 02.01.2027).
/// A volume whose driver keeps no counters gives nothing, and the panel shows a dash.
/// </summary>
public sealed class DiskActivity
{
    const uint IoctlDiskPerformance = 0x70020;
    const uint ShareReadWrite = 3, OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISK_PERFORMANCE
    {
        public long BytesRead, BytesWritten, ReadTime, WriteTime, IdleTime;
        public uint ReadCount, WriteCount, QueueDepth, SplitCount;
        public long QueryTime;
        public uint StorageDeviceNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 8)] public string StorageManagerName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputSize, out DISK_PERFORMANCE output, int outputSize, out int returned, IntPtr overlapped);

    Dictionary<string, DISK_PERFORMANCE> _before = new();

    /// <summary>The load of each drive since the previous call; a drive read for the first time is missing.</summary>
    public Dictionary<string, DiskLoad> Read(IEnumerable<string> letters)
    {
        var counters = new Dictionary<string, DISK_PERFORMANCE>();
        var result = new Dictionary<string, DiskLoad>();
        foreach (var letter in letters)
        {
            if (Counters(letter) is not { } now) continue;
            counters[letter] = now;
            if (!_before.TryGetValue(letter, out var was)) continue;

            // время счётчиков — в сотнях наносекунд; после переподключения диска они идут с нуля
            double ticks = now.QueryTime - was.QueryTime;
            if (ticks <= 0 || now.BytesRead < was.BytesRead || now.BytesWritten < was.BytesWritten) continue;
            double seconds = ticks / TimeSpan.TicksPerSecond;
            result[letter] = new DiskLoad((now.BytesRead - was.BytesRead) / 1048576.0 / seconds,
                                          (now.BytesWritten - was.BytesWritten) / 1048576.0 / seconds,
                                          Math.Clamp(100 * (1 - (now.IdleTime - was.IdleTime) / ticks), 0, 100));
        }
        _before = counters;
        return result;
    }

    static DISK_PERFORMANCE? Counters(string letter)
    {
        using var volume = CreateFileW(@"\\.\" + letter + ":", 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (volume.IsInvalid) return null;
        return DeviceIoControl(volume, IoctlDiskPerformance, IntPtr.Zero, 0, out var c, Marshal.SizeOf<DISK_PERFORMANCE>(), out _, IntPtr.Zero) ? c : null;
    }
}

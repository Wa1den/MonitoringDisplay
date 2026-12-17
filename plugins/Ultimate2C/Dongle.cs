using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace MonitoringDisplay.Ultimate2C;

/// <summary>
/// The service HID channel of the dongle, apart from its Xbox controller interface.
///
/// 2DC8:310A is the dongle with the gamepad connected, and also the gamepad itself on a cable;
/// with the gamepad off the dongle is 2DC8:301C. Reports are 64 bytes both ways, 0x81 to the
/// device and 0x02 from it.
///
/// Commands that write and erase the flash go through the same channel, so only the two requests
/// below are ever sent, both constant.
/// </summary>
sealed class Dongle : IDisposable
{
    const string Device = "vid_2dc8&pid_310a";
    const int ReportSize = 64;
    const ushort UsagePage = 0xFF7A, Usage = 1;

    /// <summary>Answers came within 2–5 ms on 17.12.2026.</summary>
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    /// <summary>Reads 8 bytes of memory at 0x8368, where the patched dongle has <see cref="Patch"/> and the stock one zeros.</summary>
    static readonly byte[] PatchRequest = Report([0x81, 0x05, 0x05, 0, 0, 0, 0x08, 0, 0, 0, 0, 0, 0, 0, 0x68, 0x83]);
    static readonly byte[] PatchAnswer = [0x02, 0x05, 0, 0, 0x05, 0, 0x08, 0, 0, 0, 0, 0, 0, 0, 0x68, 0x83, 0, 0];
    static readonly byte[] Patch = [0x30, 0x65, 0x04, 0xEC, 0x23, 0x48, 0x81, 0xAB];

    static readonly byte[] ChargeRequest = Report([0x81, 0x05, 0xB0]);
    static readonly byte[] ChargeAnswer = [0x02, 0x05, 0, 0, 0xB0, 0];

    /// <summary>Where the data of an answer begins.</summary>
    const int Data = 18;

    readonly FileStream _stream;

    Dongle(SafeFileHandle handle) => _stream = new FileStream(handle, FileAccess.ReadWrite, 0, isAsync: true);

    static byte[] Report(ReadOnlySpan<byte> start)
    {
        var report = new byte[ReportSize];
        start.CopyTo(report);
        return report;
    }

    /// <summary>HID interfaces of the device present now. Opens nothing, so it may be called often.</summary>
    public static IReadOnlyList<string> Find()
    {
        HidD_GetHidGuid(out var hid);
        // между двумя вызовами список мог вырасти: следующая проверка через 2 с прочтёт его
        if (CM_Get_Device_Interface_List_SizeW(out int length, ref hid, null, 0) != 0 || length <= 1) return [];
        var buffer = new char[length];
        if (CM_Get_Device_Interface_ListW(ref hid, null, buffer, length, 0) != 0) return [];
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.Contains(Device, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Opens the service channel; null if the interface is another one, e.g. the keyboard of the same device.</summary>
    public static Dongle? Open(string path)
    {
        // без прав на чтение и запись: клавиатуру и мышь Windows иначе не открывает
        using (var probe = CreateFileW(path, 0, ShareReadWrite, 0, OpenExisting, 0, 0))
            if (probe.IsInvalid || !IsService(probe)) return null;

        // при синхронном открытии ожидающее чтение блокирует запись
        var handle = CreateFileW(path, GenericReadWrite, ShareReadWrite, 0, OpenExisting, Overlapped, 0);
        if (!handle.IsInvalid) return new Dongle(handle);
        var error = new Win32Exception();
        handle.Dispose();
        throw error;
    }

    static bool IsService(SafeFileHandle handle)
    {
        if (!HidD_GetPreparsedData(handle, out nint data)) return false;
        try
        {
            return HidP_GetCaps(data, out var caps) == HidpSuccess && caps is { UsagePage: UsagePage, Usage: Usage }
                && caps.InputLength == ReportSize && caps.OutputLength == ReportSize;
        }
        finally { HidD_FreePreparsedData(data); }
    }

    /// <summary>Whether this is the dongle with the patched firmware. Without it the charge must not be asked for.</summary>
    public async Task<bool> IsPatchedAsync(CancellationToken token) =>
        (await AskAsync(PatchRequest, PatchAnswer, token)).AsSpan(Data, Patch.Length).SequenceEqual(Patch);

    /// <summary>Percent from 1 to 100; 0 until the gamepad has sent it.</summary>
    public async Task<int> ChargeAsync(CancellationToken token) => (await AskAsync(ChargeRequest, ChargeAnswer, token))[Data];

    /// <summary>Sends a request and returns the report that begins as its answer does; the others are skipped.</summary>
    async Task<byte[]> AskAsync(byte[] request, byte[] answer, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(Timeout);
        try
        {
            await _stream.WriteAsync(request, limit.Token);
            var report = new byte[ReportSize];
            while (true)
            {
                int read = await _stream.ReadAsync(report, limit.Token);
                if (read == ReportSize && report.AsSpan().StartsWith(answer)) return report;
                if (read == 0) throw new IOException("канал донгла закрыт");
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("донгл не ответил за секунду");
        }
    }

    public void Dispose() => _stream.Dispose();

    // ---- Windows ----

    const uint GenericReadWrite = 0xC0000000, ShareReadWrite = 3, OpenExisting = 3, Overlapped = 0x40000000;
    const int HidpSuccess = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputLength, OutputLength, FeatureLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
    }

    [DllImport("hid.dll")]
    static extern void HidD_GetHidGuid(out Guid guid);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_FreePreparsedData(nint data);

    [DllImport("hid.dll")]
    static extern int HidP_GetCaps(nint data, out HIDP_CAPS caps);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid guid, string? device, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? device, [Out] char[] buffer, int length, int flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
}

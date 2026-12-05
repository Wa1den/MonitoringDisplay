using System;
using System.Diagnostics;

using Microsoft.Win32;

namespace MonitoringDisplay;

/// <summary>
/// The per-user Run key, as in MqttPc.
///
/// Not a scheduled task and not the machine-wide key: both need administrator rights, and
/// reading the shared memory of AIDA64 and RTSS needs none.
/// </summary>
public static class Autostart
{
    const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "MonitoringDisplay";

    public static bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
                return key?.GetValue(ValueName) != null;
            }
            catch (Exception ex)
            {
                Log.Write("автозапуск", "не удалось прочитать ключ: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// The copy the Run entry starts when it is not this one, otherwise null.
    /// </summary>
    /// <remarks>
    /// The entry holds whichever copy last switched it on, and a second copy (a fresh download,
    /// a build being tried out) would otherwise show the box ticked while Windows keeps starting
    /// the other one. The entry is left alone here: which copy should start is the user's call,
    /// made by switching autostart off and on in that copy. From MouseKeep, Docs/Интерфейс.md,
    /// «Автозапуск».
    /// </remarks>
    public static string? OtherCopy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key?.GetValue(ValueName) is not string s || s.Length == 0) return null;

            // аргументы после пути в кавычках к копии не относятся
            string target = s.Trim();
            if (target.StartsWith('"'))
            {
                int end = target.IndexOf('"', 1);
                target = end > 0 ? target[1..end] : target.Trim('"');
            }

            string? exe = Process.GetCurrentProcess().MainModule?.FileName;
            return exe != null && SamePath(target, exe) ? null : target;
        }
        catch (Exception ex)
        {
            Log.Write("автозапуск", "не удалось прочитать ключ: " + ex.Message);
            return null;
        }
    }

    static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b),
                                 StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            if (key == null) return;

            if (!enabled)
            {
                key.DeleteValue(ValueName, false);
                return;
            }

            string? exe = Process.GetCurrentProcess().MainModule?.FileName;
            if (exe == null) return;

            // кавычки обязательны: путь по умолчанию содержит пробелы
            key.SetValue(ValueName, "\"" + exe + "\"");
        }
        catch (Exception ex)
        {
            Log.Write("автозапуск", "не удалось записать ключ: " + ex.Message);
        }
    }
}

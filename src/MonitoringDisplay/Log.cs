using System;
using System.IO;

namespace MonitoringDisplay;

/// <summary>
/// The journal file next to the settings.
///
/// The panel runs unattended on a screen nobody looks at closely: a sensor that went missing
/// after an AIDA64 update, or a game that was never detected, shows up as a dash on the panel
/// and nowhere else. The file is what remains to look at afterwards.
/// </summary>
public static class Log
{
    static readonly object Gate = new();
    static string _path = "";

    /// <summary>Sets the file; a journal over 1 MB is started anew, so it never grows unbounded.</summary>
    public static void Start(string path)
    {
        lock (Gate)
        {
            _path = path;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
            }
            catch
            {
                // журнал не обязан работать
            }
        }
    }

    public static void Write(string area, string message)
    {
        lock (Gate)
        {
            if (_path.Length == 0) return;
            try
            {
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{area}] {message}{Environment.NewLine}");
            }
            catch
            {
                // диск заполнен, файл занят: программа продолжает без журнала
            }
        }
    }
}

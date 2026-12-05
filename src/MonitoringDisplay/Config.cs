using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace MonitoringDisplay;

/// <summary>
/// Settings in <c>%AppData%\MonitoringDisplay\config.json</c>.
///
/// There is no settings window yet: the screen is chosen from the tray menu, everything else is
/// edited in the file. A broken or unknown file gives the defaults instead of a failed start.
/// </summary>
public sealed class Config
{
    /// <summary>The folder with config.json and the journal; a sandbox run points it elsewhere.</summary>
    public static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitoringDisplay");

    static string FilePath => Path.Combine(Folder, "config.json");

    /// <summary>
    /// The panel's screen by EDID model; the device name only tells apart two screens of the
    /// same model (Docs/Решения.md, «Привязка экрана по модели из EDID»).
    /// </summary>
    public string ScreenModel { get; set; } = "";
    public string ScreenDevice { get; set; } = "";

    /// <summary>City for Open-Meteo; empty hides the weather.</summary>
    public string WeatherCity { get; set; } = "";

    /// <summary>
    /// Drive letter to AIDA64 temperature sensor, e.g. "C" → "THDD2", for disks the automatic
    /// matching cannot tell apart: two drives of one model differ only by serial, and Windows
    /// reports an NVMe serial in a form AIDA64 does not use.
    /// </summary>
    public Dictionary<string, string> DiskSensors { get; set; } = new();

    /// <summary>Letters to show, in order; empty shows the fixed drives, at most four.</summary>
    public List<string> Disks { get; set; } = new();

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config();
        }
        catch (Exception ex)
        {
            Log.Write("настройки", "config.json не прочитан, взяты умолчания: " + ex.Message);
        }
        return new Config();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex)
        {
            Log.Write("настройки", "config.json не записан: " + ex.Message);
        }
    }
}

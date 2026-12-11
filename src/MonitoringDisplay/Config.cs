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
/// <summary>A program on the list of games: the path of its executable and a readable name.</summary>
public sealed class GameApp
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
}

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

    /// <summary>The panel covers its whole screen; otherwise it is a window of <see cref="PanelScale"/> on it.</summary>
    public bool PanelFullscreen { get; set; } = true;

    /// <summary>Width of the windowed panel, in percent of the screen's width; the height follows 16:9.</summary>
    public double PanelScale { get; set; } = 40;

    /// <summary>The windowed panel over other windows.</summary>
    public bool PanelTopmost { get; set; }

    /// <summary>
    /// Offset of the windowed panel from the corner of its screen, in pixels; empty centres it.
    /// Set by dragging and saved at once, like the window geometry.
    /// </summary>
    public int? PanelX { get; set; }
    public int? PanelY { get; set; }

    /// <summary>City for Open-Meteo; empty hides the weather.</summary>
    public string WeatherCity { get; set; } = "";

    /// <summary>
    /// Drive letter to AIDA64 temperature sensor, e.g. "C" → "THDD2", for disks the automatic
    /// matching cannot tell apart: two drives of one model differ only by serial, and Windows
    /// reports an NVMe serial in a form AIDA64 does not use.
    /// </summary>
    public Dictionary<string, string> DiskSensors { get; set; } = new();

    /// <summary>The header shows the charge HeadsetSwitch and MouseKeep share, a dash while they do not run.</summary>
    public bool BatteryHeadset { get; set; } = true;
    public bool BatteryMouse { get; set; } = true;

    /// <summary>The headset and the mouse leave the header after 10 s without data, instead of a dash.</summary>
    public bool HideAbsentBatteries { get; set; } = true;

    /// <summary>Devices whose charge Windows reports but the header does not show, by id (<see cref="Sources.DeviceBatterySource"/>).</summary>
    public List<string> HiddenBatteries { get; set; } = new();

    /// <summary>Charge below which, in percent, the header shows the number on a red plate.</summary>
    public int BatteryLow { get; set; } = 20;

    /// <summary>
    /// Programs that count as games even in a window: a game in a 16:9 window on an ultrawide
    /// screen does not cover it and is not recognised otherwise.
    /// </summary>
    public List<GameApp> GameApps { get; set; } = new();

    /// <summary>AIDA64 sensor chosen for a card value, e.g. "cpu.fan" → "FCPUOPT"; missing means the default (<see cref="MonitoringDisplay.Sensors"/>).</summary>
    public Dictionary<string, string> SensorIds { get; set; } = new();

    /// <summary>The AIDA64 adapter number the GPU card and video memory are read from.</summary>
    public int GpuIndex { get; set; } = 1;

    /// <summary>Windows id of the network adapter the speed is counted on; empty picks the one with the internet.</summary>
    public string NetAdapter { get; set; } = "";

    /// <summary>Address to ping for the network card; empty switches the ping off.</summary>
    public string PingHost { get; set; } = "";

    /// <summary>Traffic, down and up together in MB/s, above which the network widget comes forward.</summary>
    public double NetTriggerMBps { get; set; } = 2;

    /// <summary>Letters to show, in order; empty shows the fixed drives, at most four.</summary>
    public List<string> Disks { get; set; } = new();

    /// <summary>Finer settings of each widget by its id (<see cref="WidgetOptions"/>).</summary>
    public Dictionary<string, WidgetStyle> Widgets { get; set; } = new();

    /// <summary>Language of the settings window, the tray menu and the weather description (Docs/Локализация.md).</summary>
    public string Language { get; set; } = "ru";

    /// <summary>Language of the panel page: labels, units, the date. English by default: it is shorter, and space on the screen is what counts.</summary>
    public string PanelLanguage { get; set; } = "en";

    /// <summary>A soft glow around the rings and bars in the colour of their widget.</summary>
    public bool Glow { get; set; } = true;

    /// <summary>Widgets in the places of each screen (<see cref="Layouts"/>).</summary>
    public Dictionary<string, List<SlotConfig>> PanelLayout { get; set; } = Layouts.Defaults();

    /// <summary>Whether the panel is on its screen; switched by the Show/Hide button, outside Apply.</summary>
    public bool PanelShown { get; set; } = true;

    /// <summary>Whether the window shows the canvas; a way of looking, not an edit.</summary>
    public bool ShowCanvas { get; set; } = true;

    public bool StartMinimized { get; set; }
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>The material under the settings window: "mica", "micaalt" or "acrylic", as in CaseLight.</summary>
    public string Backdrop { get; set; } = "micaalt";

    /// <summary>
    /// Mirrors the Run key, read once at start; not stored, since autostart belongs to the
    /// machine and to one copy of the program (Docs/Интерфейс.md, «Автозапуск»).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Autostart { get; set; }

    // геометрия окна настроек: сохраняется сама, помимо «Применить»
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 720;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public Config Clone()
    {
        var copy = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(this, Json))!;
        copy.Autostart = Autostart;
        return copy;
    }

    public void CopyFrom(Config other)
    {
        var copy = other.Clone();
        foreach (var p in typeof(Config).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            if (p.CanWrite) p.SetValue(this, p.GetValue(copy));
    }

    /// <summary>Same user-edited settings; window geometry and the shown state do not count as edits.</summary>
    public bool SameAs(Config other) => Editable(this) == Editable(other);

    static string Editable(Config c)
    {
        var copy = c.Clone();
        copy.WindowLeft = copy.WindowTop = null;
        copy.PanelX = copy.PanelY = null;
        copy.WindowWidth = copy.WindowHeight = 0;
        copy.PanelShown = false;
        copy.ShowCanvas = false;
        return JsonSerializer.Serialize(copy) + c.Autostart;
    }

    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var config = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config();
                config.PanelLayout = Layouts.Normalize(config.PanelLayout);
                config.Widgets ??= new();
                config.HiddenBatteries ??= new();
                config.SensorIds ??= new();
                config.GameApps ??= new();
                return config;
            }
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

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

    /// <summary>
    /// Size of the windowed panel, in percent of the screen's width for a horizontal aspect and
    /// of its height for a vertical one; the other side follows the aspect.
    /// </summary>
    public double PanelScale { get; set; } = 40;

    /// <summary>
    /// Aspect ratio of the panel's layout (<see cref="Layouts.Aspects"/>): "16:9", "9:16", "4:1",
    /// "1:4", or "auto" for the one nearest to the panel's screen.
    /// </summary>
    public string PanelAspect { get; set; } = Layouts.Auto;

    /// <summary>Size of everything on the panel, percent; 100 fits the reference scene of the aspect into the panel.</summary>
    public double PanelZoom { get; set; } = 100;

    /// <summary>The grid chosen for each aspect and layout, as "16:9|main" → "2-3", where main is the id of the layout; a missing entry is the aspect's default.</summary>
    public Dictionary<string, string> PanelGrids { get; set; } = new();

    /// <summary>Widgets in the places of each grid, as "16:9|main|2-3" → places; a missing entry is the default layout.</summary>
    public Dictionary<string, List<SlotConfig>> PanelLayouts { get; set; } = new();

    /// <summary>The layouts with their conditions in order of priority; the main one, without conditions, is always the last.</summary>
    public List<LayoutConfig> PanelVariants { get; set; } = LayoutConfig.Defaults();

    /// <summary>Whether a game brought up the game screen in files before 0.17; read once into <see cref="PanelVariants"/>, never written.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? GameScreen { get; set; }

    /// <summary>The windowed panel over other windows.</summary>
    public bool PanelTopmost { get; set; }

    /// <summary>
    /// Offset of the windowed panel from the corner of its screen, in pixels; empty centres it.
    /// Set by dragging and saved at once, like the window geometry.
    /// </summary>
    public int? PanelX { get; set; }
    public int? PanelY { get; set; }

    /// <summary>What the header shows. With nothing on, there is no header and the widgets take its place.</summary>
    public bool HeaderDate { get; set; } = true;
    public bool HeaderWeather { get; set; } = true;

    /// <summary>The weather in words beside the temperature, e.g. "Light rain".</summary>
    public bool HeaderWeatherText { get; set; } = true;
    public bool HeaderCharge { get; set; } = true;
    public bool HeaderClock { get; set; } = true;

    /// <summary>City for Open-Meteo; empty hides the weather.</summary>
    public string WeatherCity { get; set; } = "";

    /// <summary>Coordinates of the city picked from the search; empty for a name typed before 0.15.1, which is looked up.</summary>
    public double? WeatherLat { get; set; }
    public double? WeatherLon { get; set; }

    /// <summary>Chance of rain or snow within three hours, %, at which the weather widget comes forward.</summary>
    public double WeatherTriggerChance { get; set; } = 50;

    /// <summary>
    /// Drive letter to AIDA64 temperature sensor, e.g. "C" → "THDD2", for disks the automatic
    /// matching cannot tell apart: two drives of one model differ only by serial, and Windows
    /// reports an NVMe serial in a form AIDA64 does not use.
    /// </summary>
    public Dictionary<string, string> DiskSensors { get; set; } = new();

    /// <summary>Plugins switched on, by the name of their DLL or folder (<see cref="PluginHost"/>).</summary>
    public List<string> Plugins { get; set; } = new();

    /// <summary>Options of plugins changed from their defaults, "plugin/option".</summary>
    public Dictionary<string, bool> PluginOptions { get; set; } = new();

    /// <summary>The charge of HeadsetSwitch and MouseKeep in files before 0.16.0; read once by <see cref="PluginHost.Migrate"/>, never written.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? BatteryHeadset { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? BatteryMouse { get; set; }

    /// <summary>A device of a plugin leaves the header after 10 s without data, instead of a dash.</summary>
    public bool HideAbsentBatteries { get; set; } = true;

    /// <summary>Devices the header does not show, by id: of Windows (<see cref="Sources.DeviceBatterySource"/>) and of plugins ("plugin/device").</summary>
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

    /// <summary>Share of time the busiest drive shown is busy, %, from which the drives widget comes forward.</summary>
    public double DisksTriggerLoad { get; set; } = 50;

    /// <summary>Processor load, %, above which the process top comes forward.</summary>
    public double ProcsTriggerLoad { get; set; } = 70;

    /// <summary>How long the load must stay above <see cref="ProcsTriggerLoad"/>, s: a short spike does not swap cards.</summary>
    public double ProcsTriggerSeconds { get; set; } = 10;

    /// <summary>Count WebView2 processes into the program that started them, as Task Manager does; off shows them as one row of their own.</summary>
    public bool ProcsGroupWebView { get; set; } = true;

    /// <summary>Minutes the Claude widget stays forward while a finished task has not been looked at; 0 keeps it until it has been.</summary>
    public int ClaudeKeepMinutes { get; set; } = 5;

    /// <summary>Sessions that finished before this moment are off the card; set by the button and saved at once.</summary>
    public DateTime? ClaudeClearedAt { get; set; }

    /// <summary>Hours after which an idle session leaves the card by itself; 0 keeps it.</summary>
    public int ClaudeIdleHours { get; set; }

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

    /// <summary>The single layout of files before 0.14.0, main and game screen of 16:9; read once into <see cref="PanelLayouts"/>, never written.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, List<SlotConfig>>? PanelLayout { get; set; }

    /// <summary>Whether the panel is on its screen; switched by the Show/Hide button, outside Apply.</summary>
    public bool PanelShown { get; set; } = true;

    /// <summary>Whether the window shows the canvas; a way of looking, not an edit.</summary>
    public bool ShowCanvas { get; set; } = true;

    /// <summary>Whether the canvas shows the number of each place over its card; a way of looking, not an edit.</summary>
    public bool ShowPlaceNumbers { get; set; } = true;

    public bool StartMinimized { get; set; }
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>
    /// Asks GitHub for a newer release at startup. Off by default: it is a request out of the
    /// machine, which the user turns on, as in Rimlight.
    /// </summary>
    public bool CheckUpdates { get; set; }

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
        copy.ClaudeClearedAt = null;
        copy.ShowCanvas = false;
        copy.ShowPlaceNumbers = false;
        return JsonSerializer.Serialize(copy) + c.Autostart;
    }

    /// <summary>
    /// Reads the settings. <paramref name="plugins"/> starts the plugins before the layouts are
    /// checked: their widgets and grids have to be known by then.
    /// </summary>
    public static Config Load(Action<Config>? plugins = null)
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var config = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config();
                config.Plugins ??= new();
                config.PluginOptions ??= new();
                config.HiddenBatteries ??= new();
                plugins?.Invoke(config);
                Layouts.Normalize(config, config.PanelLayout);
                config.PanelLayout = null;
                config.Widgets ??= new();
                config.SensorIds ??= new();
                config.GameApps ??= new();
                return config;
            }
        }
        catch (Exception ex)
        {
            Log.Write("настройки", "config.json не прочитан, взяты умолчания: " + ex.Message);
        }
        var fresh = Fresh();
        plugins?.Invoke(fresh);
        return fresh;
    }

    /// <summary>
    /// Settings of a first start: the language is Russian on a Russian Windows and English on any
    /// other. The default of <see cref="Language"/> itself stays for files without the field.
    /// </summary>
    static Config Fresh() => new()
    {
        Language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? "ru" : "en"
    };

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

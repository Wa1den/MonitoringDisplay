using System.Collections.Generic;
using System.Linq;

namespace MonitoringDisplay;

/// <summary>
/// Finer settings of one widget. Empty, zero and false mean "the default" (<see cref="WidgetOptions"/>),
/// so a file written before a setting existed keeps the panel looking as it did.
/// </summary>
public sealed class WidgetStyle
{
    /// <summary>Accent colour as #rrggbb.</summary>
    public string Color { get; set; } = "";

    /// <summary>Memory: colour of video memory as #rrggbb; empty is the colour of the GPU widget.</summary>
    public string VramColor { get; set; } = "";

    /// <summary>
    /// What the chart shows: "load" or "temp" in the CPU and GPU cards, "ft" (frame time) or
    /// "fps" in the game card, one of <see cref="WidgetOptions.MemCharts"/> in the large memory card.
    /// </summary>
    public string Chart { get; set; } = "";

    /// <summary>Temperature from which the ring takes the warning colour, °C (<see cref="WidgetOptions.WarnColor"/>).</summary>
    public double Warn { get; set; }

    /// <summary>CPU and GPU: no second temperature (CCD, hotspot) under the main one.</summary>
    public bool HideSecondary { get; set; }

    /// <summary>CPU and GPU: no device model in the card header.</summary>
    public bool HideModel { get; set; }

    /// <summary>Top of the frame time chart, ms, when the scale is fixed.</summary>
    public double FrameMax { get; set; }

    /// <summary>Top of the FPS chart when the scale is fixed.</summary>
    public double FpsMax { get; set; }

    /// <summary>The game chart scales to the largest value on it instead of a fixed top.</summary>
    public bool DynamicScale { get; set; }

    /// <summary>How long the player stays forward after the music stops, s.</summary>
    public int Hold { get; set; }

    /// <summary>Player: no spot in the colour of the cover on the background behind the card.</summary>
    public bool HideSpot { get; set; }

    /// <summary>Player: no equalizer behind the contents of the card.</summary>
    public bool HideEqualizer { get; set; }

    /// <summary>
    /// CPU, GPU and game: numbers on the vertical scale of the chart in the large card. Null is
    /// the default, which differs by widget: the game chart has them, the CPU and GPU charts not.
    /// </summary>
    public bool? Axis { get; set; }

    /// <summary>The same in the compact CPU and GPU card.</summary>
    public bool? AxisMini { get; set; }

    /// <summary>CPU and GPU: what the chart of the compact card shows, "load" or "temp"; empty is the temperature.</summary>
    public string ChartMini { get; set; } = "";

    /// <summary>Game: the time under the chart ("−30 s" … "now"). Null is the default, shown.</summary>
    public bool? TimeAxis { get; set; }

    /// <summary>Game: the chart drawn as "bars" instead of a line; empty is the line.</summary>
    public string ChartStyle { get; set; } = "";

    /// <summary>Drives: what the small card shows, "load" (reads and writes) or the free space (empty).</summary>
    public string DisksMini { get; set; } = "";

    /// <summary>Process top: what the small and large cards sort by, "mem" or the processor (empty).</summary>
    public string Sort { get; set; } = "";
}

/// <summary>Defaults of the widget settings and the colours to choose from.</summary>
public static class WidgetOptions
{
    /// <summary>
    /// The colour choices: the categorical palette validated for the dark surface when the
    /// panel was designed, plus two neutrals. Text on the panel stays white; the colour goes
    /// to the label mark, the ring, the bars and the chart.
    /// </summary>
    public static readonly (string Key, string Hex)[] Palette =
    {
        ("color.blue", "#3987e5"), ("color.green", "#0ca30c"), ("color.aqua", "#199e70"), ("color.violet", "#9085e9"),
        ("color.yellow", "#c98500"), ("color.orange", "#d95926"), ("color.magenta", "#d55181"), ("color.red", "#e66767"),
        ("color.white", "#f0efec"), ("color.grey", "#c3c2b7"),
    };

    static readonly Dictionary<string, string> DefaultColors = new()
    {
        ["cpu"] = "#3987e5", ["gpu"] = "#0ca30c", ["mem"] = "#9085e9", ["disks"] = "#c98500",
        ["claude"] = "#d95926", ["net"] = "#199e70", ["player"] = "#f0efec", ["fps"] = "#c3c2b7", ["procs"] = "#d55181",
        ["weather"] = "#c98500",
    };

    public static string Color(Config c, string id) =>
        Get(c, id).Color is { Length: 7 } color ? color
        : Layouts.Find(id)?.PluginColor is { } own && System.Text.RegularExpressions.Regex.IsMatch(own, "^#[0-9a-fA-F]{6}$") ? own
        : DefaultColors.GetValueOrDefault(id, "#c3c2b7");

    /// <summary>The video memory colour as chosen: empty while it follows the GPU widget.</summary>
    public static string VramChoice(Config c) => Get(c, "mem").VramColor is { Length: 7 } color ? color : "";

    /// <summary>
    /// The ring past its threshold: yellow, or red where the widget itself is yellow and the
    /// change would not be seen.
    /// </summary>
    public static string WarnColor(Config c, string id) =>
        string.Equals(Color(c, id), "#c98500", System.StringComparison.OrdinalIgnoreCase) ? "#e04848" : "#fab219";

    /// <summary>Charts of the large memory card: used RAM, used video memory, mean module temperature, video memory temperature.</summary>
    public static readonly string[] MemCharts = { "ram", "vram", "ramtemp", "vramtemp" };

    public static string Chart(Config c, string id) => id switch
    {
        "fps" => Get(c, id).Chart == "fps" ? "fps" : "ft",
        "mem" => MemCharts.Contains(Get(c, id).Chart) ? Get(c, id).Chart : "ram",
        _ => Get(c, id).Chart == "temp" ? "temp" : "load"
    };

    public static string ChartMini(Config c, string id) => Get(c, id).ChartMini == "load" ? "load" : "temp";

    public static double Warn(Config c, string id) => Get(c, id).Warn is > 0 and var w ? w : id == "gpu" ? 83 : 85;

    public static bool ShowSecondary(Config c, string id) => !Get(c, id).HideSecondary;

    public static bool ShowModel(Config c, string id) => !Get(c, id).HideModel;

    public static double FrameMax(Config c) => Get(c, "fps").FrameMax is > 0 and var m ? m : 40;

    public static double FpsMax(Config c) => Get(c, "fps").FpsMax is > 0 and var m ? m : 165;

    public static bool DynamicScale(Config c) => Get(c, "fps").DynamicScale;

    public static int Hold(Config c) => Get(c, "player").Hold is > 0 and var h ? h : 15;

    public static bool Spot(Config c) => !Get(c, "player").HideSpot;

    public static bool Equalizer(Config c) => !Get(c, "player").HideEqualizer;

    /// <summary>Widgets whose chart can show the numbers of its vertical scale.</summary>
    public static bool HasAxis(string id) => id is "cpu" or "gpu" or "fps";

    public static bool TimeAxis(Config c) => Get(c, "fps").TimeAxis ?? true;

    public static bool Bars(Config c) => Get(c, "fps").ChartStyle == "bars";

    public static string Sort(Config c) => Get(c, "procs").Sort == "mem" ? "mem" : "cpu";

    public static string DisksMini(Config c) => Get(c, "disks").DisksMini == "load" ? "load" : "space";

    public static bool Axis(Config c, string id, bool mini) =>
        (mini ? Get(c, id).AxisMini : Get(c, id).Axis) ?? id == "fps";

    static readonly WidgetStyle Empty = new();

    /// <summary>
    /// The settings of a widget for reading. Nothing is added to the settings here: an empty
    /// entry written by a mere read would count as an unsaved edit.
    /// </summary>
    static WidgetStyle Get(Config c, string id) => c.Widgets.TryGetValue(id, out var style) ? style : Empty;

    /// <summary>The settings of a widget for editing, created on the first edit.</summary>
    public static WidgetStyle Edit(Config c, string id)
    {
        if (!c.Widgets.TryGetValue(id, out var style)) c.Widgets[id] = style = new WidgetStyle();
        return style;
    }

    /// <summary>What the page gets: every widget with its settings resolved.</summary>
    public static Dictionary<string, object> ForPage(Config c) => Layouts.Widgets.Select(w => w.Id).ToDictionary(id => id, id => (object)new
    {
        color = Color(c, id),
        chart = Chart(c, id),
        chartMini = id is "cpu" or "gpu" ? ChartMini(c, id) : null,
        warn = Warn(c, id),
        hot = WarnColor(c, id),
        vram = id == "mem" ? VramChoice(c) is { Length: > 0 } v ? v : Color(c, "gpu") : null,
        secondary = ShowSecondary(c, id),
        model = ShowModel(c, id),
        axis = HasAxis(id) ? Axis(c, id, false) : (bool?)null,
        axisMini = HasAxis(id) ? Axis(c, id, true) : (bool?)null,
        xaxis = id != "fps" || TimeAxis(c),
        bars = id == "fps" && Bars(c),
        sort = id == "procs" ? Sort(c) : null,
        mini = id == "disks" ? DisksMini(c) : null,
        // верх шкалы игры: 0 — по данным
        max = id != "fps" || DynamicScale(c) ? 0 : Chart(c, id) == "fps" ? FpsMax(c) : FrameMax(c)
    });
}

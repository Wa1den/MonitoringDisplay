using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using MonitoringDisplay.Sources;

namespace MonitoringDisplay;

/// <summary>
/// Where each value on the CPU, GPU and memory cards comes from in AIDA64, and which of them the
/// user may point at another sensor.
///
/// The defaults are the ids AIDA64 gives on this machine (Ryzen, one NVIDIA card). Elsewhere the
/// names differ: an Intel board has no TCCD1, a fan header may be FCPUOPT or FCHA1, a second card
/// is SGPU2…, so temperatures, fans and power can be chosen by hand, and the card takes the
/// whole set of one adapter by its number (<see cref="Config.GpuIndex"/>).
/// </summary>
public static class Sensors
{
    /// <summary>Values whose sensor is chosen on the widget's page; the rest follow the adapter.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Choosable = new Dictionary<string, string[]>
    {
        ["cpu"] = new[] { "cpu.temp", "cpu.ccd", "cpu.power", "cpu.fan" },
        ["gpu"] = new[] { "gpu.fan" },
    };

    public static string Default(Config c, string value)
    {
        int n = Math.Max(1, c.GpuIndex);
        return value switch
        {
            "cpu.load" => "SCPUUTI",
            "cpu.clock" => "SCPUCLK",
            "cpu.power" => "PCPUPKG",
            "cpu.fan" => "FCPU",
            "cpu.temp" => "TCPU",
            "cpu.ccd" => "TCCD1",
            "gpu.load" => $"SGPU{n}UTI",
            "gpu.clock" => $"SGPU{n}CLK",
            "gpu.power" => $"PGPU{n}",
            "gpu.fan" => $"FGPU{n}",
            "gpu.temp" => $"TGPU{n}",
            "gpu.hot" => $"TGPU{n}HOT",
            "ram.used" => "SUSEDMEM",
            "ram.free" => "SFREEMEM",
            "vram.used" => "SUSEDVMEM",
            "vram.free" => "SFREEVMEM",
            "vram.temp" => $"TGPU{n}MEM",
            "vram.volt" => $"VGPU{n}",
            _ => ""
        };
    }

    /// <summary>The AIDA64 id a value is read from: the user's choice, or the default.</summary>
    public static string Id(Config c, string value) =>
        c.SensorIds.TryGetValue(value, out var id) && !string.IsNullOrEmpty(id) ? id : Default(c, value);

    /// <summary>The AIDA64 kind offered for a choosable value.</summary>
    public static string KindOf(string value) => value switch
    {
        "cpu.temp" or "cpu.ccd" => "temp",
        "cpu.fan" or "gpu.fan" => "fan",
        "cpu.power" => "pwr",
        _ => ""
    };

    /// <summary>The unit after a value of an AIDA64 kind in a drop-down.</summary>
    public static string Unit(string kind) => kind switch
    {
        "temp" => " °C",
        "fan" => " " + Text.Loc.T("unit.rpm"),
        "pwr" => " " + Text.Loc.T("unit.w"),
        _ => ""
    };

    /// <summary>What a widget's card shows, to be checked for missing data.</summary>
    public static IEnumerable<string> Needed(Config c, string widget) => widget switch
    {
        "cpu" => new[] { "cpu.temp", "cpu.load", "cpu.clock", "cpu.power", "cpu.fan" }
                 .Concat(WidgetOptions.ShowSecondary(c, "cpu") ? new[] { "cpu.ccd" } : Array.Empty<string>()),
        "gpu" => new[] { "gpu.temp", "gpu.load", "gpu.clock", "gpu.power", "gpu.fan" }
                 .Concat(WidgetOptions.ShowSecondary(c, "gpu") ? new[] { "gpu.hot" } : Array.Empty<string>()),
        "mem" => new[] { "ram.used", "vram.used", "vram.temp", "vram.volt", "dimm" },
        _ => Array.Empty<string>()
    };

    /// <summary>Adapter numbers AIDA64 publishes values for: 1 for SGPU1UTI, TGPU1 and so on.</summary>
    public static IReadOnlyList<int> GpuIndices(IReadOnlyDictionary<string, AidaValue> values) =>
        values.Keys.Select(k => Regex.Match(k, @"^(?:SGPU|TGPU|PGPU|FGPU|VGPU)(\d+)"))
              .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value))
              .Distinct().OrderBy(x => x).ToList();
}

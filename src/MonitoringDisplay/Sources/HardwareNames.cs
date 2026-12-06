using System;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace MonitoringDisplay.Sources;

/// <summary>
/// CPU and graphics card names for the card headers. AIDA64 does not put them into shared
/// memory, so they come from WMI, shortened to what fits a header line.
/// </summary>
public static class HardwareNames
{
    /// <summary>The processor and the graphics adapters, discrete ones first, as AIDA64 usually numbers them.</summary>
    public static (string Cpu, string[] Gpus) Read()
    {
        string cpu = "";
        var gpus = new System.Collections.Generic.List<string>();
        try
        {
            using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor"))
                cpu = s.Get().Cast<ManagementObject>().Select(o => o["Name"]?.ToString() ?? "").FirstOrDefault() ?? "";

            using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
            {
                // виртуальные адаптеры удалённого доступа и базовый драйвер карточкой не бывают
                var names = s.Get().Cast<ManagementObject>().Select(o => o["Name"]?.ToString() ?? "")
                             .Where(n => n.Length > 0 && !Regex.IsMatch(n, "Basic Render|Basic Display|Virtual|Remote Display|Parsec|Meta Virtual", RegexOptions.IgnoreCase))
                             .ToList();
                gpus.AddRange(names.OrderByDescending(n => n.Contains("NVIDIA") || n.Contains("Radeon RX") || n.Contains("Arc")));
            }
        }
        catch (Exception ex)
        {
            Log.Write("железо", "WMI: " + ex.Message);
        }

        // «AMD Ryzen 7 7800X3D 8-Core Processor» → «Ryzen 7 7800X3D»
        cpu = Regex.Replace(cpu, @"\(R\)|\(TM\)|\s+\d+-Core Processor|\s+Processor|^AMD\s+|^Intel\s+", "").Trim();
        return (cpu, gpus.Select(g => Regex.Replace(g, @"^NVIDIA\s+|^AMD\s+|^Intel\(R\)\s+", "").Trim()).ToArray());
    }
}

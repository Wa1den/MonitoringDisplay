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
    public static (string Cpu, string Gpu) Read()
    {
        string cpu = "", gpu = "";
        try
        {
            using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor"))
                cpu = s.Get().Cast<ManagementObject>().Select(o => o["Name"]?.ToString() ?? "").FirstOrDefault() ?? "";

            using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
            {
                var names = s.Get().Cast<ManagementObject>().Select(o => o["Name"]?.ToString() ?? "").ToList();
                gpu = names.FirstOrDefault(n => n.Contains("NVIDIA") || n.Contains("Radeon RX") || n.Contains("Arc"))
                      ?? names.FirstOrDefault() ?? "";
            }
        }
        catch (Exception ex)
        {
            Log.Write("железо", "WMI: " + ex.Message);
        }

        // «AMD Ryzen 7 7800X3D 8-Core Processor» → «Ryzen 7 7800X3D»
        cpu = Regex.Replace(cpu, @"\(R\)|\(TM\)|\s+\d+-Core Processor|\s+Processor|^AMD\s+|^Intel\s+", "").Trim();
        gpu = Regex.Replace(gpu, @"^NVIDIA\s+|^AMD\s+", "").Trim();
        return (cpu, gpu);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace MonitoringDisplay.Sources;

/// <summary>A drive on the panel: letter, free and total space, AIDA64 temperature sensor.</summary>
public sealed record Disk(string Letter, double FreeGb, double TotalGb, string? Sensor);

/// <summary>
/// Drives with their free space and the AIDA64 sensor that carries their temperature.
///
/// AIDA64 names a temperature by the drive model (THDD1 "Samsung SSD 970 EVO Plus 1TB") and
/// adds the serial when two drives share a model. Windows gives the letter → disk → model
/// chain, but reports an NVMe serial as an EUI-64 ("0025_3851_31B0_022F."), not the serial
/// AIDA64 shows, so two drives of one model are told apart by order instead: on this machine
/// AIDA64 numbers them by descending disk number (C: on disk 2 is THDD2, G: on disk 1 is
/// THDD3). That is one observation, so <see cref="Config.DiskSensors"/> overrides it.
/// </summary>
public sealed class DiskSource
{
    readonly Config _config;
    Dictionary<string, (string Model, int Number)> _physical = new();
    Dictionary<string, string> _sensors = new();
    bool _logged;

    public DiskSource(Config config) => _config = config;

    /// <summary>Reads the letter → disk → model chain; WMI takes a second, so not on the UI thread.</summary>
    public void Discover()
    {
        var result = new Dictionary<string, (string, int)>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            var models = new Dictionary<int, string>();
            using (var disks = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, FriendlyName FROM MSFT_PhysicalDisk")))
                foreach (ManagementObject d in disks.Get())
                    if (int.TryParse(d["DeviceId"]?.ToString(), out int id)) models[id] = d["FriendlyName"]?.ToString()?.Trim() ?? "";

            using var parts = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DriveLetter, DiskNumber FROM MSFT_Partition"));
            foreach (ManagementObject p in parts.Get())
            {
                if (p["DriveLetter"] is not char letter || letter == '\0') continue;
                int number = Convert.ToInt32(p["DiskNumber"]);
                result[letter.ToString().ToUpperInvariant()] = (models.GetValueOrDefault(number, ""), number);
            }
        }
        catch (Exception ex)
        {
            Log.Write("диски", "WMI: " + ex.Message);
        }
        _physical = result;
        _logged = false;
    }

    /// <summary>Matches the sensors again on the next read: an override in the settings changed.</summary>
    public void Rematch() => _logged = false;

    public List<Disk> Read(AidaSource aida)
    {
        if (_sensors.Count == 0 || !_logged) _sensors = MatchSensors(aida);

        var letters = _config.Disks.Count > 0
            ? _config.Disks.Select(l => l.Trim().TrimEnd(':').ToUpperInvariant()).Take(4).ToList()
            : DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => d.Name[..1].ToUpperInvariant()).Take(4).ToList();

        var list = new List<Disk>();
        foreach (var letter in letters)
        {
            try
            {
                var info = new DriveInfo(letter);
                if (!info.IsReady) continue;
                list.Add(new Disk(letter, info.AvailableFreeSpace / 1e9, info.TotalSize / 1e9, _sensors.GetValueOrDefault(letter)));
            }
            catch
            {
                // буква из настроек, которой нет
            }
        }
        return list;
    }

    Dictionary<string, string> MatchSensors(AidaSource aida)
    {
        var map = new Dictionary<string, string>();

        // датчики дисков: THDD1, THDD2…; THDD1TS2 и подобные — второй датчик того же диска
        var sensors = aida.Values
            .Where(kv => Regex.IsMatch(kv.Key, @"^THDD\d+$"))
            .Select(kv => (Id: kv.Key, Index: int.Parse(kv.Key[4..]), kv.Value.Label))
            .OrderBy(s => s.Index)
            .ToList();
        if (sensors.Count == 0) return map;

        foreach (var group in _physical.GroupBy(p => p.Value.Model))
        {
            if (group.Key.Length == 0) continue;
            var drives = group.OrderByDescending(p => p.Value.Number).ToList();
            var candidates = sensors.Where(s => s.Label.StartsWith(group.Key, StringComparison.OrdinalIgnoreCase)).ToList();
            for (int i = 0; i < Math.Min(drives.Count, candidates.Count); i++)
                map[drives[i].Key] = candidates[i].Id;
        }

        foreach (var (letter, sensor) in _config.DiskSensors)
            map[letter.Trim().TrimEnd(':').ToUpperInvariant()] = sensor;

        if (!_logged)
        {
            _logged = true;
            Log.Write("диски", "датчики: " + string.Join(", ", map.OrderBy(kv => kv.Key).Select(kv =>
                $"{kv.Key}: {kv.Value} ({aida.Values.GetValueOrDefault(kv.Value).Label})")));
        }
        return map;
    }
}

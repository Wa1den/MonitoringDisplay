using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.RegularExpressions;

namespace MonitoringDisplay.Sources;

/// <summary>One value from AIDA64: kind (sys, temp, fan, volt, pwr…), label and raw text.</summary>
public readonly record struct AidaValue(string Kind, string Label, string Text)
{
    public double? Number => double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
}

/// <summary>
/// The sensor list AIDA64 publishes in shared memory, read the way MqttPc reads it.
///
/// AIDA64 publishes only what is ticked in Preferences → Hardware Monitoring → External
/// Applications. With the defaults that is 41 values and no loads or clocks; after the user
/// ticked everything on 05.12.2026 there were 114.
/// </summary>
public sealed class AidaSource
{
    static readonly Regex Sensor = new(
        @"<(?<kind>\w+)><id>(?<id>[^<]*)</id><label>(?<label>[^<]*)</label><value>(?<value>[^<]*)</value></\k<kind>>",
        RegexOptions.Compiled);

    bool? _available;

    public IReadOnlyDictionary<string, AidaValue> Values { get; private set; } = new Dictionary<string, AidaValue>();

    public void Refresh()
    {
        string? text = ReadShared();
        bool available = text != null;
        if (available != _available)
        {
            _available = available;
            Log.Write("aida", available ? "общая память AIDA64 открыта" : "общей памяти AIDA64 нет: AIDA64 не запущена или выгрузка выключена");
        }

        var values = new Dictionary<string, AidaValue>();
        if (text != null)
            foreach (Match m in Sensor.Matches(text))
                values[m.Groups["id"].Value] = new AidaValue(m.Groups["kind"].Value, m.Groups["label"].Value, m.Groups["value"].Value);
        Values = values;
    }

    public double? Num(string id) => Values.TryGetValue(id, out var v) ? v.Number : null;

    /// <summary>
    /// Opened only if it exists: creating it instead gives an empty section whenever AIDA64 is
    /// not running, and nothing is read from it after (MqttPc, Python version). The Global name
    /// is for AIDA64 running as a service.
    /// </summary>
    static string? ReadShared()
    {
        foreach (var name in new[] { "AIDA64_SensorValues", @"Global\AIDA64_SensorValues" })
        {
            try
            {
                using var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
                using var view = map.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
                using var memory = new MemoryStream();
                view.CopyTo(memory);

                // текст кончается нулём, дальше секция добита до размера страницы
                var bytes = memory.GetBuffer();
                int end = Array.IndexOf(bytes, (byte)0, 0, (int)memory.Length);
                return Encoding.UTF8.GetString(bytes, 0, end < 0 ? (int)memory.Length : end);
            }
            catch (FileNotFoundException)
            {
                // AIDA64 не запущена или общая память выключена
            }
            catch (Exception ex)
            {
                Log.Write("aida", name + ": " + ex.Message);
            }
        }
        return null;
    }
}

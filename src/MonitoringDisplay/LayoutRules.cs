using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

using static MonitoringDisplay.Text.Loc;

namespace MonitoringDisplay;

/// <summary>
/// One layout of the panel with the conditions it is shown under. Its grids and widgets lie in
/// <see cref="Config.PanelGrids"/> and <see cref="Config.PanelLayouts"/> under its id.
/// </summary>
public sealed class LayoutConfig
{
    /// <summary>"main", "game" or a generated one; the first two are the screens of files before 0.17.</summary>
    public string Id { get; set; } = "";

    /// <summary>Empty for the two built-in layouts until renamed, so their names follow the language.</summary>
    public string Name { get; set; } = "";

    /// <summary>The built-in layout whose default grids and widgets it falls back to where nothing is stored.</summary>
    public string Like { get; set; } = Layouts.Main;

    public bool Enabled { get; set; } = true;

    /// <summary>All the conditions are needed rather than any one of them.</summary>
    public bool All { get; set; }

    public List<ConditionConfig> When { get; set; } = new();

    /// <summary>The layouts of a first start, also of files before 0.17: the game one above the main one.</summary>
    public static List<LayoutConfig> Defaults() => new()
    {
        new() { Id = Layouts.Game, Like = Layouts.Game, When = { new() { Kind = ConditionConfig.Game } } },
        new() { Id = Layouts.Main }
    };
}

/// <summary>A condition of a layout. The fields of the other kinds stay at their defaults.</summary>
public sealed class ConditionConfig
{
    public const string Game = "game", Time = "time", App = "app", Plugin = "plugin";

    public string Kind { get; set; } = Game;

    /// <summary>Days of the week of a time condition, 1 is Monday.</summary>
    public List<int> Days { get; set; } = new() { 1, 2, 3, 4, 5 };

    /// <summary>Minutes from midnight. An interval with the end before the start runs past midnight; equal ends are the whole day.</summary>
    public int From { get; set; } = 9 * 60;
    public int To { get; set; } = 18 * 60;

    /// <summary>Programs of an app condition; any one of them is enough.</summary>
    public List<GameApp> Apps { get; set; } = new();

    /// <summary>The program's window has to be the active one, rather than the program just running.</summary>
    public bool Active { get; set; }

    /// <summary>The condition of a plugin, "plugin/condition". It stays in the settings while the plugin is off, and does not hold then.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PluginId { get; set; }

    /// <summary>What the running plugin says of its condition; null while it is off.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ConditionInfo? PluginInfo => Layouts.Conditions.FirstOrDefault(c => c.Id == PluginId);

    /// <summary>Seconds the condition still holds after the program has closed or its window is no longer active.</summary>
    public int Hold { get; set; } = 5;
    public const int MaxHold = 3600;

    /// <summary>
    /// The condition in words, for the line under the name of a layout; null while it is not
    /// filled in and can never hold.
    /// </summary>
    public string? Words()
    {
        switch (Kind)
        {
            case Time:
                if (Days.Count == 0) return null;
                string days = DayWords();
                return From == To ? days : T("when.time.words", days, TimeText(From), TimeText(To));
            case App:
                if (Apps.Count == 0) return null;
                return T(Active ? "when.app.active.words" : "when.app.running.words", string.Join(", ", Apps.Select(a => a.Name)));
            case Plugin:
                return PluginInfo?.Title ?? T("widget.missing", PluginId!);
            default:
                return T("when.game.words");
        }
    }

    public static string DayName(int day) => T("day." + day);

    public static string TimeText(int minutes) => $"{minutes / 60}:{minutes % 60:00}";

    /// <summary>"9", "9:30", "09.30" and "930" are all taken; null for anything else.</summary>
    public static int? ParseTime(string text)
    {
        var parts = text.Trim().Split(':', '.', ',', ' ');
        if (parts.Length == 1 && parts[0].Length is 3 or 4) parts = [parts[0][..^2], parts[0][^2..]];
        if (parts.Length > 2 || parts.Any(p => p.Length is 0 or > 2)) return null;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int h)) return null;
        int m = 0;
        if (parts.Length == 2 && !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out m)) return null;
        if (h == 24 && m == 0) h = 0;
        return h < 24 && m < 60 ? h * 60 + m : null;
    }

    /// <summary>Days with runs of three and more joined: "Mon–Fri", "Mon, Wed".</summary>
    string DayWords()
    {
        var days = Days.Distinct().Order().ToList();
        if (days.Count == 7) return T("day.every");
        var parts = new List<string>();
        for (int i = 0; i < days.Count;)
        {
            int j = i;
            while (j + 1 < days.Count && days[j + 1] == days[j] + 1) j++;
            if (j - i >= 2) parts.Add(DayName(days[i]) + "–" + DayName(days[j]));
            else for (int k = i; k <= j; k++) parts.Add(DayName(days[k]));
            i = j + 1;
        }
        return string.Join(", ", parts);
    }

    public bool HoldsAt(DateTime now)
    {
        static int Day(DateTime d) => d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek;
        int at = now.Hour * 60 + now.Minute;
        if (From == To) return Days.Contains(Day(now));
        if (From < To) return Days.Contains(Day(now)) && at >= From && at < To;
        // ночной интервал принадлежит дню, в который начался
        return at >= From && Days.Contains(Day(now)) || at < To && Days.Contains(Day(now.AddDays(-1)));
    }

    public void Normalize()
    {
        if (Kind is not (Game or Time or App or Plugin) || Kind == Plugin && string.IsNullOrEmpty(PluginId)) Kind = Game;
        Days = (Days ?? new()).Where(d => d is >= 1 and <= 7).Distinct().Order().ToList();
        From = Math.Clamp(From, 0, 1439);
        To = Math.Clamp(To, 0, 1439);
        Hold = Math.Clamp(Hold, 0, MaxHold);
        Apps = (Apps ?? new()).Where(a => !string.IsNullOrEmpty(a?.Path)).ToList();
    }
}

/// <summary>
/// Picks the layout to show: the first in the order of the list whose conditions hold, else the
/// main one, which is always the last.
/// </summary>
public sealed class LayoutRules
{
    readonly Func<HashSet<string>?> _running;
    readonly Func<string, bool> _plugin;

    /// <summary>When a program was last seen running or active; each condition has its own time to hold after that.</summary>
    readonly Dictionary<(string File, bool Active), DateTime> _seen = new();

    /// <param name="running">File names of the running programs; asked only when a condition needs them.</param>
    /// <param name="plugin">Whether the condition of a plugin with this id holds.</param>
    public LayoutRules(Func<HashSet<string>?> running, Func<string, bool> plugin) => (_running, _plugin) = (running, plugin);

    public string Pick(Config config, bool game)
    {
        var now = DateTime.Now;
        var utc = DateTime.UtcNow;
        Look(config, utc);
        foreach (var layout in config.PanelVariants)
        {
            if (layout.Id == Layouts.Main) break;
            if (!layout.Enabled || layout.When.Count == 0) continue;
            bool Holds(ConditionConfig c) => c.Kind switch
            {
                ConditionConfig.Time => c.HoldsAt(now),
                ConditionConfig.App => c.Apps.Any(a => _seen.TryGetValue((FileOf(a), c.Active), out var at) && utc - at <= TimeSpan.FromSeconds(c.Hold)),
                ConditionConfig.Plugin => _plugin(c.PluginId!),
                _ => game
            };
            if (layout.All ? layout.When.All(Holds) : layout.When.Any(Holds)) return layout.Id;
        }
        return Layouts.Main;
    }

    /// <summary>
    /// Programs are told apart by the file name, not the path: programs that update themselves
    /// into a folder named after the version would be lost with every update.
    /// </summary>
    static string FileOf(GameApp app) => Path.GetFileName(app.Path).ToLowerInvariant();

    /// <summary>Notes which of the programs in the conditions run or are active now.</summary>
    void Look(Config config, DateTime now)
    {
        var wanted = config.PanelVariants.Where(l => l.Enabled).SelectMany(l => l.When).Where(c => c.Kind == ConditionConfig.App && c.Apps.Count > 0).ToList();
        foreach (var gone in _seen.Where(s => now - s.Value > TimeSpan.FromSeconds(ConditionConfig.MaxHold)).Select(s => s.Key).ToList()) _seen.Remove(gone);

        if (wanted.Any(c => !c.Active) && _running() is { } running)
            foreach (var app in wanted.Where(c => !c.Active).SelectMany(c => c.Apps))
                if (running.Contains(FileOf(app))) _seen[(FileOf(app), false)] = now;

        if (wanted.Any(c => c.Active))
        {
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid);
            _seen[(Path.GetFileName(GameApps.PathOf(pid)).ToLowerInvariant(), true)] = now;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MonitoringDisplay.Sources;

/// <summary>One Claude Code session for the card: its name and what it does now.</summary>
public sealed record ClaudeSession(string Name, string State, DateTime Since);

/// <summary>A usage window: percent used and when it resets.</summary>
public sealed record ClaudeLimit(double Percent, DateTimeOffset? ResetsAt);

/// <summary>
/// Claude Code sessions and usage limits.
///
/// Sessions come from <c>~/.claude/sessions/&lt;pid&gt;.json</c>, which every running Claude Code
/// keeps: name, folder and status ("busy" while it works, "idle" otherwise) with the time of
/// the last change. Only the .json files are read: the .key files beside them hold tokens.
/// A file outlives a session that crashed, so a session counts only while its process runs.
///
/// The limits are not on disk anywhere Claude Code keeps them: the mod engine hands them to
/// mods (<c>$.session.usage()</c>). The mod usage-share writes them to <c>~/.claude/usage-share/usage.json</c>,
/// format in Docs/Решения.md, «Передача лимитов Claude».
/// </summary>
public sealed class ClaudeSource
{
    static readonly string SessionsDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");

    /// <summary>
    /// In the profile, not in %LOCALAPPDATA%: Claude Desktop is an MSIX package, and what its
    /// processes write under AppData lands in the package's private copy
    /// (Packages\Claude_…\LocalCache), which a program outside the package does not see. The
    /// first version of the mod wrote there, and the panel showed no limits (05.12.2026).
    /// </summary>
    public static readonly string DefaultUsageFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "usage-share", "usage.json");

    /// <summary>Limits older than this are not shown: the mod has not run for half a day.</summary>
    static readonly TimeSpan UsageStale = TimeSpan.FromHours(12);

    /// <summary>The condition holds this long after the last session that worked or waited, so a short pause between turns does not swap cards.</summary>
    static readonly TimeSpan HoldAfterBusy = TimeSpan.FromSeconds(30);

    /// <summary>The usage file; a sandbox run reads one from its own folder instead of the real one.</summary>
    public string UsageFile { get; }

    public ClaudeSource(string? usageFile = null) => UsageFile = usageFile ?? DefaultUsageFile;

    DateTime _lastBusy = DateTime.MinValue;
    bool? _usageLogged;

    public IReadOnlyList<ClaudeSession> Sessions { get; private set; } = Array.Empty<ClaudeSession>();
    public ClaudeLimit? FiveHour { get; private set; }
    public ClaudeLimit? Week { get; private set; }

    /// <summary>
    /// The widget's condition: a session works or waits for an answer now, or did a moment ago.
    /// Anything but "idle" counts, waiting included (the user's request of 05.12.2026): a session
    /// that waits for a permission or a question needs a look as much as one that works.
    /// </summary>
    public bool Active => DateTime.UtcNow - _lastBusy < HoldAfterBusy;

    public void Refresh()
    {
        Sessions = ReadSessions();
        if (Sessions.Any(s => s.State != "idle")) _lastBusy = DateTime.UtcNow;
        ReadUsage();
    }

    static List<ClaudeSession> ReadSessions()
    {
        var list = new List<ClaudeSession>();
        if (!Directory.Exists(SessionsDir)) return list;

        foreach (var file in Directory.EnumerateFiles(SessionsDir, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                if (!root.TryGetProperty("pid", out var pidEl) || !Alive(pidEl.GetInt32())) continue;

                string name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "";
                if (name.Length == 0 && root.TryGetProperty("cwd", out var cwd)) name = Path.GetFileName(cwd.GetString() ?? "") ?? "";
                string state = root.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString()! : "idle";
                long since = root.TryGetProperty("statusUpdatedAt", out var su) && su.TryGetInt64(out var v) ? v : 0;

                list.Add(new ClaudeSession(name, state, DateTimeOffset.FromUnixTimeMilliseconds(since).UtcDateTime));
            }
            catch
            {
                // файл пишется в эту секунду или битый: следующий опрос прочтёт
            }
        }

        // работающие первым, затем ждущие ответа, затем свободные; внутри — по свежести
        return list.OrderBy(s => s.State == "busy" ? 0 : s.State == "idle" ? 2 : 1)
                   .ThenByDescending(s => s.Since).ToList();
    }

    static bool Alive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    void ReadUsage()
    {
        ClaudeLimit? five = null, week = null;
        try
        {
            if (File.Exists(UsageFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(UsageFile));
                var root = doc.RootElement;
                long updated = root.TryGetProperty("updatedAt", out var u) && u.TryGetInt64(out var t) ? t : 0;
                if (root.TryGetProperty("version", out var ver) && ver.GetInt32() == 1 &&
                    DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(updated) < UsageStale)
                {
                    five = Limit(root, "fiveHour");
                    week = Limit(root, "sevenDay");
                }
            }
        }
        catch
        {
            // мод переписывает файл в эту секунду: прежние значения остаются до следующего опроса
            return;
        }

        FiveHour = five;
        Week = week;

        bool has = five != null || week != null;
        if (has != _usageLogged)
        {
            _usageLogged = has;
            Log.Write("claude", has ? "лимиты из " + UsageFile : "лимитов нет: " + UsageFile + " отсутствует или устарел");
        }
    }

    /// <summary>
    /// A window from the file. Once its reset time has passed the window starts over, so it
    /// shows zero until the mod writes the new one.
    /// </summary>
    static ClaudeLimit? Limit(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object) return null;
        double pct = w.TryGetProperty("pct", out var p) && p.TryGetDouble(out var d) ? d : 0;
        DateTimeOffset? resets = w.TryGetProperty("resetsAt", out var r) && r.TryGetInt64(out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
        if (resets is { } at && at < DateTimeOffset.UtcNow) return new ClaudeLimit(0, null);
        return new ClaudeLimit(Math.Clamp(pct, 0, 100), resets);
    }
}

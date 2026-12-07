using System;
using System.Collections.Generic;
using System.Linq;

using static MonitoringDisplay.Text.Loc;

namespace MonitoringDisplay;

/// <summary>Size of a place on the panel grid of six columns and two rows.</summary>
public enum SlotKind
{
    Full,    // весь верхний ряд, 6 колонок
    Wide,    // половина верхнего ряда, 3 колонки
    Small    // треть нижнего ряда, 2 колонки: 1/6 экрана
}

/// <summary>
/// One place on a screen: the widget shown there, and up to three that come forward while
/// their condition holds, in order of priority: of several conditions met, the first wins.
/// A trigger replaces the main widget in the same place, so the other cards never move (the
/// user's request of 05.12.2026: the player swapping places with memory confused). In the
/// full-width place the game narrows to two thirds instead, and the trigger takes the third
/// it frees (the user's request of 07.12.2026).
/// </summary>
public sealed class SlotConfig
{
    public const int MaxTriggers = 3;

    public string Main { get; set; } = "";
    public List<string> Triggers { get; set; } = new();

    /// <summary>The single trigger of files before 0.12.0; read once into <see cref="Triggers"/>, never written.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Trigger { get; set; }
}

/// <summary>A widget the panel can show, where it fits and whether a condition brings it forward.</summary>
public sealed record WidgetInfo(string Id, SlotKind[] Fits, bool HasCondition)
{
    public string Title => T("widget." + Id);

    /// <summary>What brings the widget forward, in words for the window; null for a widget without a condition.</summary>
    public string? Condition => HasCondition ? T("cond." + Id) : null;
}

/// <summary>
/// The screens of the panel and what can stand in their places.
///
/// Two screens for now: the main one and the one shown while a game runs. The geometry of a
/// screen is fixed, the widgets in its places are the user's choice.
/// </summary>
public static class Layouts
{
    public const string Main = "main";
    public const string Game = "game";

    public static readonly string[] Screens = { Main, Game };

    public static string ScreenTitle(string screen) => T(screen == Game ? "screen.game" : "screen.main");

    public static IReadOnlyList<SlotKind> Geometry(string screen) => screen == Game
        ? new[] { SlotKind.Full, SlotKind.Small, SlotKind.Small, SlotKind.Small }
        : new[] { SlotKind.Wide, SlotKind.Wide, SlotKind.Small, SlotKind.Small, SlotKind.Small };

    public static string PlaceTitle(string screen, int index) => (screen, index) switch
    {
        (Game, 0) => T("place.top"),
        (Main, 0) => T("place.topleft"),
        (Main, 1) => T("place.topright"),
        _ => T((index - (screen == Game ? 1 : 2)) switch { 0 => "place.bottomleft", 1 => "place.bottommiddle", _ => "place.bottomright" })
    };

    public static int Span(SlotKind kind) => kind switch { SlotKind.Full => 6, SlotKind.Wide => 3, _ => 2 };

    /// <summary>
    /// CPU and GPU fit a small place too: the page then draws their compact card, temperature
    /// and one chart. Claude fits a wide place as well: a large ring of the five-hour limit and
    /// a longer list of sessions.
    /// </summary>
    public static readonly WidgetInfo[] Widgets =
    {
        new("cpu", new[] { SlotKind.Wide, SlotKind.Small }, false),
        new("gpu", new[] { SlotKind.Wide, SlotKind.Small }, false),
        new("fps", new[] { SlotKind.Full }, false),
        new("mem", new[] { SlotKind.Small }, false),
        new("disks", new[] { SlotKind.Small }, false),
        new("claude", new[] { SlotKind.Wide, SlotKind.Small }, true),
        new("player", new[] { SlotKind.Small }, true),
        new("net", new[] { SlotKind.Small }, true),
    };

    public static WidgetInfo? Find(string id) => Widgets.FirstOrDefault(w => w.Id == id);

    public static Dictionary<string, List<SlotConfig>> Defaults() => new()
    {
        [Main] = new()
        {
            new() { Main = "cpu" }, new() { Main = "gpu" },
            new() { Main = "mem" }, new() { Main = "disks", Triggers = { "player" } }, new() { Main = "claude" },
        },
        [Game] = new()
        {
            new() { Main = "fps" },
            new() { Main = "cpu" }, new() { Main = "gpu" }, new() { Main = "mem", Triggers = { "player" } },
        },
    };

    /// <summary>
    /// The size a trigger of the place is drawn at: the place itself, except the full-width
    /// one, where the trigger takes the third the narrowed game frees.
    /// </summary>
    public static SlotKind TriggerKind(SlotKind kind) => kind == SlotKind.Full ? SlotKind.Small : kind;

    /// <summary>
    /// Brings a layout read from disk to the current geometry: missing screens and places get
    /// the defaults, unknown or misplaced widgets are dropped, so a hand-edited or older file
    /// never breaks the panel.
    /// </summary>
    public static Dictionary<string, List<SlotConfig>> Normalize(Dictionary<string, List<SlotConfig>>? read)
    {
        var defaults = Defaults();
        var result = new Dictionary<string, List<SlotConfig>>();
        foreach (var screen in Screens)
        {
            var geometry = Geometry(screen);
            var have = read != null && read.TryGetValue(screen, out var list) ? list : new List<SlotConfig>();
            var slots = new List<SlotConfig>();
            for (int i = 0; i < geometry.Count; i++)
            {
                var slot = i < have.Count && have[i] != null ? have[i] : defaults[screen][i];
                string main = Fits(slot.Main, geometry[i]) ? slot.Main : defaults[screen][i].Main;
                var wanted = (slot.Triggers ?? new List<string>()).ToList();
                if (wanted.Count == 0 && !string.IsNullOrEmpty(slot.Trigger)) wanted.Add(slot.Trigger);
                var kind = TriggerKind(geometry[i]);
                var triggers = wanted.Where(t => Fits(t, kind) && Find(t)?.HasCondition == true && t != main)
                                     .Distinct().Take(SlotConfig.MaxTriggers).ToList();
                slots.Add(new SlotConfig { Main = main, Triggers = triggers });
            }
            result[screen] = slots;
        }
        return result;
    }

    public static bool Fits(string id, SlotKind kind) => Find(id) is { } w && w.Fits.Contains(kind);
}

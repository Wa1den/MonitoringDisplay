using System;
using System.Collections.Generic;
using System.Linq;

using MonitoringDisplay.Plugins;
using static MonitoringDisplay.Text.Loc;

namespace MonitoringDisplay;

/// <summary>Size of a place on the panel grid; the page draws each widget in a variant for it.</summary>
public enum SlotKind
{
    Full,    // очень большое: на всю ширину 16:9 и полосы, на два ряда вертикального экрана
    Wide,    // большое
    Small    // малое
}

/// <summary>
/// One place of a grid: its size and how many columns and rows of the grid it covers. The
/// page lays places out in order, row by row, as CSS grid auto-placement does.
/// </summary>
public sealed record Place(SlotKind Kind, int Cols, int Rows)
{
    /// <summary>
    /// A conditional widget in a full-width place takes a small place at its right and the game
    /// narrows (the user's request of 07.12.2026). On a vertical screen the game has nowhere to
    /// narrow, and such a place has no conditional widgets.
    /// </summary>
    public bool Splits => Kind == SlotKind.Full && Cols >= 6;
}

/// <summary>
/// A grid of places for one screen. <see cref="Scale"/> enlarges the reference scene of the
/// aspect: the large-screen grids fit eight columns of cards of the usual size.
/// </summary>
public sealed record PanelGrid(string Aspect, string Id, int Columns, int RowCount, Place[] Places, double Scale = 1)
{
    /// <summary>The title a plugin gave its grid; null for the program's own.</summary>
    public string? PluginTitle { get; init; }

    public string Title => PluginTitle ?? T("grid." + Aspect.Replace(':', 'x') + "." + Id);
}

/// <summary>
/// An aspect ratio of the panel with its reference scene, in the pixels the cards are laid out
/// in, and the grids it offers. The 16:9 scene is the user's 8″ 1920×1080 screen pixel for
/// pixel; the 4:1 scene is a 9.16″ 1920×480 bar, whose pixel is 1.28 times larger, so text of
/// the same pixel size comes out the same size on both.
/// </summary>
public sealed record Aspect(string Id, int Width, int Height, string Header, PanelGrid[] Grids, string MainGrid, string GameGrid)
{
    public double Ratio => (double)Width / Height;
    public PanelGrid Grid(string id) => Grids.FirstOrDefault(g => g.Id == id) ?? Grids[0];
}

/// <summary>A widget the panel can show, where it fits and whether a condition brings it forward.</summary>
public sealed record WidgetInfo(string Id, SlotKind[] Fits, bool HasCondition)
{
    public string? PluginTitle { get; init; }
    public string? PluginCondition { get; init; }
    public string? PluginColor { get; init; }

    public string Title => PluginTitle ?? T("widget." + Id);

    /// <summary>What brings the widget forward, in words for the window; null for a widget without a condition.</summary>
    public string? Condition => !HasCondition ? null : PluginCondition ?? T("cond." + Id);
}

/// <summary>A condition a running plugin offers for the layouts, by its id "plugin/condition".</summary>
public sealed record ConditionInfo(string Id, string Title, string? Note);

/// <summary>
/// One place on a screen: the widget shown there, and up to three that come forward while
/// their condition holds, in order of priority: of several conditions met, the first wins.
/// A trigger replaces the main widget in the same place, so the other cards never move (the
/// user's request of 05.12.2026: the player swapping places with memory confused).
/// </summary>
public sealed class SlotConfig
{
    public const int MaxTriggers = 3;

    public string Main { get; set; } = "";
    public List<string> Triggers { get; set; } = new();

    /// <summary>The single trigger of files before 0.12.0; read once into <see cref="Triggers"/>, never written.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Trigger { get; set; }

    public SlotConfig Copy() => new() { Main = Main, Triggers = Triggers.ToList() };
}

/// <summary>
/// Aspect ratios, their grids and what can stand in the places.
///
/// The user picks the aspect (or leaves it to the panel's screen), then a grid for each layout
/// of the list (<see cref="Config.PanelVariants"/>). The widgets are kept for every aspect,
/// layout and grid, so trying another grid and coming back loses nothing. A «screen» in the
/// code below is the id of a layout: until 0.17 there were two, the main and the game screen.
/// </summary>
public static class Layouts
{
    public const string Main = "main";
    public const string Game = "game";
    public const string Auto = "auto";

    public static LayoutConfig? Variant(Config c, string id) => c.PanelVariants.FirstOrDefault(l => l.Id == id);

    public static string VariantTitle(Config c, string id) =>
        Variant(c, id) is { Name.Length: > 0 } own ? own.Name : T(id == Game ? "screen.game" : "screen.main");

    /// <summary>The built-in layout whose defaults apply to this one.</summary>
    static string Like(Config c, string id) => Variant(c, id)?.Like == Game ? Game : Main;

    /// <summary>
    /// A new layout with the grids and widgets of another one, for every aspect. It goes above
    /// the main layout and below the rest, and has no conditions yet.
    /// </summary>
    public static LayoutConfig AddVariant(Config c, string from)
    {
        string id;
        do id = Guid.NewGuid().ToString("N")[..8]; while (Variant(c, id) != null);

        string name = T("layouts.new");
        for (int n = 2; c.PanelVariants.Any(l => l.Name == name); n++) name = T("layouts.new.n", n);

        foreach (var (key, grid) in c.PanelGrids.ToList())
            if (key.Split('|') is [var aspect, var screen] && screen == from) c.PanelGrids[aspect + "|" + id] = grid;
        foreach (var (key, slots) in c.PanelLayouts.ToList())
            if (key.Split('|') is [var aspect, var screen, var grid] && screen == from)
                c.PanelLayouts[aspect + "|" + id + "|" + grid] = slots.Select(s => s.Copy()).ToList();

        var made = new LayoutConfig { Id = id, Name = name, Like = Like(c, from) };
        c.PanelVariants.Insert(c.PanelVariants.FindIndex(l => l.Id == Main), made);
        return made;
    }

    public static void RemoveVariant(Config c, string id)
    {
        if (id == Main) return;
        c.PanelVariants.RemoveAll(l => l.Id == id);
        foreach (var key in c.PanelGrids.Keys.Where(k => k.Split('|').ElementAtOrDefault(1) == id).ToList()) c.PanelGrids.Remove(key);
        foreach (var key in c.PanelLayouts.Keys.Where(k => k.Split('|').ElementAtOrDefault(1) == id).ToList()) c.PanelLayouts.Remove(key);
    }

    /// <summary>The list as read from disk: ids unique and fit for a key, the main layout there and last.</summary>
    static void NormalizeVariants(Config c)
    {
        var list = (c.PanelVariants ?? LayoutConfig.Defaults())
            .Where(l => l != null && !string.IsNullOrEmpty(l.Id) && !l.Id.Contains('|')).DistinctBy(l => l.Id).ToList();
        var main = list.FirstOrDefault(l => l.Id == Main) ?? new LayoutConfig { Id = Main };
        list.Remove(main);
        list.Add(main);
        main.Enabled = true;
        main.When = new();
        foreach (var l in list)
        {
            l.Name ??= "";
            if (l.Name.Length == 0 && l.Id is not (Main or Game)) l.Name = T("layouts.new");
            l.Like = l.Id == Game || l.Id != Main && l.Like == Game ? Game : Main;
            l.When = (l.When ?? new()).Where(w => w != null).ToList();
            foreach (var w in l.When) w.Normalize();
        }
        if (c.GameScreen == false && list.FirstOrDefault(l => l.Id == Game) is { } game) game.Enabled = false;
        c.GameScreen = null;
        c.PanelVariants = list;
    }

    /// <summary>
    /// Grid from a list of places: W — large, S — small, F — extra large, a digit after the
    /// letter — rows the place covers. Columns per kind come from the aspect.
    /// </summary>
    static PanelGrid G(string aspect, string id, int columns, int rows, string places, (int F, int W, int S) span, double scale = 1) =>
        new(aspect, id, columns, rows, places.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p =>
        {
            var kind = p[0] switch { 'F' => SlotKind.Full, 'W' => SlotKind.Wide, _ => SlotKind.Small };
            int cols = kind switch { SlotKind.Full => span.F, SlotKind.Wide => span.W, _ => span.S };
            return new Place(kind, cols, p.Length > 1 ? p[1] - '0' : 1);
        }).ToArray(), scale);

    static readonly Aspect[] OwnAspects = Build();

    /// <summary>The program's aspects and grids with those of the running plugins.</summary>
    public static Aspect[] Aspects { get; private set; } = OwnAspects;

    static Aspect[] Build()
    {
        var h = (6, 3, 2);   // горизонтальные: очень большое на 6 колонок, большое на 3, малое на 2
        var v = (2, 2, 1);   // 9:16: большое на всю ширину, малое на половину
        var bar = (1, 1, 1); // 1:4: одна колонка, большие места выше на ряды
        const double big = 4.0 / 3;   // сцена 2560×1440: восемь колонок карточек обычного размера
        return new[]
        {
            new Aspect("16:9", 1920, 1080, "top", new[]
            {
                G("16:9", "2-3", 6, 2, "W W S S S", h),
                G("16:9", "3-2", 6, 2, "S S S W W", h),
                G("16:9", "3-3", 6, 2, "S S S S S S", h),
                G("16:9", "2-2", 6, 2, "W W W W", h),
                G("16:9", "1-3", 6, 2, "F S S S", h),
                G("16:9", "1-2", 6, 2, "F W W", h),
                G("16:9", "1-1", 6, 2, "F F", h),
                G("16:9", "big-2", 8, 2, "W W S S S S S", h, big),
                G("16:9", "big-1", 8, 2, "F S S S S S", h, big),
            }, "2-3", "1-3"),
            new Aspect("9:16", 1080, 1920, "two", new[]
            {
                G("9:16", "2-4", 2, 4, "W W S S S S", v),
                G("9:16", "1-6", 2, 4, "W S S S S S S", v),
                G("9:16", "8", 2, 4, "S S S S S S S S", v),
                G("9:16", "4", 2, 4, "W W W W", v),
                G("9:16", "f-4", 2, 4, "F2 S S S S", v),
                G("9:16", "f-2", 2, 4, "F2 W W", v),
            }, "2-4", "2-4"),
            new Aspect("4:1", 2450, 612, "top", new[]
            {
                G("4:1", "2-1", 8, 1, "W W S", h),
                G("4:1", "4", 8, 1, "S S S S", h),
                G("4:1", "f-1", 8, 1, "F S", h),
            }, "2-1", "f-1"),
            new Aspect("1:4", 612, 2450, "stack", new[]
            {
                G("1:4", "4", 1, 4, "S S S S", bar),
                G("1:4", "w-2", 1, 4, "W2 S S", bar),
                G("1:4", "2", 1, 4, "W2 W2", bar),
                G("1:4", "f-1", 1, 4, "F3 S", bar),
            }, "4", "w-2"),
        };
    }

    public static Aspect FindAspect(string id) => Aspects.FirstOrDefault(a => a.Id == id) ?? Aspects[0];

    /// <summary>The aspect from the settings, or for «auto» the one nearest to the panel's proportions.</summary>
    public static Aspect Resolve(string setting, double ratio)
    {
        if (setting != Auto && Aspects.Any(a => a.Id == setting)) return FindAspect(setting);
        double r = Math.Log(ratio > 0 ? ratio : 16.0 / 9);
        return Aspects.MinBy(a => Math.Abs(Math.Log(a.Ratio) - r))!;
    }

    public static string KindTitle(SlotKind kind) => T(kind switch { SlotKind.Full => "grid.full", SlotKind.Wide => "grid.wide", _ => "grid.small" });

    public static string PlaceTitle(int index) => T("place.n", index + 1);

    /// <summary>
    /// Every widget has a large and a small variant; the extra large one, a whole row as the
    /// game had, only the game, the player, Claude, the process top and the weather (the user's decisions).
    /// </summary>
    static readonly WidgetInfo[] OwnWidgets =
    {
        new("cpu", new[] { SlotKind.Wide, SlotKind.Small }, false),
        new("gpu", new[] { SlotKind.Wide, SlotKind.Small }, false),
        new("fps", new[] { SlotKind.Full, SlotKind.Wide, SlotKind.Small }, false),
        new("mem", new[] { SlotKind.Wide, SlotKind.Small }, false),
        new("disks", new[] { SlotKind.Wide, SlotKind.Small }, false),
        new("claude", new[] { SlotKind.Full, SlotKind.Wide, SlotKind.Small }, true),
        new("player", new[] { SlotKind.Full, SlotKind.Wide, SlotKind.Small }, true),
        new("net", new[] { SlotKind.Wide, SlotKind.Small }, true),
        new("procs", new[] { SlotKind.Full, SlotKind.Wide, SlotKind.Small }, true),
        new("weather", new[] { SlotKind.Full, SlotKind.Wide, SlotKind.Small }, true),
    };

    /// <summary>The program's widgets, then those of the running plugins.</summary>
    public static WidgetInfo[] Widgets { get; private set; } = OwnWidgets;

    /// <summary>
    /// A widget or grid of a plugin, by its id "plugin/name". Such ids stay in the settings while
    /// the plugin is off or missing, so switching it on again brings the layout back.
    /// </summary>
    public static bool OfPlugin(string id) => id.Contains('/');

    /// <summary>The name of a widget, also of one whose plugin is off.</summary>
    public static string WidgetTitle(string id) => Find(id)?.Title ?? T("widget.missing", id);

    /// <summary>The conditions of the running plugins.</summary>
    public static IReadOnlyList<ConditionInfo> Conditions { get; private set; } = [];

    /// <summary>Takes the widgets, grids and conditions of the running plugins in place of the previous ones.</summary>
    public static void SetPlugins(IEnumerable<WidgetInfo> widgets, IReadOnlyList<(string Id, PluginGrid Grid)> grids, IReadOnlyList<ConditionInfo> conditions)
    {
        Conditions = conditions;
        Widgets = OwnWidgets.Concat(widgets).ToArray();
        var aspects = OwnAspects.ToList();
        foreach (var group in grids.GroupBy(g => g.Grid.Aspect))
        {
            int at = aspects.FindIndex(a => a.Id == group.Key);
            var first = group.First().Grid;
            var scene = at >= 0 ? aspects[at]
                : new Aspect(group.Key, first.Width, first.Height, first.Header switch { HeaderStyle.TwoRows => "two", HeaderStyle.Column => "stack", _ => "top" }, [], "", "");
            // сцена другой величины при тех же пропорциях — масштаб, как у сеток большого экрана
            var added = group.Select(g => new PanelGrid(group.Key, g.Id, g.Grid.Columns, g.Grid.Rows,
                g.Grid.Places.Select(p => new Place(PluginHost.Kind(p.Size), p.Columns, p.Rows)).ToArray(), (double)g.Grid.Width / scene.Width) { PluginTitle = g.Grid.Title }).ToArray();
            if (at >= 0) aspects[at] = scene with { Grids = scene.Grids.Concat(added).ToArray() };
            else aspects.Add(scene with
            {
                Grids = added,
                MainGrid = added[0].Id,
                GameGrid = (added.FirstOrDefault(g => g.Places.Any(p => p.Kind == SlotKind.Full)) ?? added[0]).Id
            });
        }
        Aspects = aspects.ToArray();
    }

    /// <summary>
    /// Height of the header in the pixels of the scene, 0 without one. A header of several rows
    /// shrinks by what the settings take out of it; a single row keeps its height.
    /// </summary>
    public static int HeaderHeight(Config c, string header)
    {
        if (!c.HeaderDate && !c.HeaderWeather && !c.HeaderCharge && !c.HeaderClock) return 0;
        int Row(bool on, int height) => on ? height : 0;
        return header switch
        {
            "two" => 11 + Math.Max(Row(c.HeaderDate, 72) + Row(c.HeaderWeather, 100), Row(c.HeaderClock, 135) + Row(c.HeaderCharge, 84)),
            "stack" => 30 + Row(c.HeaderClock, 163) + Row(c.HeaderDate, 82) + Row(c.HeaderWeather, 110) + Row(c.HeaderCharge, 115),
            _ => 140
        };
    }

    /// <summary>Throws when a plugin's grid cannot be laid out: the message goes beside the plugin.</summary>
    public static void CheckGrid(PluginGrid g)
    {
        void Need(bool ok, string what) { if (!ok) throw new InvalidOperationException(T("plugins.error.grid", g.Id, what)); }
        Need(g.Aspect.Length is > 0 and <= 20 && !g.Aspect.Contains('|'), "Aspect");
        Need(g.Width is >= 300 and <= 8000 && g.Height is >= 300 and <= 8000, "Width, Height");
        Need(g.Columns is >= 1 and <= 24 && g.Rows is >= 1 and <= 24, "Columns, Rows");
        Need(g.Places.Count > 0 && g.Places.All(p => p.Columns >= 1 && p.Columns <= g.Columns && p.Rows >= 1 && p.Rows <= g.Rows), "Places");
        var grid = new PanelGrid(g.Aspect, g.Id, g.Columns, g.Rows, g.Places.Select(p => new Place(PluginHost.Kind(p.Size), p.Columns, p.Rows)).ToArray());
        Need(GridPreview.Cells(grid).All(c => c.Row + c.Rows <= g.Rows), "Places > Rows");
        // к сеткам программы подходит только сцена тех же пропорций: шапка и масштаб общие
        if (OwnAspects.FirstOrDefault(a => a.Id == g.Aspect) is { } own)
            Need(Math.Abs((double)g.Width / g.Height / own.Ratio - 1) < .02, "Width : Height ≠ " + g.Aspect);
    }

    public static WidgetInfo? Find(string id) => Widgets.FirstOrDefault(w => w.Id == id);

    public static bool Fits(string id, SlotKind kind) => Find(id) is { } w && w.Fits.Contains(kind);

    /// <summary>
    /// The size a trigger of the place is drawn at: the place itself, except the full-width
    /// one, where the trigger takes a small place the narrowed game frees; null where a place
    /// takes no triggers.
    /// </summary>
    public static SlotKind? TriggerKind(Place place) => place.Kind != SlotKind.Full ? place.Kind : place.Splits ? SlotKind.Small : null;

    // ---- выбор сетки и раскладка ----

    static string GridKey(Aspect a, string screen) => a.Id + "|" + screen;
    static string LayoutKey(Aspect a, string screen, PanelGrid g) => a.Id + "|" + screen + "|" + g.Id;

    public static PanelGrid GridFor(Config c, Aspect a, string screen) =>
        a.Grid(c.PanelGrids.TryGetValue(GridKey(a, screen), out var id) && a.Grids.Any(g => g.Id == id) ? id : Like(c, screen) == Game ? a.GameGrid : a.MainGrid);

    /// <summary>
    /// The widgets of a screen: the stored layout of its grid, or the default one. The default is
    /// a copy and is not stored: an entry made by reading would count as an unsaved change.
    /// </summary>
    public static List<SlotConfig> Slots(Config c, Aspect a, string screen)
    {
        var grid = GridFor(c, a, screen);
        return c.PanelLayouts.TryGetValue(LayoutKey(a, screen, grid), out var list) ? list : Default(grid, Like(c, screen), null);
    }

    /// <summary>Keeps a layout edited in the window; the list may be the default copy <see cref="Slots"/> gave.</summary>
    public static void Store(Config c, Aspect a, string screen, List<SlotConfig> slots) =>
        c.PanelLayouts[LayoutKey(a, screen, GridFor(c, a, screen))] = slots;

    /// <summary>
    /// Another grid for a screen. A grid used before gets its own layout back; a new one is
    /// filled from the widgets of the current grid in their order, so a switch keeps the user's
    /// choice as far as the new places allow.
    /// </summary>
    public static void ChooseGrid(Config c, Aspect a, string screen, string gridId)
    {
        var old = Slots(c, a, screen);
        var grid = a.Grid(gridId);
        c.PanelGrids[GridKey(a, screen)] = grid.Id;
        var key = LayoutKey(a, screen, grid);
        if (!c.PanelLayouts.ContainsKey(key)) c.PanelLayouts[key] = Default(grid, Like(c, screen), old);
    }

    static readonly string[] MainOrder = { "cpu", "gpu", "mem", "disks", "claude", "net", "player", "procs", "weather" };
    static readonly string[] GameOrder = { "fps", "cpu", "gpu", "mem", "disks", "net", "claude", "player", "procs", "weather" };

    /// <summary>
    /// Fills the places in order with the first widget that fits and is not on the screen yet:
    /// from <paramref name="from"/> first, then by the screen's order. Triggers go along with
    /// their main widget where they still fit; the player, if it is not on the screen, waits
    /// behind the disks on the main screen and behind memory on the game one, as before 0.14.
    /// </summary>
    static List<SlotConfig> Default(PanelGrid grid, string screen, List<SlotConfig>? from)
    {
        var order = (from?.Select(s => s.Main) ?? Enumerable.Empty<string>()).Concat(screen == Game ? GameOrder : MainOrder).Distinct().ToList();
        var used = new HashSet<string>();
        var slots = new List<SlotConfig>();
        foreach (var place in grid.Places)
        {
            string main = order.FirstOrDefault(id => !used.Contains(id) && Fits(id, place.Kind))
                          ?? Widgets.First(w => w.Fits.Contains(place.Kind)).Id;
            used.Add(main);
            var slot = new SlotConfig { Main = main };
            if (from?.FirstOrDefault(s => s.Main == main) is { } was && TriggerKind(place) is { } tk)
                slot.Triggers = was.Triggers.Where(t => Fits(t, tk)).ToList();
            slots.Add(slot);
        }

        bool placed(string id) => slots.Any(s => s.Main == id || s.Triggers.Contains(id));
        if (!placed("player"))
        {
            string host = screen == Game ? "mem" : "disks";
            int at = slots.FindIndex(s => s.Main == host);
            if (at < 0 || TriggerKind(grid.Places[at]) is not { } k || !Fits("player", k))
                at = Enumerable.Range(0, slots.Count).LastOrDefault(i => TriggerKind(grid.Places[i]) is { } kk && Fits("player", kk), -1);
            if (at >= 0) slots[at].Triggers.Insert(0, "player");
        }
        return Normalize(grid, slots);
    }

    /// <summary>
    /// Brings layouts read from disk to the current grids: places beyond the grid are dropped,
    /// missing ones get the default, unknown or misplaced widgets are replaced, so a hand-edited
    /// or older file never breaks the panel. The single layout of files before 0.14 becomes the
    /// layout of the 16:9 grids it was made for.
    /// </summary>
    public static void Normalize(Config c, Dictionary<string, List<SlotConfig>>? legacy)
    {
        c.PanelGrids ??= new();
        c.PanelLayouts ??= new();
        NormalizeVariants(c);
        var wide = FindAspect("16:9");
        if (legacy != null)
            foreach (var screen in new[] { Main, Game })
                if (legacy.TryGetValue(screen, out var list) && list != null)
                    c.PanelLayouts.TryAdd(LayoutKey(wide, screen, wide.Grid(screen == Game ? "1-3" : "2-3")), list);

        foreach (var key in c.PanelGrids.Keys.ToList())
        {
            var parts = key.Split('|');
            if (c.PanelGrids[key] is { } chosen && OfPlugin(chosen)) continue;
            if (parts.Length != 2 || Aspects.All(a => a.Id != parts[0]) || Variant(c, parts[1]) == null
                || FindAspect(parts[0]).Grids.All(g => g.Id != c.PanelGrids[key]))
                c.PanelGrids.Remove(key);
        }
        foreach (var key in c.PanelLayouts.Keys.ToList())
        {
            var parts = key.Split('|');
            var aspect = parts.Length == 3 ? Aspects.FirstOrDefault(a => a.Id == parts[0]) : null;
            var grid = aspect?.Grids.FirstOrDefault(g => g.Id == parts[2]);
            if (grid == null && parts.Length == 3 && OfPlugin(parts[2]) && c.PanelLayouts[key] != null) continue;
            if (grid == null || Variant(c, parts[1]) == null) { c.PanelLayouts.Remove(key); continue; }
            c.PanelLayouts[key] = Normalize(grid, c.PanelLayouts[key] ?? new());
        }
    }

    static List<SlotConfig> Normalize(PanelGrid grid, List<SlotConfig> have)
    {
        var slots = new List<SlotConfig>();
        for (int i = 0; i < grid.Places.Length; i++)
        {
            var place = grid.Places[i];
            var slot = i < have.Count && have[i] != null ? have[i] : new SlotConfig();
            static bool Away(string id) => OfPlugin(id) && Find(id) == null;
            string main = Fits(slot.Main, place.Kind) || Away(slot.Main) ? slot.Main : Widgets.First(w => w.Fits.Contains(place.Kind)).Id;
            var wanted = (slot.Triggers ?? new List<string>()).ToList();
            if (wanted.Count == 0 && !string.IsNullOrEmpty(slot.Trigger)) wanted.Add(slot.Trigger);
            var kind = TriggerKind(place);
            var triggers = kind is { } k
                ? wanted.Where(t => (Away(t) || Fits(t, k) && Find(t)?.HasCondition == true) && t != main).Distinct().Take(SlotConfig.MaxTriggers).ToList()
                : new List<string>();
            slots.Add(new SlotConfig { Main = main, Triggers = triggers });
        }
        return slots;
    }

    /// <summary>
    /// What the page needs to draw a screen: the reference scene, the grid and its places. The
    /// page has no grids of its own, only this.
    /// </summary>
    public static object PageGrid(Aspect a, PanelGrid g) => new
    {
        w = Math.Round(a.Width * g.Scale),
        h = Math.Round(a.Height * g.Scale),
        cols = g.Columns,
        rows = g.RowCount,
        places = g.Places.Select(p => new { k = p.Kind switch { SlotKind.Full => "F", SlotKind.Wide => "W", _ => "S" }, c = p.Cols, r = p.Rows, split = p.Splits }).ToArray(),
    };
}

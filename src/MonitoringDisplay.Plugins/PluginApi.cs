using System;
using System.Collections.Generic;

namespace MonitoringDisplay.Plugins;

/// <summary>Version of this contract. A plugin built against another one is not started.</summary>
public static class PluginApi
{
    /// <summary>Raised on any change a plugin built earlier would break on.</summary>
    public const int Version = 1;
}

/// <summary>
/// A plugin: widgets, devices whose charge the header shows, grids and conditions that switch
/// layouts, in any combination.
///
/// The program finds every public non-abstract class implementing this in a DLL of the plugins
/// folder, creates it with a parameterless constructor and calls <see cref="Start"/>. Nothing of
/// a DLL runs until the user switches the plugin on.
///
/// The program reads all properties on its UI thread, the values and the charge once a second:
/// they return what the plugin already has, and what takes time is done on the plugin's own thread.
/// </summary>
public interface IPanelPlugin : IDisposable
{
    /// <summary>Return <see cref="PluginApi.Version"/>: the number is compiled into the plugin.</summary>
    int ApiVersion { get; }

    /// <summary>
    /// Latin letters, digits and dashes, e.g. "air-quality". Layouts and colours are stored
    /// under it, so it stays the same between versions.
    /// </summary>
    string Id { get; }

    /// <summary>Shown in the list of plugins.</summary>
    string Name { get; }

    /// <summary>One line on what the plugin adds, for the same list.</summary>
    string Description { get; }

    /// <summary>Widgets the plugin adds. The list is read when the plugin starts and when the language changes.</summary>
    IReadOnlyList<IPanelWidget> Widgets => [];

    /// <summary>Devices whose charge the header shows. Read every second, so a device may come and go.</summary>
    IReadOnlyList<IChargeDevice> Devices => [];

    /// <summary>Grids the plugin adds. Read when the plugin starts and when the language changes.</summary>
    IReadOnlyList<PluginGrid> Grids => [];

    /// <summary>
    /// Conditions the user can give a layout, beside the program's own. Read when the plugin
    /// starts and when the language changes. The program has them since 0.17.
    /// </summary>
    IReadOnlyList<IPanelCondition> Conditions => [];

    /// <summary>Checkboxes the settings window shows in the section of the plugin, under Widgets. Their state is <see cref="IPluginContext.Option"/>.</summary>
    IReadOnlyList<PluginOption> Options => [];

    /// <summary>Begins the work. Returns at once; an exception is caught and shown beside the plugin.</summary>
    void Start(IPluginContext context);
}

/// <summary>What the program gives a plugin.</summary>
public interface IPluginContext
{
    /// <summary>A folder of the plugin's own for its settings and cache. Exists by the time of <see cref="IPanelPlugin.Start"/>.</summary>
    string DataFolder { get; }

    /// <summary>
    /// Language of the program, "ru", "en" or a code added as a file. Changes while the plugin
    /// runs: read it whenever a text is composed, and fall back to English for an unknown code.
    /// </summary>
    string Language { get; }

    /// <summary>
    /// The city of the weather settings; null while none is set or its coordinates are not found
    /// yet. Changes while the plugin runs. May be read from any thread.
    /// </summary>
    PluginPlace? Place { get; }

    /// <summary>
    /// Whether an option of <see cref="IPanelPlugin.Options"/> is on. Follows the checkbox at
    /// once, before Apply. May be read from any thread. Since program version 0.17.0.
    /// </summary>
    bool Option(string id);

    /// <summary>Writes a line to the program's journal. May be called from any thread.</summary>
    void Log(string text);
}

/// <summary>A setting of a plugin, a checkbox.</summary>
/// <param name="Id">Latin letters, digits and dashes; unique within the plugin. The state is stored under it.</param>
/// <param name="Title">Caption of the checkbox, in the program's language.</param>
/// <param name="Default">The state until the user changes it.</param>
/// <param name="Help">What it does, for the tooltip; null for no tooltip.</param>
/// <param name="Needs">Id of the option without which this one does nothing: its checkbox is greyed out then.</param>
public sealed record PluginOption(string Id, string Title, bool Default, string? Help = null, string? Needs = null);

/// <summary>A place on the map.</summary>
/// <param name="Name">Name of the city as the settings show it.</param>
/// <param name="Latitude">Degrees, north is positive.</param>
/// <param name="Longitude">Degrees, east is positive.</param>
public sealed record PluginPlace(string Name, double Latitude, double Longitude);

/// <summary>The three standard sizes of a place on the panel.</summary>
public enum PlaceSize
{
    /// <summary>About 615×435 in the pixels of the 16:9 scene.</summary>
    Small,

    /// <summary>About 930×435.</summary>
    Large,

    /// <summary>The full width of the panel, about 1880×435.</summary>
    ExtraLarge
}

/// <summary>
/// A widget. Its card is HTML the plugin gives for every size it supports; the program fills
/// the card with <see cref="Values"/> every second.
///
/// Attributes the page fills in, where a key is one of <see cref="Values"/> or, with a dot, a
/// value of the program itself such as "cpu.temp":
/// <c>data-v="key"</c> a number, with <c>data-d</c> decimals; <c>data-t="key"</c> a text;
/// <c>data-bar="key"</c> width of the element from <c>data-min</c> to <c>data-max</c>;
/// <c>data-gauge="key"</c> a ring with <c>data-min</c>, <c>data-max</c>, <c>data-warn</c>;
/// <c>data-chart="key"</c> ten minutes of a value listed in <see cref="History"/>, with
/// <c>data-min</c>, <c>data-max</c>, <c>data-grid</c>, <c>data-unit</c>.
/// </summary>
public interface IPanelWidget
{
    /// <summary>Latin letters, digits and dashes; unique within the plugin and the same between versions.</summary>
    string Id { get; }

    /// <summary>Shown in the settings window, in the program's language.</summary>
    string Title { get; }

    /// <summary>The sizes the widget can be placed in: one, two or all three.</summary>
    IReadOnlyList<PlaceSize> Sizes { get; }

    /// <summary>Accent colour until the user picks another, as #rrggbb. The card gets the chosen one as the CSS variable <c>--c</c>.</summary>
    string Color => "#c3c2b7";

    /// <summary>
    /// What brings the widget forward over another one in its place, in words, e.g. "the air is
    /// bad". Null for a widget that only stands in a place of its own.
    /// </summary>
    string? Condition => null;

    /// <summary>Whether <see cref="Condition"/> holds now.</summary>
    bool Active => false;

    /// <summary>
    /// Contents of the card for a size. The card is a size container, so <c>@container</c>
    /// rules of <see cref="Css"/> adapt it to a place of other proportions.
    /// </summary>
    string Html(PlaceSize size);

    /// <summary>Styles of the card. They apply only inside it.</summary>
    string Css => "";

    /// <summary>
    /// Body of a JavaScript function <c>(card, values, size)</c> called after every update, for
    /// what the attributes cannot do: lists, icons, drawings. Size is "S", "W" or "F". Empty if
    /// not needed.
    /// </summary>
    string Script => "";

    /// <summary>
    /// The values now, by key; keys have no dots. Null shows as a dash. A dictionary filled on
    /// another thread is replaced by a new one, not changed in place.
    /// </summary>
    IReadOnlyDictionary<string, object?> Values { get; }

    /// <summary>Keys of numeric values the program records every second for charts.</summary>
    IReadOnlyList<string> History => [];
}

/// <summary>
/// A condition that brings up a layout of the panel. The user adds it to a layout in the Layouts
/// section.
/// </summary>
public interface IPanelCondition
{
    /// <summary>Latin letters, digits and dashes; unique within the plugin and the same between versions: layouts are stored with it.</summary>
    string Id { get; }

    /// <summary>The condition in words in the program's language, in lower case: "a gamepad is connected". It is joined with others by «or» and «and».</summary>
    string Title { get; }

    /// <summary>What exactly is checked, for the tooltip; null for none.</summary>
    string? Note => null;

    /// <summary>
    /// Whether the condition holds now; read once a second. The panel switches at once, so a
    /// value that wavers around a threshold needs a margin or a delay in the plugin.
    /// </summary>
    bool Holds { get; }
}

/// <summary>What a device is, for its icon in the header.</summary>
public enum ChargeKind { Headset, Mouse, Keyboard, Gamepad, Laptop, Other }

/// <summary>Charge of a device.</summary>
/// <param name="Percent">0 to 100.</param>
/// <param name="Charging">Whether it is on the cable or a dock.</param>
public readonly record struct Charge(int Percent, bool Charging);

/// <summary>A device whose charge the header shows.</summary>
public interface IChargeDevice
{
    /// <summary>Latin letters, digits and dashes; unique within the plugin. The user's choice to hide the device is stored under it.</summary>
    string Id { get; }

    /// <summary>Shown in the settings window.</summary>
    string Name { get; }

    /// <summary>The icon in the header.</summary>
    ChargeKind Kind { get; }

    /// <summary>The charge now; null while it is not known or the device is away.</summary>
    Charge? Charge { get; }
}

/// <summary>The header above the widgets.</summary>
public enum HeaderStyle
{
    /// <summary>One row, 140 px high, for a wide scene.</summary>
    Row,

    /// <summary>Two rows, 230 px, for a scene about 1080 px wide.</summary>
    TwoRows,

    /// <summary>A column, 500 px, for a scene about 612 px wide.</summary>
    Column
}

/// <summary>One place of a grid.</summary>
/// <param name="Size">Which view a widget takes here.</param>
/// <param name="Columns">How many columns of the grid the place covers.</param>
/// <param name="Rows">How many rows it covers.</param>
public sealed record GridPlace(PlaceSize Size, int Columns, int Rows = 1);

/// <summary>
/// A grid of places for a panel of any proportions.
///
/// <see cref="Aspect"/> is the name the user picks the proportions by, e.g. "21:9". Grids of one
/// name are offered together, also next to the program's own ones (16:9, 9:16, 4:1, 1:4) if the
/// proportions match. With «auto» the panel takes the proportions nearest to its screen.
///
/// Places are laid out in order, row by row. The scene is the size in pixels the cards are drawn
/// in before the whole panel is scaled to the screen: a small place is meant to be about 600 px
/// wide and 400 px high.
/// </summary>
/// <param name="Id">Latin letters, digits and dashes; unique within the plugin.</param>
/// <param name="Title">What the grid looks like, e.g. "2 large, 4 small".</param>
/// <param name="Aspect">Name of the proportions.</param>
/// <param name="Width">Width of the scene, px.</param>
/// <param name="Height">Height of the scene, px.</param>
/// <param name="Columns">Columns of the grid.</param>
/// <param name="Rows">Rows of the grid.</param>
/// <param name="Places">The places in order.</param>
/// <param name="Header">The header above the grid.</param>
public sealed record PluginGrid(string Id, string Title, string Aspect, int Width, int Height, int Columns, int Rows,
                                IReadOnlyList<GridPlace> Places, HeaderStyle Header = HeaderStyle.Row);

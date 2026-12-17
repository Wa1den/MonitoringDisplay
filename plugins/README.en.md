# MonitoringDisplay plugins

*[Русский](README.md)*

A plugin is a DLL that adds widgets, devices with a charge, grids and conditions for
switching layouts to the panel.

## Installing

1. Put the DLL into `%AppData%\MonitoringDisplay\plugins`. A plugin of several files goes there
   as a folder. The path opens from the Plugins section of the settings.
2. Switch the plugin on in the same section.

Close the program before replacing a DLL with a newer version: a loaded file is locked.

A `plugins` folder next to the program is read too. A plugin runs with the program's rights, so
switch on only those you trust.

## Plugins in this folder

| Plugin | Adds |
| --- | --- |
| [MonitoringDisplay.AirQuality.dll](https://github.com/Wa1den/MonitoringDisplay/raw/master/plugins/MonitoringDisplay.AirQuality.dll) | an air quality widget of three sizes with Open-Meteo data, the city comes from the weather settings. Also the example for authors, [source](AirQuality) |
| [MonitoringDisplay.SharedCharge.dll](https://github.com/Wa1den/MonitoringDisplay/raw/master/plugins/MonitoringDisplay.SharedCharge.dll) | charge of the headset and the mouse from HeadsetSwitch 1.2.0+ and MouseKeep, [source](SharedCharge) |
| [MonitoringDisplay.Ultimate2C.dll](https://github.com/Wa1den/MonitoringDisplay/raw/master/plugins/MonitoringDisplay.Ultimate2C.dll) | charge of the 8BitDo Ultimate 2C Wireless gamepad through its 2.4 GHz dongle, [source](Ultimate2C). Requires patched firmware in the [dongle](https://github.com/GalaxyXYZ888/8bitdo-ultimate-2c-battery) and the [gamepad](https://github.com/jgus-org/8bitdo-2c-re-flake/pull/12), the stock one does not report the charge |

## Writing your own

Requires the .NET 9 SDK. Clone the repository, copy the `AirQuality` folder and rename the
project, the assembly and the `Id`. To build:

```
dotnet build plugins/AirQuality -c Release
```

A plugin is a public class implementing `IPanelPlugin` with a parameterless constructor. All
members are described in [PluginApi.cs](../src/MonitoringDisplay.Plugins/PluginApi.cs).

`Start` receives an `IPluginContext`: the plugin's folder for settings and cache (`DataFolder`),
the program's language (`Language`), the city of the weather settings with its coordinates
(`Place`) and the journal (`Log`). The language and the city change on the go, so read them anew
each time.

### Widget

`IPanelWidget` gives the markup of the card for each size in `Sizes` (`Small`, `Large`,
`ExtraLarge`) and a `Values` dictionary. The program reads the dictionary once a second and fills
the card by attributes:

| Attribute | Does |
| --- | --- |
| `data-v="key"` | a number, `data-d` sets the decimals |
| `data-t="key"` | a text |
| `data-bar="key"` | width of the element from `data-min` to `data-max` |
| `data-gauge="key"` | a ring with `data-min`, `data-max` and the `data-warn` threshold |
| `data-chart="key"` | a ten-minute chart with `data-min`, `data-max`, `data-grid`, `data-unit`; `data-axis` turns the scale labels on |

A key without a dot comes from `Values`, one with a dot from the program's own values, such as
`cpu.temp`. The key of a chart is also listed in `History`.

The card uses the page's classes: `hd` is the heading row, `lbl` the title, `r` the note on the
right, `gauge`, `gv` and `n` a ring and the number in it, `bar` a bar. The widget's colour is in
the `--c` variable. Styles from `Css` apply only inside the card, and `@container` rules adapt it
to a place of another shape. Lists and drawings are done by `Script`, in JavaScript.

Do network requests and other long work on your own thread, like `LoopAsync` in the example:
the plugin's properties are read on the window's thread.

With `Condition` and `Active` set, the widget can be assigned as a conditional one.

### Device with a charge

`IChargeDevice` gives the name, the kind for the icon and the charge; `Charge` is `null` while
there is no data. The device appears in the Batteries section, where it can be hidden.

### Layout condition

`IPanelCondition` gives a title in lower case and `Holds`: whether the condition holds now. The
program reads it once a second, and it appears in the «Add a condition» menu of the Layouts
section. The panel switches at once, so a value that wavers around a threshold needs a margin or
a delay in the plugin itself. Conditions work in the program since version 0.17.

```csharp
sealed class Connected(Pad pad) : IPanelCondition
{
    public string Id => "connected";
    public string Title => "a gamepad is connected";
    public bool Holds => pad.Connected;
}

public IReadOnlyList<IPanelCondition> Conditions => [new Connected(_pad)];
```

### Settings

A plugin with widgets or settings has a section of its own in the menu, under Widgets. It holds
the colours of the widgets and the checkboxes from `Options`, which the program stores with its
own settings. `IPluginContext.Option("id")` returns the state. It changes right after the click,
so read it anew each time. Requires program version 0.17.0 or later.

```csharp
public IReadOnlyList<PluginOption> Options => [new("ping", "Show the ping", true)];
```

### Grid

`PluginGrid` describes the scene in pixels, the number of columns and rows, and the places in
order. The proportions can be any. If the program already has them (16:9, 9:16, 4:1, 1:4), the
grid joins its own ones.

```csharp
// a 2520×1080 scene, eight columns, two rows: two large places and a small one, four small below
static readonly GridPlace Small = new(PlaceSize.Small, 2), Large = new(PlaceSize.Large, 3);

public IReadOnlyList<PluginGrid> Grids =>
    [new("wide", "2 large, 5 small", "21:9", 2520, 1080, 8, 2, [Large, Large, Small, Small, Small, Small, Small])];
```

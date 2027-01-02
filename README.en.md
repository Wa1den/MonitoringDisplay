# MonitoringDisplay

*[Русский](README.md)*

[![Web demo](https://img.shields.io/badge/Web_demo-open-3987e5?style=for-the-badge)](https://wa1den.github.io/MonitoringDisplay/?lang=en)
[![Donate](https://img.shields.io/badge/Donate-Tribute-26A5E4?style=for-the-badge&logo=telegram&logoColor=white)](https://web.tribute.tg/d/WaG)

A monitoring panel for a secondary monitor, full screen or in a window: hardware, game, music,
network, processes, Claude Code limits, weather and device charge.

**[Open the web demo](https://wa1den.github.io/MonitoringDisplay/?lang=en)**: a live panel in the browser, seventeen example layouts.
A ready build is on the [releases](https://github.com/Wa1den/MonitoringDisplay/releases) page.

[![Main screen](docs/panel-en.png)](https://wa1den.github.io/MonitoringDisplay/?lang=en)

## Widgets

Ten widgets, each with a large and a small view; five also have an extra large one across the
full width of the panel.

| Widget | Shows | Extra large | Conditional |
| --- | --- | :---: | --- |
| **CPU** | temperature in a ring, load, clock, power, fan, second temperature (CCD), load or temperature chart | | |
| **GPU** | the same for the graphics card, the second temperature is the hotspot | | |
| **Memory** | RAM and video memory in use, module temperature, a chart of choice | | |
| **Storage** | free space, fill, temperature, reads and writes of every drive | | drive load above a threshold |
| **Network** | download and upload with a chart, ping to a set address | | traffic above a threshold |
| **Processes** | the programs that load the processor or hold memory the most; the processes of one program are summed | yes | processor load above a threshold |
| **Game** | FPS, 1 % low, frame time, GPU load, frame time or FPS chart | yes | |
| **Player** | the track from system media sessions: cover, artist, position, equaliser in the colour of the cover | yes | music is playing |
| **Claude** | Claude Code limits for 5 hours and the week, sessions and their status | yes | a task is running, or a finished one has not been viewed |
| **Weather** | now, by the hour with the chance of rain, the week, wind, humidity, sunrise and sunset | yes | rain or snow is coming soon |

A conditional widget takes the place of the main one for a while, the other cards stay where
they are. One place can have up to three of them.

The header above the widgets holds the date, time, weather and the charge of headphones, mouse,
gamepad and other devices. The weather leaves the header while its widget is on the screen.
Each part of the header can be turned off; with no header, the widgets take its place.

Each widget has its own settings section: colour, chart, scale, thresholds, value sources.

## Layout

There can be any number of layouts, and they switch by conditions:

* a game is running;
* days of the week and time, such as weekdays from 9 to 18;
* a program is running, or its window is active;
* a condition from a plugin.

A layout can have several conditions, with any one of them enough or all of them needed. When
several layouts fit, the topmost in the list is shown; drag them to change the order. When none
fits, the panel shows the main one. The list starts with two layouts, game and main.

Each layout gets its own grid of extra large, large and small places.

![Panel during a game](docs/panel-game-en.png)

There are grids for screens of five shapes; "auto" takes the one closest to the screen:

| Shape | Reference scene | Example screen |
| --- | --- | --- |
| 16:9 | 1920×1080 | 7–8″ 1920×1080 |
| 16:9, large screen | 2560×1440 | 24–27″ monitor, more places in the grid |
| 9:16 | 1080×1920 | the same screen turned vertical |
| 4:1 | 2450×612 | 9″ 1920×480 bar |
| 1:4 | 612×2450 | the same bar vertical |

The panel is drawn on the reference scene and scaled to fill the screen. The font size on top
of that is adjustable from 50 to 120 %.

## Plugins

A plugin is a DLL that extends the panel. One plugin can add several things at once:

* widgets in any of the three sizes, with data from the internet, another program or the panel
  itself. They are placed in the layout like the built-in ones, conditional places included, and
  have a colour of choice;
* devices whose charge the header shows;
* grids, also for proportions the program does not have, such as 21:9;
* conditions that switch the layouts.

To install a plugin, download the DLL, put it into `%AppData%\MonitoringDisplay\plugins` and
switch it on in the Plugins section. The program does not need a restart. The code of a plugin
runs only after it is switched on and has the program's rights, so switch on those you trust.

An error in a plugin is shown beside it in the settings, and the panel goes on working. A layout
with the widgets of a plugin that is off is kept.

The colours of the widgets and the settings of a plugin are in its section, under Widgets.

### Available plugins

| Plugin | Adds | Download |
| --- | --- | --- |
| [Air quality](plugins/AirQuality) | a widget of three sizes: the European index, PM2.5, PM10, NO₂ and O₃ from Open-Meteo. The city comes from the weather settings. As a conditional widget it appears when the air is bad | [DLL](https://github.com/Wa1den/MonitoringDisplay/raw/master/plugins/MonitoringDisplay.AirQuality.dll) |
| [HeadsetSwitch and MouseKeep](plugins/SharedCharge) | charge of the headset and the mouse from these programs in the header. Requires HeadsetSwitch 1.2.0 or newer | [DLL](https://github.com/Wa1den/MonitoringDisplay/raw/master/plugins/MonitoringDisplay.SharedCharge.dll) |
| [8BitDo Ultimate 2C](plugins/Ultimate2C) | charge of the Ultimate 2C Wireless gamepad in the header when it is connected through the 2.4 GHz dongle. Requires patched firmware in the [dongle](https://github.com/GalaxyXYZ888/8bitdo-ultimate-2c-battery) and the [gamepad](https://github.com/jgus-org/8bitdo-2c-re-flake/pull/12), the stock one does not report the charge | [DLL](https://github.com/Wa1den/MonitoringDisplay/raw/master/plugins/MonitoringDisplay.Ultimate2C.dll) |

[plugins/README.en.md](plugins/README.en.md) describes how to write your own.

## Settings

![Settings window](docs/settings-en.png)

The right side of the settings window holds a live copy of the panel: click a card and choose
what goes in it. The numbers on the cards match the place numbers in the Widgets section. The
panel takes the whole selected screen or sits in a window on top of other windows.

## Data sources

* AIDA64: temperatures, load, clocks, power, fans, memory. AIDA64 needs shared memory enabled:
  Preferences → Hardware Monitoring → External Applications. Without AIDA64, CPU load and
  memory come from Windows, and the settings sections list the missing values at the top;
* RivaTuner Statistics Server: FPS and the time of every frame. A full-screen game is detected
  automatically, windowed games are added to a list in the settings;
* Windows: network, disks, the track from system media sessions with its cover, audio for the
  player's equaliser;
* Claude Code: sessions and their status, limits come from an add-on described
  [below](#claude-limits);
* charge: Bluetooth devices and gamepads come from Windows. Headphones and mouse from
  my own programs HeadsetSwitch and MouseKeep are added by a [plugin](plugins/SharedCharge), the
  8BitDo Ultimate 2C gamepad on its dongle by [another](plugins/Ultimate2C);
* Open-Meteo: weather.

## Claude limits

Claude Code limits for 5 hours and the week are written to a file by a small add-on,
[usage-share](claude/usage-share); without it the Claude card shows "no limits". To install,
in a Claude Code terminal:

```
/plugin install usage-share --marketplace Wa1den/MonitoringDisplay
```

In the Claude app: "+" next to the prompt box → Plugins → Add marketplace
`Wa1den/MonitoringDisplay` → Add plugin.

## Build

Requires Windows 11, .NET 9 Desktop Runtime and WebView2 Runtime (included in Windows 11).

```
dotnet publish src/MonitoringDisplay -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

Settings are stored in `%AppData%\MonitoringDisplay\config.json`.

Since 0.15.0 the program can check for updates itself: the "Check for updates at startup" box in General. A new version is installed from the window by a button, the file is checked against the release checksum, and if the new copy does not start, the previous one comes back.

---

Design inspired by [PhoneBox](https://github.com/ersinkoc/phonebox).

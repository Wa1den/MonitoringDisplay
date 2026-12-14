# MonitoringDisplay

*[Русский](README.md)*

[![Donate](https://img.shields.io/badge/Donate-Tribute-26A5E4?style=for-the-badge&logo=telegram&logoColor=white)](https://web.tribute.tg/d/WaG)

A monitoring panel for a secondary monitor, full screen or in a window. A ready build is on the
[releases](https://github.com/Wa1den/MonitoringDisplay/releases) page.

On one screen: CPU and GPU temperatures and load with charts, memory, disks, network, the
programs that load the processor the most, the current track, Claude Code limits, weather and
the charge of headphones, mouse and gamepad.
Start a game and the panel switches to the game screen: FPS, frame time chart, 1 % low.

![Main screen](docs/panel-en.png)

![Panel during a game](docs/panel-game-en.png)

## Screen shapes

The panel is laid out for screens of five shapes. The aspect ratio is chosen in the Panel
section; "auto" takes the one closest to the screen:

| Shape | Reference scene | Example screen |
| --- | --- | --- |
| 16:9 | 1920×1080 | 7–8″ 1920×1080 |
| 16:9, large screen | 2560×1440 | 24–27″ monitor, more places in the grid |
| 9:16 | 1080×1920 | the same screen turned vertical |
| 4:1 | 2450×612 | 9″ 1920×480 bar |
| 1:4 | 612×2450 | the same bar vertical |

The panel is drawn on the reference scene and scaled to fill the screen. The font size on top
of that is adjustable from 50 to 120 %.

![Large screen 2560×1440](docs/format-big-en.png)

![4:1 bar](docs/format-4x1-en.png)

<p>
  <img src="docs/format-9x16-en.png" width="360" alt="9:16 screen">
  <img src="docs/format-1x4-en.png" width="160" alt="1:4 bar">
</p>

## Layout

Two screens, main and game, each with its own grid from the list for the chosen shape. Places
in a grid come in three sizes: extra large across the full width, large and small. Each place
holds a widget. Up to three conditional widgets can be added to it: the player while music is
playing, Claude while a task is running, the network while traffic is above a threshold, the
process top while processor load is above a threshold. Such a widget takes the place of the
main one, the other cards stay where they are.

A 16:9 grid with an extra large place and three small ones, the process top in the extra large
place:

![Grid "1-3"](docs/layout-1-3-en.png)

Six small places:

![Grid "3-3"](docs/layout-3-3-en.png)

![Panel with the player](docs/panel-player-en.png)

![Settings window](docs/settings-en.png)

The right side of the settings window holds a live copy of the panel: click a card and choose
what goes in it. The numbers on the cards match the place numbers in the Layout section. Each
widget has its own section: colour, chart, scale, value sources. The panel takes the whole
selected screen or sits in a window on top of other windows.

## Widgets

Every widget has a large and a small view; the game, the player, Claude and the process top also
have an extra large one.

| Widget | Shows |
| --- | --- |
| CPU | temperature in a ring, load, clock, power, fan, second temperature (CCD), load or temperature chart |
| GPU | the same for the graphics card, the second temperature is the hotspot |
| Memory | RAM and video memory in use, module temperature, a chart of choice |
| Storage | free space, fill and temperature of every drive |
| Network | download and upload with a chart, ping to a set address |
| Processes | the programs that load the processor or hold memory the most; the processes of one program are summed |
| Game | FPS, 1 % low, frame time, GPU load, frame time or FPS chart |
| Player | the track from system media sessions: cover, artist, position, equaliser |
| Claude | Claude Code limits for 5 hours and the week, sessions and their status |

The header above the widgets holds the date, time, weather and device charge.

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
* charge: headphones and mouse come from my own programs HeadsetSwitch and MouseKeep. Without
  them the header shows the charge of Bluetooth devices and gamepads reported by Windows;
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

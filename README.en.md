# MonitoringDisplay

*[Русский](README.md)*

[![Donate](https://img.shields.io/badge/Donate-Tribute-26A5E4?style=for-the-badge&logo=telegram&logoColor=white)](https://web.tribute.tg/d/WaG)

A monitoring panel for a secondary monitor, full screen or in a window. A ready build is on the
[releases](https://github.com/Wa1den/MonitoringDisplay/releases) page.

On one screen: CPU and GPU temperatures and load with charts, memory, disks, network, the
current track, Claude Code limits, weather and the charge of headphones, mouse and gamepad.
Start a game and the panel switches to the game screen: FPS, frame time chart, 1 % low.

![Main screen](docs/panel-en.png)

![Panel during a game](docs/panel-game-en.png)

## Layout

Two screens, main and game, with a widget in each place. Up to three conditional widgets can be
added to it: the player while music is playing, Claude while a task is running, the network
while traffic is above a threshold. Such a widget takes the place of the main one, the other
cards stay where they are.

![Panel with the player](docs/panel-player-en.png)

![Settings window](docs/settings-en.png)

The right side of the settings window holds a live copy of the panel: click a card and choose
what goes in it. Each widget has its own section: colour, chart, scale, value sources. The
panel takes the whole selected screen or sits in a 16:9 window on top of other windows.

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

---

Design inspired by [PhoneBox](https://github.com/ersinkoc/phonebox).

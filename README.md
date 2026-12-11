# MonitoringDisplay

*[English](README.en.md)*

[![Поддержать](https://img.shields.io/badge/%D0%9F%D0%BE%D0%B4%D0%B4%D0%B5%D1%80%D0%B6%D0%B0%D1%82%D1%8C-Tribute-26A5E4?style=for-the-badge&logo=telegram&logoColor=white)](https://web.tribute.tg/d/WaG)

Панель мониторинга для вывода на дополнительном мониторе во весь экран или в области. Готовая
сборка — в [релизах](https://github.com/Wa1den/MonitoringDisplay/releases).

На одном экране: температуры и загрузка CPU и GPU с графиками, память, диски, сеть, текущий
трек, лимиты Claude Code, погода и заряд наушников, мыши и геймпада. Запускаете игру, и панель
сама переходит на игровой экран: FPS, график времени кадра, 1 % low.

![Панель основного экрана](docs/panel.png)

![Панель во время игры](docs/panel-game.png)

## Раскладка

Два экрана, основной и игровой, в каждом месте свой виджет. К нему можно добавить до трёх
виджетов по условию: плеер, пока играет музыка, Claude, пока идёт задача, сеть, пока трафик
выше порога. Такой виджет встаёт на место основного, остальные карточки не сдвигаются.

![Панель с плеером](docs/panel-player.png)

![Окно настроек](docs/settings.png)

Справа в окне настроек живая копия панели: щёлкните карточку и выберите, что в ней будет. У
каждого виджета свой раздел: цвет, график, шкала, источник значений. Панель занимает весь
выбранный экран или висит окном 16:9 поверх остальных.

## Откуда данные

* AIDA64: температуры, загрузка, частоты, мощность, вентиляторы, память. В AIDA64 нужна общая
  память: Preferences → Hardware Monitoring → External Applications. Без AIDA64 загрузку CPU и
  память даёт Windows, а в разделах настроек сверху написано, каких значений не хватает;
* RivaTuner Statistics Server: FPS и время каждого кадра. Игра на весь экран определяется сама,
  игры в окне добавляются в список в настройках;
* Windows: сеть, диски, трек из системных медиасессий с обложкой, звук для эквалайзера плеера;
* Claude Code: сессии и их статус, лимиты передаёт аддон, о нём [ниже](#лимиты-claude);
* заряд: наушники и мышь — из моих программ HeadsetSwitch и MouseKeep. Без них в шапке заряд
  Bluetooth-устройств и геймпадов, который отдаёт Windows;
* Open-Meteo: погода.

## Лимиты Claude

Лимиты Claude Code на 5 часов и неделю записывает в файл небольшой аддон
[usage-share](claude/usage-share), без него карточка Claude показывает «no limits». Установка в
терминале Claude Code:

```
/plugin install usage-share --marketplace Wa1den/MonitoringDisplay
```

В приложении Claude: «+» рядом с полем ввода → Plugins → Add marketplace
`Wa1den/MonitoringDisplay` → Add plugin.

## Сборка

Нужны Windows 11, .NET 9 Desktop Runtime и WebView2 Runtime (в Windows 11 есть).

```
dotnet publish src/MonitoringDisplay -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

Настройки лежат в `%AppData%\MonitoringDisplay\config.json`.

---

Оформление вдохновлено [PhoneBox](https://github.com/ersinkoc/phonebox).

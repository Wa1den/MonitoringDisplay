# Плагины MonitoringDisplay

*[English](README.en.md)*

Плагин — DLL, которая добавляет на панель виджеты, устройства для показа заряда,
сетки и условия переключения раскладок.

## Установка

1. Положите DLL в `%AppData%\MonitoringDisplay\plugins`. Плагин из нескольких файлов кладётся
   туда папкой. Путь открывается из раздела «Плагины» в настройках.
2. Включите плагин в том же разделе.

Перед заменой DLL на новую версию закройте программу: загруженный файл занят.

Папка `plugins` рядом с программой тоже читается. Плагин работает с правами программы, поэтому
включайте только те, которым доверяете.

## Плагины в этой папке

| Плагин | Что добавляет |
| --- | --- |
| [MonitoringDisplay.AirQuality.dll](https://github.com/Wa1den/MonitoringDisplay/raw/master/plugins/MonitoringDisplay.AirQuality.dll) | виджет качества воздуха трёх размеров с данными Open-Meteo, город берётся из настроек погоды. Он же пример для авторов, [исходники](AirQuality) |
| [MonitoringDisplay.SharedCharge.dll](https://github.com/Wa1den/MonitoringDisplay/raw/master/plugins/MonitoringDisplay.SharedCharge.dll) | заряд наушников и мыши из HeadsetSwitch 1.2.0+ и MouseKeep, [исходники](SharedCharge) |
| [MonitoringDisplay.Ultimate2C.dll](https://github.com/Wa1den/MonitoringDisplay/raw/master/plugins/MonitoringDisplay.Ultimate2C.dll) | заряд геймпада 8BitDo Ultimate 2C Wireless через донгл 2.4 ГГц, [исходники](Ultimate2C). Нужны изменённые прошивки [донгла](https://github.com/GalaxyXYZ888/8bitdo-ultimate-2c-battery) и [геймпада](https://github.com/jgus-org/8bitdo-2c-re-flake/pull/12), с заводскими заряд не читается |

## Как написать свой

Нужен .NET 9 SDK. Склонируйте репозиторий, скопируйте папку `AirQuality` и переименуйте проект,
сборку и `Id`. Сборка:

```
dotnet build plugins/AirQuality -c Release
```

Плагин — открытый класс с `IPanelPlugin` и конструктором без параметров. Все члены описаны в
[PluginApi.cs](../src/MonitoringDisplay.Plugins/PluginApi.cs).

`Start` получает `IPluginContext`: папку плагина для настроек и кэша (`DataFolder`), язык
программы (`Language`), город из настроек погоды с координатами (`Place`) и запись в журнал
(`Log`). Язык и город меняются на ходу, поэтому читайте их каждый раз заново.

### Виджет

`IPanelWidget` отдаёт разметку карточки для каждого размера из `Sizes` (`Small`, `Large`,
`ExtraLarge`) и словарь `Values`. Программа читает словарь раз в секунду и подставляет значения
по атрибутам:

| Атрибут | Что делает |
| --- | --- |
| `data-v="key"` | число, `data-d` задаёт знаки после запятой |
| `data-t="key"` | текст |
| `data-bar="key"` | ширина элемента от `data-min` до `data-max` |
| `data-gauge="key"` | кольцо с `data-min`, `data-max` и порогом `data-warn` |
| `data-chart="key"` | график за 10 минут с `data-min`, `data-max`, `data-grid`, `data-unit`; `data-axis` включает подписи шкалы |

Ключ без точки берётся из `Values`, с точкой — из значений программы, например `cpu.temp`. Для
графика ключ указывается ещё и в `History`.

Карточка использует готовые классы страницы: `hd` — строка заголовка, `lbl` — название, `r` —
подпись справа, `gauge`, `gv` и `n` — кольцо и число в нём, `bar` — полоса. Цвет виджета лежит в
переменной `--c`. Стили из `Css` действуют только внутри карточки, а правила `@container`
подстраивают её под место другой формы. Списки и рисунки делает `Script`, код на JavaScript.

Сетевые запросы и другую долгую работу ведите в своём потоке, как `LoopAsync` в примере:
свойства плагина читаются в потоке окна.

Если заданы `Condition` и `Active`, виджет можно назначить по условию.

### Устройство с зарядом

`IChargeDevice` отдаёт название, вид для значка и заряд. Без данных `Charge` равен `null`.
Устройство появляется в разделе «Заряд», где его можно скрыть.

### Условие раскладки

`IPanelCondition` отдаёт название со строчной буквы и `Holds`: выполнено ли условие сейчас.
Программа читает его раз в секунду, а в разделе «Раскладки» оно появляется в меню «Добавить
условие». Панель переключается сразу, поэтому для значения, которое колеблется около порога,
нужен запас или задержка в самом плагине. Условия работают в программе с версии 0.17.

```csharp
sealed class Connected(Pad pad) : IPanelCondition
{
    public string Id => "connected";
    public string Title => "геймпад подключён";
    public bool Holds => pad.Connected;
}

public IReadOnlyList<IPanelCondition> Conditions => [new Connected(_pad)];
```

### Настройки

У плагина с виджетами или настройками есть свой раздел в меню, под «Виджетами». Там выбирается
цвет виджетов и стоят галки из `Options`, программа хранит их вместе со своими настройками.
Состояние отдаёт `IPluginContext.Option("id")`, оно меняется сразу после щелчка, поэтому читайте
его каждый раз заново. Нужна программа 0.17.0 или новее.

```csharp
public IReadOnlyList<PluginOption> Options => [new("ping", "Показывать задержку", true)];
```

### Сетка

`PluginGrid` описывает сцену в пикселях, число колонок и рядов и места по порядку. Соотношение
сторон может быть любым. Если у программы такое уже есть (16:9, 9:16, 4:1, 1:4), сетка
добавляется к её сеткам.

```csharp
// сцена 2520×1080, восемь колонок, два ряда: два больших места и малое, под ними четыре малых
static readonly GridPlace Small = new(PlaceSize.Small, 2), Large = new(PlaceSize.Large, 3);

public IReadOnlyList<PluginGrid> Grids =>
    [new("wide", "2 больших, 5 малых", "21:9", 2520, 1080, 8, 2, [Large, Large, Small, Small, Small, Small, Small])];
```

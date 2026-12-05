# MonitoringDisplay

Панель мониторинга на отдельном небольшом экране: температуры, загрузка и частоты CPU и GPU с
графиками за 10 минут, память, диски, погода. Во время игры панель переключается на FPS и
график времени кадра. Значения берутся из AIDA64 и RivaTuner Statistics Server.

## Сборка и запуск

```
dotnet build MonitoringDisplay.sln -c Release
```

Сборка одним файлом:

```
dotnet publish src/MonitoringDisplay -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

Нужны Windows 11, .NET 9 Desktop Runtime и WebView2 Runtime (в Windows 11 есть). Окна
настроек пока нет: экран выбирается в меню значка в трее, остальное задаётся в
`%AppData%\MonitoringDisplay\config.json`.

| Поле | Что задаёт |
| --- | --- |
| `WeatherCity` | город для погоды с Open-Meteo; пусто — погода не показывается |
| `Disks` | буквы дисков в нужном порядке; пусто — первые четыре локальных |
| `DiskSensors` | датчик AIDA64 для буквы, например `"C": "THDD2"`, если автоматическое сопоставление ошиблось |

AIDA64 отдаёт в общую память только отмеченное в Preferences → Hardware Monitoring →
External Applications, там должна стоять «Enable shared memory» и нужные датчики.

## Источники

* AIDA64, общая память `AIDA64_SensorValues`: температуры, загрузка, частоты, мощность,
  вентиляторы, память;
* RTSS, общая память `RTSSSharedMemoryV2`: игра на переднем плане, FPS, время кадра;
* Windows: свободное место на дисках, названия CPU и GPU;
* Open-Meteo: погода.

Игрой считается процесс на переднем плане, окно которого закрывает весь экран и для которого
RTSS считает кадры.

## Чем отличается от PhoneBox

Оформление взято у [PhoneBox](https://github.com/ersinkoc/phonebox) (MIT), но PhoneBox
выводит панель на телефон и половина его функций — сенсорное управление. Здесь панель
показывается на мониторе компьютера и ничего не принимает от касаний. Датчики берутся из
AIDA64, которую PhoneBox не читает.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MonitoringDisplay.Text;

/// <summary>
/// Strings by key (Docs/Локализация.md). Russian and English are built in and written out as
/// JSON to the lang folder beside the settings on first run; from then on the folder is what
/// gets read, so a translation is corrected or added without a rebuild.
///
/// Two languages are in use at once: the program's, which <see cref="T(string)"/> follows, and
/// the panel's, whose "panel.*" strings <see cref="PanelStrings"/> hands to the page.
///
/// The built-in strings are one table of key, Russian and English, rather than two
/// dictionaries: the two languages cannot drift apart in their keys, and a repeated key is
/// reported in the journal instead of silently overwriting the first.
/// </summary>
public static class Loc
{
    /// <summary>
    /// Bumped whenever the built-in strings change. Files on disk win over the built-ins, so an
    /// old file would hide a reworded string; a mismatched version rewrites the two built-in
    /// files, added languages are left alone.
    /// </summary>
    const string Version = "4";

    const string VersionKey = "_version";
    const string NameKey = "_name";

    /// <summary>
    /// How many known keys a file must carry to be taken for a translation: enough to keep an
    /// unrelated JSON file out of the list, few enough to let a partial translation in.
    /// </summary>
    const int MinKnownKeys = 8;

    static readonly string[] BuiltinCodes = { "ru", "en" };

    public static string Language { get; private set; } = "ru";

    static Dictionary<string, string> _current = new();
    static string[] _available = BuiltinCodes;
    static readonly Dictionary<string, string> _names = new();

    public static string Directory { get; private set; } = Path.Combine(Config.Folder, "lang");

    public static void Configure(string directory) => Directory = directory;

    public static string[] Available => _available;

    public static string DisplayName(string code) => _names.TryGetValue(code, out var name) ? name : BuiltinName(code);

    static string BuiltinName(string code) => code switch { "ru" => "Русский", "en" => "English", _ => code };

    /// <summary>Known language or Russian: a code from the settings may name a file since removed.</summary>
    public static string Known(string code, string fallback = "ru") => Array.IndexOf(_available, code) >= 0 ? code : fallback;

    /// <summary>Writes the built-in files when needed, reads the folder and switches the program's language.</summary>
    public static void Load(string language)
    {
        WriteDefaults();
        Scan();
        Language = Known(language);
        _current = Table(Language);
    }

    /// <summary>
    /// Every string of a language: English underneath, so a key missing from a translation
    /// shows in English rather than as its name, then the built-in language, then its file.
    /// </summary>
    public static Dictionary<string, string> Table(string code)
    {
        var strings = Builtin("en", withMeta: false);
        if (Array.IndexOf(BuiltinCodes, code) >= 0) Overlay(strings, Builtin(code, withMeta: false));
        Overlay(strings, ReadLocale(code));
        return strings;
    }

    /// <summary>The page's strings in the panel's language, keys without the "panel." prefix.</summary>
    public static Dictionary<string, string> PanelStrings(string code) =>
        Table(Known(code, "en")).Where(kv => kv.Key.StartsWith("panel.")).ToDictionary(kv => kv.Key[6..], kv => kv.Value);

    static void Overlay(Dictionary<string, string> onto, Dictionary<string, string>? from)
    {
        if (from == null) return;
        foreach (var kv in from) if (!kv.Key.StartsWith('_')) onto[kv.Key] = kv.Value;
    }

    public static string T(string key) => _current.TryGetValue(key, out var v) ? v : key;

    public static string T(string key, params object?[] args)
    {
        try { return string.Format(T(key), args); }
        catch (FormatException) { return T(key); }
    }

    // ---- файлы ---------------------------------------------------------------

    static void Scan()
    {
        _names.Clear();
        foreach (var code in BuiltinCodes) _names[code] = BuiltinName(code);

        var extra = new List<string>();
        try
        {
            foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
            {
                string code = Path.GetFileNameWithoutExtension(path);
                var loaded = ReadLocale(code);
                if (loaded == null) continue;
                if (Array.IndexOf(BuiltinCodes, code) < 0) extra.Add(code);
                if (loaded.TryGetValue(NameKey, out var name) && name.Trim().Length > 0) _names[code] = name.Trim();
                else _names.TryAdd(code, code);
            }
        }
        catch (Exception ex)
        {
            Log.Write("язык", "не удалось прочитать папку переводов: " + ex.Message);
        }

        extra.Sort(StringComparer.OrdinalIgnoreCase);
        _available = BuiltinCodes.Concat(extra).ToArray();
    }

    static Dictionary<string, string>? ReadLocale(string code)
    {
        string path = Path.Combine(Directory, code + ".json");
        if (!File.Exists(path)) return null;

        Dictionary<string, string>? loaded;
        try
        {
            // нестроковое значение бросает исключение здесь — это и есть проверка формата
            loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            Log.Write("язык", "не удалось прочитать перевод " + Path.GetFileName(path) + ": " + ex.Message);
            return null;
        }

        var known = Builtin("en", withMeta: false);
        if (loaded == null || loaded.Keys.Count(known.ContainsKey) < MinKnownKeys)
        {
            Log.Write("язык", "не похоже на перевод, файл пропущен: " + Path.GetFileName(path));
            return null;
        }
        return loaded;
    }

    static void WriteDefaults()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);

            // без ослабленного кодировщика каждая кириллическая буква превращается в \uXXXX
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            foreach (var code in BuiltinCodes)
            {
                string path = Path.Combine(Directory, code + ".json");
                if (File.Exists(path) && VersionOf(path) == Version) continue;
                File.WriteAllText(path, JsonSerializer.Serialize(Builtin(code, withMeta: true), options));
            }
        }
        catch (Exception ex)
        {
            Log.Write("язык", "не удалось записать переводы: " + ex.Message);
        }
    }

    static string VersionOf(string path)
    {
        try
        {
            var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            return d != null && d.TryGetValue(VersionKey, out var v) ? v : "";
        }
        catch { return ""; }
    }

    static bool _checked;

    static Dictionary<string, string> Builtin(string code, bool withMeta)
    {
        if (!_checked)
        {
            _checked = true;
            foreach (var dup in Strings.GroupBy(s => s.Key).Where(g => g.Count() > 1))
                Log.Write("язык", "ключ повторяется во встроенных строках: " + dup.Key);
        }

        var d = new Dictionary<string, string>();
        if (withMeta)
        {
            d[NameKey] = BuiltinName(code);
            d[VersionKey] = Version;
        }
        foreach (var (key, ru, en) in Strings) d[key] = code == "ru" ? ru : en;
        return d;
    }

    // ---- встроенные строки ---------------------------------------------------

    static readonly (string Key, string Ru, string En)[] Strings =
    {
        ("app.running", "MonitoringDisplay уже запущен.", "MonitoringDisplay is already running."),

        ("nav.layout", "Раскладка", "Layout"),
        ("nav.panel", "Панель", "Panel"),
        ("nav.cpu", "CPU", "CPU"),
        ("nav.gpu", "GPU", "GPU"),
        ("nav.game", "Игра", "Game"),
        ("nav.mem", "Память", "Memory"),
        ("nav.disks", "Диски", "Drives"),
        ("nav.net", "Сеть", "Network"),
        ("nav.procs", "Процессы", "Processes"),
        ("nav.player", "Плеер", "Player"),
        ("nav.claude", "Claude", "Claude"),
        ("nav.weather", "Погода", "Weather"),
        ("nav.bats", "Заряд", "Batteries"),
        ("nav.general", "Общее", "General"),

        ("title.show", "Показать", "Show"),
        ("title.hide", "Скрыть", "Hide"),
        ("title.canvas", "Холст", "Canvas"),
        ("title.numbers", "Номера мест", "Place numbers"),
        ("canvas.triggers", "По условию", "Conditional"),
        ("canvas.triggers.note", "Показывает на холсте виджеты «по условию» так, будто их условие выполнено.",
                                 "Shows the conditional widgets on the canvas as if their condition held."),

        ("bar.dirty", "Есть несохранённые изменения", "There are unsaved changes"),
        ("bar.apply", "Применить", "Apply"),
        ("bar.cancel", "Отмена", "Cancel"),

        ("screen.main", "Основной", "Main"),
        ("screen.game", "Игровой", "Game"),
        ("place.n", "Место {0}", "Place {0}"),

        ("grid.16x9.2-3", "2 больших сверху, 3 малых снизу", "2 large above, 3 small below"),
        ("grid.16x9.3-2", "3 малых сверху, 2 больших снизу", "3 small above, 2 large below"),
        ("grid.16x9.3-3", "6 малых", "6 small"),
        ("grid.16x9.2-2", "4 больших", "4 large"),
        ("grid.16x9.1-3", "Очень большое сверху, 3 малых снизу", "Extra large above, 3 small below"),
        ("grid.16x9.1-2", "Очень большое сверху, 2 больших снизу", "Extra large above, 2 large below"),
        ("grid.16x9.1-1", "2 очень больших", "2 extra large"),
        ("grid.16x9.big-2", "Большой экран: 2 больших и малое, 4 малых", "Large screen: 2 large and a small, 4 small"),
        ("grid.16x9.big-1", "Большой экран: очень большое и малое, 4 малых", "Large screen: extra large and a small, 4 small"),
        ("grid.9x16.2-4", "2 больших, 4 малых", "2 large, 4 small"),
        ("grid.9x16.1-6", "Большое, 6 малых", "Large, 6 small"),
        ("grid.9x16.8", "8 малых", "8 small"),
        ("grid.9x16.4", "4 больших", "4 large"),
        ("grid.9x16.f-4", "Очень большое, 4 малых", "Extra large, 4 small"),
        ("grid.9x16.f-2", "Очень большое, 2 больших", "Extra large, 2 large"),
        ("grid.4x1.2-1", "2 больших и малое", "2 large and a small"),
        ("grid.4x1.4", "4 малых", "4 small"),
        ("grid.4x1.f-1", "Очень большое и малое", "Extra large and a small"),
        ("grid.1x4.4", "4 малых", "4 small"),
        ("grid.1x4.w-2", "Большое, 2 малых", "Large, 2 small"),
        ("grid.1x4.2", "2 больших", "2 large"),
        ("grid.1x4.f-1", "Очень большое, малое", "Extra large, a small"),

        ("widget.cpu", "CPU", "CPU"),
        ("widget.gpu", "GPU", "GPU"),
        ("widget.fps", "Игра: FPS и время кадра", "Game: FPS and frame time"),
        ("widget.mem", "Память", "Memory"),
        ("widget.disks", "Диски", "Drives"),
        ("widget.claude", "Claude", "Claude"),
        ("widget.player", "Плеер", "Player"),
        ("widget.net", "Сеть", "Network"),
        ("widget.procs", "Топ процессов", "Top processes"),
        ("cond.claude", "сессия работает или ждёт ответа", "a session works or waits for an answer"),
        ("cond.player", "играет музыка", "music plays"),
        ("cond.net", "трафик выше порога", "traffic is above the threshold"),
        ("cond.procs", "загрузка CPU выше порога", "CPU load is above the threshold"),

        ("layout.form.header", "Форма панели", "Panel shape"),
        ("layout.aspect", "Соотношение сторон", "Aspect ratio"),
        ("layout.aspect.auto", "Авто, сейчас {0}", "Auto, now {0}"),
        ("layout.aspect.note", "От соотношения зависят сетки в «Раскладке». «Авто» берёт ближайшее к экрану панели: 16:9 для обычного экрана, 9:16 для повёрнутого, 4:1 и 1:4 для экрана-полосы. Раскладка запоминается для каждого соотношения отдельно.",
                               "The grids in Layout depend on the aspect ratio. Auto takes the one nearest to the panel's screen: 16:9 for a usual screen, 9:16 for a rotated one, 4:1 and 1:4 for a bar screen. The layout is kept for each aspect ratio separately."),
        ("layout.zoom", "Размер шрифта", "Font size"),
        ("layout.zoom.note", "Размер текста и карточек. При 100 % на экране 8″ 1920×1080 текст того же размера, что у прежней панели AIDA64. Меньше — карточки мельче и места между ними больше.",
                             "Size of text and cards. At 100 % on an 8″ 1920×1080 screen the text is as large as on the former AIDA64 panel. Less makes the cards smaller with more room between them."),
        ("layout.gamescreen", "Автоматически переключаться на игровой экран", "Switch to the game screen automatically"),
        ("layout.gamescreen.note", "Пока идёт игра, панель показывает игровой экран.",
                                   "While a game runs, the panel shows the game screen."),
        ("layout.screen", "Экран", "Screen"),
        ("layout.screen.note", "Основной экран показан всегда, игровой — пока идёт игра. Тот же выбор стоит над холстом.",
                               "The main screen is always shown, the game screen while a game runs. The same choice is above the canvas."),
        ("layout.grid", "Сетка", "Grid"),
        ("layout.grid.choose", "Выбрать сетку", "Choose a grid"),
        ("layout.grid.note", "Сетка выбирается для каждого экрана отдельно. В новой сетке места заполняются виджетами прежней по порядку; к сетке, где уже была раскладка, возвращается её раскладка.",
                             "Each screen has its own grid. In a new grid the places are filled with the widgets of the previous one in order; a grid that had a layout before gets it back."),
        ("grid.dialog", "Сетка: {0}, экран «{1}»", "Grid: {0}, {1} screen"),
        ("grid.header", "шапка", "header"),
        ("grid.full", "огромный", "huge"),
        ("grid.wide", "большой", "large"),
        ("grid.small", "маленький", "small"),
        ("layout.summary", "{0} · по условию {1}", "{0} · conditional {1}"),
        ("layout.widget", "Виджет", "Widget"),
        ("layout.trigger", "По условию", "Conditional"),
        ("layout.trigger.note", "Пока условие не выполнено, на месте стоит основной виджет. Как виджет по условию выглядит, показывает галка «По условию» над холстом.",
                                "While the condition does not hold, the main widget stays in the place. The Conditional box above the canvas shows how the conditional widget looks."),
        ("layout.trigger.next", "По условию, {0}-й", "Conditional, no. {0}"),
        ("layout.trigger.order", "Если выполнено несколько условий, на панели виджет из списка выше.",
                                 "When several conditions hold, the panel shows the widget from the list above."),
        ("layout.trigger.split", "Пока условие выполнено, виджет встаёт справа малой карточкой, а основной сужается на её ширину. Галка «По условию» над холстом показывает, как это выглядит.",
                                 "While the condition holds, the widget takes a small card on the right and the main one narrows by its width. The Conditional box above the canvas shows how it looks."),
        ("layout.trigger.none", "нет", "none"),
        ("layout.trigger.item", "{0}, когда {1}", "{0} when {1}"),

        ("panel.screen.header", "Экран панели", "Panel screen"),
        ("panel.screen", "Экран", "Screen"),
        ("panel.screen.note", "Экран запоминается по модели из EDID, поэтому перестановка кабеля между разъёмами видеокарты его не меняет. Если экран отключён, панель скрывается и возвращается, когда он появится снова.",
                              "The screen is remembered by its model from EDID, so moving the cable to another port of the graphics card does not change it. While the screen is disconnected the panel is hidden, and it comes back when the screen does."),
        ("panel.screen.missing", "{0} — не подключён", "{0} — not connected"),
        ("panel.fullscreen", "На весь экран", "Full screen"),
        ("panel.fullscreen.note", "Панель занимает весь выбранный экран и лежит поверх панели задач. Без галки панель — окно на этом экране: его размер, место и положение над другими окнами задаются ниже.",
                                  "The panel takes the whole chosen screen and lies over the taskbar. Without it the panel is a window on that screen; its size, place and stacking are set below."),
        ("panel.scale", "Размер окна", "Window size"),
        ("panel.scale.note", "Длинная сторона окна панели в процентах от той же стороны экрана, другая сторона — по соотношению из «Раскладки». Всё на панели уменьшается вместе с окном.",
                             "The long side of the panel window in percent of the same side of the screen; the other side follows the aspect ratio set in Layout. Everything on the panel scales with the window."),
        ("panel.topmost", "Поверх других окон", "Always on top"),
        ("panel.topmost.note", "Окно панели не уходит под другие окна. Щелчок по панели не забирает клавиатуру у игры и в этом режиме.",
                               "The panel window stays above other windows. A click on the panel does not take the keyboard from a game in this mode either."),
        ("panel.move", "Разрешить перемещение", "Allow moving"),
        ("panel.move.stop", "Закончить перемещение", "Stop moving"),
        ("panel.centre", "По центру", "Centre"),
        ("panel.move.note", "Пока перемещение разрешено, панель показывает рамку, и её можно тащить мышью, в том числе на другой экран. Место запоминается сразу. «По центру» возвращает окно в середину выбранного экрана.",
                            "While moving is allowed the panel shows a frame and can be dragged with the mouse, also to another screen. The place is saved at once. «Centre» puts the window back in the middle of the chosen screen."),
        ("panel.screen.none", "не выбран", "not chosen"),
        ("state.header", "Состояние", "State"),
        ("state.panel", "Панель", "Panel"),
        ("state.panel.noscreen", "экран не подключён", "screen not connected"),
        ("state.panel.shown", "показана: {0}", "shown on {0}"),
        ("state.panel.hidden", "скрыта", "hidden"),
        ("state.aida", "AIDA64", "AIDA64"),
        ("state.aida.note", "Значения из общей памяти AIDA64. Если значений нет, AIDA64 не запущена или в её настройках выключена выгрузка: Preferences → Hardware Monitoring → External Applications.",
                            "Values from the shared memory of AIDA64. With no values AIDA64 is not running, or sharing is off in its settings: Preferences → Hardware Monitoring → External Applications."),
        ("state.aida.values", "значений: {0}", "{0} values"),
        ("state.nodata", "нет данных", "no data"),
        ("look.header", "Оформление", "Look"),
        ("look.language", "Язык панели", "Panel language"),
        ("look.language.note", "Подписи, единицы и дата на панели. Описание погоды в шапке идёт на языке программы.",
                               "Labels, units and the date on the panel. The weather description in the header follows the program's language."),
        ("look.glow", "Свечение колец и полос", "Glow of rings and bars"),
        ("look.glow.note", "Мягкий ореол цвета виджета вокруг колец температуры и лимитов и вокруг полос.",
                           "A soft halo in the widget's colour around the temperature and limit rings and around the bars."),

        ("color", "Цвет", "Colour"),
        ("color.note", "Цвет метки, кольца, полос и графика карточки. Текст на панели остаётся белым.",
                       "Colour of the card's mark, ring, bars and chart. Text on the panel stays white."),
        ("color.blue", "Синий", "Blue"),
        ("color.green", "Зелёный", "Green"),
        ("color.aqua", "Аква", "Aqua"),
        ("color.violet", "Фиолетовый", "Violet"),
        ("color.yellow", "Жёлтый", "Yellow"),
        ("color.orange", "Оранжевый", "Orange"),
        ("color.magenta", "Пурпурный", "Magenta"),
        ("color.red", "Красный", "Red"),
        ("color.white", "Белый", "White"),
        ("color.grey", "Серый", "Grey"),

        ("hw.chart", "График в большой карточке", "Chart in the large card"),
        ("hw.chart.mini", "График в компактной карточке", "Chart in the compact card"),
        ("hw.chart.mini.note", "Компактная карточка стоит в месте на треть нижнего ряда, обычно на игровом экране. По умолчанию её график — температура.",
                               "The compact card stands in a place a third of the bottom row wide, usually on the game screen. Its chart shows the temperature by default."),
        ("hw.chart.load", "Загрузка", "Load"),
        ("hw.chart.temp", "Температура", "Temperature"),
        ("hw.warn", "Порог «горячо»", "Hot from"),
        ("hw.warn.note", "С этой температуры кольцо становится жёлтым. Цифры остаются белыми: красный и жёлтый текст на тёмном фоне читается хуже.",
                         "From this temperature the ring turns yellow. The figures stay white: red and yellow text reads worse on the dark background."),
        ("hw.secondary.cpu", "Температура CCD под основной", "CCD temperature under the main one"),
        ("hw.secondary.gpu", "Горячая точка под основной температурой", "Hotspot under the main temperature"),
        ("hw.model", "Модель в заголовке карточки", "Model in the card header"),
        ("hw.axis", "Шкала графика в большой карточке", "Chart scale in the large card"),
        ("hw.axis.mini", "Шкала графика в компактной карточке", "Chart scale in the compact card"),
        ("axis.note", "Числа у линий сетки слева от графика.", "Numbers at the grid lines left of the chart."),

        ("game.color.note", "Цвет графика.", "Colour of the chart."),
        ("game.chart", "График", "Chart"),
        ("game.chart.note", "Время кадра показывает каждый фриз отдельным пиком. FPS за несколько минут показывает, как держится частота кадров в целом.",
                            "Frame time shows every stutter as a spike of its own. FPS over a few minutes shows how the frame rate holds overall."),
        ("game.chart.fps", "FPS за 5 минут", "FPS over 5 minutes"),
        ("game.chart.ft", "Время кадра за 30 секунд", "Frame time over 30 seconds"),
        ("game.dynamic", "Шкала по наибольшему значению", "Scale to the largest value"),
        ("game.dynamic.note", "Верх шкалы подстраивается под наибольшее значение на графике. Без галки верх задаётся ползунком ниже, и график разных игр сравним между собой.",
                              "The top of the scale follows the largest value on the chart. Without it the top is set by the slider below, and charts of different games compare."),
        ("game.fpsmax", "Верх шкалы FPS", "Top of the FPS scale"),
        ("game.fpsmax.note", "Обычно ставится частота обновления монитора: выше неё кадры всё равно не видны.",
                             "Usually the refresh rate of the monitor: frames above it are not seen anyway."),
        ("game.ftmax", "Верх шкалы времени кадра", "Top of the frame time scale"),
        ("game.ftmax.note", "Кадры дольше этого значения упираются в верх графика. При 40 мс видны фризы до 25 кадров в секунду; на слабой игре шкалу стоит поднять.",
                            "Frames longer than this hit the top of the chart. At 40 ms stutters down to 25 frames per second are seen; for a demanding game raise the scale."),
        ("game.axis", "Шкала графика", "Chart scale"),
        ("game.style", "Вид графика", "Chart style"),
        ("game.style.line", "Линия", "Line"),
        ("game.style.bars", "Столбики", "Bars"),
        ("game.style.note", "Столбик на каждую точку графика: у времени кадра — худший кадр за 0,2 с, у FPS — среднее за 3 с.",
                            "A bar for every point of the chart: the worst frame in 0.2 s for frame time, the average over 3 s for FPS."),
        ("game.timeaxis", "Время под графиком", "Time under the chart"),
        ("game.timeaxis.note", "Подписи начала и конца отрезка времени по краям под графиком, например «−30 s» и «now». Без них график выше.",
                               "The start and end of the time span at the ends under the chart, such as “−30 s” and “now”. Without them the chart is taller."),
        ("game.now", "Сейчас", "Now"),
        ("game.apps", "Игры в окне", "Games in a window"),
        ("game.apps.note", "Программа из списка считается игрой, даже если её окно не закрывает экран: например, игра 16:9 на ультрашироком мониторе. Кадры для неё всё равно должен считать RivaTuner Statistics Server.",
                           "A program on the list counts as a game even when its window does not cover the screen, for example a 16:9 game on an ultrawide monitor. RivaTuner Statistics Server still has to count its frames."),
        ("game.apps.empty", "Список пуст.", "The list is empty."),
        ("game.apps.add", "Добавить из активных", "Add from running"),
        ("game.apps.add.note", "Программы, у которых сейчас открыто окно. Двойной щелчок или «Добавить» вносит выбранную в список.",
                               "Programs with a window open right now. A double click or Add puts the chosen one on the list."),
        ("game.apps.pick", "Добавить", "Add"),
        ("game.apps.forget", "Убрать из списка", "Remove from the list"),
        ("game.now.note", "Игрой считается программа на переднем плане, для которой RivaTuner Statistics Server считает кадры, если её окно закрывает весь экран или она есть в списке выше.",
                          "A game is the program in the foreground whose frames RivaTuner Statistics Server counts, when its window covers the whole screen or it is on the list above."),
        ("game.none", "нет", "none"),

        ("mem.chart", "График", "Chart"),
        ("mem.chart.ram", "Занято ОЗУ", "RAM used"),
        ("mem.chart.vram", "Занято видеопамяти", "Video memory used"),
        ("mem.chart.ramtemp", "Температура ОЗУ, средняя по модулям", "RAM temperature, mean of the modules"),
        ("mem.chart.vramtemp", "Температура видеопамяти", "Video memory temperature"),
        ("mem.chart.note", "Есть у большой карточки, а у малой — только на большом экране, где под полосами остаётся место.",
                           "Shown in the large card; the small one has it only on a large screen, where there is room under the bars."),
        ("mem.note", "Цвет полосы ОЗУ и метки карточки. Полоса видеопамяти берёт цвет GPU.",
                     "Colour of the RAM bar and of the card's mark. The video memory bar takes the GPU colour."),

        ("disks.color.note", "Цвет полос заполнения и метки карточки.", "Colour of the fill bars and of the card's mark."),
        ("disks.note", "На панели помещаются четыре диска. Температура берётся из AIDA64: датчик подбирается по модели диска, а одинаковые модели различаются по порядку, поэтому здесь его можно выбрать вручную.",
                       "Four drives fit on the panel. The temperature comes from AIDA64: the sensor is matched by the drive's model, and drives of one model only by their order, so it can be chosen here by hand."),
        ("disks.size", "{0}:  {1} ГБ", "{0}:  {1} GB"),
        ("disks.show", "Показывать на панели", "Show on the panel"),
        ("disks.sensor", "Датчик температуры", "Temperature sensor"),
        ("disks.sensor.now", "Датчик температуры (сейчас {0})", "Temperature sensor (now {0})"),
        ("disks.auto", "Автоматически", "Automatic"),

        ("net.color.note", "Цвет приёма на графике и метки карточки. Отдача рисуется серым.",
                           "Colour of download on the chart and of the card's mark. Upload is drawn grey."),
        ("net.ping", "Адрес для пинга", "Address to ping"),
        ("net.ping.note", "Пинг до этого адреса раз в 2 секунды показывается в заголовке карточки. Пустое поле выключает пинг: это пакеты, уходящие с машины, и без спроса они не отправляются. Подойдёт адрес роутера или, например, 1.1.1.1.",
                          "The ping to this address every 2 seconds shows in the card header. An empty field turns the ping off: these are packets leaving the machine, and they are not sent unasked. The router's address will do, or 1.1.1.1, for example."),
        ("net.trigger", "Порог трафика для условия", "Traffic threshold for the condition"),
        ("net.trigger.note", "Сеть как виджет «по условию» выходит на своё место, когда приём и отдача вместе дольше 3 секунд выше порога, и держится 10 секунд после спада.",
                             "The network as a conditional widget comes forward when download and upload together stay above the threshold for over 3 seconds, and holds 10 seconds after they drop."),
        ("net.note", "Скорость считает Windows по выбранному адаптеру.", "Windows counts the speed on the chosen adapter."),
        ("net.adapter", "Адаптер", "Adapter"),
        ("procs.sort", "Порядок", "Order"),
        ("procs.sort.cpu", "По загрузке процессора", "By processor load"),
        ("procs.sort.mem", "По памяти", "By memory"),
        ("procs.sort.note", "Для малой и большой карточки. В очень большом месте два списка рядом: по процессору и по памяти.",
                            "For the small and large cards. An extra large place shows two lists side by side: by processor and by memory."),
        ("procs.trigger", "Порог загрузки для условия", "Load threshold for the condition"),
        ("procs.trigger.note", "Топ как виджет «по условию» выходит на своё место, когда загрузка процессора выше порога дольше времени ниже, и держится 15 секунд после спада.",
                               "The top as a conditional widget comes forward when the processor load stays above the threshold for longer than the time below, and holds 15 seconds after it drops."),
        ("procs.trigger.time", "Дольше", "For longer than"),
        ("procs.webview", "Объединять WebView2 с программой", "Merge WebView2 into its program"),
        ("procs.webview.note", "Многие программы показывают окна через встроенный браузер WebView2, и его процессы — отдельный exe. С галкой они считаются за свою программу, как в диспетчере задач; без неё все идут одной строкой «Microsoft Edge WebView2».",
                               "Many programs show their windows through the built-in WebView2 browser, whose processes are a separate exe. With the box ticked they count towards their program, as in Task Manager; without it they all go into one Microsoft Edge WebView2 row."),
        ("procs.trigger.time.note", "Короткий всплеск загрузки карточки не меняет.", "A short spike of load does not swap cards."),
        ("procs.note", "Процессы одной программы складываются, как на вкладке «Процессы» диспетчера задач. Загрузка — доля всего процессора, средняя за 4 секунды; память — частный рабочий набор, как в столбце «Память» диспетчера.",
                       "The processes of one program are summed, as on the Processes tab of Task Manager. Load is the share of the whole processor, averaged over 4 seconds; memory is the private working set, as in the Memory column of Task Manager."),
        ("net.adapter.auto", "Авто: {0}", "Auto: {0}"),
        ("net.adapter.none", "нет подключения", "no connection"),
        ("net.adapter.gone", "адаптер не найден", "adapter not found"),
        ("net.adapter.note", "«Авто» берёт адаптер с выходом в интернет. При включённом VPN это физический адаптер: через него идёт и трафик VPN.",
                             "«Auto» takes the adapter that leads to the internet. With a VPN on that is the physical adapter: the VPN traffic passes it too."),

        ("sensors.header", "Датчики", "Sensors"),
        ("pick.cpu.temp", "Температура", "Temperature"),
        ("pick.cpu.ccd", "Вторая температура", "Second temperature"),
        ("pick.cpu.power", "Мощность", "Power"),
        ("pick.cpu.fan", "Вентилятор", "Fan"),
        ("pick.gpu.fan", "Вентилятор", "Fan"),
        ("pick.auto", "Авто: {0} — {1}", "Auto: {0} — {1}"),
        ("pick.absent", "нет данных", "no data"),
        ("pick.note", "Значения AIDA64 этого вида с текущими показаниями. «Авто» берёт датчик, который подходит по умолчанию; на другой машине он может называться иначе или отсутствовать.",
                      "AIDA64 values of this kind with their current readings. «Auto» takes the default sensor; on another machine it may be named differently or be absent."),
        ("gpu.adapter", "Видеокарта", "Graphics card"),
        ("gpu.adapter.item", "GPU {0}: {1}, {2}", "GPU {0}: {1}, {2}"),
        ("gpu.adapter.note", "Номер адаптера в AIDA64. Все значения карточки GPU и видеопамять в карточке памяти берутся у него. Модель подписана по списку адаптеров Windows и может не совпасть, если видеокарт несколько: тогда сверяйтесь по температуре.",
                             "The adapter number in AIDA64. Every value of the GPU card and the video memory on the memory card come from it. The model comes from the Windows adapter list and may not match with several cards: check by the temperature then."),

        ("sensor.cpu.temp", "температура", "temperature"),
        ("sensor.cpu.load", "загрузка", "load"),
        ("sensor.cpu.clock", "частота", "clock"),
        ("sensor.cpu.power", "мощность", "power"),
        ("sensor.cpu.fan", "вентилятор", "fan"),
        ("sensor.cpu.ccd", "вторая температура", "second temperature"),
        ("sensor.gpu.temp", "температура", "temperature"),
        ("sensor.gpu.load", "загрузка", "load"),
        ("sensor.gpu.clock", "частота", "clock"),
        ("sensor.gpu.power", "мощность", "power"),
        ("sensor.gpu.fan", "вентилятор", "fan"),
        ("sensor.gpu.hot", "горячая точка", "hotspot"),
        ("sensor.ram.used", "память", "memory"),
        ("sensor.vram.used", "видеопамять", "video memory"),
        ("sensor.vram.temp", "температура видеопамяти", "video memory temperature"),
        ("sensor.vram.volt", "напряжение видеопамяти", "video memory voltage"),
        ("sensor.dimm", "температура модулей памяти", "memory module temperature"),
        ("sensor.disk", "температура диска {0}:", "temperature of drive {0}:"),

        ("warn.noaida", "AIDA64 не отдаёт данные: она не запущена или выгрузка выключена (Preferences → Hardware Monitoring → External Applications). Без неё нет: {0}.",
                        "AIDA64 shares no data: it is not running or sharing is off (Preferences → Hardware Monitoring → External Applications). Without it there is no {0}."),
        ("warn.missing", "AIDA64 не отдаёт: {0}. Отметьте эти значения в AIDA64: Preferences → Hardware Monitoring → External Applications.",
                         "AIDA64 does not share: {0}. Tick these values in AIDA64: Preferences → Hardware Monitoring → External Applications."),
        ("warn.missing.pick", "AIDA64 не отдаёт: {0}. Отметьте эти значения в AIDA64 (Preferences → Hardware Monitoring → External Applications) или выберите другой датчик ниже.",
                              "AIDA64 does not share: {0}. Tick these values in AIDA64 (Preferences → Hardware Monitoring → External Applications) or choose another sensor below."),
        ("warn.missing.disks", "AIDA64 не отдаёт: {0}. Датчик можно выбрать ниже или отметить в AIDA64: Preferences → Hardware Monitoring → External Applications.",
                               "AIDA64 does not share: {0}. Choose the sensor below or tick it in AIDA64: Preferences → Hardware Monitoring → External Applications."),
        ("warn.rtss", "RivaTuner Statistics Server не запущен. FPS, время кадра и 1 % low берутся из него, и игра определяется, только пока он работает.",
                      "RivaTuner Statistics Server is not running. FPS, frame time and 1% low come from it, and a game is recognised only while it runs."),
        ("warn.net", "Не найден сетевой адаптер с подключением: скорость сети считать не по чему.",
                     "No connected network adapter found: there is nothing to count the speed on."),

        ("player.color.note", "Цвет полосы позиции трека.", "Colour of the track position bar."),
        ("player.hold", "Держать после остановки", "Hold after stopping"),
        ("player.hold.note", "Сколько плеер как виджет «по условию» остаётся на месте после паузы или остановки. Короткая задержка убирает карточку при переключении трека, длинная держит её на паузе.",
                             "How long the player as a conditional widget stays after a pause or stop. A short hold removes the card between tracks, a long one keeps it through a pause."),
        ("player.eq", "Эквалайзер на фоне карточки", "Equalizer behind the card"),
        ("player.eq.note", "Полупрозрачный спектр звука за названием трека, пока музыка играет. Звук снимается только в это время.",
                           "A translucent sound spectrum behind the track title while music plays. Sound is captured only then."),
        ("player.spot", "Пятно цвета обложки на фоне", "Spot in the cover's colour behind"),
        ("player.spot.note", "Пока музыка играет, за карточкой плеера светится пятно в цвет обложки и пульсирует в такт басам. Без эквалайзера пульсирует медленно и ровно.",
                             "While music plays, a spot in the cover's colour glows behind the player card and pulses with the bass. Without the equalizer it pulses slowly and evenly."),
        ("player.now", "Сейчас играет", "Now playing"),
        ("player.now.note", "Трек из системных медиасессий Windows: то же, что показывает всплывающее окно громкости.",
                            "The track from the media sessions of Windows: the same as the volume flyout shows."),
        ("player.nothing", "ничего не играет", "nothing plays"),
        ("player.track", "{0}: {1} — {2}", "{0}: {1} — {2}"),
        ("player.paused", "{0} (пауза)", "{0} (paused)"),

        ("claude.color.note", "Цвет метки и колец лимитов. Статус сессии раскрашен отдельно: работает — зелёным, ждёт ответа — жёлтым.",
                              "Colour of the card's mark and of the limit rings. A session's status has colours of its own: green while it works, yellow while it waits for an answer."),
        ("claude.sessions", "Сессии", "Sessions"),
        ("claude.sessions.note", "Сессии Claude Code из ~/.claude/sessions. Виджет Claude по условию выводится, пока сессия работает или ждёт ответа, и ещё 30 секунд после.",
                                 "Claude Code sessions from ~/.claude/sessions. The Claude widget as a conditional one comes forward while a session works or waits for an answer, and 30 seconds after."),
        ("claude.sessions.value", "всего {0}, работают или ждут {1}", "{0} in all, {1} working or waiting"),
        ("claude.sessions.none", "нет", "none"),
        ("claude.limits", "Лимиты", "Limits"),
        ("claude.limits.note", "Лимиты пишет мод usage-share в ~/.claude/usage-share/usage.json, пока работает Claude Code. Через 12 часов без обновления они не показываются.",
                               "The limits are written by the usage-share mod to ~/.claude/usage-share/usage.json while Claude Code runs. After 12 hours without an update they are not shown."),
        ("claude.limits.value", "5 часов {0} %, неделя {1} %", "5 hours {0} %, week {1} %"),
        ("claude.limits.none", "нет файла мода или он устарел", "no file from the mod, or it is out of date"),

        ("weather.city", "Город", "City"),
        ("weather.city.note", "Город ищется в справочнике Open-Meteo, подходят названия на английском и на русском. Пустое поле убирает погоду с панели. Погода обновляется раз в 10 минут.",
                              "The city is looked up in the Open-Meteo directory; English and Russian names both work. An empty field removes the weather from the panel. The weather is refreshed every 10 minutes."),
        ("weather.now", "Сейчас", "Now"),
        ("weather.nocity", "город не задан", "no city set"),
        ("weather.query", "запрос…", "requesting…"),
        ("weather.notfound", "город не найден: {0}", "city not found: {0}"),
        ("weather.status", "{0}: {1}°, {2}, {3}", "{0}: {1}°, {2}, {3}"),
        ("weather.clear", "Ясно", "Clear"),
        ("weather.mostlyclear", "Преимущественно ясно", "Mostly clear"),
        ("weather.partly", "Переменная облачность", "Partly cloudy"),
        ("weather.overcast", "Пасмурно", "Overcast"),
        ("weather.fog", "Туман", "Fog"),
        ("weather.rime", "Туман с изморозью", "Rime fog"),
        ("weather.drizzle", "Морось", "Drizzle"),
        ("weather.freezingdrizzle", "Ледяная морось", "Freezing drizzle"),
        ("weather.lightrain", "Небольшой дождь", "Light rain"),
        ("weather.rain", "Дождь", "Rain"),
        ("weather.heavyrain", "Сильный дождь", "Heavy rain"),
        ("weather.freezingrain", "Ледяной дождь", "Freezing rain"),
        ("weather.lightsnow", "Небольшой снег", "Light snow"),
        ("weather.snow", "Снег", "Snow"),
        ("weather.heavysnow", "Сильный снег", "Heavy snow"),
        ("weather.grains", "Снежная крупа", "Snow grains"),
        ("weather.showers", "Ливень", "Showers"),
        ("weather.heavyshowers", "Сильный ливень", "Heavy showers"),
        ("weather.snowshowers", "Снегопад", "Snow showers"),
        ("weather.storm", "Гроза", "Thunderstorm"),
        ("weather.code", "Код погоды {0}", "Weather code {0}"),

        ("bats.low", "Низкий заряд", "Low charge"),
        ("bats.low.note", "Ниже этого заряда число в шапке стоит белым на красной плашке.",
                          "Below this charge the number in the header is white on a red plate."),
        ("bats.sources", "Откуда заряд", "Where the charge comes from"),
        ("bats.headset", "Наушники из HeadsetSwitch", "Headset from HeadsetSwitch"),
        ("bats.headset.note", "Заряд передаёт HeadsetSwitch с версии 1.2.0, пока он запущен; без данных в шапке прочерк. Без HeadsetSwitch галку стоит снять.", "HeadsetSwitch shares the charge from version 1.2.0 on, while it runs; without data the header shows a dash. Without HeadsetSwitch, untick this."),
        ("bats.mouse", "Мышь из MouseKeep", "Mouse from MouseKeep"),
        ("bats.mouse.note", "Заряд передаёт MouseKeep, пока он запущен; без данных в шапке прочерк. Без MouseKeep галку стоит снять.",
                            "MouseKeep shares the charge while it runs; without data the header shows a dash. Without MouseKeep, untick this."),
        ("bats.hide", "Скрывать, если нет данных", "Hide without data"),
        ("bats.hide.note", "Наушники и мышь уходят из шапки, когда HeadsetSwitch или MouseKeep не отдаёт заряд дольше 10 секунд: программа закрыта или устройство выключено. Без галки на их месте прочерк.",
                           "The headset and the mouse leave the header when HeadsetSwitch or MouseKeep shares no charge for over 10 seconds: the program is closed or the device is off. Without it they show a dash."),
        ("bats.windows", "Устройства Windows", "Windows devices"),
        ("bats.windows.note", "Заряд, который знает сама Windows: Bluetooth-мыши, клавиатуры и наушники, контроллеры, батарея ноутбука. Подключённые устройства с галкой показываются в шапке. Список обновляется раз в 30 секунд.",
                              "Charge Windows itself knows: Bluetooth mice, keyboards and headsets, controllers, the laptop battery. Connected devices with a tick are shown in the header. The list refreshes every 30 seconds."),
        ("bats.windows.none", "Windows сейчас не сообщает заряд ни одного устройства. Так его обычно отдают Bluetooth-устройства; проводные и с собственным приёмником — нет.",
                              "Windows reports no device charge right now. Bluetooth devices usually report it; wired ones and ones with their own receiver do not."),
        ("bats.disconnected", "не подключено", "not connected"),
        ("bats.laptop", "Батарея", "Battery"),
        ("bats.value", "{0} %", "{0} %"),
        ("bats.charging", "{0} %, заряжается", "{0} %, charging"),
        ("bats.none", "нет данных", "no data"),

        ("general.behaviour", "Поведение", "Behaviour"),
        ("general.autostart", "Запускаться вместе с Windows", "Start with Windows"),
        ("general.autostart.other", "Запускается другая копия по адресу: {0}", "Another copy starts from: {0}"),
        ("general.startmin", "Запускаться свёрнутой", "Start minimised"),
        ("general.tray", "Сворачивать в трей", "Minimise to tray"),
        ("general.tray.note", "Крестик и сворачивание прячут окно в трей, панель продолжает работать. Выход — через меню значка в трее.",
                              "The close button and minimising hide the window in the tray, and the panel goes on working. Exit is in the tray icon's menu."),
        ("general.backdrop", "Фон окна", "Window background"),
        ("general.backdrop.note", "Материал, которым Windows заполняет фон окна. Mica и Mica Alt окрашены в цвет обоев рабочего стола, Mica Alt сильнее. Сквозь акрил размыто видны окна позади.",
                                  "The material Windows fills the window background with. Mica and Mica Alt are tinted with the colour of the desktop wallpaper, Mica Alt more strongly. Acrylic shows the windows behind, blurred."),
        ("general.backdrop.mica", "Mica", "Mica"),
        ("general.backdrop.micaalt", "Mica Alt", "Mica Alt"),
        ("general.backdrop.acrylic", "Акрил", "Acrylic"),
        ("general.language", "Язык программы", "Program language"),
        ("general.language.note", "Окно настроек, меню значка и описание погоды на панели. Свой перевод кладётся файлом в папку переводов.",
                                  "The settings window, the icon menu and the weather description on the panel. A translation of your own goes into the translations folder as a file."),
        ("about.header", "О программе", "About"),
        ("about.version", "Версия", "Version"),
        ("about.updates", "Проверять обновления при запуске", "Check for updates at startup"),
        ("about.updates.note", "Один запрос к GitHub при запуске. О новой версии скажет карточка над разделом, а если окно свёрнуто, то и уведомление. Устанавливается она только по кнопке.",
                               "One request to GitHub at startup. A card above the section tells you about a new version, and a notification too while the window is minimized. It is installed only by the button."),
        ("about.files", "Папка настроек, журнала и переводов", "Settings, journal and translations folder"),
        ("about.project", "Исходный код и релизы", "Source code and releases"),
        ("about.donate", "Поддержать", "Donate"),

        ("update.available", "Вышла версия {0}.", "Version {0} has been released."),
        ("update.details", "Обновить…", "Update…"),
        ("update.title", "MonitoringDisplay {0}", "MonitoringDisplay {0}"),
        ("update.install", "Установить и перезапустить", "Install and restart"),
        ("update.open", "Открыть на GitHub", "Open on GitHub"),
        ("update.close", "Закрыть", "Close"),
        ("update.hide", "Скрыть до следующего запуска", "Hide until the next start"),
        ("update.nonotes", "К релизу нет описания.", "The release has no description."),
        ("update.downloading", "Скачивание: {0:0.0} из {1:0.0} МБ", "Downloading: {0:0.0} of {1:0.0} MB"),
        ("update.restarting", "Запуск версии {0}…", "Starting version {0}…"),
        ("update.manual.asset", "В релизе нет файла программы с контрольной суммой, установить его можно только вручную со страницы релиза.",
                                "The release has no program file with a checksum, so it can only be installed by hand from the release page."),
        ("update.manual.folder", "В папку программы нельзя писать, поэтому установить можно только вручную со страницы релиза.",
                                 "The program folder cannot be written to, so the update can only be installed by hand from the release page."),
        ("update.failed.download", "Скачать не удалось: {0}", "Download failed: {0}"),
        ("update.failed.hash", "Скачанный файл не совпал с контрольной суммой релиза и удалён.", "The downloaded file did not match the release checksum and was deleted."),
        ("update.failed.swap", "Не удалось заменить файл программы: {0}", "Could not replace the program file: {0}"),
        ("update.failed.start", "Версия {0} не запустилась, работает прежняя: {1}.", "Version {0} did not start, the previous one is running: {1}."),
        ("update.child.exited", "новая копия вышла с кодом {0}", "the new copy exited with code {0}"),
        ("update.child.silent", "новая копия не показала панель за {0:0} с", "the new copy did not show the panel within {0:0} s"),

        ("status.saved", "Настройки сохранены", "Settings saved"),
        ("status.noscreen", "Экран панели не подключён", "The panel screen is not connected"),
        ("status.shown", "Панель показана: {0}", "Panel on {0}"),
        ("status.hidden", "Панель скрыта", "Panel hidden"),

        ("tray.open", "Открыть", "Open"),
        ("tray.show", "Показать панель", "Show the panel"),
        ("tray.hide", "Скрыть панель", "Hide the panel"),
        ("tray.screen", "Экран", "Screen"),
        ("tray.reload", "Перезагрузить панель", "Reload the panel"),
        ("tray.exit", "Выход", "Exit"),

        ("monitor.name", "Экран {0}", "Display {0}"),
        ("monitor.primary", "{0}, основной", "{0}, primary"),

        ("unit.c", " °C", " °C"),
        ("unit.s", " с", " s"),
        ("unit.ms", " мс", " ms"),
        ("unit.mbps", " МБ/с", " MB/s"),
        ("unit.rpm", "об/мин", "RPM"),
        ("unit.w", "Вт", "W"),

        // ---- страница панели: уходят странице без префикса, на языке панели ----
        ("panel.locale", "ru-RU", "en-GB"),
        ("panel.drag", "Перетащите панель мышью", "Drag the panel with the mouse"),

        // подсказки холста: что показывает элемент карточки; на языке программы
        ("tip.chart", "График: {0}", "Chart: {0}"),
        ("tip.cpu.name", "Модель процессора", "Processor model"),
        ("tip.cpu.temp", "Температура CPU", "CPU temperature"),
        ("tip.cpu.ccd", "Температура CCD", "CCD temperature"),
        ("tip.cpu.load", "Загрузка CPU", "CPU load"),
        ("tip.cpu.clock", "Частота CPU", "CPU clock"),
        ("tip.cpu.power", "Мощность CPU", "CPU power"),
        ("tip.cpu.fan", "Вентилятор CPU", "CPU fan"),
        ("tip.gpu.name", "Модель видеокарты", "Graphics card model"),
        ("tip.gpu.temp", "Температура GPU", "GPU temperature"),
        ("tip.gpu.hot", "Горячая точка GPU", "GPU hotspot"),
        ("tip.gpu.load", "Загрузка GPU", "GPU load"),
        ("tip.gpu.clock", "Частота GPU", "GPU clock"),
        ("tip.gpu.power", "Мощность GPU", "GPU power"),
        ("tip.gpu.fan", "Вентилятор GPU", "GPU fan"),
        ("tip.ram", "Оперативная память: занято и всего", "Memory: used and total"),
        ("tip.dimm", "Температура модулей памяти", "Memory module temperature"),
        ("tip.vram", "Видеопамять: занято и всего", "Video memory: used and total"),
        ("tip.vram.used", "Занято видеопамяти", "Video memory used"),
        ("tip.vram.temp", "Температура видеопамяти", "Video memory temperature"),
        ("tip.vram.volt", "Напряжение видеопамяти", "Video memory voltage"),
        ("tip.disk.free", "Свободно на диске {0}", "Free on drive {0}"),
        ("tip.disk.temp", "Температура диска {0}", "Drive {0} temperature"),
        ("tip.disk.used", "Заполнение диска {0}", "Drive {0} fill"),
        ("tip.claude.h5", "Лимит Claude на 5 часов", "Claude 5-hour limit"),
        ("tip.claude.wk", "Недельный лимит Claude", "Claude weekly limit"),
        ("tip.claude.h5reset", "Сброс лимита на 5 часов", "5-hour limit reset"),
        ("tip.claude.wkreset", "Сброс недельного лимита", "Weekly limit reset"),
        ("tip.claude.count", "Всего сессий", "Sessions in all"),
        ("tip.session", "Сессия: {0}", "Session: {0}"),
        ("tip.media.app", "Проигрыватель", "Player app"),
        ("tip.media.cover", "Обложка", "Cover"),
        ("tip.media.title", "Трек", "Track"),
        ("tip.media.artist", "Исполнитель", "Artist"),
        ("tip.media.pos", "Позиция в треке", "Track position"),
        ("tip.media.dur", "Длительность трека", "Track length"),
        ("tip.net.down", "Приём", "Download"),
        ("tip.net.up", "Отдача", "Upload"),
        ("tip.net.ping", "Пинг", "Ping"),
        ("tip.game.fps", "Кадров в секунду", "Frames per second"),
        ("tip.game.low", "1 % low: частота самых медленных кадров", "1% low: rate of the slowest frames"),
        ("tip.game.ft", "Время кадра", "Frame time"),
        ("tip.game.name", "Игра", "Game"),
        ("tip.game.time", "Время в игре", "Time in the game"),
        ("tip.ram.pct", "Занято ОЗУ", "RAM used"),
        ("tip.vram.pct", "Занято видеопамяти", "Video memory used"),
        ("tip.ram.temp", "Температура ОЗУ, средняя по модулям", "RAM temperature, mean of the modules"),
        ("tip.ft", "время кадра", "frame time"),
        ("tip.fpsh", "FPS", "FPS"),
        ("tip.netchart", "приём и отдача", "download and upload"),
        ("tip.procs.cpu", "Загрузка процессора программой, все её процессы вместе", "Processor load of the program, all its processes together"),
        ("tip.procs.mem", "Память программы, все её процессы вместе", "Memory of the program, all its processes together"),
        ("tip.date", "Дата", "Date"),
        ("tip.clock", "Время", "Time"),
        ("tip.wx.temp", "Температура на улице", "Outside temperature"),
        ("tip.wx.text", "Погода", "Weather"),
        ("tip.bat.headset", "Заряд наушников", "Headset charge"),
        ("tip.bat.mouse", "Заряд мыши", "Mouse charge"),
        ("tip.bat.keyboard", "Заряд клавиатуры", "Keyboard charge"),
        ("tip.bat.gamepad", "Заряд геймпада", "Gamepad charge"),
        ("tip.bat.laptop", "Заряд ноутбука", "Laptop charge"),
        ("tip.bat.device", "Заряд устройства", "Device charge"),
        ("panel.mem", "Память", "Memory"),
        ("panel.disks", "Диски", "Storage"),
        ("panel.net", "Сеть", "Network"),
        ("panel.procs", "Процессы", "Processes"),
        ("panel.mb", "МБ", "MB"),
        ("panel.game", "Игра", "Game"),
        ("panel.player", "Плеер", "Player"),
        ("panel.paused", "{0} · пауза", "{0} · paused"),
        ("panel.nothing", "ничего не играет", "nothing plays"),
        ("panel.nolimits", "нет лимитов", "no limits"),
        ("panel.resets", "сброс {0}", "resets {0}"),
        ("panel.week", "неделя", "week"),
        ("panel.working", "работает", "working"),
        ("panel.waiting", "ждёт", "waiting"),
        ("panel.idle", "свободна", "idle"),
        ("panel.now", "сейчас", "now"),
        ("panel.min", "{0} мин", "{0} min"),
        ("panel.hours", "{0} ч", "{0} h"),
        ("panel.nosessions", "нет сессий", "no sessions"),
        ("panel.sessions", "сессий: {0}", "{0} sessions"),
        ("panel.nogame", "нет игры", "no game"),
        ("panel.noping", "нет пинга", "no ping"),
        ("panel.pingms", "{0} мс", "{0} ms"),
        ("panel.low", "1% low", "1% low"),
        ("panel.frame", "Кадр", "Frame"),
        ("panel.frametime", "Время кадра", "Frame time"),
        ("panel.fps", "FPS", "FPS"),
        ("panel.download", "Приём", "Download"),
        ("panel.upload", "Отдача", "Upload"),
        ("panel.load", "Загрузка", "Load"),
        ("panel.temp", "Температура", "Temperature"),
        ("panel.hotspot", "hotspot", "hotspot"),   // общепринятое слово, «горячая» непонятно (решение пользователя 11.12.2026)
        ("panel.ms", "мс", "ms"),
        ("panel.ghz", "ГГц", "GHz"),
        ("panel.w", "Вт", "W"),
        ("panel.rpm", "об/мин", "RPM"),
        ("panel.gb", "ГБ", "GB"),
        ("panel.v", "В", "V"),
        ("panel.kbs", "КБ/с", "KB/s"),
        ("panel.mbs", "МБ/с", "MB/s"),
        ("panel.ago30s", "−30 с", "−30 s"),
        ("panel.ago5m", "−5 мин", "−5 min"),
    };
}

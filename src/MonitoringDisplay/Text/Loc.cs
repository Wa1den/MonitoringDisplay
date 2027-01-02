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
    const string Version = "13";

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

        ("nav.layout", "Раскладки", "Layouts"),
        ("nav.widgets", "Виджеты", "Widgets"),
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
        ("nav.plugins", "Плагины", "Plugins"),
        ("nav.general", "Общее", "General"),

        ("title.show", "Показать", "Show"),
        ("title.hide", "Скрыть", "Hide"),
        ("title.canvas", "Холст", "Canvas"),
        ("title.numbers", "Номера мест", "Place numbers"),
        ("canvas.triggers", "По условию", "Conditional"),
        ("canvas.triggers.note", "Показывает виджеты по условию, даже если условие не выполнено.",
                                 "Shows the conditional widgets even when their condition does not hold."),

        ("bar.dirty", "Есть несохранённые изменения", "There are unsaved changes"),
        ("bar.apply", "Применить", "Apply"),
        ("bar.cancel", "Отмена", "Cancel"),

        ("screen.main", "Основная", "Main"),
        ("screen.game", "Игровая", "Game"),
        ("place.n", "Место {0}", "Place {0}"),

        ("grid.16x9.2-3", "2 больших сверху, 3 малых снизу", "2 large above, 3 small below"),
        ("grid.16x9.3-2", "3 малых сверху, 2 больших снизу", "3 small above, 2 large below"),
        ("grid.16x9.3-3", "6 малых", "6 small"),
        ("grid.16x9.2-2", "4 больших", "4 large"),
        ("grid.16x9.1-3", "Огромное сверху, 3 малых снизу", "Extra large above, 3 small below"),
        ("grid.16x9.1-2", "Огромное сверху, 2 больших снизу", "Extra large above, 2 large below"),
        ("grid.16x9.1-1", "2 огромных", "2 extra large"),
        ("grid.16x9.big-2", "Большой экран: 2 больших и малое, 4 малых", "Large screen: 2 large and a small, 4 small"),
        ("grid.16x9.big-1", "Большой экран: огромное и малое, 4 малых", "Large screen: extra large and a small, 4 small"),
        ("grid.9x16.2-4", "2 больших, 4 малых", "2 large, 4 small"),
        ("grid.9x16.1-6", "Большое, 6 малых", "Large, 6 small"),
        ("grid.9x16.8", "8 малых", "8 small"),
        ("grid.9x16.4", "4 больших", "4 large"),
        ("grid.9x16.f-4", "Огромное, 4 малых", "Extra large, 4 small"),
        ("grid.9x16.f-2", "Огромное, 2 больших", "Extra large, 2 large"),
        ("grid.4x1.2-1", "2 больших и малое", "2 large and a small"),
        ("grid.4x1.4", "4 малых", "4 small"),
        ("grid.4x1.f-1", "Огромное и малое", "Extra large and a small"),
        ("grid.1x4.4", "4 малых", "4 small"),
        ("grid.1x4.w-2", "Большое, 2 малых", "Large, 2 small"),
        ("grid.1x4.2", "2 больших", "2 large"),
        ("grid.1x4.f-1", "Огромное, малое", "Extra large, a small"),

        ("widget.cpu", "CPU", "CPU"),
        ("widget.gpu", "GPU", "GPU"),
        ("widget.fps", "Игра: FPS и время кадра", "Game: FPS and frame time"),
        ("widget.mem", "Память", "Memory"),
        ("widget.disks", "Диски", "Drives"),
        ("widget.claude", "Claude", "Claude"),
        ("widget.player", "Плеер", "Player"),
        ("widget.net", "Сеть", "Network"),
        ("widget.procs", "Топ процессов", "Top processes"),
        ("widget.weather", "Погода", "Weather"),
        ("widget.missing", "{0} (плагин выключен)", "{0} (plugin is off)"),
        ("cond.weather", "вероятны осадки", "rain or snow is likely"),
        ("cond.claude", "сессия работает или ждёт ответа", "a session works or waits for an answer"),
        ("cond.player", "играет музыка", "music plays"),
        ("cond.disks", "нагрузка диска выше порога", "a drive's load is above the threshold"),
        ("cond.net", "трафик выше порога", "traffic is above the threshold"),
        ("cond.procs", "загрузка CPU выше порога", "CPU load is above the threshold"),

        ("layout.aspect", "Соотношение сторон", "Aspect ratio"),
        ("layout.aspect.auto", "Авто, сейчас {0}", "Auto, now {0}"),
        ("layout.aspect.note", "Определяет доступные сетки. «Авто» подбирает ближайшее к экрану панели. Раскладка хранится отдельно для каждого соотношения.",
                               "Sets which grids are available. Auto picks the one nearest to the panel's screen. The layout is kept separately for each aspect ratio."),
        ("layout.zoom", "Размер шрифта", "Font size"),
        ("layout.zoom.note", "Размер текста и карточек. Чем он меньше, тем больше промежутки между карточками.",
                             "Size of text and cards. The smaller it is, the more room there is between the cards."),
        ("canvas.layout.note", "Раскладка на холсте.", "The layout on the canvas."),
        ("layouts.note", "Панель показывает верхнюю раскладку, у которой выполнены условия.",
                         "The panel shows the topmost layout whose conditions hold."),
        ("layouts.now", "сейчас на панели", "on the panel now"),
        ("layouts.add", "Добавить раскладку", "Add a layout"),
        ("layouts.add.note", "Новая раскладка получает сетку и виджеты раскладки «{0}».", "The new layout gets the grid and widgets of {0}."),
        ("layouts.new", "Новая раскладка", "New layout"),
        ("layouts.new.n", "Новая раскладка {0}", "New layout {0}"),
        ("layouts.name", "Название", "Name"),
        ("layouts.enabled", "Показывать на панели, когда выполнены условия", "Show on the panel when the conditions hold"),
        ("layouts.drag", "Перетащите, чтобы изменить порядок", "Drag to change the order"),
        ("layouts.delete", "Удалить раскладку", "Delete the layout"),
        ("layouts.main.note", "Всегда последняя", "Always the last one"),
        ("layouts.main.words", "Когда не подошла ни одна другая", "When no other one fits"),
        ("layouts.never", "Условий нет, на панели не появится", "No conditions, will not appear on the panel"),
        ("layouts.when", "Условия", "Conditions"),
        ("layouts.when.note", "Когда условия больше не выполнены, панель переходит к следующей подходящей раскладке.",
                              "When the conditions no longer hold, the panel goes to the next layout that fits."),
        ("layouts.join", "Показывать, когда выполнено", "Show when"),
        ("layouts.join.any", "любое условие", "any condition holds"),
        ("layouts.join.all", "все условия", "all conditions hold"),
        ("when.add", "Добавить условие", "Add a condition"),
        ("when.remove", "Убрать условие", "Remove the condition"),
        ("when.or", " или ", " or "),
        ("when.and", " и ", " and "),
        ("when.unset.words", "условие не заполнено", "a condition is not filled in"),
        ("when.game", "Запущена игра", "A game is running"),
        ("when.game.note", "Активная программа на весь экран или из списка в разделе «Игра». Нужен RivaTuner Statistics Server.",
                           "The active program, full screen or on the list in the Game section. RivaTuner Statistics Server is needed."),
        ("when.game.words", "запущена игра", "a game is running"),
        ("when.time", "Дни и время", "Days and time"),
        ("when.time.note", "Интервал через полночь, например с 22:00 до 6:00, относится к дню, в который начался. Одинаковое время значит весь день.",
                           "An interval past midnight, such as 22:00 to 6:00, belongs to the day it starts on. Equal times mean the whole day."),
        ("when.time.from", "с", "from"),
        ("when.time.to", "до", "to"),
        ("when.time.words", "{0}, {1}–{2}", "{0}, {1}–{2}"),
        ("when.app", "Запущено приложение", "A program is running"),
        ("when.app.note", "Если приложений несколько, достаточно одного.",
                          "With several programs, one is enough."),
        ("when.app.state", "Приложение", "The program"),
        ("when.app.running", "запущено", "is running"),
        ("when.app.active", "в активном окне", "is in the active window"),
        ("when.app.hold", "Не переключать после закрытия, секунд", "Keep after closing, seconds"),
        ("when.app.hold.note", "Сколько раскладка остаётся на панели, когда приложение закрыто или его окно уже не активно. Не больше 3600.",
                               "How long the layout stays on the panel once the program has closed or its window is no longer active. 3600 at most."),
        ("when.app.running.words", "запущено: {0}", "running: {0}"),
        ("when.app.active.words", "в активном окне: {0}", "in the active window: {0}"),
        ("day.1", "Пн", "Mon"),
        ("day.2", "Вт", "Tue"),
        ("day.3", "Ср", "Wed"),
        ("day.4", "Чт", "Thu"),
        ("day.5", "Пт", "Fri"),
        ("day.6", "Сб", "Sat"),
        ("day.7", "Вс", "Sun"),
        ("day.every", "каждый день", "every day"),
        ("layout.screen", "Раскладка", "Layout"),
        ("layout.screen.note", "Раскладка, для которой выбираются сетка и виджеты.", "The layout whose grid and widgets are being chosen."),
        ("layout.grid", "Сетка", "Grid"),
        ("layout.grid.choose", "Выбрать сетку", "Choose a grid"),
        ("layout.grid.note", "Число и размер мест. У каждой раскладки своя сетка, виджеты прежней сетки сохраняются.",
                             "Number and size of places. Each layout has its own grid, and the widgets of the previous grid are kept."),
        ("grid.dialog", "Сетка: {0}, раскладка «{1}»", "Grid: {0}, {1} layout"),
        ("grid.header", "шапка", "header"),
        ("grid.full", "огромный", "extra large"),
        ("grid.wide", "большой", "large"),
        ("grid.small", "малый", "small"),
        ("layout.summary", "{0} · по условию {1}", "{0} · conditional {1}"),
        ("layout.widget", "Виджет", "Widget"),
        ("layout.trigger", "По условию", "Conditional"),
        ("layout.trigger.note", "Виджет заменяет основной, пока выполнено условие.", "The widget replaces the main one while the condition holds."),
        ("layout.trigger.next", "По условию, {0}-й", "Conditional, no. {0}"),
        ("layout.trigger.order", "Если выполнено несколько условий, показывается виджет из списка выше.",
                                 "When several conditions hold, the widget from the list above is shown."),
        ("layout.trigger.split", "Пока условие выполнено, виджет занимает малое место справа, а основной сужается.",
                                 "While the condition holds, the widget takes a small place on the right and the main one narrows."),
        ("layout.trigger.none", "нет", "none"),
        ("layout.trigger.disks", "{0}, если малая карточка показывает нагрузку", "{0}, if the small card shows the load"),
        ("layout.trigger.item", "{0}, когда {1}", "{0} when {1}"),

        ("header.header", "Шапка", "Header"),
        ("header.note", "Если выключить всё, виджеты займут место шапки.", "With everything off, the widgets take the header's place."),
        ("header.date", "Показывать дату", "Show the date"),
        ("header.weather", "Показывать погоду", "Show the weather"),
        ("header.text", "Показывать текст прогноза", "Show the weather description"),
        ("header.charge", "Показывать заряд устройств", "Show device charge"),
        ("header.clock", "Показывать часы", "Show the clock"),
        ("panel.screen.header", "Экран панели", "Panel screen"),
        ("panel.screen", "Экран", "Screen"),
        ("panel.screen.note", "Экран запоминается по модели. При его отключении панель скрывается, при подключении появляется снова.",
                              "The screen is remembered by its model. The panel is hidden when it is disconnected and comes back when it is connected."),
        ("panel.screen.missing", "{0} — не подключён", "{0} — not connected"),
        ("panel.fullscreen", "На весь экран", "Full screen"),
        ("panel.fullscreen.note", "Панель занимает весь экран поверх других окон. Если выключено, она отображается в окне.",
                                  "The panel takes the whole screen above other windows. When off, it is shown in a window."),
        ("panel.scale", "Размер окна", "Window size"),
        ("panel.scale.note", "Длинная сторона окна в процентах от стороны экрана. Содержимое масштабируется вместе с окном.",
                             "The long side of the window in percent of the screen's side. The content scales with the window."),
        ("panel.topmost", "Поверх других окон", "Always on top"),
        ("panel.topmost.note", "Щелчок по панели не забирает фокус ввода у активного окна.",
                               "A click on the panel does not take the keyboard focus from the active window."),
        ("panel.move", "Разрешить перемещение", "Allow moving"),
        ("panel.move.stop", "Закончить перемещение", "Stop moving"),
        ("panel.centre", "По центру", "Centre"),
        ("panel.move.note", "Панель перетаскивается мышью, положение сохраняется сразу. «По центру» возвращает её в середину экрана.",
                            "The panel is dragged with the mouse and its place is saved at once. “Centre” puts it back in the middle of the screen."),
        ("panel.screen.none", "не выбран", "not chosen"),
        ("look.header", "Оформление", "Look"),
        ("look.language", "Язык панели", "Panel language"),
        ("look.language.note", "Подписи и единицы измерения. Дата и погода выводятся на языке программы.",
                               "Labels and units. The date and the weather follow the program's language."),
        ("look.glow", "Свечение колец и полос", "Glow of rings and bars"),

        ("color", "Цвет", "Colour"),
        ("color.note", "Цвет метки, кольца, полос и графика.", "Colour of the mark, ring, bars and chart."),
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
        ("hw.chart.mini", "График в малой карточке", "Chart in the small card"),
        ("hw.chart.load", "Загрузка", "Load"),
        ("hw.chart.temp", "Температура", "Temperature"),
        ("hw.warn", "Порог предупреждения", "Warning threshold"),
        ("hw.warn.note", "Начиная с этой температуры кольцо становится жёлтым, а у жёлтого виджета — красным.",
                         "From this temperature on the ring turns yellow, or red if the widget itself is yellow."),
        ("hw.secondary.cpu", "Температура CCD", "CCD temperature"),
        ("hw.secondary.gpu", "Температура горячей точки", "Hotspot temperature"),
        ("hw.model", "Название модели", "Model name"),
        ("hw.axis", "Шкала графика в большой карточке", "Chart scale in the large card"),
        ("hw.axis.mini", "Шкала графика в малой карточке", "Chart scale in the small card"),
        ("axis.note", "Числовые подписи слева от графика.", "Numbers to the left of the chart."),

        ("game.color.note", "Цвет графика.", "Colour of the chart."),
        ("game.chart", "График", "Chart"),
        ("game.chart.note", "На графике времени кадра видны отдельные фризы, на графике FPS — изменение частоты кадров за длительное время.",
                            "The frame time chart shows single stutters, the FPS chart shows how the frame rate changes over a longer time."),
        ("game.chart.fps", "FPS за 5 минут", "FPS over 5 minutes"),
        ("game.chart.ft", "Время кадра за 30 секунд", "Frame time over 30 seconds"),
        ("game.dynamic", "Шкала по наибольшему значению", "Scale to the largest value"),
        ("game.dynamic.note", "Верхняя граница подстраивается под значения на графике. Если выключено, она задаётся ползунком.",
                              "The upper limit adjusts to the values on the chart. When off, it is set by the slider."),
        ("game.fpsmax", "Верхняя граница шкалы FPS", "Upper limit of the FPS scale"),
        ("game.fpsmax.note", "Значения выше границы обрезаются по верхнему краю графика.",
                             "Values above the limit are cut off at the top of the chart."),
        ("game.ftmax", "Верхняя граница шкалы времени кадра", "Upper limit of the frame time scale"),
        ("game.ftmax.note", "Значения выше границы обрезаются по верхнему краю графика.",
                            "Values above the limit are cut off at the top of the chart."),
        ("game.axis", "Шкала графика", "Chart scale"),
        ("game.style", "Вид графика", "Chart style"),
        ("game.style.line", "Линия", "Line"),
        ("game.style.bars", "Столбики", "Bars"),
        ("game.style.note", "Столбики показывают каждую точку графика отдельно.", "Bars show every point of the chart separately."),
        ("game.timeaxis", "Время под графиком", "Time under the chart"),
        ("game.timeaxis.note", "Подписи начала и конца отрезка. Без них график выше.",
                               "Labels for the start and end of the span. Without them the chart is taller."),
        ("game.now", "Сейчас", "Now"),
        ("game.apps", "Игры в окне", "Games in a window"),
        ("game.apps.note", "Программы из списка считаются играми и без полноэкранного режима. Для них тоже нужен RivaTuner Statistics Server.",
                           "Programs on the list count as games without full screen too. They also need RivaTuner Statistics Server."),
        ("game.apps.empty", "Список пуст.", "The list is empty."),
        ("game.apps.add", "Добавить из активных", "Add from running"),
        ("game.apps.add.note", "Программы с открытыми окнами. Двойной щелчок добавляет программу в список.",
                               "Programs with open windows. A double click adds a program to the list."),
        ("game.apps.pick", "Добавить", "Add"),
        ("game.apps.forget", "Убрать из списка", "Remove from the list"),
        ("game.now.note", "Активная программа на весь экран или из списка ниже, для которой RivaTuner Statistics Server считает кадры.",
                          "The active program, full screen or on the list below, whose frames RivaTuner Statistics Server counts."),
        ("game.none", "нет", "none"),

        ("mem.chart", "График", "Chart"),
        ("mem.chart.ram", "Занято ОЗУ", "RAM used"),
        ("mem.chart.vram", "Занято видеопамяти", "Video memory used"),
        ("mem.chart.ramtemp", "Температура ОЗУ, средняя по модулям", "RAM temperature, mean of the modules"),
        ("mem.chart.vramtemp", "Температура видеопамяти", "Video memory temperature"),
        ("mem.chart.note", "В малой карточке график виден, только если хватает высоты.",
                           "The small card shows the chart only when it is tall enough."),
        ("mem.color.note", "Цвет метки, полосы и графиков ОЗУ.", "Colour of the mark and of the RAM bar and charts."),
        ("mem.vram", "Цвет видеопамяти", "Video memory colour"),
        ("mem.vram.gpu", "Как у виджета GPU", "Same as the GPU widget"),

        ("disks.color.note", "Цвет метки и полос.", "Colour of the mark and the bars."),
        ("disks.mini", "Малая карточка", "Small card"),
        ("disks.mini.space", "Занятое место", "Used space"),
        ("disks.mini.load", "Нагрузка", "Load"),
        ("disks.mini.note", "Нагрузка — чтение и запись вместе, полоса показывает долю времени, когда диск занят. Большая карточка показывает место, а чтение и запись отдельно, если хватает высоты.",
                            "Load is reads and writes together; the bar shows the share of time the drive is busy. The large card shows the space, with reads and writes apart when it is tall enough."),
        ("disks.trigger", "Порог нагрузки", "Load threshold"),
        ("disks.trigger.note", "Виджет по условию появляется, когда самый нагруженный из показанных дисков занят не меньше этой доли времени дольше 3 секунд, и скрывается через 10 секунд после спада. В малом месте условие работает, только если малая карточка показывает нагрузку.",
                               "The conditional widget appears when the busiest of the drives shown is busy for at least this share of time for over 3 seconds, and hides 10 seconds after it drops. In a small place the condition works only if the small card shows the load."),
        ("disks.note", "Датчик температуры AIDA64 подбирается по модели диска. Для дисков одной модели его может потребоваться выбрать вручную.",
                       "The AIDA64 temperature sensor is matched by the drive's model. For drives of one model it may have to be chosen by hand."),
        ("disks.size", "{0}:  {1} ГБ", "{0}:  {1} GB"),
        ("disks.show", "Показывать на панели", "Show on the panel"),
        ("disks.sensor", "Датчик температуры", "Temperature sensor"),
        ("disks.sensor.now", "Датчик температуры (сейчас {0})", "Temperature sensor (now {0})"),
        ("disks.auto", "Автоматически", "Automatic"),

        ("net.color.note", "Цвет метки и графика приёма. Отдача показана серым.", "Colour of the mark and the download chart. Upload is grey."),
        ("net.ping", "Адрес для пинга", "Address to ping"),
        ("net.ping.note", "Адрес, до которого раз в 2 секунды измеряется пинг. Пустое поле отключает измерение.",
                          "The address pinged every 2 seconds. An empty field turns the ping off."),
        ("net.trigger", "Порог трафика", "Traffic threshold"),
        ("net.trigger.note", "Виджет по условию появляется, когда приём и отдача в сумме превышают порог дольше 3 секунд, и скрывается через 10 секунд после спада.",
                             "The conditional widget appears when download and upload together exceed the threshold for over 3 seconds, and hides 10 seconds after they drop."),
        ("net.adapter", "Адаптер", "Adapter"),
        ("procs.sort", "Сортировка", "Sorting"),
        ("procs.sort.cpu", "По загрузке процессора", "By processor load"),
        ("procs.sort.mem", "По памяти", "By memory"),
        ("procs.sort.note", "Для малой и большой карточек. В огромной показаны оба списка.",
                            "For the small and large cards. The extra large one shows both lists."),
        ("procs.trigger", "Порог загрузки", "Load threshold"),
        ("procs.trigger.note", "Виджет по условию появляется, когда загрузка процессора превышает порог дольше заданного времени, и скрывается через 15 секунд после спада.",
                               "The conditional widget appears when the processor load exceeds the threshold for longer than the set time, and hides 15 seconds after it drops."),
        ("procs.trigger.time", "Длительность превышения", "Time above the threshold"),
        ("procs.webview", "Объединять WebView2 с программой", "Merge WebView2 into its program"),
        ("procs.webview.note", "Процессы WebView2 учитываются в программе, которая их запустила. Если выключено, они показаны отдельной строкой.",
                               "WebView2 processes count towards the program that started them. When off, they are shown as a separate row."),
        ("procs.trigger.time.note", "Более короткие всплески загрузки не учитываются.", "Shorter spikes of load are ignored."),
        ("procs.note", "Показатели всех процессов программы складываются. Загрузка — доля всего процессора, средняя за 4 секунды.",
                       "The values of all processes of a program are summed. Load is the share of the whole processor, averaged over 4 seconds."),
        ("net.adapter.auto", "Авто: {0}", "Auto: {0}"),
        ("net.adapter.none", "нет подключения", "no connection"),
        ("net.adapter.gone", "адаптер не найден", "adapter not found"),
        ("net.adapter.note", "«Авто» выбирает адаптер с доступом в интернет. При включённом VPN это физический адаптер.",
                             "“Auto” picks the adapter with internet access. With a VPN on it is the physical adapter."),

        ("sensors.header", "Датчики", "Sensors"),
        ("pick.cpu.temp", "Температура", "Temperature"),
        ("pick.cpu.ccd", "Вторая температура", "Second temperature"),
        ("pick.cpu.power", "Мощность", "Power"),
        ("pick.cpu.fan", "Вентилятор", "Fan"),
        ("pick.gpu.fan", "Вентилятор", "Fan"),
        ("pick.auto", "Авто: {0} — {1}", "Auto: {0} — {1}"),
        ("pick.absent", "нет данных", "no data"),
        ("pick.note", "Датчик AIDA64, с которого берётся значение. «Авто» использует датчик по умолчанию.",
                      "The AIDA64 sensor the value is read from. “Auto” uses the default sensor."),
        ("gpu.adapter", "Видеокарта", "Graphics card"),
        ("gpu.adapter.item", "GPU {0}: {1}, {2}", "GPU {0}: {1}, {2}"),
        ("gpu.adapter.note", "Номер адаптера в AIDA64, с которого берутся значения GPU и видеопамяти. При нескольких видеокартах название может не соответствовать номеру, нужную можно определить по температуре.",
                             "The AIDA64 adapter number the GPU and video memory values are read from. With several graphics cards the name may not match the number; the right one can be told by its temperature."),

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

        ("warn.noaida", "Нет данных AIDA64: программа не запущена или выключена общая память (Preferences → Hardware Monitoring → External Applications). Недоступны: {0}.",
                        "No data from AIDA64: it is not running or shared memory is off (Preferences → Hardware Monitoring → External Applications). Unavailable: {0}."),
        ("warn.missing", "Нет данных AIDA64: {0}. Значения включаются в разделе Preferences → Hardware Monitoring → External Applications.",
                         "No data from AIDA64: {0}. The values are turned on in Preferences → Hardware Monitoring → External Applications."),
        ("warn.missing.pick", "Нет данных AIDA64: {0}. Значения включаются в разделе Preferences → Hardware Monitoring → External Applications, другой датчик выбирается ниже.",
                              "No data from AIDA64: {0}. The values are turned on in Preferences → Hardware Monitoring → External Applications, another sensor can be chosen below."),
        ("warn.missing.disks", "Нет данных AIDA64: {0}. Значения включаются в разделе Preferences → Hardware Monitoring → External Applications, другой датчик выбирается ниже.",
                               "No data from AIDA64: {0}. The values are turned on in Preferences → Hardware Monitoring → External Applications, another sensor can be chosen below."),
        ("warn.rtss", "RivaTuner Statistics Server не запущен. Без него игра не определяется, а FPS и время кадра недоступны.",
                      "RivaTuner Statistics Server is not running. Without it games are not detected, and FPS and frame time are unavailable."),
        ("warn.net", "Подключённый сетевой адаптер не найден.", "No connected network adapter found."),

        ("player.color.note", "Цвет полосы воспроизведения.", "Colour of the playback bar."),
        ("player.hold", "Задержка после остановки", "Delay after stopping"),
        ("player.hold.note", "Сколько виджет по условию остаётся на панели после паузы или остановки.",
                             "How long the conditional widget stays on the panel after a pause or stop."),
        ("player.eq", "Эквалайзер", "Equalizer"),
        ("player.eq.note", "Спектр звука на фоне карточки во время воспроизведения.", "The sound spectrum behind the card during playback."),
        ("player.spot", "Подсветка в цвет обложки", "Glow in the cover's colour"),
        ("player.spot.note", "Свечение вокруг карточки во время воспроизведения. При включённом эквалайзере пульсирует в такт басам.",
                             "A glow around the card during playback. With the equalizer on it pulses with the bass."),
        ("player.now", "Сейчас играет", "Now playing"),
        ("player.now.note", "Трек из медиасессий Windows.", "The track from the Windows media sessions."),
        ("player.nothing", "ничего не играет", "nothing plays"),
        ("player.track", "{0}: {1} — {2}", "{0}: {1} — {2}"),
        ("player.paused", "{0} (пауза)", "{0} (paused)"),

        ("claude.color.note", "Цвет метки и колец лимитов. Статус сессии окрашен отдельно.",
                              "Colour of the mark and the limit rings. A session's status has its own colour."),
        ("claude.keep", "Скрытие виджета", "Hide the widget"),
        ("claude.keep.value", "через {0} мин", "after {0} min"),
        ("claude.keep.never", "не скрывать", "never"),
        ("claude.keep.note", "Сколько виджет по условию остаётся на панели, пока завершённая задача не просмотрена. Просмотренной она считается, когда её сессия открыта в приложении Claude.",
                             "How long the conditional widget stays on the panel while a finished task has not been viewed. It counts as viewed once its session is opened in the Claude app."),
        ("claude.clear", "Очистить завершённые", "Clear finished"),
        ("claude.clear.note", "Убирает завершённые сессии из виджета до следующей задачи в них.",
                              "Removes finished sessions from the widget until their next task."),
        ("claude.idle", "Автоочистка idle-сессий", "Clear idle sessions automatically"),
        ("claude.idle.value", "старше {0} ч", "older than {0} h"),
        ("claude.idle.never", "выключена", "off"),
        ("claude.idle.note", "Убирает из виджета сессии, которые простаивают дольше заданного времени. Сессия вернётся, когда в ней начнётся новая задача. Сами сессии Claude Code не закрываются.",
                             "Removes sessions idle for longer than the set time from the widget. A session returns once a new task starts in it. The Claude Code sessions themselves are not closed."),
        ("claude.sessions", "Сессии", "Sessions"),
        ("claude.sessions.note", "Открытые сессии Claude Code. Виджет по условию появляется, когда сессия работает или ждёт ответа.",
                                 "Open Claude Code sessions. The conditional widget appears while a session works or waits for an answer."),
        ("claude.sessions.value", "всего {0}, работают или ждут {1}", "{0} in all, {1} working or waiting"),
        ("claude.sessions.none", "нет", "none"),
        ("claude.limits", "Лимиты", "Limits"),
        ("claude.limits.note", "Лимиты передаёт аддон usage-share во время работы Claude Code. Данные старше 12 часов не показываются.",
                               "The usage-share add-on passes the limits while Claude Code runs. Data older than 12 hours is not shown."),
        ("claude.limits.value", "5 часов {0} %, неделя {1} %", "5 hours {0} %, week {1} %"),
        ("claude.limits.none", "нет данных usage-share", "no data from usage-share"),

        ("weather.city", "Город", "City"),
        ("weather.city.note", "Погода Open-Meteo, обновляется раз в 10 минут. Город выбирается из найденных вариантов, пустое поле убирает погоду с панели. Пока виджет погоды на экране, в шапке её нет.",
                              "Weather from Open-Meteo, refreshed every 10 minutes. The city is picked from the places found; an empty field removes the weather from the panel. While the weather widget is on the screen, the header does not show it."),
        ("weather.color.note", "Цвет метки, графика и полос недели.", "Colour of the mark, the chart and the bars of the week."),
        ("weather.trigger", "Порог вероятности осадков", "Chance of precipitation threshold"),
        ("weather.trigger.note", "Виджет по условию показывается, если дождь или снег уже идёт либо его вероятность на ближайшие три часа не ниже порога.",
                                 "The conditional widget is shown when it already rains or snows, or when the chance of it within three hours is at or above the threshold."),
        ("weather.search", "Искать", "Search"),
        ("weather.search.none", "Ничего не найдено.", "Nothing found."),
        ("weather.search.failed", "Справочник городов недоступен.", "The city directory is unavailable."),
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

        ("bats.low", "Порог низкого заряда", "Low charge threshold"),
        ("bats.low.note", "Заряд ниже порога выделяется красным.", "A charge below the threshold is marked red."),
        ("bats.plugins", "Устройства плагинов", "Plugin devices"),
        ("bats.plugins.none", "Включённые плагины не добавляют устройств.", "The plugins that are on add no devices."),
        ("plugins.note", "DLL плагина или папка с ней кладётся в папку плагинов. Код плагина запускается только после включения.",
                         "Put the plugin's DLL, or a folder with it, into the plugins folder. A plugin's code runs only once it is switched on."),
        ("plugins.trust", "Плагин работает с правами программы. Включайте только те, которым доверяете.", "A plugin runs with the program's rights. Switch on only those you trust."),
        ("plugins.folder", "Папка плагинов", "Plugins folder"),
        ("plugins.none", "В папке нет плагинов.", "The folder has no plugins."),
        ("plugins.docs", "Готовые плагины и как написать свой", "Available plugins and how to write one"),
        ("plugins.widgets", "Виджеты", "Widgets"),
        ("plugins.devices", "Устройства", "Devices"),
        ("plugins.grids", "Сетки", "Grids"),
        ("plugins.conditions", "Условия раскладок", "Layout conditions"),
        ("plugins.color", "Цвет: {0}", "Colour: {0}"),
        ("plugins.error.empty", "В DLL нет класса плагина.", "The DLL has no plugin class."),
        ("plugins.error.version", "Плагин собран под версию контракта {0}, программе нужна {1}.", "The plugin is built for contract version {0}, the program needs {1}."),
        ("plugins.error.id", "Недопустимый Id «{0}»: нужны латинские буквы, цифры и дефис.", "Invalid Id “{0}”: Latin letters, digits and dashes only."),
        ("plugins.error.twice", "Id «{0}» уже занят.", "The Id “{0}” is already taken."),
        ("plugins.error.sizes", "У виджета «{0}» не указан ни один размер.", "The widget “{0}” has no sizes."),
        ("plugins.error.grid", "Сетка «{0}» не подходит, ошибка в {1}.", "The grid “{0}” does not fit, the error is in {1}."),
        ("bats.hide", "Скрывать без данных", "Hide without data"),
        ("bats.hide.note", "Устройство убирается из шапки через 10 секунд без данных. Если выключено, вместо заряда показан прочерк.",
                           "A device leaves the header after 10 seconds without data. When off, a dash is shown instead of the charge."),
        ("bats.windows", "Устройства Windows", "Windows devices"),
        ("bats.windows.note", "Устройства, заряд которых известен Windows. Отмеченные показываются в шапке, пока подключены.",
                              "Devices whose charge Windows knows. The ticked ones are shown in the header while connected."),
        ("bats.windows.none", "Windows не сообщает заряд ни одного устройства.", "Windows reports no device charge."),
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
        ("general.tray.note", "Свёрнутое или закрытое окно убирается в трей, панель продолжает работать. Выход — в меню значка.",
                              "A minimised or closed window goes to the tray, and the panel keeps working. Exit is in the icon's menu."),
        ("general.backdrop", "Фон окна", "Window background"),
        ("general.backdrop.note", "Материал фона Windows. Mica и Mica Alt окрашены в цвет обоев, через акрил видны размытые окна позади.",
                                  "The Windows background material. Mica and Mica Alt take the colour of the wallpaper, acrylic shows the windows behind, blurred."),
        ("general.backdrop.mica", "Mica", "Mica"),
        ("general.backdrop.micaalt", "Mica Alt", "Mica Alt"),
        ("general.backdrop.acrylic", "Акрил", "Acrylic"),
        ("general.language", "Язык программы", "Program language"),
        ("general.language.note", "Язык окна настроек, меню значка, даты и погоды. Другие переводы добавляются файлами в папку переводов.",
                                  "Language of the settings window, the icon menu, the date and the weather. Other translations are added as files to the translations folder."),
        ("about.header", "О программе", "About"),
        ("about.version", "Версия", "Version"),
        ("about.updates", "Проверять обновления при запуске", "Check for updates at startup"),
        ("about.updates.note", "Один запрос к GitHub при запуске. Новая версия устанавливается только по кнопке.",
                               "One request to GitHub at startup. A new version is installed only by the button."),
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
        ("status.aida.on", "AIDA64 подключена", "AIDA64 connected"),
        ("status.aida.off", "AIDA64 не подключена", "AIDA64 not connected"),
        ("status.aida.note", "Данные берутся из общей памяти AIDA64. Она включается в разделе Preferences → Hardware Monitoring → External Applications.",
                             "The data comes from the shared memory of AIDA64. It is turned on in Preferences → Hardware Monitoring → External Applications."),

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
        ("tip.disk.read", "Чтение с диска {0}", "Reads from drive {0}"),
        ("tip.disk.write", "Запись на диск {0}", "Writes to drive {0}"),
        ("tip.disk.rate", "Чтение и запись диска {0}", "Reads and writes of drive {0}"),
        ("tip.disk.active", "Доля времени, когда диск {0} занят", "Share of time drive {0} is busy"),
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
        ("tip.wx.range", "Максимум и минимум за сегодня", "High and low for today"),
        ("tip.wx.wind", "Ветер и влажность", "Wind and humidity"),
        ("tip.wx.hours", "Прогноз по часам: температура и вероятность осадков", "Hourly forecast: temperature and chance of precipitation"),
        ("tip.wx.chart", "Температура на сутки вперёд, столбики — вероятность осадков", "Temperature for the next 24 hours; the bars are the chance of precipitation"),
        ("tip.wx.week", "Прогноз на неделю: минимум и максимум за день", "Forecast for the week: daily low and high"),
        ("tip.wx.sun", "Восход и закат", "Sunrise and sunset"),
        ("tip.bat.headset", "Заряд наушников", "Headset charge"),
        ("tip.bat.mouse", "Заряд мыши", "Mouse charge"),
        ("tip.bat.keyboard", "Заряд клавиатуры", "Keyboard charge"),
        ("tip.bat.gamepad", "Заряд геймпада", "Gamepad charge"),
        ("tip.bat.laptop", "Заряд ноутбука", "Laptop charge"),
        ("tip.bat.device", "Заряд устройства", "Device charge"),
        ("panel.mem", "Память", "Memory"),
        ("panel.disks", "Диски", "Storage"),
        ("panel.read", "чт.", "read"),
        ("panel.write", "зап.", "write"),
        ("panel.net", "Сеть", "Network"),
        ("panel.procs", "Процессы", "Processes"),
        ("panel.mb", "МБ", "MB"),
        ("panel.game", "Игра", "Game"),
        ("panel.player", "Плеер", "Player"),
        ("panel.paused", "{0} · пауза", "{0} · paused"),
        ("panel.nothing", "ничего не играет", "nothing plays"),
        ("panel.nolimits", "нет лимитов", "no limits"),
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
        ("panel.plugin.off", "Плагин выключен", "Plugin is off"),
        ("panel.weather", "Погода", "Weather"),
        // содержимое карточки погоды, на языке программы
        ("panel.wx.feels", "Ощущается {0}", "Feels like {0}"),
        ("panel.wx.wind", "{0} м/с", "{0} m/s"),
        ("panel.wx.hum", "влажность {0}%", "humidity {0}%"),
        ("panel.wx.sun", "восход {0} · закат {1}", "sunrise {0} · sunset {1}"),
        ("panel.wx.nocity", "Город не задан", "No city set"),
        ("panel.wx.nodata", "Нет данных", "No data"),
    };
}

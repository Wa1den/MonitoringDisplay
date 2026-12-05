using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MonitoringDisplay;

/// <summary>
/// The settings window, built in code like the neighbouring programs (Docs/Интерфейс.md):
/// sections on the left, the page in the middle, the panel's state and its Show/Hide button
/// on the right.
///
/// Edits apply live and reach the disk on Apply. The shown state, the screen picked from the
/// tray and the window geometry are not edits and are written straight away.
/// </summary>
public sealed class MainWindow : Window
{
    const double PageWidth = 470;
    const double SideMinWidth = 300;
    const double CardGutter = 14;   // полоса прокрутки Fluent ложится поверх содержимого

    static readonly string[] Sections = { "Экран", "Погода", "Диски", "Общее" };
    static readonly string[] Glyphs = { "", "", "", "" };

    readonly Config _settings;
    Config _saved;
    readonly Host _host;
    readonly bool _sandbox;
    readonly Tray? _tray;
    readonly DispatcherTimer _ui = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _weatherDelay = new() { Interval = TimeSpan.FromSeconds(1.5) };

    ListBox _nav = null!;
    DockPanel _rail = null!;
    ContentControl _pageHost = null!;
    Border _dirtyBar = null!;
    TextBlock _status = null!;
    Button _toggle = null!;
    TextBlock _sideScreen = null!, _sideState = null!, _sideAida = null!, _sideGame = null!, _sideWeather = null!;
    TextBlock? _weatherNow;

    bool _rebuildingUi;
    int _page;
    bool _reallyClosing;
    long _holdUntil;

    public event Action? ExitRequested;

    public MainWindow(Config settings, Host host, bool sandbox, int startPage, bool startMinimized)
    {
        _settings = settings;
        _host = host;
        _sandbox = sandbox;
        _page = Math.Clamp(startPage, 0, Sections.Length - 1);

        // Галка автозапуска показывает запись в Run, а не флаг в файле. Читается до снимка,
        // иначе окно сразу считало бы настройки изменёнными (Docs/Интерфейс.md, «Автозапуск»).
        _settings.Autostart = Autostart.Enabled;
        _saved = _settings.Clone();

        Title = "MonitoringDisplay" + (sandbox ? " — sandbox" : "");
        MinHeight = 420;
        RestoreWindowGeometry();

        // Свёрнутым окно должно стать до Show, иначе секунду стоит пустой рамкой
        // (Docs/Интерфейс.md, «Запуск свёрнутым»). В песочнице не сворачивается: свёрнутое окно
        // WPF не рисует, и снимать было бы нечего.
        if ((startMinimized || _settings.StartMinimized) && !sandbox)
        {
            WindowState = WindowState.Minimized;
            ShowActivated = false;
            if (_settings.MinimizeToTray) ShowInTaskbar = false;
        }

        if (sandbox)
        {
            ShowActivated = false;
            ShowInTaskbar = false;
            SourceInitialized += (_, _) => Native.Cloak(new WindowInteropHelper(this).Handle);
        }
        else
        {
            _tray = new Tray
            {
                Screens = () => (Native.Monitors(), _host.Screen),
                PanelShown = () => _settings.PanelShown
            };
            _tray.OpenRequested += ShowFromTray;
            _tray.ToggleRequested += TogglePanel;
            _tray.ScreenChosen += ChooseScreenFromTray;
            _tray.ReloadRequested += _host.ReloadPage;
            _tray.ExitRequested += () => { _reallyClosing = true; Close(); };
        }

        _host.ScreenRemembered += m =>
        {
            foreach (var c in new[] { _settings, _saved }) { c.ScreenModel = m.Model; c.ScreenDevice = m.DeviceName; }
            _saved.Save();
        };

        Content = BuildLayout();
        Ui.WatchTheme(this);

        _weatherDelay.Tick += (_, _) => { _weatherDelay.Stop(); _host.RestartWeather(); };

        Loaded += (_, _) =>
        {
            RebuildSections();
            FitMinWidth();
            _ui.Tick += (_, _) => OnTick();
            _ui.Start();
            OnTick();

            if (Application.Current != null)
                Application.Current.SessionEnding += (_, _) => _reallyClosing = true;

            // StateChanged на начальное состояние не приходит, поэтому в трей окно уводится здесь
            if (WindowState == WindowState.Minimized && _settings.MinimizeToTray) Hide();
            if (!_sandbox) ShowInTaskbar = true;
            if (_sandbox) _ = SnapLoop();
        };

        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && _settings.MinimizeToTray && !_sandbox) Hide();
        };

        Closing += OnClosing;
    }

    /// <summary>For the restart after a .NET update: whether the new copy starts out of sight.</summary>
    public bool OutOfSight => !IsVisible || WindowState == WindowState.Minimized;

    static string Version => typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "—";

    // ---- раскладка --------------------------------------------------------

    UIElement BuildLayout()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PageWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = SideMinWidth });

        _nav = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Top };
        ScrollViewer.SetHorizontalScrollBarVisibility(_nav, ScrollBarVisibility.Disabled);
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 9, 12, 9)));
        itemStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 1)));
        _nav.ItemContainerStyle = itemStyle;
        _nav.SelectionChanged += (_, _) =>
        {
            if (_rebuildingUi) return;
            if (_nav.SelectedIndex >= 0) ShowPage(_nav.SelectedIndex);
        };

        _rail = new DockPanel { Margin = new Thickness(6, 12, 6, 12) };
        _rail.Children.Add(_nav);
        Grid.SetColumn(_rail, 0);
        grid.Children.Add(_rail);

        var page = new Grid { Margin = new Thickness(0, 12, 0, 12) };
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _pageHost = new ContentControl();
        page.Children.Add(_pageHost);
        _dirtyBar = BuildDirtyBar();
        Grid.SetRow(_dirtyBar, 1);
        page.Children.Add(_dirtyBar);
        Grid.SetColumn(page, 1);
        grid.Children.Add(page);

        var side = BuildSide();
        Grid.SetColumn(side, 2);
        grid.Children.Add(side);

        // полоса статуса за пределами сетки: растянутая через ColumnSpan, она раздвигала бы столбцы
        _status = new TextBlock { Foreground = Ui.FgDim, FontSize = Ui.TextSize, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var bottom = new DockPanel { Margin = new Thickness(12, 0, 12, 10) };
        bottom.Children.Add(_status);

        var root = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(grid);
        return root;
    }

    Border BuildDirtyBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = "Есть несохранённые изменения",
            Foreground = Ui.Warn,
            FontSize = Ui.TextSize,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        });
        row.Children.Add(Ui.Btn("Применить", ApplySettings, accent: true));
        row.Children.Add(Ui.Btn("Отмена", CancelSettings));

        var bar = Ui.Card(row);
        bar.Margin = new Thickness(0, 8, CardGutter, 0);
        bar.Visibility = Visibility.Collapsed;
        return bar;
    }

    /// <summary>
    /// The right column: where the panel is, the button that shows or hides it, and what the
    /// sources answer. Built once and refreshed by the timer.
    /// </summary>
    UIElement BuildSide()
    {
        var side = new StackPanel { Margin = new Thickness(0, 12, 12, 12) };

        _sideScreen = Ui.Value();
        _sideState = Ui.Value();
        _toggle = Ui.Btn("Скрыть", TogglePanel, accent: true);
        _toggle.MinWidth = 110;   // подпись меняется, кнопка не должна прыгать
        _toggle.Margin = new Thickness(0, 10, 0, 0);
        _toggle.HorizontalAlignment = HorizontalAlignment.Left;

        var panel = new StackPanel();
        panel.Children.Add(SideHeader("Панель"));
        panel.Children.Add(Ui.Readout("Экран", _sideScreen));
        panel.Children.Add(Ui.Readout("Состояние", _sideState));
        panel.Children.Add(_toggle);
        var panelCard = Ui.Card(panel);
        panelCard.Margin = new Thickness(0, 0, 0, 12);
        side.Children.Add(panelCard);

        _sideAida = Ui.Value();
        _sideGame = Ui.Value();
        _sideWeather = Ui.Value();
        var sources = new StackPanel();
        sources.Children.Add(SideHeader("Источники"));
        sources.Children.Add(Ui.Readout("AIDA64", _sideAida, "Значения из общей памяти AIDA64. Если значений нет, AIDA64 не запущена или в её настройках выключена выгрузка: Preferences → Hardware Monitoring → External Applications."));
        sources.Children.Add(Ui.Readout("Игра", _sideGame, "Игрой считается программа на переднем плане, окно которой закрывает весь экран и для которой RivaTuner Statistics Server считает кадры."));
        sources.Children.Add(Ui.Readout("Погода", _sideWeather));
        side.Children.Add(Ui.Card(sources));

        return side;
    }

    static TextBlock SideHeader(string text) => new()
    {
        Text = text,
        Foreground = Ui.Fg,
        FontWeight = FontWeights.SemiBold,
        FontSize = Ui.TextSize,
        Margin = new Thickness(0, 0, 0, 6)
    };

    void RefreshSide()
    {
        var screen = _host.Screen;
        _sideScreen.Text = screen?.DisplayName ?? "не подключён";
        _sideState.Text = screen == null ? "экрана нет" : _settings.PanelShown ? "показана" : "скрыта";
        _toggle.Content = _settings.PanelShown ? "Скрыть" : "Показать";
        _toggle.IsEnabled = screen != null;

        _sideAida.Text = _host.AidaCount > 0 ? $"{_host.AidaCount} значений" : "нет данных";
        _sideGame.Text = _host.GameName ?? "нет";
        _sideWeather.Text = _host.WeatherStatus;
        if (_weatherNow != null) _weatherNow.Text = _host.WeatherStatus;
    }

    // ---- страницы ---------------------------------------------------------

    void RebuildSections()
    {
        _rebuildingUi = true;
        _nav.Items.Clear();
        for (int i = 0; i < Sections.Length; i++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = Glyphs[i], FontFamily = Ui.IconFont, FontSize = 15, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = Sections[i], FontSize = Ui.TextSize, VerticalAlignment = VerticalAlignment.Center });
            _nav.Items.Add(new ListBoxItem { Content = row });
        }
        _nav.SelectedIndex = _page;
        ShowPage(_page);
        RefreshSide();
        Done();
    }

    /// <summary>Drops the rebuild flag once the layout has settled: controls raise change events on entering the tree.</summary>
    void Done() => Dispatcher.BeginInvoke(new Action(() => _rebuildingUi = false), DispatcherPriority.ApplicationIdle);

    void ShowPage(int index)
    {
        _page = index;
        bool was = _rebuildingUi;
        _rebuildingUi = true;
        _weatherNow = null;
        _pageHost.Content = index switch
        {
            0 => ScreenPage(),
            1 => WeatherPage(),
            2 => DisksPage(),
            _ => GeneralPage()
        };
        if (!was) Done();
    }

    static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };

    static UIElement Card(params UIElement[] items)
    {
        var stack = new StackPanel();
        foreach (var item in items) stack.Children.Add(item);
        var card = Ui.Card(stack);
        card.Margin = new Thickness(0, 0, CardGutter, 12);
        return card;
    }

    static StackPanel Stack(params UIElement[] items)
    {
        var stack = new StackPanel();
        foreach (var item in items) stack.Children.Add(item);
        return stack;
    }

    // ---- раздел «Экран» ---------------------------------------------------

    UIElement ScreenPage()
    {
        var monitors = Native.Monitors();
        var names = monitors.Select(m => m.DeviceName).ToList();
        string current = _host.Screen?.DeviceName ?? "";
        if (!names.Contains(current)) { names.Insert(0, ""); current = ""; }

        string Caption(string device) => device.Length == 0
            ? (_settings.ScreenModel.Length > 0 ? _settings.ScreenModel + " — не подключён" : "не выбран")
            : monitors.First(m => m.DeviceName == device).DisplayName;

        return Scroll(Stack(Card(
            Ui.Header("Экран панели"),
            Ui.Combo("Экран", names, current, Caption, device =>
            {
                if (_rebuildingUi || device.Length == 0) return;
                var m = monitors.First(x => x.DeviceName == device);
                _settings.ScreenModel = m.Model;
                _settings.ScreenDevice = m.DeviceName;
                _host.ApplyScreen();
                RefreshSide();
                Touch();
            }, "Экран запоминается по модели из EDID, поэтому перестановка кабеля между разъёмами видеокарты его не меняет. Если экран отключён, панель скрывается и возвращается, когда он появится снова."))));
    }

    void ChooseScreenFromTray(MonitorInfo m)
    {
        foreach (var c in new[] { _settings, _saved }) { c.ScreenModel = m.Model; c.ScreenDevice = m.DeviceName; }
        _saved.Save();
        _host.ApplyScreen();
        Log.Write("экран", "выбран из меню значка: " + m.DisplayName);
        if (_page == 0) ShowPage(0);
        RefreshSide();
    }

    // ---- раздел «Погода» --------------------------------------------------

    UIElement WeatherPage()
    {
        _weatherNow = Ui.Value(_host.WeatherStatus);
        return Scroll(Stack(Card(
            Ui.Header("Погода"),
            Ui.Text("Город", _settings.WeatherCity, v =>
            {
                if (_rebuildingUi) return;
                _settings.WeatherCity = v.Trim();
                // запрос уходит, когда ввод остановился, а не на каждую букву
                _weatherDelay.Stop();
                _weatherDelay.Start();
                Touch();
            }, "Город ищется в справочнике Open-Meteo, подходят названия на английском и на русском. Пустое поле убирает погоду с панели. Погода обновляется раз в 10 минут."),
            Ui.Readout("Сейчас", _weatherNow))));
    }

    // ---- раздел «Диски» ---------------------------------------------------

    UIElement DisksPage()
    {
        var fixedDrives = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => (Letter: d.Name[..1].ToUpperInvariant(), Size: d.TotalSize / 1e9))
            .ToList();
        var shown = _settings.Disks.Count > 0
            ? _settings.Disks.Select(l => l.Trim().TrimEnd(':').ToUpperInvariant()).ToList()
            : fixedDrives.Select(d => d.Letter).Take(4).ToList();

        var sensors = _host.DiskSensorChoices();
        var sensorIds = new List<string> { "" };
        sensorIds.AddRange(sensors.Select(s => s.Id));
        string SensorCaption(string id) => id.Length == 0 ? "Автоматически" : id + " — " + sensors.First(s => s.Id == id).Label;

        var stack = Stack(Card(Ui.Note("На панели помещаются четыре диска. Температура берётся из AIDA64: датчик подбирается по модели диска, а одинаковые модели различаются по порядку, поэтому здесь его можно выбрать вручную.")));

        foreach (var (letter, size) in fixedDrives)
        {
            string auto = _host.DiskList.FirstOrDefault(d => d.Letter == letter)?.Sensor ?? "";
            string current = _settings.DiskSensors.TryGetValue(letter, out var s) && sensorIds.Contains(s) ? s : "";

            stack.Children.Add(Card(
                Ui.Header($"{letter}:  {size:0} ГБ"),
                Ui.Check("Показывать на панели", shown.Contains(letter), on =>
                {
                    if (_rebuildingUi) return;
                    var list = _settings.Disks.Count > 0 ? _settings.Disks.ToList() : shown.ToList();
                    list.RemoveAll(l => l.Trim().TrimEnd(':').ToUpperInvariant() == letter);
                    if (on) list.Add(letter);
                    _settings.Disks = list.OrderBy(l => l).ToList();
                    _host.RefreshDisks();
                    Touch();
                }),
                Ui.Combo("Датчик температуры" + (current.Length == 0 && auto.Length > 0 ? $" (сейчас {auto})" : ""),
                         sensorIds, current, SensorCaption, id =>
                {
                    if (_rebuildingUi) return;
                    if (id.Length == 0) _settings.DiskSensors.Remove(letter);
                    else _settings.DiskSensors[letter] = id;
                    _host.RefreshDisks();
                    Touch();
                })));
        }

        return Scroll(stack);
    }

    // ---- раздел «Общее» ---------------------------------------------------

    UIElement GeneralPage()
    {
        var otherCopy = Ui.Note("");
        otherCopy.Margin = new Thickness(0, 0, 0, 8);
        void ShowOtherCopy()
        {
            string? other = _settings.Autostart ? Autostart.OtherCopy() : null;
            otherCopy.Text = other == null ? "" : "Запускается другая копия по адресу: " + other;
            otherCopy.Visibility = other == null ? Visibility.Collapsed : Visibility.Visible;
        }
        ShowOtherCopy();

        var behaviour = Card(
            Ui.Header("Поведение"),
            Ui.Check("Запускаться вместе с Windows", _settings.Autostart, v =>
            {
                if (_rebuildingUi) return;
                _settings.Autostart = v;
                ShowOtherCopy();
                Touch();
            }),
            otherCopy,
            Ui.Check("Запускаться свёрнутой", _settings.StartMinimized,
                     v => { if (!_rebuildingUi) { _settings.StartMinimized = v; Touch(); } }),
            Ui.Check("Сворачивать в трей", _settings.MinimizeToTray,
                     v => { if (!_rebuildingUi) { _settings.MinimizeToTray = v; Touch(); } },
                     "Крестик и сворачивание прячут окно в трей, панель продолжает работать. Выход — через меню значка в трее."));

        var about = Card(
            Ui.Header("О программе"),
            Ui.Readout("Версия", Ui.Value(Version)),
            Ui.Caption("Настройки и журнал"),
            Ui.PathLink(Path.Combine(Config.Folder, "config.json")),
            Ui.PathLink(Path.Combine(Config.Folder, "MonitoringDisplay.log")));

        return Scroll(Stack(behaviour, about));
    }

    // ---- правки -----------------------------------------------------------

    void Touch() => _dirtyBar.Visibility = _settings.SameAs(_saved) ? Visibility.Collapsed : Visibility.Visible;

    void ApplySettings()
    {
        // Ключ Run общий с рабочей копией: проба записала бы туда путь к сборке из ветки.
        // Запись трогается, только когда флаг правда меняется (Docs/Интерфейс.md, «Автозапуск»).
        if (!_sandbox && _settings.Autostart != Autostart.Enabled) Autostart.Set(_settings.Autostart);

        _saved = _settings.Clone();
        _saved.Save();
        Say("Настройки сохранены", 3000);
        Touch();
    }

    void CancelSettings()
    {
        bool cityChanged = _settings.WeatherCity != _saved.WeatherCity;
        _settings.CopyFrom(_saved);

        _host.ApplyScreen();
        _host.RefreshDisks();
        if (cityChanged) { _weatherDelay.Stop(); _host.RestartWeather(); }

        RebuildSections();
        Touch();
    }

    /// <summary>Shows or hides the panel; the state is kept for the next start, outside Apply.</summary>
    void TogglePanel()
    {
        bool shown = !_settings.PanelShown;
        _settings.PanelShown = _saved.PanelShown = shown;
        _saved.Save();
        _host.ApplyScreen();
        Log.Write("панель", shown ? "показана" : "скрыта");
        RefreshSide();
    }

    // ---- состояние --------------------------------------------------------

    void OnTick()
    {
        RefreshSide();
        var screen = _host.Screen;
        SayFromTick(screen == null ? "Экран панели не подключён"
                    : _settings.PanelShown ? "Панель на экране " + screen.DisplayName : "Панель скрыта");
    }

    void Say(string text, int holdMs = 0)
    {
        _status.Text = text;
        _holdUntil = Environment.TickCount64 + holdMs;
    }

    void SayFromTick(string text)
    {
        if (Environment.TickCount64 < _holdUntil) return;
        _status.Text = text;
    }

    // ---- окно -------------------------------------------------------------

    void FitMinWidth()
    {
        _rail.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double frame = ActualWidth > 0 && Content is FrameworkElement content && content.ActualWidth > 0
            ? ActualWidth - content.ActualWidth
            : 16;
        if (frame < 0 || frame > 40) frame = 16;
        MinWidth = _rail.DesiredSize.Width + PageWidth + SideMinWidth + frame;
        if (Width < MinWidth) Width = MinWidth;
    }

    void RestoreWindowGeometry()
    {
        Width = _settings.WindowWidth;
        Height = Math.Max(MinHeight, _settings.WindowHeight);

        if (_settings.WindowLeft is not { } left || _settings.WindowTop is not { } top)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        // положение восстанавливается, только если попадает на подключённые мониторы
        if (left > SystemParameters.VirtualScreenLeft - 600 && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
            top > SystemParameters.VirtualScreenTop - Height && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
        {
            Left = left;
            Top = top;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    void SaveWindowGeometry()
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (bounds.IsEmpty) return;
        foreach (var s in new[] { _settings, _saved })
        {
            s.WindowLeft = bounds.Left;
            s.WindowTop = bounds.Top;
            s.WindowWidth = bounds.Width;
            s.WindowHeight = bounds.Height;
        }
    }

    void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_reallyClosing && _settings.MinimizeToTray && !_sandbox)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        if (!_sandbox) SaveWindowGeometry();
        _saved.Save();
        _ui.Stop();
        _tray?.Dispose();
        ExitRequested?.Invoke();
    }

    /// <summary>Ends the program from outside: the sandbox timer, the .NET update restart.</summary>
    public void CloseForExit()
    {
        _reallyClosing = true;
        Close();
    }

    // ---- песочница --------------------------------------------------------

    /// <summary>Writes the window to settings.png every 5 s, so a sandbox run can be checked without the screen.</summary>
    async Task SnapLoop()
    {
        while (IsLoaded)
        {
            await Task.Delay(5000);
            try { Snap(Path.Combine(Config.Folder, "settings.png")); }
            catch (Exception ex) { Log.Write("песочница", "снимок окна: " + ex.Message); }
        }
    }

    void Snap(string file)
    {
        if (Content is not FrameworkElement root || root.ActualWidth < 1) return;
        double w = root.ActualWidth, h = root.ActualHeight;

        // VisualBrush без Viewbox растягивает границы нарисованного, а не окно (заметка из VideoTrim)
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Ui.PanelSolid, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(root) { Viewbox = new Rect(0, 0, w, h), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None },
                             null, new Rect(0, 0, w, h));
        }
        var bmp = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        png.Save(fs);
    }
}

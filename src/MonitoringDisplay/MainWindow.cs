using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace MonitoringDisplay;

/// <summary>
/// The settings window, laid out as CaseLight (Docs/Интерфейс.md): sections on the left, the
/// page in the middle, the canvas with a live copy of the panel on the right. The title bar
/// carries the Show/Hide button and the canvas switch over the page, and the canvas tools over
/// the canvas.
///
/// Edits apply live and reach the disk on Apply. The shown state, the canvas switch, the screen
/// picked from the tray and the window geometry are not edits and are written straight away.
/// </summary>
public sealed partial class MainWindow : Window
{
    const double PageWidth = 470;
    const double CanvasMinWidth = 420;
    const double CardGutter = 14;   // полоса прокрутки Fluent ложится поверх содержимого

    const int LayoutSection = 0;
    // раздел на каждый виджет панели, между общими «Раскладка», «Экран» и «Общее»
    static readonly string[] Sections =
        { "Раскладка", "Экран", "CPU", "GPU", "Игра", "Память", "Диски", "Сеть", "Плеер", "Claude", "Погода", "Общее" };
    static readonly string[] Glyphs =
        { "", "", "", "", "", "", "", "", "", "", "", "" };

    readonly Config _settings;
    Config _saved;
    readonly Host _host;
    readonly bool _sandbox;
    readonly Tray? _tray;
    readonly DispatcherTimer _ui = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _weatherDelay = new() { Interval = TimeSpan.FromSeconds(1.5) };

    DockPanel _root = null!;
    ListBox _nav = null!;
    DockPanel _rail = null!;
    StackPanel _titleName = null!;
    ContentControl _pageHost = null!;
    Border _dirtyBar = null!;
    TextBlock _status = null!;
    Button _toggle = null!;
    CheckBox _canvasToggle = null!;
    StackPanel _canvasTools = null!;
    ToggleButton _mainScreenButton = null!, _gameScreenButton = null!;
    CheckBox _triggersToggle = null!;
    ColumnDefinition _canvasColumn = null!;
    Grid _canvasHost = null!;
    PanelView _canvas = null!;
    TextBlock? _stateScreen, _statePanel, _stateAida, _stateGame, _stateWeather, _stateMedia, _weatherNow;

    string _screen = Layouts.Main;   // экран раскладки на холсте и на странице
    int _selected = -1;
    double? _wideWidth;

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
        Icon = Logo(32);
        MinHeight = 480;
        RestoreWindowGeometry();

        // Свёрнутым окно должно стать до Show, иначе секунду стоит пустой рамкой
        // (Docs/Интерфейс.md, «Запуск свёрнутым»). В песочнице не сворачивается.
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
        _host.SlotClicked += i => Dispatcher.BeginInvoke(() => SelectSlot(i, fromCanvas: true));

        _canvas = _host.CreatePreview();
        SetupChrome();
        Content = BuildLayout();
        Ui.WatchTheme(this);

        _weatherDelay.Tick += (_, _) => { _weatherDelay.Stop(); _host.RestartWeather(); };

        Loaded += (_, _) =>
        {
            RebuildSections();
            ApplyCanvasVisibility();
            SyncPreview();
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
            // свёрнутое окно для WPF остаётся видимым: холст скрывается сам, и Host его усыпляет
            _canvas.Visibility = WindowState == WindowState.Minimized ? Visibility.Hidden : Visibility.Visible;
        };

        Closing += OnClosing;
    }

    /// <summary>For the restart after a .NET update: whether the new copy starts out of sight.</summary>
    public bool OutOfSight => !IsVisible || WindowState == WindowState.Minimized;

    static string Version => typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "—";

    // ---- каркас -----------------------------------------------------------

    UIElement BuildLayout()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PageWidth) });
        _canvasColumn = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        grid.ColumnDefinitions.Add(_canvasColumn);

        // полоса заголовка — первая строка той же сетки: над каждым столбцом стоит своё
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleHeight) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ---- заголовок
        _titleName = BuildTitleName();
        grid.Children.Add(_titleName);
        grid.Children.Add(BuildTitleActions());
        _canvasTools = BuildCanvasTools();
        Grid.SetColumn(_canvasTools, 2);
        grid.Children.Add(_canvasTools);

        // ---- слева разделы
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
        Grid.SetRow(_rail, 1);
        grid.Children.Add(_rail);

        // ---- по центру страница и полоса несохранённого
        var page = new Grid { Margin = new Thickness(0, 12, 12, 12) };
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _pageHost = new ContentControl();
        page.Children.Add(_pageHost);
        _dirtyBar = BuildDirtyBar();
        Grid.SetRow(_dirtyBar, 1);
        page.Children.Add(_dirtyBar);
        Grid.SetRow(page, 1);
        Grid.SetColumn(page, 1);
        grid.Children.Add(page);

        // ---- справа холст: копия панели с пропорциями экрана 16:9
        _canvasHost = new Grid { Margin = new Thickness(0, 12, 12, 12) };
        _canvas.HorizontalAlignment = HorizontalAlignment.Center;
        _canvas.VerticalAlignment = VerticalAlignment.Top;
        _canvasHost.Children.Add(_canvas);
        _canvasHost.SizeChanged += (_, _) => FitCanvas();
        Grid.SetRow(_canvasHost, 1);
        Grid.SetColumn(_canvasHost, 2);
        grid.Children.Add(_canvasHost);

        // ---- низ: статус, за пределами сетки, чтобы длинная строка не раздвигала столбцы
        _status = new TextBlock
        {
            Foreground = Ui.FgDim,
            FontSize = Ui.TextSize,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 12, 8),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _root = new DockPanel();
        DockPanel.SetDock(_status, Dock.Bottom);
        _root.Children.Add(_status);
        _root.Children.Add(grid);
        return _root;
    }

    /// <summary>The panel on screen: one button whose caption follows the state, and the canvas switch.</summary>
    FrameworkElement BuildTitleActions()
    {
        _toggle = Ui.Btn("Скрыть", TogglePanel, accent: true);
        _toggle.Margin = new Thickness(0);
        _toggle.MinWidth = 96;   // одна ширина на обе подписи, чтобы флажок рядом не сдвигался

        _canvasToggle = (CheckBox)Ui.Check("Холст", _settings.ShowCanvas, v =>
        {
            if (_rebuildingUi) return;
            _settings.ShowCanvas = _saved.ShowCanvas = v;
            _saved.Save();
            ApplyCanvasVisibility();
        });
        _canvasToggle.Margin = new Thickness(16, 0, 0, 0);

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(_toggle);
        row.Children.Add(_canvasToggle);

        // заголовок перетаскивает окно везде, кроме помеченного; признак наследуется
        WindowChrome.SetIsHitTestVisibleInChrome(row, true);
        Grid.SetColumn(row, 1);
        return row;
    }

    /// <summary>Over the canvas: which screen it shows, and whether conditional widgets are shown as if their condition held.</summary>
    StackPanel BuildCanvasTools()
    {
        ToggleButton ScreenButton(string screen)
        {
            var b = new ToggleButton { Content = Layouts.ScreenTitle(screen), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 4, 0) };
            b.Click += (_, _) => ChooseScreen(screen);
            return b;
        }
        _mainScreenButton = ScreenButton(Layouts.Main);
        _gameScreenButton = ScreenButton(Layouts.Game);

        _triggersToggle = (CheckBox)Ui.Check("По условию", false, v => SyncPreview());
        _triggersToggle.Margin = new Thickness(12, 0, 0, 0);
        _triggersToggle.ToolTip = "Показывает на холсте виджеты «по условию» так, будто их условие выполнено.";

        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, _captionWidth + CaptionGap, 0)
        };
        tools.Children.Add(_mainScreenButton);
        tools.Children.Add(_gameScreenButton);
        tools.Children.Add(_triggersToggle);
        WindowChrome.SetIsHitTestVisibleInChrome(tools, true);
        return tools;
    }

    Border BuildDirtyBar()
    {
        var text = new TextBlock
        {
            Text = "Есть несохранённые изменения",
            Foreground = Ui.Warn,
            FontSize = Ui.TextSize,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var apply = Ui.Btn("Применить", ApplySettings, accent: true);
        var cancel = Ui.Btn("Отмена", CancelSettings);
        cancel.Margin = new Thickness(0);

        var dock = new DockPanel();
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(apply, Dock.Right);
        dock.Children.Add(cancel);
        dock.Children.Add(apply);
        dock.Children.Add(text);

        var card = Ui.Card(dock);
        card.Padding = new Thickness(12);
        card.Margin = new Thickness(0, 10, CardGutter, 0);
        card.Visibility = Visibility.Collapsed;
        return card;
    }

    /// <summary>
    /// Sizes the canvas copy to the panel's 16:9 inside the column. WebView2 draws in a window
    /// of its own and cannot be scaled by WPF, so it gets the size itself.
    /// </summary>
    void FitCanvas()
    {
        double w = _canvasHost.ActualWidth, h = _canvasHost.ActualHeight;
        if (w < 10 || h < 10) return;
        double cw = Math.Min(w, h * 16 / 9);
        _canvas.Width = Math.Floor(cw);
        _canvas.Height = Math.Floor(cw * 9 / 16);
    }

    // ---- разделы ----------------------------------------------------------

    void RebuildSections()
    {
        _rebuildingUi = true;
        _nav.Items.Clear();
        for (int i = 0; i < Sections.Length; i++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = Glyphs[i], FontFamily = Ui.IconFont, FontSize = 16, Foreground = Ui.Fg, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = Sections[i], FontSize = Ui.TextSize, Foreground = Ui.Fg, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            _nav.Items.Add(new ListBoxItem { Content = row });
        }
        _nav.SelectedIndex = _page;
        ShowPage(_page);
        _canvasToggle.IsChecked = _settings.ShowCanvas;
        RefreshState();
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
        _stateScreen = null;
        _statePanel = null;
        _pageHost.Content = index switch
        {
            0 => LayoutPage(),
            1 => ScreenPage(),
            2 => TemperatureWidgetPage("cpu", "CPU"),
            3 => TemperatureWidgetPage("gpu", "GPU"),
            4 => GamePage(),
            5 => ColorOnlyPage("mem", "Память", "Цвет полосы ОЗУ и метки карточки. Полоса видеопамяти берёт цвет GPU."),
            6 => DisksPage(),
            7 => NetPage(),
            8 => PlayerPage(),
            9 => ColorOnlyPage("claude", "Claude", "Источника данных Claude пока нет: карточка показывает заготовку без значений."),
            10 => WeatherPage(),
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

    static Border Card(params UIElement[] items)
    {
        var stack = new StackPanel();
        foreach (var item in items) stack.Children.Add(item);

        // первый заголовок карточки не добавляет свой отступ к её полю
        if (stack.Children.Count > 0 && stack.Children[0] is FrameworkElement first)
            first.Margin = new Thickness(first.Margin.Left, 0, first.Margin.Right, first.Margin.Bottom);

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

    // ---- раздел «Раскладка» -----------------------------------------------

    /// <summary>
    /// The places of the screen shown on the canvas, each with its widget and the one that
    /// replaces it while its condition holds. A click on the canvas selects the place here.
    /// </summary>
    UIElement LayoutPage()
    {
        var stack = Stack(Card(
            Ui.Combo("Экран", Layouts.Screens, _screen, Layouts.ScreenTitle, s =>
            {
                if (_rebuildingUi) return;
                ChooseScreen(s);
            }, "Основной экран показан всегда, игровой — пока идёт игра в полноэкранном режиме. Тот же выбор стоит над холстом."),
            Ui.Note("Место выбирается щелчком по карточке на холсте. Виджет «по условию» встаёт на место основного, пока выполнено его условие, остальные карточки не двигаются.")));

        var geometry = Layouts.Geometry(_screen);
        var slots = _settings.PanelLayout[_screen];
        Border? selectedCard = null;

        // Места свёрнуты до строки с названием и тем, что в них стоит; развёрнуто одно,
        // выбранное здесь или на холсте. Длинный список раскрытых мест читался кашей, а
        // прокрутка над ним то и дело попадала в выпадающий список (просьба пользователя 05.12.2026).
        for (int i = 0; i < geometry.Count; i++)
        {
            int index = i;
            var kind = geometry[i];
            var slot = slots[i];
            bool open = i == _selected;

            string Name(string id) => Layouts.Find(id)!.Title + (kind == SlotKind.Small && id is "cpu" or "gpu" ? ", компактный" : kind == SlotKind.Wide && id == "claude" ? ", крупный" : "");
            string summary = Name(slot.Main) + (slot.Trigger.Length > 0 ? " · по условию " + Layouts.Find(slot.Trigger)!.Title : "");

            var head = new DockPanel { Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand };
            var chevron = new TextBlock { Text = open ? "" : "", FontFamily = Ui.IconFont, FontSize = 12, Foreground = Ui.FgDim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(chevron, Dock.Right);
            head.Children.Add(chevron);
            head.Children.Add(new TextBlock
            {
                Foreground = Ui.Fg,
                FontSize = Ui.TextSize,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Inlines =
                {
                    new System.Windows.Documents.Run(Layouts.PlaceTitle(_screen, i)) { FontWeight = FontWeights.SemiBold },
                    new System.Windows.Documents.Run("   " + summary) { Foreground = Ui.FgDim }
                }
            });
            head.MouseLeftButtonUp += (_, _) => SelectSlot(open ? -1 : index, fromCanvas: false);

            var children = new List<UIElement> { head };
            if (open)
            {
                var mains = Layouts.Widgets.Where(w => w.Fits.Contains(kind)).Select(w => w.Id).ToList();
                var triggers = new List<string> { "" };
                triggers.AddRange(Layouts.Widgets.Where(w => w.Condition != null && w.Fits.Contains(kind)).Select(w => w.Id));

                var mainCombo = Ui.Combo("Виджет", mains, slot.Main, Name, id =>
                {
                    if (_rebuildingUi) return;
                    slot.Main = id;
                    LayoutEdited(index);
                });
                if (mainCombo is FrameworkElement m) m.Margin = new Thickness(0, 12, 0, 4);
                children.Add(mainCombo);

                if (triggers.Count > 1)
                    children.Add(Ui.Combo("По условию", triggers, slot.Trigger,
                        id => id.Length == 0 ? "нет" : $"{Layouts.Find(id)!.Title}, когда {Layouts.Find(id)!.Condition}", id =>
                        {
                            if (_rebuildingUi) return;
                            slot.Trigger = id;
                            LayoutEdited(index);
                        }, "Пока условие не выполнено, на месте стоит основной виджет. Как виджет по условию выглядит, показывает галка «По условию» над холстом."));
            }

            var card = Card(children.ToArray());
            if (open)
            {
                card.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
                card.BorderThickness = new Thickness(2);
                selectedCard = card;
            }
            stack.Children.Add(card);
        }

        var scroll = Scroll(stack);
        if (selectedCard != null) Dispatcher.BeginInvoke(() => selectedCard.BringIntoView(), DispatcherPriority.Loaded);
        return scroll;
    }

    void LayoutEdited(int index)
    {
        _selected = index;
        _host.LayoutChanged();
        SyncPreview();
        Touch();
    }

    void ChooseScreen(string screen)
    {
        if (_screen != screen) _selected = -1;
        _screen = screen;
        SyncPreview();
        if (_page == LayoutSection) ShowPage(LayoutSection);
    }

    /// <summary>A place chosen on the canvas or on the page: the page shows it, the canvas outlines it.</summary>
    void SelectSlot(int index, bool fromCanvas)
    {
        _selected = index;
        SyncPreview();
        if (fromCanvas && _page != LayoutSection)
        {
            _rebuildingUi = true;
            _nav.SelectedIndex = LayoutSection;
            Done();
        }
        // страница пересобирается после текущего события мыши, иначе щелчок уходит в уже снятую карточку
        Dispatcher.BeginInvoke(() => ShowPage(LayoutSection), DispatcherPriority.Input);
    }

    void SyncPreview()
    {
        _mainScreenButton.IsChecked = _screen == Layouts.Main;
        _gameScreenButton.IsChecked = _screen == Layouts.Game;
        _host.SetPreview(_screen, _selected, _triggersToggle.IsChecked == true);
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

        _stateScreen = Ui.Value();
        _statePanel = Ui.Value();
        _stateAida = Ui.Value();
        _stateGame = Ui.Value();
        _stateWeather = Ui.Value();
        _stateMedia = Ui.Value();

        var page = Scroll(Stack(
            Card(
                Ui.Header("Экран панели"),
                Ui.Combo("Экран", names, current, Caption, device =>
                {
                    if (_rebuildingUi || device.Length == 0) return;
                    var m = monitors.First(x => x.DeviceName == device);
                    _settings.ScreenModel = m.Model;
                    _settings.ScreenDevice = m.DeviceName;
                    _host.ApplyScreen();
                    RefreshState();
                    Touch();
                }, "Экран запоминается по модели из EDID, поэтому перестановка кабеля между разъёмами видеокарты его не меняет. Если экран отключён, панель скрывается и возвращается, когда он появится снова.")),
            Card(
                Ui.Header("Состояние"),
                Ui.Readout("Панель", _statePanel),
                Ui.Readout("AIDA64", _stateAida, "Значения из общей памяти AIDA64. Если значений нет, AIDA64 не запущена или в её настройках выключена выгрузка: Preferences → Hardware Monitoring → External Applications."),
                Ui.Readout("Игра", _stateGame, "Игрой считается программа на переднем плане, окно которой закрывает весь экран и для которой RivaTuner Statistics Server считает кадры."),
                Ui.Readout("Погода", _stateWeather),
                Ui.Readout("Плеер", _stateMedia, "Трек из системных медиасессий Windows: то же, что показывает всплывающее окно громкости. Виджет плеера по условию выводится, пока музыка играет, и ещё 15 секунд после остановки."))));
        RefreshState();
        return page;
    }

    void ChooseScreenFromTray(MonitorInfo m)
    {
        foreach (var c in new[] { _settings, _saved }) { c.ScreenModel = m.Model; c.ScreenDevice = m.DeviceName; }
        _saved.Save();
        _host.ApplyScreen();
        Log.Write("экран", "выбран из меню значка: " + m.DisplayName);
        if (_page == 1) ShowPage(1);   // раздел «Экран»
        RefreshState();
    }

    /// <summary>The Show/Hide caption and the readouts of the screen page, refreshed by the timer.</summary>
    void RefreshState()
    {
        var screen = _host.Screen;
        _toggle.Content = _settings.PanelShown ? "Скрыть" : "Показать";
        _toggle.IsEnabled = screen != null;

        if (_statePanel != null)
        {
            _statePanel!.Text = screen == null ? "экран не подключён" : _settings.PanelShown ? "показана на " + screen.DisplayName : "скрыта";
            _stateAida!.Text = _host.AidaCount > 0 ? $"{_host.AidaCount} значений" : "нет данных";
            _stateGame!.Text = _host.GameName ?? "нет";
            _stateWeather!.Text = _host.WeatherStatus;
            var track = _host.Track;
            _stateMedia!.Text = track == null ? "ничего не играет" : $"{track.App}: {track.Artist} — {track.Title}" + (track.Playing ? "" : " (пауза)");
        }
        if (_weatherNow != null) _weatherNow.Text = _host.WeatherStatus;
    }

    // ---- разделы виджетов -------------------------------------------------

    /// <summary>A widget setting changed: the panel and the canvas redraw at once, Apply saves it.</summary>
    void WidgetEdited()
    {
        _host.LayoutChanged();
        Touch();
    }

    public sealed record Swatch(string Name, Brush Brush);

    static readonly DataTemplate SwatchTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
        "<StackPanel Orientation='Horizontal'>" +
        "<Border Width='14' Height='14' CornerRadius='4' Margin='0,0,10,0' VerticalAlignment='Center' Background='{Binding Brush}'/>" +
        "<TextBlock Text='{Binding Name}' VerticalAlignment='Center'/>" +
        "</StackPanel></DataTemplate>");

    /// <summary>
    /// The accent colour of a widget, chosen from the palette, with a swatch beside each name:
    /// a colour named in words only is a guess.
    /// </summary>
    UIElement ColorPicker(string id, string? help = null)
    {
        string current = WidgetOptions.Color(_settings, id);

        // Пункты — данные с шаблоном, а не готовые элементы: элемент в поле выбранного Fluent
        // ставит по центру, а шаблон данных — по левому краю, как обычный текст.
        var box = new ComboBox { Margin = new Thickness(0, 2, 0, 0), ItemTemplate = SwatchTemplate };
        int selected = -1;
        foreach (var (name, hex) in WidgetOptions.Palette)
        {
            box.Items.Add(new Swatch(name, new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex))));
            if (string.Equals(hex, current, StringComparison.OrdinalIgnoreCase)) selected = box.Items.Count - 1;
        }
        box.SelectedIndex = selected;

        int shown = selected;
        box.SelectionChanged += (_, _) =>
        {
            if (_rebuildingUi || box.SelectedIndex < 0 || box.SelectedIndex == shown) return;
            shown = box.SelectedIndex;
            WidgetOptions.Edit(_settings, id).Color = WidgetOptions.Palette[box.SelectedIndex].Hex;
            WidgetEdited();
        };
        return Ui.Labeled("Цвет", box, help ?? "Цвет метки, кольца, полос и графика карточки. Текст на панели остаётся белым.");
    }

    UIElement ColorOnlyPage(string id, string title, string note) =>
        Scroll(Stack(Card(Ui.Header(title), ColorPicker(id), Ui.Note(note))));

    /// <summary>CPU and GPU: colour, what the chart shows, and the temperature at which the ring turns yellow.</summary>
    UIElement TemperatureWidgetPage(string id, string title)
    {
        var charts = new[] { "load", "temp" };
        return Scroll(Stack(Card(
            Ui.Header(title),
            ColorPicker(id),
            Ui.Combo("График в большой карточке", charts, WidgetOptions.Chart(_settings, id),
                     c => c == "temp" ? "Температура" : "Загрузка", c =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, id).Chart = c;
                WidgetEdited();
            }, "Компактная карточка на игровом экране всегда показывает температуру."),
            Ui.Slider("Порог «горячо»", WidgetOptions.Warn(_settings, id), 60, 100, 1, v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, id).Warn = v;
                WidgetEdited();
            }, " °C", "С этой температуры кольцо становится жёлтым. Цифры остаются белыми: красный и жёлтый текст на тёмном фоне читается хуже."),
            Ui.Check(id == "cpu" ? "Температура CCD под основной" : "Горячая точка под основной температурой",
                     WidgetOptions.ShowSecondary(_settings, id), v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, id).HideSecondary = !v;
                WidgetEdited();
            }),
            Ui.Check("Модель в заголовке карточки", WidgetOptions.ShowModel(_settings, id), v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, id).HideModel = !v;
                WidgetEdited();
            }))));
    }

    /// <summary>The game card: colour, which chart, and how the top of its scale is set.</summary>
    UIElement GamePage()
    {
        bool fps = WidgetOptions.Chart(_settings, "fps") == "fps";
        bool dynamic = WidgetOptions.DynamicScale(_settings);

        var items = new List<UIElement>
        {
            Ui.Header("Игра"),
            ColorPicker("fps", "Цвет графика."),
            Ui.Combo("График", new[] { "ft", "fps" }, fps ? "fps" : "ft",
                     c => c == "fps" ? "FPS за 5 минут" : "Время кадра за 30 секунд", c =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, "fps").Chart = c;
                WidgetEdited();
                ShowPage(_page);   // ползунок верха шкалы свой у каждого графика
            }, "Время кадра показывает каждый фриз отдельным пиком. FPS за несколько минут показывает, как держится частота кадров в целом."),
            Ui.Check("Шкала по наибольшему значению", dynamic, v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, "fps").DynamicScale = v;
                WidgetEdited();
                ShowPage(_page);
            }, "Верх шкалы подстраивается под наибольшее значение на графике. Без галки верх задаётся ползунком ниже, и график разных игр сравним между собой.")
        };

        if (!dynamic)
            items.Add(fps
                ? Ui.Slider("Верх шкалы FPS", WidgetOptions.FpsMax(_settings), 30, 360, 5, v =>
                  {
                      if (_rebuildingUi) return;
                      WidgetOptions.Edit(_settings, "fps").FpsMax = v;
                      WidgetEdited();
                  }, "", "Обычно ставится частота обновления монитора: выше неё кадры всё равно не видны.")
                : Ui.Slider("Верх шкалы времени кадра", WidgetOptions.FrameMax(_settings), 20, 100, 5, v =>
                  {
                      if (_rebuildingUi) return;
                      WidgetOptions.Edit(_settings, "fps").FrameMax = v;
                      WidgetEdited();
                  }, " мс", "Кадры дольше этого значения упираются в верх графика. При 40 мс видны фризы до 25 кадров в секунду; на слабой игре шкалу стоит поднять."));

        return Scroll(Stack(Card(items.ToArray())));
    }

    UIElement NetPage() => Scroll(Stack(Card(
        Ui.Header("Сеть"),
        ColorPicker("net", "Цвет приёма на графике и метки карточки. Отдача рисуется серым."),
        Ui.Text("Адрес для пинга", _settings.PingHost, v =>
        {
            if (_rebuildingUi) return;
            _settings.PingHost = v.Trim();
            Touch();
        }, "Пинг до этого адреса раз в 2 секунды показывается в заголовке карточки. Пустое поле выключает пинг: это пакеты, уходящие с машины, и без спроса они не отправляются. Подойдёт адрес роутера или, например, 1.1.1.1."),
        Ui.Slider("Порог трафика для условия", _settings.NetTriggerMBps, 0.5, 50, 0.5, v =>
        {
            if (_rebuildingUi) return;
            _settings.NetTriggerMBps = v;
            Touch();
        }, " МБ/с", "Сеть как виджет «по условию» выходит на своё место, когда приём и отдача вместе дольше 3 секунд выше порога, и держится 10 секунд после спада."),
        Ui.Note("Скорость берётся из AIDA64 по первому сетевому адаптеру."))));

    UIElement PlayerPage() => Scroll(Stack(Card(
        Ui.Header("Плеер"),
        ColorPicker("player", "Цвет полосы позиции трека."),
        Ui.Slider("Держать после остановки", WidgetOptions.Hold(_settings), 1, 60, 1, v =>
        {
            if (_rebuildingUi) return;
            WidgetOptions.Edit(_settings, "player").Hold = (int)v;
            Touch();
        }, " с", "Сколько плеер как виджет «по условию» остаётся на месте после паузы или остановки. Короткая задержка убирает карточку при переключении трека, длинная держит её на паузе."),
        Ui.Check("Эквалайзер на фоне карточки", WidgetOptions.Equalizer(_settings), v =>
        {
            if (_rebuildingUi) return;
            WidgetOptions.Edit(_settings, "player").HideEqualizer = !v;
            WidgetEdited();
        }, "Полупрозрачный спектр звука за названием трека, пока музыка играет. Звук снимается только в это время."),
        Ui.Check("Пятно цвета обложки на фоне", WidgetOptions.Spot(_settings), v =>
        {
            if (_rebuildingUi) return;
            WidgetOptions.Edit(_settings, "player").HideSpot = !v;
            WidgetEdited();
        }, "Пока музыка играет, за карточкой плеера светится пятно в цвет обложки и пульсирует в такт басам. Без эквалайзера пульсирует медленно и ровно."))));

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

        var stack = Stack(Card(Ui.Header("Диски"), ColorPicker("disks", "Цвет полос заполнения и метки карточки."), Ui.Note("На панели помещаются четыре диска. Температура берётся из AIDA64: датчик подбирается по модели диска, а одинаковые модели различаются по порядку, поэтому здесь его можно выбрать вручную.")));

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

        var look = Card(
            Ui.Header("Оформление"),
            Ui.Check("Свечение колец и полос", _settings.Glow, v =>
            {
                if (_rebuildingUi) return;
                _settings.Glow = v;
                WidgetEdited();
            }, "Мягкий ореол цвета виджета вокруг колец температуры и лимитов и вокруг полос."));

        var about = Card(
            Ui.Header("О программе"),
            Ui.Readout("Версия", Ui.Value(Version)),
            Ui.Caption("Настройки и журнал"),
            Ui.PathLink(Path.Combine(Config.Folder, "config.json")),
            Ui.PathLink(Path.Combine(Config.Folder, "MonitoringDisplay.log")));

        return Scroll(Stack(behaviour, look, about));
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
        _host.LayoutChanged();
        if (cityChanged) { _weatherDelay.Stop(); _host.RestartWeather(); }

        RebuildSections();
        SyncPreview();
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
        RefreshState();
    }

    // ---- состояние --------------------------------------------------------

    void OnTick()
    {
        RefreshState();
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

    /// <summary>The left column: the wider of the section list and the title beside the logo.</summary>
    double LeftColumnWidth()
    {
        _rail.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _titleName.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Max(_rail.DesiredSize.Width, _titleName.DesiredSize.Width);
    }

    /// <summary>
    /// Shows or hides the canvas. Without it the window narrows to the rail and the page; the
    /// narrow width is computed and assigned, not left to SizeToContent (Docs/Интерфейс.md,
    /// «Ширина окна при скрытой наглядной части»). The wide width is remembered at the moment
    /// of hiding, so the window comes back to it.
    /// </summary>
    void ApplyCanvasVisibility()
    {
        bool show = _settings.ShowCanvas;
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _canvasHost.Visibility = visibility;
        _canvasTools.Visibility = visibility;
        _canvasColumn.Width = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

        double narrow = LeftColumnWidth() + PageWidth;
        if (!show)
        {
            if (_wideWidth == null && ActualWidth > narrow + 50) _wideWidth = ActualWidth;
            MinWidth = 0;
            MaxWidth = double.PositiveInfinity;
            Width = narrow;
            MinWidth = MaxWidth = narrow;
        }
        else
        {
            MaxWidth = double.PositiveInfinity;
            MinWidth = narrow + CanvasMinWidth;
            Width = Math.Max(MinWidth, _wideWidth ?? _settings.WindowWidth);
            _wideWidth = null;
        }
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

        // в узком виде запоминается широкая ширина: окно вернётся к ней вместе с холстом
        double width = _settings.ShowCanvas ? bounds.Width : _wideWidth ?? _settings.WindowWidth;
        foreach (var s in new[] { _settings, _saved })
        {
            s.WindowLeft = bounds.Left;
            s.WindowTop = bounds.Top;
            s.WindowWidth = width;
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

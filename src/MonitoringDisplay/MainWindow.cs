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

using MonitoringDisplay.Plugins;
using MonitoringDisplay.Text;
using static MonitoringDisplay.Text.Loc;
using Directory = System.IO.Directory;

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

    const int PanelSection = 0;
    const int LayoutSection = 1;
    const int WidgetSection = 2;
    const int CpuSection = 3;
    const int GpuSection = 4;
    const int BatterySection = 13;   // последний из вложенных в «Виджеты», первый — CPU
    const int PluginSection = 14;
    // выше 120 % крупный текст уже не помещается в карточки (проверка пользователя 11.12.2026)
    const double ZoomMax = 120;
    // раздел на каждый виджет панели, между общими «Панель», «Раскладки», «Виджеты», «Погода», «Заряд» и «Общее»
    static readonly string[] Sections =
        { "nav.panel", "nav.layout", "nav.widgets", "nav.cpu", "nav.gpu", "nav.game", "nav.mem", "nav.disks", "nav.net", "nav.procs", "nav.player", "nav.claude", "nav.weather", "nav.bats", "nav.plugins", "nav.general" };
    static readonly string[] Glyphs =
        { "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "" };

    readonly Config _settings;
    Config _saved;
    readonly Host _host;
    readonly bool _sandbox;
    readonly Tray? _tray;
    readonly DispatcherTimer _ui = new() { Interval = TimeSpan.FromSeconds(1) };

    DockPanel _root = null!;
    ListBox _nav = null!;
    DockPanel _rail = null!;
    StackPanel _titleName = null!;
    ContentControl _pageHost = null!;
    Border _dirtyBar = null!;
    TextBlock _status = null!, _aidaStatus = null!, _aidaTip = null!;
    Button _toggle = null!;
    CheckBox _canvasToggle = null!, _numbersToggle = null!;
    StackPanel _canvasTools = null!;
    CheckBox _triggersToggle = null!;
    ColumnDefinition _canvasColumn = null!;
    Grid _canvasHost = null!;
    PanelView _canvas = null!;
    TextBlock? _stateGame, _stateMedia, _weatherNow, _stateSessions, _stateLimits;
    TextBlock _dirtyText = null!;
    Button _applyButton = null!, _cancelButton = null!;

    string _screen = Layouts.Main;   // id раскладки на холсте и на странице
    int _selected = -1;
    double? _wideWidth;

    bool _rebuildingUi;
    int _page;
    bool _reallyClosing;
    long _holdUntil;

    public event Action? ExitRequested;

    /// <summary>Layout and place the widget page opens on, from <c>--place game:0</c> of a test run.</summary>
    public static (string Screen, int Index)? StartPlace { get; set; }

    public MainWindow(Config settings, Host host, bool sandbox, int startPage, bool startMinimized)
    {
        _settings = settings;
        _host = host;
        _sandbox = sandbox;
        FindPluginPages();
        _page = Math.Clamp(startPage, 0, Sections.Length + _pluginPages.Count - 1);
        if (StartPlace is { } place && Layouts.Variant(settings, place.Screen) != null)
        {
            _screen = place.Screen;
            _selected = place.Index;
            _layoutOpen = true;
        }

        // Галка автозапуска показывает запись в Run, а не флаг в файле. Читается до снимка,
        // иначе окно сразу считало бы настройки изменёнными (Docs/Интерфейс.md, «Автозапуск»).
        _settings.Autostart = Autostart.Enabled;
        _saved = _settings.Clone();

        Title = "MonitoringDisplay" + (sandbox ? " — sandbox" : "");
        // кадры из ico, а не один рисунок 32: на 175 % панель задач берёт значок крупнее
        // (Docs/Интерфейс.md, «Значок окна»)
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Icon.ico"));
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
            foreach (var c in new[] { _settings, _saved })
            {
                c.ScreenModel = m.Model;
                c.ScreenDevice = m.DeviceName;
                // основной экран находится сам, только когда он единственный: панель на весь экран
                // закрыла бы рабочий стол, поэтому она начинает окном
                if (m.IsPrimary) c.PanelFullscreen = false;
            }
            _saved.Save();
        };
        _host.SlotClicked += i => Dispatcher.BeginInvoke(() => SelectSlot(i, fromCanvas: true));
        _host.PanelResized += () => Dispatcher.BeginInvoke(OnPanelPlaced);
        // место окна панели, как геометрия этого окна, пишется сразу, мимо «Применить»
        _host.PanelMoved += (x, y) =>
        {
            foreach (var c in new[] { _settings, _saved }) { c.PanelX = x; c.PanelY = y; }
            _saved.Save();
        };

        _canvas = _host.CreatePreview();
        SetupChrome();
        Content = BuildLayout();
        Ui.WatchTheme(this);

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
            _host.WindowUp();

            // после панели и без ожидания: медленный ответ GitHub не должен задерживать запуск
            if (_settings.CheckUpdates || InstallWithoutAsking) _ = AnnounceUpdateAsync();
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
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 8, 12, 8)));
        itemStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 1)));
        _nav.ItemContainerStyle = itemStyle;
        // пункты отступают от полосы прокрутки, только пока она видна; место под неё в ширине есть всегда
        _nav.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
            _nav.Padding = new Thickness(0, 0, e.ExtentHeight > e.ViewportHeight ? CardGutter : 0, 0)));
        _nav.SelectionChanged += (_, _) =>
        {
            if (_rebuildingUi) return;
            if (_nav.SelectedItem is not ListBoxItem { Tag: int page }) return;
            if (page == WidgetSection || Nested(page)) UnfoldWidgets(true);
            ShowPage(page);
        };

        _rail = new DockPanel { Margin = new Thickness(6, 12, 6, 12) };
        _rail.Children.Add(_nav);
        Grid.SetRow(_rail, 1);
        grid.Children.Add(_rail);

        // ---- по центру новая версия, страница и полоса несохранённого
        var page = new Grid { Margin = new Thickness(0, 12, 12, 12) };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _updateCard = BuildUpdateCard();
        page.Children.Add(_updateCard);
        _pageHost = new ContentControl();
        Grid.SetRow(_pageHost, 1);
        page.Children.Add(_pageHost);
        _dirtyBar = BuildDirtyBar();
        Grid.SetRow(_dirtyBar, 2);
        page.Children.Add(_dirtyBar);
        Grid.SetRow(page, 1);
        Grid.SetColumn(page, 1);
        grid.Children.Add(page);

        // ---- справа холст: копия панели с пропорциями экрана 16:9
        _canvasHost = new Grid { Margin = new Thickness(0, 12, 12, 12) };
        PrepareCanvas();
        _canvasHost.Children.Add(_canvas);
        _host.PreviewRecreated += view =>
        {
            // браузер холста умер: новый холст встаёт на место прежнего, тот Host закрывает сам
            _canvasHost.Children.Remove(_canvas);
            _canvas = view;
            PrepareCanvas();
            _canvasHost.Children.Add(_canvas);
            FitCanvas();
        };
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
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _aidaTip = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
        _aidaStatus = new TextBlock
        {
            Foreground = Ui.FgDim,
            FontSize = Ui.TextSize,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 0, 0, 0),
            ToolTip = _aidaTip
        };
        var statusBar = new DockPanel { Margin = new Thickness(12, 0, 12, 8) };
        DockPanel.SetDock(_aidaStatus, Dock.Right);
        statusBar.Children.Add(_aidaStatus);
        statusBar.Children.Add(_status);

        _root = new DockPanel();
        DockPanel.SetDock(statusBar, Dock.Bottom);
        _root.Children.Add(statusBar);
        _root.Children.Add(grid);
        return _root;
    }

    /// <summary>The panel on screen: one button whose caption follows the state, and the canvas switch.</summary>
    FrameworkElement BuildTitleActions()
    {
        _toggle = Ui.Btn(T("title.hide"), TogglePanel, accent: true);
        _toggle.Margin = new Thickness(0);
        _toggle.MinWidth = 96;   // одна ширина на обе подписи, чтобы флажок рядом не сдвигался

        _canvasToggle = (CheckBox)Ui.Check(T("title.canvas"), _settings.ShowCanvas, v =>
        {
            if (_rebuildingUi) return;
            _settings.ShowCanvas = _saved.ShowCanvas = v;
            _saved.Save();
            ApplyCanvasVisibility();
        });
        _canvasToggle.Margin = new Thickness(16, 0, 0, 0);

        // номера мест поверх карточек холста: по ним места ищутся в списке раскладки
        _numbersToggle = (CheckBox)Ui.Check(T("title.numbers"), _settings.ShowPlaceNumbers, v =>
        {
            if (_rebuildingUi) return;
            _settings.ShowPlaceNumbers = _saved.ShowPlaceNumbers = v;
            _saved.Save();
            SyncPreview();
        });
        _numbersToggle.Margin = new Thickness(16, 0, 0, 0);

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(_toggle);
        row.Children.Add(_canvasToggle);
        row.Children.Add(_numbersToggle);

        // заголовок перетаскивает окно везде, кроме помеченного; признак наследуется
        WindowChrome.SetIsHitTestVisibleInChrome(row, true);
        Grid.SetColumn(row, 1);
        return row;
    }

    /// <summary>Over the canvas: which layout it shows, and whether conditional widgets are shown as if their condition held.</summary>
    StackPanel BuildCanvasTools()
    {
        _triggersToggle = (CheckBox)Ui.Check(T("canvas.triggers"), false, v => SyncPreview());
        _triggersToggle.Margin = new Thickness(12, 0, 0, 0);
        _triggersToggle.ToolTip = T("canvas.triggers.note");

        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, _captionWidth + CaptionGap, 0)
        };
        tools.Children.Add(BuildLayoutPicker());
        tools.Children.Add(_triggersToggle);
        WindowChrome.SetIsHitTestVisibleInChrome(tools, true);
        return tools;
    }

    Border BuildDirtyBar()
    {
        var text = _dirtyText = new TextBlock
        {
            Text = T("bar.dirty"),
            Foreground = Ui.Warn,
            FontSize = Ui.TextSize,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var apply = _applyButton = Ui.Btn(T("bar.apply"), ApplySettings, accent: true);
        var cancel = _cancelButton = Ui.Btn(T("bar.cancel"), CancelSettings);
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
    /// Sizes the canvas copy to the panel's proportions inside the column. WebView2 draws in a
    /// window of its own and cannot be scaled by WPF, so it gets the size itself.
    /// </summary>
    void PrepareCanvas()
    {
        _canvas.Corners = TryFindResource("CardCorner") is CornerRadius corner ? corner.TopLeft : 8;
        _canvas.HorizontalAlignment = HorizontalAlignment.Center;
        _canvas.VerticalAlignment = VerticalAlignment.Top;
        _canvas.Visibility = WindowState == WindowState.Minimized ? Visibility.Hidden : Visibility.Visible;
    }

    void FitCanvas()
    {
        double w = _canvasHost.ActualWidth, h = _canvasHost.ActualHeight;
        if (w < 10 || h < 10) return;
        double ratio = _host.PanelRatio;
        double cw = Math.Min(w, h * ratio);
        _canvas.Width = Math.Floor(cw);
        _canvas.Height = Math.Floor(cw / ratio);
    }

    /// <summary>The aspect the panel has, the one «auto» gives and the screen: what the shown page was built for.</summary>
    (string Aspect, string Auto, string Screen) _builtForm;

    (string Aspect, string Auto, string Screen) Form =>
        (_host.Aspect.Id, Layouts.Resolve(Layouts.Auto, _host.ScreenRatio).Id, _host.Screen?.DeviceName ?? "");

    /// <summary>
    /// The panel went to another screen or the screen was rotated: the aspect «auto» picks may be
    /// another one now, and with it the grids. The page showing them is built anew.
    /// </summary>
    void OnPanelPlaced()
    {
        FitCanvas();
        KeepAbovePanel();
        if (!IsLoaded || _builtForm == Form) return;

        bool otherGrids = _builtForm.Aspect != Form.Aspect;
        _builtForm = Form;
        if (otherGrids)
        {
            _selected = -1;
            SyncPreview();
        }
        // не раньше конца события списка: страница могла перестраиваться из-за выбора экрана в ней
        if (_page is PanelSection or WidgetSection) Dispatcher.BeginInvoke(() => ShowPage(_page), DispatcherPriority.Input);
    }

    bool _abovePanel;

    /// <summary>
    /// A full-screen panel is topmost and would cover this window on its own screen, together
    /// with the button that hides the panel. So on that screen the window is topmost too.
    /// </summary>
    void KeepAbovePanel()
    {
        if (_sandbox || _hwnd == IntPtr.Zero) return;
        const uint Keep = Native.SWP_NOACTIVATE | Native.SWP_NOMOVE | Native.SWP_NOSIZE;

        bool needed = IsVisible && WindowState != WindowState.Minimized && _settings.PanelFullscreen
                      && _host.PanelOnScreen && Native.ScreenOf(_hwnd) == _host.Screen!.Handle;
        if (needed && (!_abovePanel || Native.IsAbove(_host.PanelHandle, _hwnd)))
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Keep);
        else if (!needed && _abovePanel)
            Native.SetWindowPos(_hwnd, Native.HWND_NOTOPMOST, 0, 0, 0, 0, Keep);
        _abovePanel = needed;
    }

    /// <summary>
    /// Captions of the window frame, built once: the title bar, the canvas tools and the unsaved
    /// bar. Page rebuilds do not reach them, so a change of language renames them here
    /// (Docs/Локализация.md, «Перестроение страницы при смене языка»).
    /// </summary>
    void RetitleChrome()
    {
        _canvasToggle.Content = T("title.canvas");
        _numbersToggle.Content = T("title.numbers");
        _triggersToggle.Content = T("canvas.triggers");
        _triggersToggle.ToolTip = T("canvas.triggers.note");
        _layoutPicker.ToolTip = T("canvas.layout.note");
        FillLayoutPicker();
        _dirtyText.Text = T("bar.dirty");
        _applyButton.Content = T("bar.apply");
        _cancelButton.Content = T("bar.cancel");
        RefreshState();
    }

    /// <summary>
    /// The program's language changed: strings are read anew, the frame renamed, the pages
    /// rebuilt, and the narrow width measured again, since the longest section caption is
    /// another one now.
    /// </summary>
    void ApplyLanguage()
    {
        Loc.Load(_settings.Language);
        RetitleChrome();
        _host.PanelLanguageChanged();   // погода и дата на панели идут на языке программы
        _host.PluginsChanged();   // названия и тексты плагинов тоже; до меню, в нём их разделы
        RebuildSections();
        ApplyCanvasVisibility();
    }

    // ---- разделы ----------------------------------------------------------

    void RebuildSections()
    {
        _rebuildingUi = true;
        _nav.Items.Clear();

        // плагин мог пропасть или сменить место в списке: открытым остаётся его раздел, а не номер
        string? open = _page >= Sections.Length ? _pluginPages.ElementAtOrDefault(_page - Sections.Length)?.Id : null;
        FindPluginPages();
        if (_page >= Sections.Length)
        {
            int at = _pluginPages.FindIndex(p => p.Id == open);
            _page = at < 0 ? PluginSection : Sections.Length + at;
        }

        foreach (int i in Enumerable.Range(0, PluginSection).Concat(Enumerable.Range(Sections.Length, _pluginPages.Count)).Concat(Enumerable.Range(PluginSection, Sections.Length - PluginSection)))
        {
            bool plugin = i >= Sections.Length;
            // разделы виджетов вложены в «Виджеты»: пункты того же списка с отступом, номер раздела остаётся номером пункта
            var row = new DockPanel { Margin = new Thickness(Nested(i) ? 16 : 0, 0, 0, 0) };
            if (i == WidgetSection) row.Children.Add(BuildWidgetsFold());
            row.Children.Add(new TextBlock { Text = Glyphs[plugin ? PluginSection : i], FontFamily = Ui.IconFont, FontSize = 16, Foreground = Ui.Fg, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = plugin ? _pluginPages[i - Sections.Length].Name : T(Sections[i]), FontSize = Ui.TextSize, Foreground = Ui.Fg, Margin = new Thickness(12, 0, 0, 0), MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            _nav.Items.Add(new ListBoxItem { Tag = i, Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        // ширина меряется с раскрытыми разделами, чтобы сворачивание не сдвигало страницу
        // и с местом под полосу прокрутки, которая появляется в невысоком окне
        _nav.MinWidth = 0;
        var padding = _nav.Padding;
        _nav.Padding = new Thickness(0);
        _nav.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _nav.MinWidth = _nav.DesiredSize.Width + CardGutter;
        _nav.Padding = padding;   // ScrollChanged не придёт, если размеры списка останутся прежними
        UnfoldWidgets(_widgetsOpen || _page == WidgetSection || Nested(_page));
        SelectSection(_page);
        ShowPage(_page);
        _canvasToggle.IsChecked = _settings.ShowCanvas;
        _numbersToggle.IsChecked = _settings.ShowPlaceNumbers;
        RefreshState();
        Done();
    }

    bool _widgetsOpen;
    TextBlock _widgetsFold = null!;

    static bool Nested(int section) => section is > WidgetSection and <= BatterySection || section >= Sections.Length;

    sealed record PluginPageInfo(string Id, string Name, PluginHost.Entry Entry, IPanelPlugin Plugin);

    /// <summary>
    /// Running plugins that have something to set up. Their sections are numbered after the
    /// program's own ones, so those keep their numbers, and stand last under «Widgets».
    /// </summary>
    List<PluginPageInfo> _pluginPages = new();

    void FindPluginPages() => _pluginPages = _host.Plugins.Entries
        .SelectMany(e => e.Plugins.Select(p => PluginHost.Safe(e, () => p.Widgets.Count + p.Options.Count > 0 ? new PluginPageInfo(p.Id, p.Name, e, p) : null, null)))
        .OfType<PluginPageInfo>().ToList();

    /// <summary>Selects a section in the menu; the menu shows its page unless it is being rebuilt.</summary>
    void SelectSection(int section) => _nav.SelectedItem = _nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is int n && n == section);

    /// <summary>The arrow at the «Widgets» section. It folds the sections of the single widgets without opening a page.</summary>
    TextBlock BuildWidgetsFold()
    {
        _widgetsFold = new TextBlock
        {
            FontFamily = Ui.IconFont,
            FontSize = 12,
            Foreground = Ui.FgDim,
            Background = Brushes.Transparent,
            Padding = new Thickness(8, 4, 0, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(_widgetsFold, Dock.Right);
        _widgetsFold.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;   // иначе щелчок выберет раздел
            bool open = !_widgetsOpen;
            // открытый раздел виджета не прячется: страница переходит к «Виджетам»
            if (!open && Nested(_page)) SelectSection(WidgetSection);
            UnfoldWidgets(open);
        };
        return _widgetsFold;
    }

    void UnfoldWidgets(bool open)
    {
        _widgetsOpen = open;
        _widgetsFold.Text = open ? "\uE70E" : "\uE70D";
        foreach (var item in _nav.Items.OfType<ListBoxItem>())
            if (item.Tag is int section && Nested(section)) item.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Drops the rebuild flag once the layout has settled: controls raise change events on entering the tree.</summary>
    void Done() => Dispatcher.BeginInvoke(new Action(() => _rebuildingUi = false), DispatcherPriority.ApplicationIdle);

    void ShowPage(int index)
    {
        // перемещение панели включается на одну расстановку и с уходом из раздела выключается
        if (index != PanelSection && _host.MoveMode) _host.MoveMode = false;
        _page = index;
        _builtForm = Form;
        bool was = _rebuildingUi;
        _rebuildingUi = true;
        _deviceSet = null;
        _warnFor = null;
        _builtWithAida = _host.AidaCount > 0;
        _weatherNow = _stateGame = _stateMedia = _stateSessions = _stateLimits = null;
        _pageHost.Content = index switch
        {
            PanelSection => PanelPage(),
            LayoutSection => LayoutsPage(),
            WidgetSection => WidgetsPage(),
            CpuSection => TemperatureWidgetPage("cpu", "CPU"),
            GpuSection => TemperatureWidgetPage("gpu", "GPU"),
            5 => GamePage(),
            6 => MemPage(),
            7 => DisksPage(),
            8 => NetPage(),
            9 => ProcsPage(),
            10 => PlayerPage(),
            11 => ClaudePage(),
            12 => WeatherPage(),
            BatterySection => BatteryPage(),
            PluginSection => PluginsPage(),
            _ when index >= Sections.Length => PluginPage(_pluginPages[index - Sections.Length]),
            _ => GeneralPage()
        };
        RefreshState();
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

    // ---- раздел «Виджеты» -------------------------------------------------

    /// <summary>
    /// The grid and the places of the layout shown on the canvas, each with its widget and the one that
    /// replaces it while its condition holds. A click on the canvas selects the place here.
    /// </summary>
    UIElement WidgetsPage()
    {
        var aspect = _host.Aspect;
        var grid = Layouts.GridFor(_settings, aspect, _screen);

        // текущая сетка картинкой и кнопка окна со всеми сетками соотношения: в выпадающем
        // списке были бы только их названия
        var picture = GridPreview.Draw(aspect, grid, Layouts.HeaderHeight(_settings, aspect.Header), GridPreview.Width(aspect, 48000), captions: true);
        picture.HorizontalAlignment = HorizontalAlignment.Left;
        picture.Margin = new Thickness(0, 4, 0, 8);
        picture.ToolTip = grid.Title;
        var choose = Ui.Btn(T("layout.grid.choose"), () =>
        {
            var dialog = new GridPickerDialog(aspect, Layouts.HeaderHeight(_settings, aspect.Header), grid.Id, Layouts.VariantTitle(_settings, _screen), this);
            if (dialog.ShowDialog() != true || dialog.Result is not { } id || id == grid.Id) return;
            Layouts.ChooseGrid(_settings, aspect, _screen, id);
            _selected = -1;
            FormEdited();
        });
        choose.Margin = new Thickness(0);
        var gridBlock = new StackPanel();
        gridBlock.Children.Add(picture);
        gridBlock.Children.Add(choose);

        var stack = Stack(
            Card(
                Ui.Combo(T("layout.screen"), _settings.PanelVariants.Select(l => l.Id).ToList(), _screen, id => Layouts.VariantTitle(_settings, id), s =>
                {
                    if (_rebuildingUi) return;
                    ChooseScreen(s);
                }, T("layout.screen.note")),
                Ui.Labeled(T("layout.grid"), gridBlock, T("layout.grid.note"))));

        var slots = Layouts.Slots(_settings, aspect, _screen);
        Border? selectedCard = null;

        // Места свёрнуты до строки с названием и тем, что в них стоит; развёрнуто одно,
        // выбранное здесь или на холсте. Длинный список раскрытых мест читался кашей, а
        // прокрутка над ним то и дело попадала в выпадающий список (просьба пользователя 05.12.2026).
        for (int i = 0; i < grid.Places.Length; i++)
        {
            int index = i;
            var place = grid.Places[i];
            var kind = place.Kind;
            var slot = slots[i];
            bool open = i == _selected;

            static string Name(string id) => Layouts.WidgetTitle(id);
            string summary = slot.Triggers.Count > 0
                ? T("layout.summary", Name(slot.Main), string.Join(", ", slot.Triggers.Select(Name)))
                : Name(slot.Main);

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
                    new System.Windows.Documents.Run(Layouts.PlaceTitle(i)) { FontWeight = FontWeights.SemiBold },
                    new System.Windows.Documents.Run("   " + summary) { Foreground = Ui.FgDim }
                }
            });
            head.MouseLeftButtonUp += (_, _) => SelectSlot(open ? -1 : index, fromCanvas: false);

            var children = new List<UIElement> { head };
            if (open)
            {
                var mains = Layouts.Widgets.Where(w => w.Fits.Contains(kind)).Select(w => w.Id).ToList();
                if (!mains.Contains(slot.Main)) mains.Add(slot.Main);   // его плагин выключен
                var triggerKind = Layouts.TriggerKind(place);
                var candidates = Layouts.Widgets.Where(w => w.HasCondition && triggerKind is { } tk && w.Fits.Contains(tk)).Select(w => w.Id).ToList();

                var mainCombo = Ui.Combo(T("layout.widget"), mains, slot.Main, Name, id =>
                {
                    if (_rebuildingUi) return;
                    slot.Main = id;
                    slot.Triggers.Remove(id);
                    Layouts.Store(_settings, aspect, _screen, slots);
                    LayoutEdited(index);
                    // списки по условию зависят от основного виджета; страница пересобирается после события списка
                    Dispatcher.BeginInvoke(() => ShowPage(_page), DispatcherPriority.Input);
                });
                if (mainCombo is FrameworkElement m) m.Margin = new Thickness(0, 12, 0, 4);
                children.Add(mainCombo);

                // Виджеты по условию по порядку приоритета: следующий список появляется, когда
                // выбран предыдущий; в каждом нет основного виджета и уже выбранных выше и ниже.
                for (int k = 0; k <= slot.Triggers.Count && k < SlotConfig.MaxTriggers; k++)
                {
                    int at = k;
                    string current = at < slot.Triggers.Count ? slot.Triggers[at] : "";
                    var items = new List<string> { "" };
                    items.AddRange(candidates.Where(id => id != slot.Main && (id == current || !slot.Triggers.Contains(id))));
                    if (!items.Contains(current)) items.Add(current);   // его плагин выключен
                    if (items.Count == 1) break;
                    string label = at == 0 ? T("layout.trigger") : T("layout.trigger.next", at + 1);
                    string note = at > 0 ? T("layout.trigger.order") : kind == SlotKind.Full ? T("layout.trigger.split") : T("layout.trigger.note");
                    children.Add(Ui.Combo(label, items, current,
                        id => id.Length == 0 ? T("layout.trigger.none")
                            : id == "disks" && triggerKind == SlotKind.Small && WidgetOptions.DisksMini(_settings) != "load" ? T("layout.trigger.disks", Name(id))
                            : Layouts.Find(id) is { } w ? T("layout.trigger.item", w.Title, w.Condition) : Name(id), id =>
                        {
                            if (_rebuildingUi || id == current) return;
                            if (id.Length == 0) slot.Triggers.RemoveAt(at);
                            else if (at < slot.Triggers.Count) slot.Triggers[at] = id;
                            else slot.Triggers.Add(id);
                            Layouts.Store(_settings, aspect, _screen, slots);
                            LayoutEdited(index);
                            // следующий список появляется или пропадает вместе с этим выбором
                            Dispatcher.BeginInvoke(() => ShowPage(_page), DispatcherPriority.Input);
                        }, note));
                }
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

    /// <summary>The aspect or a grid changed: the panel window, the canvas and this page take the new form.</summary>
    void FormEdited()
    {
        _host.PlacePanel();
        _host.LayoutChanged();
        FitCanvas();
        SyncPreview();
        Touch();
        // страница пересобирается после события списка: места другие
        Dispatcher.BeginInvoke(() => ShowPage(_page), DispatcherPriority.Input);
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
        if (_page is LayoutSection or WidgetSection) ShowPage(_page);
    }

    /// <summary>A place chosen on the canvas or on the page: the page shows it, the canvas outlines it.</summary>
    void SelectSlot(int index, bool fromCanvas)
    {
        _selected = index;
        SyncPreview();
        if (fromCanvas && _page != WidgetSection)
        {
            _rebuildingUi = true;
            SelectSection(WidgetSection);
            Done();
        }
        // страница пересобирается после текущего события мыши, иначе щелчок уходит в уже снятую карточку
        Dispatcher.BeginInvoke(() => ShowPage(WidgetSection), DispatcherPriority.Input);
    }

    void SyncPreview()
    {
        if (Layouts.Variant(_settings, _screen) == null)   // отменённое добавление раскладки
        {
            _screen = Layouts.Main;
            _selected = -1;
            _layoutOpen = false;
        }
        FillLayoutPicker();
        _host.SetPreview(_screen, _selected, _triggersToggle.IsChecked == true, _settings.ShowPlaceNumbers);
    }

    // ---- раздел «Панель» ---------------------------------------------------

    /// <summary>
    /// The panel as a whole: its screen, whether it is up and has data, and what it looks like
    /// regardless of the widgets: its language and the glow.
    /// </summary>
    UIElement PanelPage()
    {
        var monitors = Native.Monitors();
        var names = monitors.Select(m => m.DeviceName).ToList();
        string current = _host.Screen?.DeviceName ?? "";
        if (!names.Contains(current)) { names.Insert(0, ""); current = ""; }

        string Caption(string device) => device.Length == 0
            ? (_settings.ScreenModel.Length > 0 ? T("panel.screen.missing", _settings.ScreenModel) : T("panel.screen.none"))
            : monitors.First(m => m.DeviceName == device).DisplayName;

        var aspects = new List<string> { Layouts.Auto };
        aspects.AddRange(Layouts.Aspects.Select(a => a.Id));
        if (!aspects.Contains(_settings.PanelAspect)) aspects.Add(_settings.PanelAspect);   // его плагин выключен

        var page = Scroll(Stack(
            Card(
                Ui.Header(T("panel.screen.header")),
                Ui.Combo(T("panel.screen"), names, current, Caption, device =>
                {
                    if (_rebuildingUi || device.Length == 0) return;
                    var m = monitors.First(x => x.DeviceName == device);
                    _settings.ScreenModel = m.Model;
                    _settings.ScreenDevice = m.DeviceName;
                    _host.ApplyScreen();
                    RefreshState();
                    Touch();
                }, T("panel.screen.note")),
                Ui.Check(T("panel.fullscreen"), _settings.PanelFullscreen, v =>
                {
                    if (_rebuildingUi) return;
                    _settings.PanelFullscreen = v;
                    if (v) _host.MoveMode = false;
                    _host.PlacePanel();
                    Touch();
                    ShowPage(_page);   // масштаб и перемещение доступны только окну
                }, T("panel.fullscreen.note")),
                Ui.Combo(T("layout.aspect"), aspects, _settings.PanelAspect,
                    id => id == Layouts.Auto ? T("layout.aspect.auto", Layouts.Resolve(Layouts.Auto, _host.ScreenRatio).Id)
                          : Layouts.Aspects.Any(a => a.Id == id) ? id : T("widget.missing", id), id =>
                    {
                        if (_rebuildingUi) return;
                        _settings.PanelAspect = id;
                        _selected = -1;
                        FormEdited();
                    }, T("layout.aspect.note")),
                Ui.Slider(T("panel.scale"), _settings.PanelScale, 15, 100, 5, v =>
                {
                    if (_rebuildingUi) return;
                    _settings.PanelScale = v;
                    _host.PlacePanel();
                    Touch();
                }, " %", T("panel.scale.note"), enabled: !_settings.PanelFullscreen),
                Ui.Check(T("panel.topmost"), _settings.PanelTopmost, v =>
                {
                    if (_rebuildingUi) return;
                    _settings.PanelTopmost = v;
                    _host.PlacePanel();
                    Touch();
                }, T("panel.topmost.note"), enabled: !_settings.PanelFullscreen),
                MoveButtons()),
            Card(
                Ui.Header(T("look.header")),
                // выше 120 % крупный текст уже не помещается в карточки
                Ui.Slider(T("layout.zoom"), Math.Min(_settings.PanelZoom, ZoomMax), 50, ZoomMax, 5, v =>
                {
                    if (_rebuildingUi) return;
                    _settings.PanelZoom = v;
                    _host.LayoutChanged();
                    Touch();
                }, " %", T("layout.zoom.note")),
                Ui.Check(T("look.glow"), _settings.Glow, v =>
                {
                    if (_rebuildingUi) return;
                    _settings.Glow = v;
                    WidgetEdited();
                })),
            HeaderCard()));
        return page;
    }

    /// <summary>What the header of the panel shows.</summary>
    UIElement HeaderCard()
    {
        UIElement Item(string key, bool on, Action<bool> set, bool enabled = true) => Ui.Check(T(key), on, v =>
        {
            if (_rebuildingUi) return;
            set(v);
            WidgetEdited();
        }, enabled: enabled);
        return Card(
            Ui.Header(T("header.header"), T("header.note")),
            Item("header.date", _settings.HeaderDate, v => _settings.HeaderDate = v),
            Item("header.weather", _settings.HeaderWeather, v =>
            {
                _settings.HeaderWeather = v;
                ShowPage(_page);   // текст прогноза доступен только вместе с погодой
            }),
            Item("header.text", _settings.HeaderWeatherText, v => _settings.HeaderWeatherText = v, _settings.HeaderWeather),
            Item("header.charge", _settings.HeaderCharge, v => _settings.HeaderCharge = v),
            Item("header.clock", _settings.HeaderClock, v => _settings.HeaderClock = v));
    }

    /// <summary>
    /// «Allow moving» and «Centre» for the windowed panel. The first switches the drag mode on
    /// the panel itself; the place lands in the settings when a drag ends.
    /// </summary>
    UIElement MoveButtons()
    {
        bool windowed = !_settings.PanelFullscreen && _host.PanelOnScreen;
        Button? move = null;
        move = Ui.Btn(T(_host.MoveMode ? "panel.move.stop" : "panel.move"), () =>
        {
            _host.MoveMode = !_host.MoveMode;
            move!.Content = T(_host.MoveMode ? "panel.move.stop" : "panel.move");
        }, accent: _host.MoveMode, enabled: windowed);
        var centre = Ui.Btn(T("panel.centre"), () =>
        {
            foreach (var c in new[] { _settings, _saved }) { c.PanelX = c.PanelY = null; }
            _saved.Save();
            _host.PlacePanel();
        }, enabled: windowed);

        var row = Ui.Row(move, centre, Ui.HelpIcon(T("panel.move.note")));
        row.Margin = new Thickness(0, 8, 0, 4);
        return row;
    }

    void ChooseScreenFromTray(MonitorInfo m)
    {
        foreach (var c in new[] { _settings, _saved }) { c.ScreenModel = m.Model; c.ScreenDevice = m.DeviceName; }
        _saved.Save();
        _host.ApplyScreen();
        Log.Write("экран", "выбран из меню значка: " + m.DisplayName);
        if (_page == PanelSection) ShowPage(PanelSection);
        RefreshState();
    }

    /// <summary>The Show/Hide caption and the readouts of the shown page, refreshed by the timer.</summary>
    void RefreshState()
    {
        var screen = _host.Screen;
        _toggle.Content = T(_settings.PanelShown ? "title.hide" : "title.show");
        _toggle.IsEnabled = screen != null;

        _aidaStatus.Text = T(_host.AidaCount > 0 ? "status.aida.on" : "status.aida.off");
        _aidaTip.Text = T("status.aida.note");
        if (_stateGame != null)
            _stateGame.Text = _host.GameName ?? T("game.none");
        if (_stateMedia != null)
        {
            var track = _host.Track;
            string text = track == null ? T("player.nothing") : T("player.track", track.App, track.Artist, track.Title);
            _stateMedia.Text = track != null && !track.Playing ? T("player.paused", text) : text;
        }
        if (_stateSessions != null)
        {
            var sessions = _host.ClaudeSessions;
            _stateSessions.Text = sessions.Count == 0 ? T("claude.sessions.none")
                : T("claude.sessions.value", sessions.Count, sessions.Count(x => x.State != "idle"));
        }
        if (_stateLimits != null)
        {
            var (five, week) = _host.ClaudeLimits;
            _stateLimits.Text = five == null && week == null ? T("claude.limits.none")
                : T("claude.limits.value", five?.Percent.ToString("0") ?? "—", week?.Percent.ToString("0") ?? "—");
        }
        if (_deviceSet != null && _page == BatterySection)
        {
            var devices = _host.DeviceBatteries;
            if (DeviceSet() != _deviceSet) { ShowPage(_page); return; }   // устройство появилось или пропало
            foreach (var d in _host.PluginDevices)
                if (_deviceRows.TryGetValue(d.Id, out var row))
                    row.Text = BatteryText(d.Charge is { } c ? new Sources.Battery(c.Percent, c.Charging) : null);
            foreach (var d in devices)
                if (_deviceRows.TryGetValue(d.Id, out var row))
                    row.Text = d.Connected ? BatteryText(new Sources.Battery(d.Percent, d.Charging)) : T("bats.disconnected");
        }
        if (_page == PluginSection) RefreshPlugins();
        if (_page == LayoutSection)
            foreach (var (id, mark) in _activeMarks)
                mark.Visibility = id == _host.ActiveLayout ? Visibility.Visible : Visibility.Collapsed;
        if (_weatherNow != null) _weatherNow.Text = _host.WeatherStatus;
        if (!_builtWithAida && _host.AidaCount > 0 && _page is CpuSection or GpuSection) { ShowPage(_page); return; }
        if (_warnFor != null && _warnBox != null && _warnText != null)
        {
            var missing = _host.Missing(_warnFor);
            _warnBox.Visibility = missing.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (missing.Count > 0) _warnText.Text = WarningText(_warnFor, missing);
        }
    }

    static string BatteryText(Sources.Battery? b) =>
        b == null ? T("bats.none") : T(b.Charging ? "bats.charging" : "bats.value", b.Percent);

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

    /// <summary>The accent colour of a widget, chosen from the palette.</summary>
    UIElement ColorPicker(string id, string? help = null, string? label = null) =>
        ColorList(label ?? T("color"), WidgetOptions.Palette.Select(p => (T(p.Key), p.Hex, p.Hex)).ToList(), WidgetOptions.Color(_settings, id),
                  hex => WidgetOptions.Edit(_settings, id).Color = hex, help ?? T("color.note"));

    /// <summary>The colour of video memory: the GPU widget's, whatever it is, or one of the palette.</summary>
    UIElement VramColorPicker()
    {
        var items = new List<(string, string, string)> { (T("mem.vram.gpu"), "", WidgetOptions.Color(_settings, "gpu")) };
        items.AddRange(WidgetOptions.Palette.Select(p => (T(p.Key), p.Hex, p.Hex)));
        return ColorList(T("mem.vram"), items, WidgetOptions.VramChoice(_settings), hex => WidgetOptions.Edit(_settings, "mem").VramColor = hex, null);
    }

    /// <summary>
    /// A list of colours with a swatch beside each name: a colour named in words only is a
    /// guess. The value stored may differ from the colour shown, as for «same as GPU».
    /// </summary>
    UIElement ColorList(string label, IReadOnlyList<(string Name, string Value, string Hex)> items, string current, Action<string> set, string? help)
    {
        // Пункты — данные с шаблоном, а не готовые элементы: элемент в поле выбранного Fluent
        // ставит по центру, а шаблон данных — по левому краю, как обычный текст.
        var box = new ComboBox { Margin = new Thickness(0, 2, 0, 0), ItemTemplate = SwatchTemplate, ItemContainerStyle = Ui.WholeRow() };
        int selected = -1;
        foreach (var (name, value, hex) in items)
        {
            box.Items.Add(new Swatch(name, new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex))));
            if (string.Equals(value, current, StringComparison.OrdinalIgnoreCase)) selected = box.Items.Count - 1;
        }
        box.SelectedIndex = selected;

        int shown = selected;
        box.SelectionChanged += (_, _) =>
        {
            if (_rebuildingUi || box.SelectedIndex < 0 || box.SelectedIndex == shown) return;
            shown = box.SelectedIndex;
            set(items[shown].Value);
            WidgetEdited();
        };
        return Ui.Labeled(label, box, help);
    }

    /// <summary>CPU and GPU: colour, what the chart shows, and the temperature at which the ring turns yellow.</summary>
    UIElement TemperatureWidgetPage(string id, string title)
    {
        var charts = new[] { "load", "temp" };
        return Scroll(Stack(Warning(id), Card(
            Ui.Header(title),
            ColorPicker(id),
            Ui.Combo(T("hw.chart"), charts, WidgetOptions.Chart(_settings, id),
                     c => T(c == "temp" ? "hw.chart.temp" : "hw.chart.load"), c =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, id).Chart = c;
                WidgetEdited();
            }),
            Ui.Combo(T("hw.chart.mini"), charts, WidgetOptions.ChartMini(_settings, id),
                     c => T(c == "temp" ? "hw.chart.temp" : "hw.chart.load"), c =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, id).ChartMini = c;
                WidgetEdited();
            }),
            Ui.Slider(T("hw.warn"), WidgetOptions.Warn(_settings, id), 60, 100, 1, v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, id).Warn = v;
                WidgetEdited();
            }, T("unit.c"), T("hw.warn.note")),
            Ui.Check(T(id == "cpu" ? "hw.secondary.cpu" : "hw.secondary.gpu"),
                     WidgetOptions.ShowSecondary(_settings, id), v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, id).HideSecondary = !v;
                WidgetEdited();
            }),
            Ui.Check(T("hw.model"), WidgetOptions.ShowModel(_settings, id), v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, id).HideModel = !v;
                WidgetEdited();
            }),
            AxisCheck(id, false, "hw.axis"),
            AxisCheck(id, true, "hw.axis.mini")), SensorsCard(id)));
    }

    /// <summary>Memory: colour and what the chart of the large card shows.</summary>
    UIElement MemPage() => Scroll(Stack(Warning("mem"), Card(
        Ui.Header(T("nav.mem")),
        ColorPicker("mem", T("mem.color.note")),
        VramColorPicker(),
        Ui.Combo(T("mem.chart"), WidgetOptions.MemCharts, WidgetOptions.Chart(_settings, "mem"), c => T("mem.chart." + c), c =>
        {
            if (_rebuildingUi) return;
            WidgetOptions.Edit(_settings, "mem").Chart = c;
            WidgetEdited();
        }, T("mem.chart.note")))));

    /// <summary>Numbers on the vertical scale of the widget's chart, in the large card or in a small place.</summary>
    UIElement AxisCheck(string id, bool mini, string key) =>
        Ui.Check(T(key), WidgetOptions.Axis(_settings, id, mini), v =>
        {
            if (_rebuildingUi) return;
            var style = WidgetOptions.Edit(_settings, id);
            if (mini) style.AxisMini = v; else style.Axis = v;
            WidgetEdited();
        }, T("axis.note"));

    /// <summary>
    /// Which AIDA64 sensors the card reads: for the GPU first the adapter, then the values that
    /// differ between machines. Each drop-down shows the current reading next to every sensor,
    /// since an id alone does not tell which fan is which.
    /// </summary>
    UIElement SensorsCard(string widget)
    {
        var items = new List<UIElement> { Ui.Header(T("sensors.header")) };
        var values = _host.AidaValues;

        if (widget == "gpu")
        {
            var indices = Sensors.GpuIndices(values).ToList();
            if (!indices.Contains(_settings.GpuIndex)) indices.Add(_settings.GpuIndex);
            indices.Sort();
            string Caption(int n)
            {
                string name = _host.GpuName(n);
                string temp = values.TryGetValue($"TGPU{n}", out var t) ? t.Text + " °C" : T("pick.absent");
                return T("gpu.adapter.item", n, name.Length > 0 ? name : "—", temp);
            }
            items.Add(Ui.Combo(T("gpu.adapter"), indices, _settings.GpuIndex, Caption, n =>
            {
                if (_rebuildingUi) return;
                _settings.GpuIndex = n;
                WidgetEdited();
                ShowPage(_page);   // у вентилятора «Авто» теперь другой датчик
            }, T("gpu.adapter.note")));
        }

        foreach (var value in Sensors.Choosable[widget]) items.Add(SensorPicker(value));
        return Card(items.ToArray());
    }

    UIElement SensorPicker(string value)
    {
        string kind = Sensors.KindOf(value);
        var values = _host.AidaValues;
        var ids = new List<string> { "" };
        ids.AddRange(values.Where(kv => kv.Value.Kind == kind).Select(kv => kv.Key));
        string current = _settings.SensorIds.GetValueOrDefault(value, "");
        if (!ids.Contains(current)) ids.Add(current);

        string Caption(string id)
        {
            string shown = id.Length == 0 ? Sensors.Default(_settings, value) : id;
            string reading = values.TryGetValue(shown, out var v) ? $"{v.Label} — {v.Text}{Sensors.Unit(kind)}" : T("pick.absent");
            return id.Length == 0 ? T("pick.auto", shown, reading) : $"{reading} ({id})";
        }

        return Ui.Combo(T("pick." + value), ids, current, Caption, id =>
        {
            if (_rebuildingUi) return;
            if (id.Length == 0) _settings.SensorIds.Remove(value);
            else _settings.SensorIds[value] = id;
            WidgetEdited();
        }, T("pick.note"));
    }

    // ---- предупреждение о нехватке данных -----------------------------------

    /// <summary>
    /// Whether the page was built with AIDA64 values at hand. Opened in the first second after
    /// start it was not, and its sensor lists were empty; it is rebuilt once the values come.
    /// </summary>
    bool _builtWithAida;

    string? _warnFor;
    Border? _warnBox;
    TextBlock? _warnText;

    /// <summary>
    /// A card at the top of a widget's page that names the data the widget lacks and where to
    /// get it; hidden while nothing is missing, refreshed with the readouts every second.
    /// </summary>
    UIElement Warning(string widget)
    {
        _warnFor = widget;
        _warnText = Ui.Value();
        _warnText.TextWrapping = TextWrapping.Wrap;
        _warnText.TextTrimming = TextTrimming.None;
        var icon = new TextBlock
        {
            Text = "\uE7BA",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 16,
            Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xE1, 0x00)),
            Margin = new Thickness(0, 2, 12, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(_warnText);
        _warnBox = Card(row);
        _warnBox.Visibility = Visibility.Collapsed;
        return _warnBox;
    }

    string WarningText(string widget, IReadOnlyList<string> missing)
    {
        if (missing.Contains("rtss")) return T("warn.rtss");
        if (missing.Contains("net.adapter")) return T("warn.net");
        string Name(string m) =>
            m.StartsWith("disk:") ? T("sensor.disk", m[5..])
            : m == "dimm" ? T("sensor.dimm")
            : $"{T("sensor." + m)} ({Sensors.Id(_settings, m)})";
        string list = string.Join(", ", missing.Select(Name));
        if (_host.AidaCount == 0) return T("warn.noaida", list);
        return T(Sensors.Choosable.ContainsKey(widget) ? "warn.missing.pick" : widget == "disks" ? "warn.missing.disks" : "warn.missing", list);
    }

    /// <summary>The game card: colour, which chart, and how the top of its scale is set.</summary>
    UIElement GamePage()
    {
        bool fps = WidgetOptions.Chart(_settings, "fps") == "fps";
        bool dynamic = WidgetOptions.DynamicScale(_settings);

        var items = new List<UIElement>
        {
            Ui.Header(T("nav.game")),
            ColorPicker("fps", T("game.color.note")),
            Ui.Combo(T("game.chart"), new[] { "ft", "fps" }, fps ? "fps" : "ft",
                     c => T(c == "fps" ? "game.chart.fps" : "game.chart.ft"), c =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, "fps").Chart = c;
                WidgetEdited();
                ShowPage(_page);   // ползунок верха шкалы свой у каждого графика
            }, T("game.chart.note")),
            Ui.Check(T("game.dynamic"), dynamic, v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, "fps").DynamicScale = v;
                WidgetEdited();
                ShowPage(_page);
            }, T("game.dynamic.note"))
        };

        if (!dynamic)
            items.Add(fps
                ? Ui.Slider(T("game.fpsmax"), WidgetOptions.FpsMax(_settings), 30, 360, 5, v =>
                  {
                      if (_rebuildingUi) return;
                      WidgetOptions.Edit(_settings, "fps").FpsMax = v;
                      WidgetEdited();
                  }, "", T("game.fpsmax.note"))
                : Ui.Slider(T("game.ftmax"), WidgetOptions.FrameMax(_settings), 20, 100, 5, v =>
                  {
                      if (_rebuildingUi) return;
                      WidgetOptions.Edit(_settings, "fps").FrameMax = v;
                      WidgetEdited();
                  }, T("unit.ms"), T("game.ftmax.note")));

        items.Add(Ui.Combo(T("game.style"), new[] { "line", "bars" }, WidgetOptions.Bars(_settings) ? "bars" : "line",
                           s => T("game.style." + s), s =>
        {
            if (_rebuildingUi) return;
            WidgetOptions.Edit(_settings, "fps").ChartStyle = s == "bars" ? "bars" : "";
            WidgetEdited();
        }, T("game.style.note")));
        items.Add(AxisCheck("fps", false, "game.axis"));
        items.Add(Ui.Check(T("game.timeaxis"), WidgetOptions.TimeAxis(_settings), v =>
        {
            if (_rebuildingUi) return;
            WidgetOptions.Edit(_settings, "fps").TimeAxis = v;
            WidgetEdited();
        }, T("game.timeaxis.note")));

        _stateGame = Ui.Value();
        items.Add(Ui.Readout(T("game.now"), _stateGame, T("game.now.note")));
        var page = Scroll(Stack(Warning("fps"), Card(items.ToArray()), GameAppsCard()));
        RefreshState();
        return page;
    }

    /// <summary>Programs that count as games in a window: each with a button to remove it, and adding from the windows open now.</summary>
    UIElement GameAppsCard()
    {
        var items = new List<UIElement> { Ui.Header(T("game.apps"), T("game.apps.note")) };
        if (_settings.GameApps.Count == 0) items.Add(Ui.Note(T("game.apps.empty")));
        foreach (var app in _settings.GameApps)
        {
            var entry = app;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var drop = Ui.Btn("✕", () =>
            {
                _settings.GameApps.Remove(entry);
                Touch();
                ShowPage(_page);
            });
            drop.Padding = new Thickness(8, 2, 8, 2);
            drop.Margin = new Thickness(8, 0, 0, 0);
            drop.ToolTip = T("game.apps.forget");
            DockPanel.SetDock(drop, Dock.Right);
            row.Children.Add(drop);
            // путь подсказкой на имени, а не значком вопроса: у длинного списка значки слились бы в частокол
            row.Children.Add(new TextBlock
            {
                Text = entry.Name,
                ToolTip = entry.Path,
                Foreground = Ui.Fg,
                FontSize = Ui.TextSize,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            items.Add(row);
        }
        items.Add(Ui.Row(Ui.Btn(T("game.apps.add"), AddGameApp)));
        return Card(items.ToArray());
    }

    void AddGameApp()
    {
        var dialog = new GamePickerDialog(GameApps.Running(), this);
        if (dialog.ShowDialog() != true || dialog.Result is not { } chosen) return;
        if (!_settings.GameApps.Any(a => string.Equals(a.Path, chosen.Path, StringComparison.OrdinalIgnoreCase)))
            _settings.GameApps.Add(chosen);
        Touch();
        ShowPage(_page);
    }

    /// <summary>Process top: colour, what the small and large cards sort by, and when the top comes forward.</summary>
    UIElement ProcsPage() => Scroll(Stack(Card(
        Ui.Header(T("nav.procs")),
        ColorPicker("procs"),
        Ui.Combo(T("procs.sort"), new[] { "cpu", "mem" }, WidgetOptions.Sort(_settings), s => T("procs.sort." + s), s =>
        {
            if (_rebuildingUi) return;
            WidgetOptions.Edit(_settings, "procs").Sort = s;
            WidgetEdited();
        }, T("procs.sort.note")),
        Ui.Slider(T("procs.trigger"), _settings.ProcsTriggerLoad, 30, 100, 5, v =>
        {
            if (_rebuildingUi) return;
            _settings.ProcsTriggerLoad = v;
            Touch();
        }, " %", T("procs.trigger.note")),
        Ui.Slider(T("procs.trigger.time"), _settings.ProcsTriggerSeconds, 3, 60, 1, v =>
        {
            if (_rebuildingUi) return;
            _settings.ProcsTriggerSeconds = v;
            Touch();
        }, T("unit.s"), T("procs.trigger.time.note")),
        Ui.Check(T("procs.webview"), _settings.ProcsGroupWebView, v =>
        {
            if (_rebuildingUi) return;
            _settings.ProcsGroupWebView = v;
            Touch();
        }, T("procs.webview.note")),
        Ui.Note(T("procs.note")))));

    UIElement NetPage() => Scroll(Stack(Warning("net"), Card(
        Ui.Header(T("nav.net")),
        ColorPicker("net", T("net.color.note")),
        NetAdapterPicker(),
        Ui.Text(T("net.ping"), _settings.PingHost, v =>
        {
            if (_rebuildingUi) return;
            _settings.PingHost = v.Trim();
            Touch();
        }, T("net.ping.note")),
        Ui.Slider(T("net.trigger"), _settings.NetTriggerMBps, 0.5, 50, 0.5, v =>
        {
            if (_rebuildingUi) return;
            _settings.NetTriggerMBps = v;
            Touch();
        }, T("unit.mbps"), T("net.trigger.note")))));

    /// <summary>The adapter the speed is counted on; «Auto» names the one it picked now.</summary>
    UIElement NetAdapterPicker()
    {
        var adapters = Sources.WindowsStats.Adapters();
        var ids = new List<string> { "" };
        ids.AddRange(adapters.Select(a => a.Id));
        if (!ids.Contains(_settings.NetAdapter)) ids.Add(_settings.NetAdapter);
        string auto = Sources.WindowsStats.Pick("")?.Name ?? T("net.adapter.none");
        string Caption(string id) =>
            id.Length == 0 ? T("net.adapter.auto", auto)
            : adapters.FirstOrDefault(a => a.Id == id) is { } a ? $"{a.Name} — {a.Description}" : T("net.adapter.gone");
        return Ui.Combo(T("net.adapter"), ids, _settings.NetAdapter, Caption, id =>
        {
            if (_rebuildingUi) return;
            _settings.NetAdapter = id;
            Touch();
        }, T("net.adapter.note"));
    }

    UIElement PlayerPage()
    {
        _stateMedia = Ui.Value();
        var page = Scroll(Stack(Card(
            Ui.Header(T("nav.player")),
            ColorPicker("player", T("player.color.note")),
            Ui.Slider(T("player.hold"), WidgetOptions.Hold(_settings), 1, 60, 1, v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, "player").Hold = (int)v;
                Touch();
            }, T("unit.s"), T("player.hold.note")),
            Ui.Check(T("player.eq"), WidgetOptions.Equalizer(_settings), v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, "player").HideEqualizer = !v;
                WidgetEdited();
            }, T("player.eq.note")),
            Ui.Check(T("player.spot"), WidgetOptions.Spot(_settings), v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, "player").HideSpot = !v;
                WidgetEdited();
            }, T("player.spot.note")),
            Ui.Readout(T("player.now"), _stateMedia, T("player.now.note")))));
        RefreshState();
        return page;
    }

    // ---- раздел «Claude» --------------------------------------------------

    UIElement ClaudePage()
    {
        _stateSessions = Ui.Value();
        _stateLimits = Ui.Value();

        // как показ панели, пишется сразу: это действие, а не настройка
        var clear = Ui.Row(Ui.Btn(T("claude.clear"), () =>
        {
            _settings.ClaudeClearedAt = _saved.ClaudeClearedAt = DateTime.UtcNow;
            _saved.Save();
            _host.ClearClaude();
            RefreshState();
        }), Ui.HelpIcon(T("claude.clear.note")));
        clear.Margin = new Thickness(0, 8, 0, 8);

        var page = Scroll(Stack(Card(
            Ui.Header(T("nav.claude")),
            ColorPicker("claude", T("claude.color.note")),
            Ui.Slider(T("claude.keep"), _settings.ClaudeKeepMinutes, 0, 15, 1, v =>
            {
                if (_rebuildingUi) return;
                _settings.ClaudeKeepMinutes = (int)v;
                Touch();
            }, help: T("claude.keep.note"), format: v => v < 1 ? T("claude.keep.never") : T("claude.keep.value", (int)v)),
            clear,
            Ui.Slider(T("claude.idle"), _settings.ClaudeIdleHours, 0, 48, 1, v =>
            {
                if (_rebuildingUi) return;
                _settings.ClaudeIdleHours = (int)v;
                Touch();
            }, help: T("claude.idle.note"), format: v => v < 1 ? T("claude.idle.never") : T("claude.idle.value", (int)v)),
            Ui.Readout(T("claude.sessions"), _stateSessions, T("claude.sessions.note")),
            Ui.Readout(T("claude.limits"), _stateLimits, T("claude.limits.note")))));
        RefreshState();
        return page;
    }

    // ---- разделы «Погода» и «Заряд» -----------------------------------------

    /// <summary>
    /// The weather in the panel's header. Typing offers places from the directory under the
    /// field, and the city changes only when one is picked: half a name often is a city too.
    /// </summary>
    UIElement WeatherPage()
    {
        _weatherNow = Ui.Value(_host.WeatherStatus);

        var box = new TextBox { Text = _settings.WeatherCity };
        var list = new ListBox { Margin = new Thickness(0, 4, 0, 4), Visibility = Visibility.Collapsed };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var message = Ui.Note("");
        message.Visibility = Visibility.Collapsed;

        IReadOnlyList<Sources.Place> places = Array.Empty<Sources.Place>();
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        int request = 0;   // ответ на прежний запрос приходит и после нового, такой отбрасывается
        bool filling = false;

        void Show(IReadOnlyList<Sources.Place> found, string note)
        {
            places = found;
            list.Items.Clear();
            foreach (var p in found) list.Items.Add(p.Title);
            list.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            message.Text = note;
            message.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Choose(Sources.Place? place)
        {
            delay.Stop();
            request++;
            Show(Array.Empty<Sources.Place>(), "");
            if (place != null)
            {
                filling = true;
                box.Text = place.Title;
                box.CaretIndex = box.Text.Length;
                filling = false;
            }
            _settings.WeatherCity = place?.Title ?? "";
            _settings.WeatherLat = place?.Lat;
            _settings.WeatherLon = place?.Lon;
            _host.RestartWeather();
            Touch();
            RefreshState();
        }

        async Task Search(bool asked)
        {
            delay.Stop();
            int mine = ++request;
            string query = box.Text.Trim();
            if (query.Length < 2) { Show(Array.Empty<Sources.Place>(), ""); return; }
            try
            {
                // справочник ищет по названию, а в поле после выбора стоят ещё область и страна
                var found = await Sources.WeatherSource.SearchAsync(query.Split(',')[0].Trim(), 8, System.Threading.CancellationToken.None);
                if (mine != request) return;
                if (asked && found.Count == 1) { Choose(found[0]); return; }
                Show(found, found.Count == 0 ? T("weather.search.none") : "");
                if (asked && found.Count > 0) list.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                Log.Write("погода", "поиск города: " + ex.Message);
                if (mine == request) Show(Array.Empty<Sources.Place>(), T("weather.search.failed"));
            }
        }

        void ChooseSelected()
        {
            if (list.SelectedIndex >= 0 && list.SelectedIndex < places.Count) Choose(places[list.SelectedIndex]);
        }

        delay.Tick += (_, _) => _ = Search(asked: false);
        box.TextChanged += (_, _) =>
        {
            if (_rebuildingUi || filling) return;
            delay.Stop();
            if (box.Text.Trim().Length == 0) Choose(null);
            else delay.Start();
        };
        box.PreviewKeyDown += (_, e) =>
        {
            bool open = list.Visibility == Visibility.Visible;
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                if (open && list.SelectedIndex >= 0) ChooseSelected(); else _ = Search(asked: true);
            }
            else if (open && e.Key == System.Windows.Input.Key.Down) list.SelectedIndex = Math.Min(list.SelectedIndex + 1, places.Count - 1);
            else if (open && e.Key == System.Windows.Input.Key.Up) list.SelectedIndex = Math.Max(list.SelectedIndex - 1, 0);
            else if (open && e.Key == System.Windows.Input.Key.Escape) Show(Array.Empty<Sources.Place>(), "");
            else return;
            e.Handled = true;
        };
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) is ListBoxItem) ChooseSelected();
        };
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            ChooseSelected();
        };

        var search = Ui.Btn(T("weather.search"), () => _ = Search(asked: true));
        search.Margin = new Thickness(8, 0, 0, 0);
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        DockPanel.SetDock(search, Dock.Right);
        row.Children.Add(search);
        row.Children.Add(box);

        var page = Scroll(Stack(Card(
            Ui.Header(T("nav.weather")),
            Ui.Labeled(T("weather.city"), row, T("weather.city.note")),
            list,
            message,
            Ui.Readout(T("weather.now"), _weatherNow)),
            Card(
                Ui.Header(T("layout.widget")),
                ColorPicker("weather", T("weather.color.note")),
                Ui.Slider(T("weather.trigger"), _settings.WeatherTriggerChance, 10, 100, 5, v =>
                {
                    if (_rebuildingUi) return;
                    _settings.WeatherTriggerChance = v;
                    Touch();
                }, " %", T("weather.trigger.note")))));
        page.Unloaded += (_, _) => { delay.Stop(); request++; };
        RefreshState();
        return page;
    }

    /// <summary>The charge in the panel's header: where it comes from and when it counts as low.</summary>
    UIElement BatteryPage()
    {
        _deviceRows.Clear();
        _deviceSet = DeviceSet();
        var page = Scroll(Stack(BatteryCard(), PluginDevicesCard()));
        RefreshState();
        return page;
    }

    /// <summary>Device rows of the header page by id, and which devices the page was built with.</summary>
    readonly Dictionary<string, TextBlock> _deviceRows = new();
    string? _deviceSet;

    string DeviceSet() => string.Join("|", _host.DeviceBatteries.Select(d => d.Id).Concat(_host.PluginDevices.Select(d => d.Id)));

    /// <summary>
    /// What the header shows of charge: every device Windows reports a level for, each with a box
    /// to hide it.
    /// </summary>
    UIElement BatteryCard()
    {
        var devices = _host.DeviceBatteries;

        var items = new List<UIElement>
        {
            Ui.Header(T("nav.bats")),
            Ui.Slider(T("bats.low"), Math.Clamp(_settings.BatteryLow, 5, 50), 5, 50, 5, v =>
            {
                if (_rebuildingUi) return;
                _settings.BatteryLow = (int)v;
                WidgetEdited();
            }, " %", T("bats.low.note")),
            Ui.Header(T("bats.windows"), T("bats.windows.note")),
        };

        if (devices.Count == 0) items.Add(Ui.Note(T("bats.windows.none")));
        foreach (var d in devices) items.Add(DeviceRow(d.Id, d.Name));
        return Card(items.ToArray());
    }

    /// <summary>A device with its charge and a box that shows it in the header.</summary>
    UIElement DeviceRow(string id, string name)
    {
        var value = _deviceRows[id] = Ui.Value();
        return CheckWithValue(name, !_settings.HiddenBatteries.Contains(id), v =>
        {
            if (_rebuildingUi) return;
            _settings.HiddenBatteries.Remove(id);
            if (!v) _settings.HiddenBatteries.Add(id);
            WidgetEdited();
        }, null, value);
    }

    /// <summary>Devices the running plugins add, each by its own box.</summary>
    UIElement PluginDevicesCard()
    {
        var items = new List<UIElement> { Ui.Header(T("bats.plugins")) };
        if (_host.PluginDevices.Count == 0) items.Add(Ui.Note(T("bats.plugins.none")));
        foreach (var d in _host.PluginDevices) items.Add(DeviceRow(d.Id, d.Name));
        items.Add(Ui.Check(T("bats.hide"), _settings.HideAbsentBatteries, v =>
        {
            if (_rebuildingUi) return;
            _settings.HideAbsentBatteries = v;
            WidgetEdited();
        }, T("bats.hide.note")));
        return Card(items.ToArray());
    }

    // ---- раздел «Плагины» -------------------------------------------------

    readonly List<(PluginHost.Entry Entry, TextBlock Error)> _pluginErrors = new();

    /// <summary>The plugins found in the folders: what each adds, its switch and its error.</summary>
    UIElement PluginsPage()
    {
        _host.Plugins.Scan();
        _pluginErrors.Clear();
        try { Directory.CreateDirectory(PluginHost.UserRoot); } catch (Exception ex) { Log.Write("плагины", ex.Message); }

        var about = new List<UIElement>
        {
            Ui.Header(T("nav.plugins"), T("plugins.trust")),
            Ui.Note(T("plugins.note")),
            Ui.Caption(T("plugins.folder")),
            Ui.PathLink(PluginHost.UserRoot),
            Ui.Caption(T("plugins.docs")),
            Ui.WebLink("https://github.com/Wa1den/MonitoringDisplay/tree/master/plugins")
        };
        if (_host.Plugins.Entries.Count == 0) about.Add(Ui.Note(T("plugins.none")));
        var stack = Stack(Card(about.ToArray()));
        foreach (var e in _host.Plugins.Entries) stack.Children.Add(PluginCard(e));
        return Scroll(stack);
    }

    UIElement PluginCard(PluginHost.Entry e)
    {
        bool on = _settings.Plugins.Contains(e.Id, StringComparer.OrdinalIgnoreCase);
        string name = e.Running ? PluginHost.Safe(e, () => string.Join(", ", e.Plugins.Select(p => p.Name)), e.Id) : e.Id;
        var items = new List<UIElement>
        {
            CheckWithValue(name, on, v =>
            {
                if (_rebuildingUi) return;
                _settings.Plugins.RemoveAll(x => string.Equals(x, e.Id, StringComparison.OrdinalIgnoreCase));
                if (v) _settings.Plugins.Add(e.Id);
                ApplyPlugins();
            }, null, Ui.Value(e.Version))
        };
        var error = Ui.Note(e.Error);
        error.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        error.Visibility = e.Error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _pluginErrors.Add((e, error));

        if (e.Running)
        {
            items.Add(Ui.Note(PluginHost.Safe(e, () => string.Join(" ", e.Plugins.Select(p => p.Description)), "")));
            var ids = e.Plugins.Select(p => PluginHost.Safe(e, () => p.Id, "")).ToList();
            bool Own(string id) => ids.Any(p => id.StartsWith(p + "/", StringComparison.Ordinal));
            void Adds(string key, IEnumerable<string> names)
            {
                string text = string.Join(", ", names);
                if (text.Length == 0) return;
                var value = Ui.Value(text);
                value.TextWrapping = TextWrapping.Wrap;
                items.Add(Ui.Readout(T(key), value));
            }
            var widgets = Layouts.Widgets.Where(w => Own(w.Id)).ToList();
            Adds("plugins.widgets", widgets.Select(w => w.Title));
            Adds("plugins.devices", _host.PluginDevices.Where(d => Own(d.Id)).Select(d => d.Name));
            Adds("plugins.grids", Layouts.Aspects.Where(a => a.Grids.Any(g => Own(g.Id))).Select(a => a.Id + " (" + string.Join("; ", a.Grids.Where(g => Own(g.Id)).Select(g => g.Title)) + ")"));
            Adds("plugins.conditions", Layouts.Conditions.Where(c => Own(c.Id)).Select(c => c.Title));
        }
        items.Add(error);
        return Card(items.ToArray());
    }

    /// <summary>The section of a plugin: the colours of its widgets and its own settings.</summary>
    UIElement PluginPage(PluginPageInfo page)
    {
        var items = new List<UIElement> { Ui.Header(page.Name), Ui.Note(PluginHost.Safe(page.Entry, () => page.Plugin.Description, "")) };
        var widgets = Layouts.Widgets.Where(w => w.Id.StartsWith(page.Id + "/", StringComparison.Ordinal)).ToList();
        foreach (var w in widgets)
            items.Add(ColorPicker(w.Id, label: widgets.Count > 1 ? T("plugins.color", w.Title) : null));
        items.AddRange(PluginHost.Safe(page.Entry, () => PluginOptions(page.Plugin), []));
        return Scroll(Stack(Card(items.ToArray())));
    }

    /// <summary>The checkboxes of a plugin. One that needs another, switched off now, is greyed out.</summary>
    List<UIElement> PluginOptions(IPanelPlugin plugin)
    {
        string prefix = plugin.Id + "/";
        var options = plugin.Options;
        bool On(PluginOption o) => _settings.PluginOptions.TryGetValue(prefix + o.Id, out bool on) ? on : o.Default;
        return options.Select(o => Ui.Check(o.Title, On(o), v =>
        {
            if (_rebuildingUi) return;
            // умолчание не хранится: вернувшаяся галка не считается правкой
            if (v == o.Default) _settings.PluginOptions.Remove(prefix + o.Id);
            else _settings.PluginOptions[prefix + o.Id] = v;
            _host.Plugins.SetOptions(_settings.PluginOptions);
            Touch();
            if (options.Any(x => x.Needs == o.Id)) ShowPage(_page);
        }, o.Help, options.FirstOrDefault(x => x.Id == o.Needs) is not { } needed || On(needed))).ToList();
    }

    /// <summary>Starts and stops plugins by the settings; the layouts, the panel's form and this page follow.</summary>
    void ApplyPlugins()
    {
        _host.PluginsChanged();
        _selected = -1;
        FormEdited();
        // разделы плагинов в меню; после текущего события, как и страница
        Dispatcher.BeginInvoke(() =>
        {
            RebuildSections();
            FitSections();
        }, DispatcherPriority.Input);
    }

    /// <summary>The menu got wider or narrower with the sections of plugins: the limits of the window follow, its own width stays if it can.</summary>
    void FitSections()
    {
        if (_settings.ShowCanvas) MinWidth = LeftColumnWidth() + PageWidth + CanvasMinWidth;
        else ApplyCanvasVisibility();
    }

    /// <summary>A plugin put into the folder or taken out shows on the page within a second, as does an error.</summary>
    void RefreshPlugins()
    {
        if (_host.Plugins.Scan())
        {
            ApplyPlugins();
            return;
        }
        foreach (var (e, text) in _pluginErrors)
        {
            text.Text = e.Error;
            text.Visibility = e.Error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>A checkbox on the left and a live value on the right of the same row.</summary>
    static UIElement CheckWithValue(string label, bool value, Action<bool> set, string? help, TextBlock current)
    {
        var row = new DockPanel();
        current.VerticalAlignment = VerticalAlignment.Center;
        current.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(current, Dock.Right);
        row.Children.Add(current);
        row.Children.Add(Ui.Check(label, value, set, help));
        return row;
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
        string SensorCaption(string id) => id.Length == 0 ? T("disks.auto") : id + " — " + sensors.First(s => s.Id == id).Label;

        var stack = Stack(Warning("disks"), Card(Ui.Header(T("nav.disks")), ColorPicker("disks", T("disks.color.note")),
            Ui.Combo(T("disks.mini"), new[] { "space", "load" }, WidgetOptions.DisksMini(_settings), v => T("disks.mini." + v), v =>
            {
                if (_rebuildingUi) return;
                WidgetOptions.Edit(_settings, "disks").DisksMini = v;
                WidgetEdited();
            }, T("disks.mini.note")),
            Ui.Slider(T("disks.trigger"), _settings.DisksTriggerLoad, 5, 100, 5, v =>
            {
                if (_rebuildingUi) return;
                _settings.DisksTriggerLoad = v;
                Touch();
            }, " %", T("disks.trigger.note")),
            Ui.Note(T("disks.note"))));

        foreach (var (letter, size) in fixedDrives)
        {
            string auto = _host.DiskList.FirstOrDefault(d => d.Letter == letter)?.Sensor ?? "";
            string current = _settings.DiskSensors.TryGetValue(letter, out var s) && sensorIds.Contains(s) ? s : "";

            stack.Children.Add(Card(
                Ui.Header(T("disks.size", letter, size.ToString("0"))),
                Ui.Check(T("disks.show"), shown.Contains(letter), on =>
                {
                    if (_rebuildingUi) return;
                    var list = _settings.Disks.Count > 0 ? _settings.Disks.ToList() : shown.ToList();
                    list.RemoveAll(l => l.Trim().TrimEnd(':').ToUpperInvariant() == letter);
                    if (on) list.Add(letter);
                    _settings.Disks = list.OrderBy(l => l).ToList();
                    _host.RefreshDisks();
                    Touch();
                }),
                Ui.Combo(current.Length == 0 && auto.Length > 0 ? T("disks.sensor.now", auto) : T("disks.sensor"),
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
            otherCopy.Text = other == null ? "" : T("general.autostart.other", other);
            otherCopy.Visibility = other == null ? Visibility.Collapsed : Visibility.Visible;
        }
        ShowOtherCopy();

        var behaviour = Card(
            Ui.Header(T("general.behaviour")),
            Ui.Combo(T("general.language"), Loc.Available, _settings.Language, Loc.DisplayName, code =>
            {
                if (_rebuildingUi) return;
                _settings.Language = code;
                Touch();
                // страница пересобирается после события списка: список сам входит в неё
                Dispatcher.BeginInvoke(ApplyLanguage, DispatcherPriority.Input);
            }, T("general.language.note")),
            Ui.Combo(T("look.language"), Loc.Available, _settings.PanelLanguage, Loc.DisplayName, code =>
            {
                if (_rebuildingUi) return;
                _settings.PanelLanguage = code;
                _host.PanelLanguageChanged();
                Touch();
            }, T("look.language.note")),
            Ui.Check(T("general.autostart"), _settings.Autostart, v =>
            {
                if (_rebuildingUi) return;
                _settings.Autostart = v;
                ShowOtherCopy();
                Touch();
            }),
            otherCopy,
            Ui.Check(T("general.startmin"), _settings.StartMinimized,
                     v => { if (!_rebuildingUi) { _settings.StartMinimized = v; Touch(); } }),
            Ui.Check(T("general.tray"), _settings.MinimizeToTray,
                     v => { if (!_rebuildingUi) { _settings.MinimizeToTray = v; Touch(); } },
                     T("general.tray.note")),
            Ui.Combo(T("general.backdrop"), Backdrops, Backdrops.Contains(_settings.Backdrop) ? _settings.Backdrop : "micaalt",
                     b => T("general.backdrop." + b), b =>
            {
                if (_rebuildingUi || b == _settings.Backdrop) return;
                _settings.Backdrop = b;
                ApplyBackdrop();
                Touch();
            }, T("general.backdrop.note")));

        var about = Card(
            Ui.Header(T("about.header")),
            Ui.Readout(T("about.version"), Ui.Value(Version)),
            Ui.Check(T("about.updates"), _settings.CheckUpdates,
                     v => { if (!_rebuildingUi) { _settings.CheckUpdates = v; Touch(); } },
                     T("about.updates.note")),
            Ui.Caption(T("about.files")),
            // папка переводов лежит в папке настроек, рядом с журналом
            Ui.PathLink(Config.Folder),
            Ui.Caption(T("about.project")),
            Ui.WebLink("https://github.com/Wa1den/MonitoringDisplay"),
            Ui.Badge(T("about.donate"), "Tribute", "https://web.tribute.tg/d/WaG"));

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
        Say(T("status.saved"), 3000);
        Touch();
    }

    void CancelSettings()
    {
        bool cityChanged = (_settings.WeatherCity, _settings.WeatherLat, _settings.WeatherLon) != (_saved.WeatherCity, _saved.WeatherLat, _saved.WeatherLon);
        bool languageChanged = _settings.Language != _saved.Language;
        bool panelLanguageChanged = _settings.PanelLanguage != _saved.PanelLanguage;
        bool pluginsChanged = !_settings.Plugins.SequenceEqual(_saved.Plugins);
        _settings.CopyFrom(_saved);
        _host.Plugins.SetOptions(_settings.PluginOptions);
        ApplyBackdrop();

        if (panelLanguageChanged || languageChanged) _host.PanelLanguageChanged();
        if (languageChanged)
        {
            Loc.Load(_settings.Language);
            RetitleChrome();
        }
        if (pluginsChanged || languageChanged) _host.PluginsChanged();

        _host.ApplyScreen();
        _host.RefreshDisks();
        _host.LayoutChanged();
        if (cityChanged) _host.RestartWeather();

        SyncPreview();   // до страницы: раскладки, выбранной в окне, после отмены может не быть
        RebuildSections();
        if (languageChanged) ApplyCanvasVisibility();
        else if (pluginsChanged) FitSections();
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
        KeepAbovePanel();
        var screen = _host.Screen;
        SayFromTick(screen == null ? T("status.noscreen")
                    : _settings.PanelShown ? T("status.shown", screen.DisplayName) : T("status.hidden"));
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
            // Первый запуск: середина основного экрана и размер не больше его рабочей области.
            // CenterScreen берёт экран с курсором, а им может оказаться экран панели.
            var area = SystemParameters.WorkArea;
            _settings.WindowWidth = Width = Math.Min(Width, area.Width);
            Height = Math.Max(MinHeight, Math.Min(Height, area.Height));
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Top + (area.Height - Height) / 2;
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

    public void ShowFromTray()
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

    /// <summary>
    /// The window at its own scale, with the canvas drawn in from the canvas.png of the same run:
    /// the canvas is a window of its own, which a WPF snapshot does not see.
    /// </summary>
    void Snap(string file)
    {
        if (Content is not FrameworkElement root || root.ActualWidth < 1) return;
        double w = root.ActualWidth, h = root.ActualHeight;
        var dpi = VisualTreeHelper.GetDpi(this);

        // VisualBrush без Viewbox растягивает границы нарисованного, а не окно (заметка из VideoTrim)
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Ui.PanelSolid, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(root) { Viewbox = new Rect(0, 0, w, h), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None },
                             null, new Rect(0, 0, w, h));

            string canvasFile = Path.Combine(Config.Folder, "canvas.png");
            if (_canvas.IsVisible && File.Exists(canvasFile) && _canvas.ActualWidth > 0)
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(File.ReadAllBytes(canvasFile));
                image.EndInit();
                var place = new Rect(_canvas.TransformToAncestor(root).Transform(new Point()), new Size(_canvas.ActualWidth, _canvas.ActualHeight));
                dc.PushClip(new RectangleGeometry(place, _canvas.Corners, _canvas.Corners));
                dc.DrawImage(image, place);
                dc.Pop();
            }
        }
        var bmp = new RenderTargetBitmap((int)Math.Round(w * dpi.DpiScaleX), (int)Math.Round(h * dpi.DpiScaleY),
                                         dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        png.Save(fs);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;


namespace MonitoringDisplay;

/// <summary>
/// The small controls the settings pages are built from.
///
/// Kept in one place so every page looks the same without a stylesheet: the window is assembled
/// in code, and repeating the same margins by hand is how panels start drifting apart.
///
/// Nothing here carries a colour of its own. Every brush is an alias declared in App.xaml over a
/// Fluent theme token, so the whole window follows the system light/dark switch without a single
/// value to keep in sync.
/// </summary>
public static class Ui
{
    /// <summary>Body text and captions share one size, so a page reads as one block.</summary>
    public const double TextSize = 14;

    /// <summary>
    /// Application resources rather than the window's own.
    ///
    /// A window dictionary is searched first and does not contain these keys; the indexer would
    /// return null and the text would fall back to system black on a dark panel.
    /// </summary>
    static Brush Res(string key) =>
        Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

    public static Brush Fg => Res("Fg");
    public static Brush FgDim => Res("FgDim");
    public static Brush Panel => Res("Panel");
    public static Brush PanelStroke => Res("PanelStroke");
    public static Brush PanelSolid => Res("PanelSolid");
    public static Brush Warn => Res("Warn");
    public static Brush Good => Res("Good");

    public static FontFamily IconFont =>
        Application.Current?.TryFindResource("Icons") as FontFamily ?? new FontFamily("Segoe UI");

    /// <summary>The aliases declared in App.xaml, each with the theme colour it stands for.</summary>
    static readonly (string Alias, string Colour)[] Aliases =
    {
        ("Fg", "TextFillColorPrimary"),
        ("FgDim", "TextFillColorSecondary"),
        ("Warn", "SystemFillColorCaution"),
        ("Good", "SystemFillColorSuccess"),
        ("Panel", "CardBackgroundFillColorDefault"),
        ("PanelStroke", "CardStrokeColorDefault"),
        ("PanelSolid", "SolidBackgroundFillColorBase")
    };

    /// <summary>
    /// A property the window points at a theme colour, so that a theme switch reaches the aliases.
    /// </summary>
    /// <remarks>
    /// The DynamicResource on an alias colour is resolved once and never again: the brushes live
    /// in the application dictionary, outside any element tree, and the switch only updates
    /// references inside the tree. Measured in CaseLight: the token went to #E4000000 while the
    /// alias stayed #FFFFFFFF, and every caption drawn with it stayed white on the light theme.
    /// A reference held by the window is updated, and its change copies the new colours into the
    /// shared brushes.
    /// </remarks>
    public static readonly DependencyProperty ThemeProbeProperty = DependencyProperty.RegisterAttached(
        "ThemeProbe", typeof(object), typeof(Ui), new PropertyMetadata(null, (_, _) => RefreshAliases()));

    public static void WatchTheme(FrameworkElement root) =>
        root.SetResourceReference(ThemeProbeProperty, "TextFillColorPrimary");

    static void RefreshAliases()
    {
        var app = Application.Current;
        if (app == null) return;

        foreach (var (alias, colour) in Aliases)
            if (app.Resources[alias] is SolidColorBrush { IsFrozen: false } brush
                && app.TryFindResource(colour) is Color c)
                brush.Color = c;
    }

    /// <summary>A panel with the card look: filled, outlined, rounded, padded.</summary>
    public static Border Card(UIElement child)
    {
        var border = new Border { Child = child };
        if (Application.Current?.TryFindResource("Card") is Style style) border.Style = style;
        return border;
    }

    /// <summary>A group heading, which may itself carry the explanation for the group.</summary>
    public static UIElement Header(string text, string? help = null)
    {
        var caption = new TextBlock
        {
            Text = text,
            Foreground = Fg,
            FontWeight = FontWeights.SemiBold,
            FontSize = TextSize,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (help == null)
        {
            caption.Margin = new Thickness(0, 16, 0, 6);
            return caption;
        }

        var row = WithHelpIcon(caption, help);
        row.Margin = new Thickness(0, 16, 0, 6);
        return row;
    }

    public static TextBlock Note(string text) => new()
    {
        Text = text,
        Foreground = FgDim,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 8),
        FontSize = TextSize
    };

    /// <summary>
    /// A value for a readout, in the same font and size as the caption beside it.
    /// </summary>
    /// <remarks>
    /// Was Consolas at 12, for figures that do not shift as they change. The values here are a
    /// status line, a percentage and a device name, not columns of numbers, and next to a 14-point
    /// Segoe UI caption the smaller monospace read as a different window.
    /// </remarks>
    public static TextBlock Value(string text = "") => new()
    {
        Text = text,
        Foreground = Fg,
        FontSize = TextSize,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    /// <summary>
    /// The glyph that carries an explanation in its tooltip.
    ///
    /// On the glyph an explanation is one hover away and takes no room until asked for; the same
    /// text as a permanent grey paragraph turns a page of eight settings into prose.
    /// </summary>
    public static TextBlock HelpIcon(string text)
    {
        var icon = new TextBlock
        {
            Text = "",
            FontFamily = IconFont,
            FontSize = 12,
            Foreground = FgDim,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Help,

            // подсказка наследует шрифт своего элемента, а у значка это шрифт иконок без букв
            ToolTip = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 340,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12
            }
        };

        ToolTipService.SetInitialShowDelay(icon, 200);
        ToolTipService.SetShowDuration(icon, 60000);
        return icon;
    }

    public static UIElement Caption(string label, string? help = null)
    {
        var caption = new TextBlock
        {
            Text = label,
            Foreground = FgDim,
            FontSize = TextSize,
            VerticalAlignment = VerticalAlignment.Center
        };

        return help == null ? caption : WithHelpIcon(caption, help);
    }

    public static UIElement Labeled(string label, UIElement editor, string? help = null)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        panel.Children.Add(Caption(label, help));
        panel.Children.Add(editor);
        return panel;
    }

    /// <summary>
    /// Lets a control report edits only once it has settled into the tree.
    /// </summary>
    /// <remarks>
    /// A WPF control raises its change event when it enters the visual tree, not only under the
    /// user's hand, and a page rebuilt on every state change is entering the tree constantly.
    /// The page-level rebuilding flag is not enough on its own: it is dropped on idle, and the
    /// event can arrive after that. Here the checkbox for microphone monitoring sent a switch-on
    /// and a switch-off to the headset a couple of seconds after it connected, which the headset
    /// answered with its mode-changed beep — and it did so only sometimes, which is what a race
    /// looks like.
    ///
    /// Arming happens after Loaded and one more hop at idle priority, so layout is finished and
    /// whatever the control wanted to raise on the way in has already been raised.
    /// </remarks>
    static void Arm(FrameworkElement element, Action arm)
    {
        element.Loaded += (_, _) =>
            element.Dispatcher.BeginInvoke(arm, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    static StackPanel WithHelpIcon(UIElement element, string help)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(element);
        row.Children.Add(HelpIcon(help));
        return row;
    }

    /// <summary>A read-only pair: what it is on the left, what it says on the right.</summary>
    public static UIElement Readout(string label, TextBlock value, string? help = null)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };

        var caption = Caption(label, help);
        DockPanel.SetDock(caption, Dock.Left);
        row.Children.Add(caption);

        value.Foreground = Fg;
        value.FontSize = TextSize;
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.TextAlignment = TextAlignment.Right;

        // длинное имя устройства обрезается многоточием, а не наезжает на подпись
        value.Margin = new Thickness(12, 0, 0, 0);
        row.Children.Add(value);

        return row;
    }

    /// <summary>
    /// A checkbox, optionally greyed out.
    ///
    /// Only the box itself is disabled, never the row: the explanation glyph beside it has to
    /// stay usable, since a setting that cannot be switched on is exactly the one whose reason
    /// someone wants to read.
    /// </summary>
    public static UIElement Check(string label, bool value, Action<bool> set, string? help = null,
                                  bool enabled = true)
    {
        var box = new CheckBox
        {
            Content = label,
            IsChecked = value,
            IsEnabled = enabled,
            FontSize = TextSize,
            Margin = new Thickness(0, 5, 0, 3),

            // стиль Fluent резервирует 120 px ширины, и при короткой подписи значок подсказки
            // уезжает далеко вправо от текста, который поясняет
            MinWidth = 0
        };

        bool armed = false;
        Arm(box, () => armed = true);

        // Значение, которое сейчас показано: событие с ним самим ничего не меняет и наружу
        // не идёт.
        bool shown = value;

        void Report(bool now)
        {
            if (!armed || now == shown) return;

            shown = now;
            set(now);
        }

        box.Checked += (_, _) => Report(true);
        box.Unchecked += (_, _) => Report(false);

        return help == null ? box : WithHelpIcon(box, help);
    }

    /// <summary>A slider that shows its own value; without it the handle is a guess.</summary>
    /// <remarks>
    /// The incoming value is put on the tick grid before it is assigned. Snapping does it
    /// otherwise, and it does it by raising ValueChanged, which a setting wired straight to the
    /// device takes for an edit and writes into the headset.
    /// </remarks>
    /// <remarks>
    /// <paramref name="follow"/> receives a function that moves the slider to a value changed
    /// elsewhere, such as the system volume moved by the keyboard. It does not report the value
    /// back, and does nothing while the slider is held, so the handle does not jump under the hand.
    /// </remarks>
    public static UIElement Slider(string label, double value, double min, double max, double step,
                                   Action<double> set, string suffix = "", string? help = null,
                                   Func<double, string>? format = null, bool enabled = true,
                                   Action<Action<double>>? follow = null)
    {
        double start = Math.Clamp(value, min, max);
        if (step > 0) start = Math.Clamp(min + Math.Round((start - min) / step) * step, min, max);

        var caption = new TextBlock { Foreground = FgDim, FontSize = TextSize };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = start,
            TickFrequency = step,
            IsSnapToTickEnabled = step > 0,

            // иначе стрелки и колесо ходят десятыми долями и спорят с прилипанием к шагу
            SmallChange = step,
            LargeChange = step * 5,
            IsEnabled = enabled,
            Margin = new Thickness(0, 2, 0, 0)
        };

        void Show() => caption.Text = label + ": " + (format != null
            ? format(slider.Value)
            : slider.Value.ToString("0.##", CultureInfo.InvariantCulture) + suffix);
        Show();

        bool armed = false;
        Arm(slider, () => armed = true);

        double shown = start;

        slider.ValueChanged += (_, _) =>
        {
            // Подпись обновляется всегда: она показывает то, что нарисовано, и права даже
            // тогда, когда правку наружу пускать нельзя.
            Show();

            if (!armed || Math.Abs(slider.Value - shown) < 1e-9) return;

            shown = slider.Value;
            set(slider.Value);
        };

        follow?.Invoke(v =>
        {
            if (slider.IsMouseCaptureWithin) return;

            double next = Math.Clamp(v, min, max);
            if (step > 0) next = Math.Clamp(min + Math.Round((next - min) / step) * step, min, max);
            if (Math.Abs(next - shown) < 1e-9) return;

            // Показанное значение ставится раньше самого ползунка, и событие от этого
            // присваивания наружу не уходит.
            shown = next;
            slider.Value = next;
        });

        // Отключённый ползунок Fluent рисует тем же акцентным цветом, что и включённый, и
        // недоступную настройку от доступной не отличить. Полупрозрачность ставится только
        // самому ползунку, значок подсказки рядом с подписью остаётся читаемым.
        void Dim() => slider.Opacity = slider.IsEnabled ? 1 : 0.4;
        slider.IsEnabledChanged += (_, _) => Dim();
        Dim();

        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        panel.Children.Add(help == null ? caption : WithHelpIcon(caption, help));
        panel.Children.Add(slider);
        return panel;
    }

    /// <summary>
    /// The theme's drop-down row, answering the mouse over its whole area. The Fluent template
    /// has no background until the row is hovered and ignores the one of the item, and WPF does
    /// not hit-test what has none: only the pixels of the content reacted, 6 % of a row with a
    /// colour swatch. The root of the template gets a transparent one.
    /// </summary>
    public static Style WholeRow()
    {
        var style = new Style(typeof(ComboBoxItem), Application.Current?.TryFindResource(typeof(ComboBoxItem)) as Style);
        style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            var row = (ComboBoxItem)sender;
            if (VisualTreeHelper.GetChildrenCount(row) > 0 && VisualTreeHelper.GetChild(row, 0) is Panel root) root.Background ??= Brushes.Transparent;
        })));
        return style;
    }

    /// <summary>
    /// A drop-down over a list of values, with the caption above it.
    ///
    /// The selection is reported as the value, not the index: the list of output devices changes
    /// whenever something is plugged in, and an index into a list that changed is how a setting
    /// ends up meaning another device.
    /// </summary>
    public static UIElement Combo<T>(string label, IReadOnlyList<T> items, T current,
                                     Func<T, string> caption, Action<T> set, string? help = null,
                                     bool enabled = true) where T : notnull
    {
        var box = new ComboBox { Margin = new Thickness(0, 2, 0, 0), IsEnabled = enabled, ItemContainerStyle = WholeRow() };
        foreach (var item in items) box.Items.Add(caption(item));

        int index = -1;
        for (int i = 0; i < items.Count; i++)
            if (Equals(items[i], current)) { index = i; break; }
        box.SelectedIndex = index;

        // Значение, которое сейчас показано. Событие с ним самим наружу не идёт: контрол
        // поднимает его и при входе в дерево, а не только под рукой пользователя.
        var shown = current;

        box.SelectionChanged += (_, _) =>
        {
            int at = box.SelectedIndex;
            if (at < 0 || at >= items.Count) return;
            if (Equals(items[at], shown)) return;

            shown = items[at];
            set(items[at]);
        };

        return Labeled(label, box, help);
    }

    /// <summary>A line of text with the caption above it.</summary>
    /// <remarks>
    /// A value equal to the one shown is not reported: assigning the text while building the page
    /// raises the same event as typing.
    /// </remarks>
    public static UIElement Text(string label, string value, Action<string> set, string? help = null)
    {
        var box = new TextBox { Text = value, Margin = new Thickness(0, 2, 0, 0) };

        string shown = value;
        box.TextChanged += (_, _) =>
        {
            if (box.Text == shown) return;

            shown = box.Text;
            set(box.Text);
        };

        return Labeled(label, box, help);
    }

    /// <summary>
    /// A whole number in a text box, reported only when it parses and falls inside the range.
    /// </summary>
    /// <remarks>
    /// Half-typed input, an empty box on the way from 1883 to 8883, is not passed on and does not
    /// overwrite the setting with nonsense; the last valid number stays in force.
    /// </remarks>
    public static UIElement IntBox(string label, int value, int min, int max, Action<int> set,
                                   string? help = null)
    {
        var box = new TextBox
        {
            Text = value.ToString(CultureInfo.InvariantCulture),
            Margin = new Thickness(0, 2, 0, 0)
        };

        int shown = value;
        box.TextChanged += (_, _) =>
        {
            if (!int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) return;
            if (v < min || v > max || v == shown) return;

            shown = v;
            set(v);
        };

        return Labeled(label, box, help);
    }

    /// <summary>A password box; the text is never shown, only replaced.</summary>
    public static UIElement Password(string label, string value, Action<string> set, string? help = null)
    {
        var box = new PasswordBox { Password = value, Margin = new Thickness(0, 2, 0, 0) };

        string shown = value;
        box.PasswordChanged += (_, _) =>
        {
            if (box.Password == shown) return;

            shown = box.Password;
            set(box.Password);
        };

        return Labeled(label, box, help);
    }

    public static Button Btn(string caption, Action onClick, bool accent = false, bool enabled = true)
    {
        var b = new Button
        {
            Content = caption,
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 6, 0),
            IsEnabled = enabled
        };

        // акцентный стиль приходит вместе с темой Fluent и без неё отсутствует
        if (accent && Application.Current?.TryFindResource("AccentButtonStyle") is Style style)
            b.Style = style;

        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>
    /// The stock hyperlink is web-blue with a red hover, both hardcoded in its default style and
    /// neither readable on the dark theme. A local foreground wins over the style triggers, so
    /// the link stays in the theme's accent colour.
    /// </summary>
    public static void StyleLink(System.Windows.Documents.Hyperlink link) =>
        link.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,
                                  "AccentTextFillColorPrimaryBrush");

    /// <summary>An address shown as a link that opens it in the browser.</summary>
    public static TextBlock WebLink(string url)
    {
        var t = new TextBlock
        {
            Foreground = FgDim,
            FontSize = TextSize,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 8)
        };

        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(url));
        StyleLink(link);
        link.Click += (_, _) => OpenUrl(url);
        t.Inlines.Add(link);

        return t;
    }

    /// <summary>
    /// The donate button drawn like the README badge (shields.io "for-the-badge": grey label,
    /// Tribute in its blue), so the same thing looks the same on GitHub and in the window.
    /// </summary>
    public static UIElement Badge(string label, string value, string url)
    {
        static Border Part(string text, string color, CornerRadius corners) => new()
        {
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
            CornerRadius = corners,
            Padding = new Thickness(10, 5, 10, 5),
            Child = new TextBlock
            {
                Text = text.ToUpperInvariant(),
                Foreground = Brushes.White,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            }
        };

        var badge = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 4),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = url
        };
        badge.Children.Add(Part(label, "#555555", new CornerRadius(4, 0, 0, 4)));
        badge.Children.Add(Part(value, "#26A5E4", new CornerRadius(0, 4, 4, 0)));
        badge.MouseLeftButtonUp += (_, _) => OpenUrl(url);
        return badge;
    }

    public static void OpenUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log.Write("окно", "не удалось открыть ссылку: " + ex.Message);
        }
    }

    /// <summary>A file path shown as a link that opens the folder holding it.</summary>
    public static TextBlock PathLink(string path)
    {
        var t = new TextBlock
        {
            Foreground = FgDim,
            FontSize = TextSize,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 8)
        };

        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(path));
        StyleLink(link);
        link.Click += (_, _) => ShowInFolder(path);
        t.Inlines.Add(link);

        return t;
    }

    static void ShowInFolder(string path)
    {
        try
        {
            // /select открывает папку с выделенным файлом; без него путь к ещё не созданному
            // файлу — выключенному журналу — не открыл бы ничего
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = System.IO.File.Exists(path) ? $"/select,\"{path}\""
                          : System.IO.Directory.Exists(path) ? $"\"{path}\""
                          : $"\"{System.IO.Path.GetDirectoryName(path)}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log.Write("окно", "не удалось открыть папку " + path + ": " + ex.Message);
        }
    }

    public static StackPanel Row(params UIElement[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
        foreach (var i in items) panel.Children.Add(i);
        return panel;
    }
}

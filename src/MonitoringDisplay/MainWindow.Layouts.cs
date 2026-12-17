using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using static MonitoringDisplay.Text.Loc;

namespace MonitoringDisplay;

/// <summary>
/// The «Layouts» section: the list of layouts in order of priority, each with the conditions it
/// is shown under. What is in a layout is edited in the «Widgets» section.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The card of <see cref="_screen"/> is unfolded; at most one is.</summary>
    bool _layoutOpen;

    /// <summary>The «on the panel now» marks of the cards by layout id; filled while the section is shown.</summary>
    readonly Dictionary<string, UIElement> _activeMarks = new();

    /// <summary>The line of conditions in words on each card, by layout id.</summary>
    readonly Dictionary<string, TextBlock> _whenWords = new();

    StackPanel? _layoutList;

    UIElement LayoutsPage()
    {
        _activeMarks.Clear();
        _whenWords.Clear();
        _layoutList = new StackPanel();
        Border? opened = null;
        foreach (var layout in _settings.PanelVariants)
        {
            bool open = _layoutOpen && layout.Id == _screen;
            var card = LayoutCard(layout, open);
            if (open) opened = card;
            _layoutList.Children.Add(card);
        }

        var add = Ui.Btn(T("layouts.add"), () =>
        {
            _screen = Layouts.AddVariant(_settings, _screen).Id;
            _layoutOpen = true;
            _selected = -1;
            LayoutsEdited();
        });
        add.ToolTip = T("layouts.add.note", Layouts.VariantTitle(_settings, _screen));
        add.HorizontalAlignment = HorizontalAlignment.Left;

        var title = Ui.Header(T("nav.layout"), T("layouts.note"));
        if (title is FrameworkElement t) t.Margin = new Thickness(0, 0, 0, 10);
        var scroll = Scroll(Stack(title, _layoutList, add));
        if (opened != null) Dispatcher.BeginInvoke(() => opened.BringIntoView(), DispatcherPriority.Loaded);
        return scroll;
    }

    Border LayoutCard(LayoutConfig layout, bool open)
    {
        bool main = layout.Id == Layouts.Main;
        var name = new TextBlock
        {
            Text = Layouts.VariantTitle(_settings, layout.Id),
            Foreground = Ui.Fg,
            FontSize = Ui.TextSize,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var mark = new TextBlock { Text = T("layouts.now"), Foreground = Ui.Good, FontSize = 12, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _activeMarks[layout.Id] = mark;
        var top = new DockPanel { LastChildFill = false };
        top.Children.Add(name);
        top.Children.Add(mark);

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(top);
        words.Children.Add(_whenWords[layout.Id] = new TextBlock
        {
            Text = LayoutWords(layout),
            Foreground = Ui.FgDim,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        });

        var head = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        var grip = new TextBlock
        {
            Text = main ? "" : "",   // замок у основной: она всегда последняя
            FontFamily = Ui.IconFont,
            FontSize = 14,
            Foreground = Ui.FgDim,
            Background = Brushes.Transparent,
            Padding = new Thickness(0, 8, 12, 8),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = main ? Cursors.Arrow : Cursors.SizeNS,
            ToolTip = T(main ? "layouts.main.note" : "layouts.drag")
        };
        head.Children.Add(grip);

        var chevron = new TextBlock { Text = open ? "" : "", FontFamily = Ui.IconFont, FontSize = 12, Foreground = Ui.FgDim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(chevron, Dock.Right);
        head.Children.Add(chevron);

        var edit = Ui.Btn(T("nav.widgets"), () =>
        {
            if (_screen != layout.Id) _selected = -1;
            _screen = layout.Id;
            SyncPreview();
            _nav.SelectedIndex = WidgetSection;
        });
        edit.Margin = new Thickness(8, 0, 0, 0);
        edit.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(edit, Dock.Right);
        head.Children.Add(edit);

        if (!main)
        {
            var on = (CheckBox)Ui.Check("", layout.Enabled, v =>
            {
                if (_rebuildingUi) return;
                layout.Enabled = v;
                _host.LayoutChanged();
                Touch();
                RefreshState();
            });
            on.Margin = new Thickness(8, 0, 0, 0);
            on.Padding = new Thickness(0);
            on.VerticalAlignment = VerticalAlignment.Center;
            on.ToolTip = T("layouts.enabled");
            DockPanel.SetDock(on, Dock.Right);
            head.Children.Add(on);
        }
        head.Children.Add(words);
        head.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            if (_screen != layout.Id) _selected = -1;
            _screen = layout.Id;
            _layoutOpen = !open;
            SyncPreview();
            Dispatcher.BeginInvoke(() => ShowPage(_page), DispatcherPriority.Input);
        };

        var items = new List<UIElement> { head };
        if (open) items.AddRange(LayoutEditor(layout, name));

        var card = Card(items.ToArray());
        if (open)
        {
            card.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
            card.BorderThickness = new Thickness(2);
        }
        if (!main) MakeDraggable(grip, card, layout);
        return card;
    }

    /// <summary>When the layout is shown, in words; the first letter is a capital one.</summary>
    static string LayoutWords(LayoutConfig layout)
    {
        if (layout.Id == Layouts.Main) return T("layouts.main.words");
        if (layout.When.Count == 0) return T("layouts.never");
        var parts = layout.When.Select(c => c.Words() ?? T("when.unset.words"));
        string text = string.Join(T(layout.All ? "when.and" : "when.or"), parts);
        return Capital(text);
    }

    static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0]) + text[1..];

    IEnumerable<UIElement> LayoutEditor(LayoutConfig layout, TextBlock title)
    {
        var name = Ui.Text(T("layouts.name"), Layouts.VariantTitle(_settings, layout.Id), v =>
        {
            if (_rebuildingUi) return;
            string own = v.Trim();
            if (layout.Id is Layouts.Main or Layouts.Game)
            {
                // у встроенной раскладки пустое имя значит «по языку программы»
                layout.Name = "";
                if (own != Layouts.VariantTitle(_settings, layout.Id)) layout.Name = own;
            }
            else layout.Name = own.Length > 0 ? own : T("layouts.new");
            title.Text = Layouts.VariantTitle(_settings, layout.Id);
            FillLayoutPicker();
            Touch();
        });
        ((FrameworkElement)name).Margin = new Thickness(0, 12, 0, 4);
        yield return name;
        if (layout.Id == Layouts.Main) yield break;

        yield return Ui.Header(T("layouts.when"), T("layouts.when.note"));
        if (layout.When.Count > 1)
            yield return Ui.Combo(T("layouts.join"), new[] { false, true }, layout.All, v => T(v ? "layouts.join.all" : "layouts.join.any"), v =>
            {
                if (_rebuildingUi) return;
                layout.All = v;
                WhenEdited(layout);
            });
        foreach (var condition in layout.When) yield return ConditionBox(layout, condition);

        var add = Ui.Btn(T("when.add"), () => { });
        var menu = new ContextMenu { PlacementTarget = add, Placement = PlacementMode.Bottom };
        foreach (string kind in new[] { ConditionConfig.Game, ConditionConfig.Time, ConditionConfig.App })
        {
            // вторая «запущена игра» ничего не добавила бы
            if (kind == ConditionConfig.Game && layout.When.Any(c => c.Kind == kind)) continue;
            var item = new MenuItem { Header = T("when." + kind) };
            item.Click += (_, _) =>
            {
                var made = new ConditionConfig { Kind = kind };
                if (kind == ConditionConfig.App && !PickApp(made)) return;
                layout.When.Add(made);
                LayoutsEdited();
            };
            menu.Items.Add(item);
        }
        // условия включённых плагинов — под чертой, каждое в раскладке один раз
        var offered = Layouts.Conditions.Where(c => layout.When.All(w => w.PluginId != c.Id)).ToList();
        if (offered.Count > 0 && menu.Items.Count > 0) menu.Items.Add(new Separator());
        foreach (var condition in offered)
        {
            var item = new MenuItem { Header = new TextBlock { Text = Capital(condition.Title) } };
            item.Click += (_, _) =>
            {
                layout.When.Add(new ConditionConfig { Kind = ConditionConfig.Plugin, PluginId = condition.Id });
                LayoutsEdited();
            };
            menu.Items.Add(item);
        }
        add.Click += (_, _) => menu.IsOpen = true;

        var drop = Ui.Btn(T("layouts.delete"), () =>
        {
            Layouts.RemoveVariant(_settings, layout.Id);
            _screen = Layouts.Main;
            _selected = -1;
            _layoutOpen = false;
            LayoutsEdited();
        });
        drop.Margin = new Thickness(0);
        DockPanel.SetDock(drop, Dock.Right);
        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(drop);
        buttons.Children.Add(add);
        yield return buttons;
    }

    /// <summary>One condition: its kind with a button to remove it, and under them what the kind needs.</summary>
    UIElement ConditionBox(LayoutConfig layout, ConditionConfig condition)
    {
        var remove = SmallCross(T("when.remove"), () =>
        {
            layout.When.Remove(condition);
            LayoutsEdited();
        });
        DockPanel.SetDock(remove, Dock.Right);

        var caption = condition.Kind == ConditionConfig.Plugin
            ? Ui.Caption(Capital(condition.Words()!), condition.PluginInfo?.Note)
            : Ui.Caption(T("when." + condition.Kind), T("when." + condition.Kind + ".note"));
        ((FrameworkElement)caption).VerticalAlignment = VerticalAlignment.Center;
        var head = new DockPanel();
        head.Children.Add(remove);
        head.Children.Add(caption);

        var body = new StackPanel();
        body.Children.Add(head);
        if (condition.Kind == ConditionConfig.Time) body.Children.Add(TimeEditor(layout, condition));
        if (condition.Kind == ConditionConfig.App) body.Children.Add(AppEditor(layout, condition));

        var box = new Border { Child = body, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 8), Margin = new Thickness(0, 4, 0, 0) };
        box.BorderBrush = Ui.PanelStroke;
        return box;
    }

    UIElement TimeEditor(LayoutConfig layout, ConditionConfig condition)
    {
        var days = new UniformGrid { Rows = 1, Margin = new Thickness(0, 8, 0, 8) };
        for (int d = 1; d <= 7; d++)
        {
            int day = d;
            var b = new ToggleButton
            {
                Content = ConditionConfig.DayName(day),
                IsChecked = condition.Days.Contains(day),
                Padding = new Thickness(0, 4, 0, 4),
                Margin = new Thickness(0, 0, day < 7 ? 4 : 0, 0),
                MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            b.Click += (_, _) =>
            {
                condition.Days = (b.IsChecked == true ? condition.Days.Append(day) : condition.Days.Where(x => x != day)).Distinct().Order().ToList();
                WhenEdited(layout);
            };
            days.Children.Add(b);
        }

        TextBox Box(int value, Action<int> set)
        {
            var box = new TextBox { Text = ConditionConfig.TimeText(value), Width = 72, VerticalAlignment = VerticalAlignment.Center };
            int shown = value;
            // Время принимается по уходу из поля или Enter: «1» по дороге к «18» уже годное время,
            // и панель успела бы переключиться.
            void Commit()
            {
                int now = ConditionConfig.ParseTime(box.Text) ?? shown;
                box.Text = ConditionConfig.TimeText(now);
                if (now == shown) return;
                shown = now;
                set(now);
                WhenEdited(layout);
            }
            box.LostKeyboardFocus += (_, _) => Commit();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
            return box;
        }
        TextBlock Word(string key, double left) => new() { Text = T(key), Foreground = Ui.FgDim, FontSize = Ui.TextSize, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(left, 0, 8, 0) };

        var time = new StackPanel { Orientation = Orientation.Horizontal };
        time.Children.Add(Word("when.time.from", 0));
        time.Children.Add(Box(condition.From, v => condition.From = v));
        time.Children.Add(Word("when.time.to", 12));
        time.Children.Add(Box(condition.To, v => condition.To = v));
        return Stack(days, time);
    }

    UIElement AppEditor(LayoutConfig layout, ConditionConfig condition)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var app in condition.Apps)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var drop = SmallCross(T("game.apps.forget"), () =>
            {
                condition.Apps.Remove(app);
                LayoutsEdited();
            });
            DockPanel.SetDock(drop, Dock.Right);
            row.Children.Add(drop);
            row.Children.Add(new TextBlock
            {
                Text = app.Name,
                ToolTip = app.Path,
                Foreground = Ui.Fg,
                FontSize = Ui.TextSize,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(row);
        }
        if (condition.Apps.Count == 0) stack.Children.Add(Ui.Note(T("game.apps.empty")));
        stack.Children.Add(Ui.Row(Ui.Btn(T("game.apps.add"), () => { if (PickApp(condition)) LayoutsEdited(); })));
        stack.Children.Add(Ui.Combo(T("when.app.state"), new[] { false, true }, condition.Active, v => T(v ? "when.app.active" : "when.app.running"), v =>
        {
            if (_rebuildingUi) return;
            condition.Active = v;
            WhenEdited(layout);
        }));

        var box = new TextBox { Text = condition.Hold.ToString(), Width = 72, VerticalAlignment = VerticalAlignment.Center };
        void Commit()
        {
            // лишнее зажимается, а не число остаётся прежним; поле показывает то, что принято
            int now = int.TryParse(box.Text.Trim(), out int v) ? Math.Clamp(v, 0, ConditionConfig.MaxHold) : condition.Hold;
            box.Text = now.ToString();
            if (now == condition.Hold) return;
            condition.Hold = now;
            WhenEdited(layout);
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        stack.Children.Add(Ui.Labeled(T("when.app.hold"), box, T("when.app.hold.note")));
        box.HorizontalAlignment = HorizontalAlignment.Left;
        box.Margin = new Thickness(0, 2, 0, 0);
        return stack;
    }

    /// <summary>Adds a program of those open now to the condition; false on cancel.</summary>
    bool PickApp(ConditionConfig condition)
    {
        var dialog = new GamePickerDialog(GameApps.Running(), this);
        if (dialog.ShowDialog() != true || dialog.Result is not { } chosen) return false;
        if (!condition.Apps.Any(a => string.Equals(a.Path, chosen.Path, StringComparison.OrdinalIgnoreCase))) condition.Apps.Add(chosen);
        return true;
    }

    static Button SmallCross(string hint, Action onClick)
    {
        var b = Ui.Btn("✕", onClick);
        b.Padding = new Thickness(8, 2, 8, 2);
        b.Margin = new Thickness(8, 0, 0, 0);
        b.ToolTip = hint;
        return b;
    }

    /// <summary>The list or a condition changed: the panel picks the layout anew, the canvas and the page follow.</summary>
    void LayoutsEdited()
    {
        _host.LayoutChanged();
        SyncPreview();
        Touch();
        // после события элемента, который это вызвал: страница строится заново вместе с ним
        Dispatcher.BeginInvoke(() => { if (_page == LayoutSection) ShowPage(_page); }, DispatcherPriority.Input);
    }

    /// <summary>A value inside a condition changed. The page stays as it is: built anew, it would take the focus from the field being gone to.</summary>
    void WhenEdited(LayoutConfig layout)
    {
        _host.LayoutChanged();
        if (_whenWords.TryGetValue(layout.Id, out var words)) words.Text = LayoutWords(layout);
        Touch();
        RefreshState();
    }

    /// <summary>
    /// Moves a card by its grip. The neighbours change places under it as the pointer passes
    /// their middle; the card itself never leaves the tree, so it keeps the mouse. The order is
    /// written once, when the button is let go.
    /// </summary>
    void MakeDraggable(TextBlock grip, Border card, LayoutConfig layout)
    {
        grip.MouseLeftButtonDown += (_, e) =>
        {
            grip.CaptureMouse();
            card.Opacity = .7;
            e.Handled = true;
        };
        grip.MouseMove += (_, e) =>
        {
            if (!grip.IsMouseCaptured || _layoutList is not { } list) return;
            double y = e.GetPosition(list).Y;
            int at = list.Children.IndexOf(card);

            double Middle(UIElement other) => other.TranslatePoint(new Point(), list).Y + other.RenderSize.Height / 2;
            void Jump(int from, int to)
            {
                var other = list.Children[from];
                list.Children.RemoveAt(from);
                list.Children.Insert(to, other);
                list.UpdateLayout();
            }
            if (at > 0 && y < Middle(list.Children[at - 1])) Jump(at - 1, at);
            // последняя в списке — основная, ниже неё ничего не встаёт
            else if (at < list.Children.Count - 2 && y > Middle(list.Children[at + 1])) Jump(at + 1, at);
        };
        grip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;   // щелчок по ручке карточку не раскрывает
            grip.ReleaseMouseCapture();
        };
        grip.LostMouseCapture += (_, _) =>
        {
            card.Opacity = 1;
            int to = _layoutList?.Children.IndexOf(card) ?? -1;
            if (to < 0 || _settings.PanelVariants.IndexOf(layout) is var was && (was < 0 || was == to)) return;
            _settings.PanelVariants.RemoveAt(was);
            _settings.PanelVariants.Insert(to, layout);
            FillLayoutPicker();
            LayoutsEdited();
        };
    }

    // ---- список раскладок над холстом --------------------------------------

    ComboBox _layoutPicker = null!;
    bool _fillingPicker;

    ComboBox BuildLayoutPicker()
    {
        _layoutPicker = new ComboBox { Width = 170, ToolTip = T("canvas.layout.note"), ItemContainerStyle = Ui.WholeRow(), VerticalAlignment = VerticalAlignment.Center };
        _layoutPicker.SelectionChanged += (_, _) =>
        {
            if (!_fillingPicker && _layoutPicker.SelectedItem is ComboBoxItem { Tag: string id } && id != _screen) ChooseScreen(id);
        };
        FillLayoutPicker();
        return _layoutPicker;
    }

    /// <summary>The names, the order or the chosen layout changed.</summary>
    void FillLayoutPicker()
    {
        _fillingPicker = true;
        var want = _settings.PanelVariants.Select(l => (l.Id, Title: Layouts.VariantTitle(_settings, l.Id))).ToList();
        var have = _layoutPicker.Items.Cast<ComboBoxItem>().Select(i => ((string)i.Tag, Title: (string)i.Content)).ToList();
        if (!want.SequenceEqual(have))
        {
            _layoutPicker.Items.Clear();
            foreach (var (id, title) in want) _layoutPicker.Items.Add(new ComboBoxItem { Content = title, Tag = id });
        }
        _layoutPicker.SelectedIndex = want.FindIndex(w => w.Id == _screen);
        _fillingPicker = false;
    }
}

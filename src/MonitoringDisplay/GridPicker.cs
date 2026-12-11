using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using static MonitoringDisplay.Text.Loc;

namespace MonitoringDisplay;

/// <summary>
/// A grid drawn small: the header and the places in their sizes, as the page lays them out. A
/// grid named in words ("2 large above, 3 small below") had to be imagined; the picture shows it.
/// </summary>
public static class GridPreview
{
    // размеры сцены страницы в её пикселях: поля, промежутки, высота шапки по её виду
    const double PadTop = 12, PadBottom = 24, PadSide = 20, HeaderGap = 14, Gap = 16;

    static double HeaderHeight(string header) => header switch { "two" => 230, "stack" => 500, _ => 140 };

    static readonly (Color Fill, Color Line) HeaderColor = (Color.FromRgb(0x4a, 0x48, 0x45), Color.FromRgb(0x8a, 0x87, 0x80));
    static readonly (Color Fill, Color Line) FullColor = (Color.FromRgb(0x6e, 0x3a, 0x1c), Color.FromRgb(0xe0, 0x8a, 0x50));
    static readonly (Color Fill, Color Line) WideColor = (Color.FromRgb(0x3d, 0x34, 0x87), Color.FromRgb(0x8a, 0x80, 0xe0));
    static readonly (Color Fill, Color Line) SmallColor = (Color.FromRgb(0x0a, 0x52, 0x42), Color.FromRgb(0x3d, 0xbb, 0x8a));

    /// <summary>Column, row and span of each place, by the same auto-placement as CSS grid: row by row, never back.</summary>
    public static List<(int Col, int Row, int Cols, int Rows)> Cells(PanelGrid g)
    {
        var taken = new HashSet<(int, int)>();
        var result = new List<(int, int, int, int)>();
        int row = 0, col = 0;
        foreach (var p in g.Places)
        {
            int c = Math.Min(p.Cols, g.Columns);
            while (true)
            {
                if (col + c > g.Columns) { row++; col = 0; continue; }
                bool free = true;
                for (int dr = 0; dr < p.Rows && free; dr++)
                    for (int dc = 0; dc < c && free; dc++)
                        free = !taken.Contains((row + dr, col + dc));
                if (free) break;
                col++;
            }
            for (int dr = 0; dr < p.Rows; dr++)
                for (int dc = 0; dc < c; dc++)
                    taken.Add((row + dr, col + dc));
            result.Add((col, row, c, p.Rows));
            col += c;
        }
        return result;
    }

    /// <summary>The picture of a grid, <paramref name="width"/> wide; with captions of the header and of each place's size.</summary>
    public static FrameworkElement Draw(Aspect a, PanelGrid g, double width, bool captions)
    {
        double sceneW = a.Width * g.Scale, sceneH = a.Height * g.Scale;
        double k = width / sceneW;
        // прозрачный фон ловит мышь между местами: подсказка с названием сетки есть над всей картинкой
        var canvas = new Canvas { Width = width, Height = Math.Round(sceneH * k), ClipToBounds = true, Background = Brushes.Transparent };

        double header = HeaderHeight(a.Header);
        double top = PadTop + header + HeaderGap;
        double gridW = sceneW - 2 * PadSide, gridH = sceneH - top - PadBottom;
        double cellW = (gridW - Gap * (g.Columns - 1)) / g.Columns;
        double cellH = (gridH - Gap * (g.RowCount - 1)) / g.RowCount;

        Add(canvas, k, PadSide, PadTop, gridW, header, HeaderColor, captions ? T("grid.header") : null);
        var cells = Cells(g);
        for (int i = 0; i < cells.Count; i++)
        {
            var (col, row, cols, rows) = cells[i];
            var kind = g.Places[i].Kind;
            var color = kind switch { SlotKind.Full => FullColor, SlotKind.Wide => WideColor, _ => SmallColor };
            Add(canvas, k,
                PadSide + col * (cellW + Gap), top + row * (cellH + Gap),
                cols * cellW + (cols - 1) * Gap, rows * cellH + (rows - 1) * Gap,
                color, captions ? Layouts.KindTitle(kind) : null);
        }
        return canvas;
    }

    static void Add(Canvas canvas, double k, double x, double y, double w, double h, (Color Fill, Color Line) color, string? caption)
    {
        var box = new Border
        {
            Width = Math.Max(1, w * k),
            Height = Math.Max(1, h * k),
            Background = new SolidColorBrush(color.Fill),
            BorderBrush = new SolidColorBrush(color.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Math.Min(6, 28 * k))
        };
        if (caption != null)
            // подпись уменьшается, если в место не влезает, но не растёт
            box.Child = new Viewbox
            {
                StretchDirection = StretchDirection.DownOnly,
                Margin = new Thickness(2, 1, 2, 1),
                Child = new TextBlock { Text = caption, FontSize = 12, Foreground = new SolidColorBrush(color.Line) }
            };
        Canvas.SetLeft(box, x * k);
        Canvas.SetTop(box, y * k);
        canvas.Children.Add(box);
    }

    /// <summary>Height of the picture <see cref="Draw"/> makes <paramref name="width"/> wide.</summary>
    public static double Height(Aspect a, double width) => Math.Round(width / a.Ratio);

    /// <summary>Width of a picture in the picker: about the same area for every aspect, so a bar is not a sliver.</summary>
    public static double Width(Aspect a, double area) => Math.Min(400, Math.Round(Math.Sqrt(area * a.Ratio)));
}

/// <summary>
/// The grids of one aspect side by side as pictures; a click picks one. A drop-down could only
/// list their names.
/// </summary>
public sealed class GridPickerDialog : Window
{
    public string? Result { get; private set; }

    public GridPickerDialog(Aspect aspect, string current, string screenTitle, Window owner)
    {
        Owner = owner;
        Title = T("grid.dialog", aspect.Id, screenTitle);
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // картинки без названий: сетку видно по ней, название — в подсказке
        double width = GridPreview.Width(aspect, 40000);
        const double padding = 10, margin = 6, border = 2;
        var panel = new WrapPanel { Margin = new Thickness(12) };
        foreach (var grid in aspect.Grids)
        {
            string id = grid.Id;
            var button = new Button
            {
                Content = GridPreview.Draw(aspect, grid, width, captions: true),
                Padding = new Thickness(padding),
                Margin = new Thickness(margin),
                BorderThickness = new Thickness(border),
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = grid.Title
            };
            // рамка у всех одной толщины, чтобы выбранная сетка не сдвигала соседние
            if (id == current) button.SetResourceReference(Control.BorderBrushProperty, "AccentFillColorDefaultBrush");
            else button.BorderBrush = Brushes.Transparent;
            button.Click += (_, _) => { Result = id; DialogResult = true; };
            panel.Children.Add(button);
        }

        // по умолчанию окно вмещает три сетки в ряд и три ряда, остальные — прокруткой
        double tileW = width + 2 * (padding + margin + border);
        double tileH = GridPreview.Height(aspect, width) + 2 * (padding + margin + border);
        int columns = Math.Min(3, aspect.Grids.Length), rows = Math.Min(3, (aspect.Grids.Length + columns - 1) / columns);
        panel.Width = columns * tileW;
        var scroll = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Width = columns * tileW + 24,
            Height = rows * tileH + 24
        };
        Content = scroll;
        SizeToContent = SizeToContent.WidthAndHeight;
        // после первого показа размер свободный: окно можно растянуть, прокрутка подстроится
        ContentRendered += (_, _) =>
        {
            SizeToContent = SizeToContent.Manual;
            scroll.Width = scroll.Height = double.NaN;
        };
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MonitoringDisplay;

/// <summary>
/// The tray icon and its menu: the panel's screen, a page reload and exit. There is no window
/// yet, so this is the whole interface on the computer side.
/// </summary>
public sealed class Tray : IDisposable
{
    readonly NotifyIcon _icon;
    readonly ToolStripMenuItem _toggle = new("Скрыть панель");
    readonly ToolStripMenuItem _screens = new("Экран");
    IntPtr _hIcon;

    public event Action? OpenRequested;
    public event Action? ToggleRequested;
    public event Action<MonitorInfo>? ScreenChosen;
    public event Action? ReloadRequested;
    public event Action? ExitRequested;

    /// <summary>Supplies the attached screens and the current one when the menu opens.</summary>
    public Func<(IReadOnlyList<MonitorInfo> All, MonitorInfo? Current)>? Screens { get; set; }

    /// <summary>Whether the panel is shown now, for the caption of the toggle.</summary>
    public Func<bool>? PanelShown { get; set; }

    public Tray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => OpenRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        _toggle.Click += (_, _) => ToggleRequested?.Invoke();
        menu.Items.Add(_toggle);
        menu.Items.Add(_screens);
        menu.Items.Add("Перезагрузить панель", null, (_, _) => ReloadRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitRequested?.Invoke());

        // список экранов известен только в момент открытия: кабель могли переставить
        menu.Opening += (_, _) =>
        {
            FillScreens();
            _toggle.Text = PanelShown?.Invoke() == true ? "Скрыть панель" : "Показать панель";
        };

        _icon = new NotifyIcon { Text = "MonitoringDisplay", ContextMenuStrip = menu, Icon = Draw(), Visible = true };
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    void FillScreens()
    {
        _screens.DropDownItems.Clear();
        if (Screens == null) return;
        var (all, current) = Screens();
        foreach (var m in all)
        {
            var item = new ToolStripMenuItem(m.DisplayName)
            {
                Checked = current != null && m.DeviceName == current.DeviceName
            };
            var chosen = m;
            item.Click += (_, _) => ScreenChosen?.Invoke(chosen);
            _screens.DropDownItems.Add(item);
        }
    }

    /// <summary>
    /// A small screen with a curve on it: light body with a dark outline, which shows on both a
    /// light and a dark taskbar (Docs/Интерфейс.md, «Рисуемый значок»).
    /// </summary>
    Icon Draw()
    {
        int size = Math.Max(16, GetSystemMetrics(49 /* SM_CXSMICON */));
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            float s = size / 16f;
            var body = new RectangleF(1 * s, 3 * s, 14 * s, 10 * s);
            using var path = Rounded(body, 2 * s);
            using (var fill = new SolidBrush(Color.FromArgb(235, 238, 242))) g.FillPath(fill, path);
            using (var edge = new Pen(Color.FromArgb(30, 30, 34), Math.Max(1, size / 16))) g.DrawPath(edge, path);
            using var line = new Pen(Color.FromArgb(57, 135, 229), 1.6f * s) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLines(line, new[] { new PointF(3.5f * s, 10 * s), new PointF(6 * s, 7.5f * s), new PointF(8.5f * s, 9 * s), new PointF(12.5f * s, 5.5f * s) });
        }
        _hIcon = bmp.GetHicon();
        return Icon.FromHandle(_hIcon);
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
    }

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);
}

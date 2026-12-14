using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

using static MonitoringDisplay.Text.Loc;

namespace MonitoringDisplay;

/// <summary>
/// The tray icon and its menu: the panel's screen, a page reload and exit. There is no window
/// yet, so this is the whole interface on the computer side.
/// </summary>
public sealed class Tray : IDisposable
{
    readonly NotifyIcon _icon;
    readonly ToolStripMenuItem _open = new();
    readonly ToolStripMenuItem _toggle = new();
    readonly ToolStripMenuItem _screens = new();
    readonly ToolStripMenuItem _reload = new();
    readonly ToolStripMenuItem _exit = new();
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
        _open.Click += (_, _) => OpenRequested?.Invoke();
        _toggle.Click += (_, _) => ToggleRequested?.Invoke();
        _reload.Click += (_, _) => ReloadRequested?.Invoke();
        _exit.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(_open);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_toggle);
        menu.Items.Add(_screens);
        menu.Items.Add(_reload);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_exit);

        // список экранов известен только в момент открытия: кабель могли переставить,
        // а подписи берутся тогда же, поэтому смена языка меню не пересобирает
        menu.Opening += (_, _) =>
        {
            FillScreens();
            _open.Text = T("tray.open");
            _toggle.Text = T(PanelShown?.Invoke() == true ? "tray.hide" : "tray.show");
            _screens.Text = T("tray.screen");
            _reload.Text = T("tray.reload");
            _exit.Text = T("tray.exit");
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

    Action? _balloonClick;

    /// <summary>
    /// A toast from the tray icon. Its click goes to the last one shown: the shell shows one at
    /// a time, so an older toast cannot be clicked any more.
    /// </summary>
    public void Balloon(string text, Action onClick)
    {
        if (_balloonClick == null) _icon.BalloonTipClicked += (_, _) => _balloonClick?.Invoke();
        _balloonClick = onClick;
        _icon.ShowBalloonTip(10000, "MonitoringDisplay", text, ToolTipIcon.Info);
    }

    /// <summary>The program's ring on a dark tile (<see cref="AppIcon"/>), at the size the shell asks for.</summary>
    Icon Draw() => AppIcon.TrayIcon(Math.Max(16, GetSystemMetrics(49 /* SM_CXSMICON */)), out _hIcon);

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

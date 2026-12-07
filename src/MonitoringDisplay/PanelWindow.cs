using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MonitoringDisplay;

/// <summary>
/// The panel on its screen: a borderless window with the page in it. It never takes activation,
/// so clicking the panel does not pull the keyboard out of a game.
///
/// Full screen it covers the chosen screen and stays above the taskbar. Otherwise it is a 16:9
/// window on that screen, as wide as the scale share of the screen, at an offset from the
/// screen's corner that the user sets by dragging; the page fits the 1920×1080 scene into
/// whatever size the window has.
/// </summary>
public sealed class PanelWindow : Window
{
    const int WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2, WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232;

    readonly Config _config;
    readonly bool _sandbox;
    MonitorInfo? _screen;
    IntPtr _hwnd;
    bool _inMove;

    readonly string? _panelDir;

    public PanelView View { get; private set; }

    /// <summary>A new copy of the page in place of one whose browser died; the old one is disposed.</summary>
    public PanelView RecreateView()
    {
        var old = View;
        View = new PanelView(preview: false, devTools: _sandbox || _panelDir != null, _panelDir, _sandbox);
        Content = View;
        try { old.Dispose(); } catch (Exception ex) { Log.Write("панель", "прежняя панель не закрылась: " + ex.Message); }
        return View;
    }

    /// <summary>The user dragged the window: its new offset from the corner of the chosen screen, in pixels.</summary>
    public event Action<int, int>? Moved;

    public PanelWindow(Config config, bool sandbox, string? panelDir)
    {
        _config = config;
        _sandbox = sandbox;
        _panelDir = panelDir;

        Title = "MonitoringDisplay";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Black;

        View = new PanelView(preview: false, devTools: sandbox || panelDir != null, panelDir, sandbox);
        Content = View;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeNonActivating(_hwnd);
            if (_sandbox) Native.Cloak(_hwnd);
            HwndSource.FromHwnd(_hwnd)?.AddHook(Hook);
            Place();
        };

        // при переезде между экранами с разным масштабом WPF подгоняет размер сам, а нужен свой;
        // во время перетаскивания окно не трогается, иначе оно прыгало бы обратно под рукой
        DpiChanged += (_, _) => { if (!_inMove) Dispatcher.BeginInvoke(Place); };
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_ENTERSIZEMOVE) _inMove = true;
        else if (msg == WM_EXITSIZEMOVE)
        {
            _inMove = false;
            if (_screen != null && Native.GetWindowRect(_hwnd, out var r))
                Moved?.Invoke(r.Left - _screen.Left, r.Top - _screen.Top);
            Dispatcher.BeginInvoke(Place);
        }
        return IntPtr.Zero;
    }

    /// <summary>Puts the panel on a screen, or hides it when the screen is gone or the panel is switched off.</summary>
    public void MoveTo(MonitorInfo? screen)
    {
        _screen = screen;
        if (screen == null)
        {
            Hide();
            return;
        }
        if (!IsVisible) Show();
        Place();
    }

    /// <summary>Applies the size, place and z-order from the settings to the current screen.</summary>
    public void Place()
    {
        if (_screen == null || _hwnd == IntPtr.Zero || _inMove) return;
        var s = _screen;
        int x = s.Left, y = s.Top, w = s.Width, h = s.Height;
        bool top = true;

        if (!_config.PanelFullscreen)
        {
            w = (int)Math.Round(s.Width * Math.Clamp(_config.PanelScale, 10, 100) / 100);
            h = (int)Math.Round(w * 9.0 / 16);
            if (h > s.Height) { h = s.Height; w = (int)Math.Round(h * 16.0 / 9); }
            x = s.Left + (_config.PanelX ?? (s.Width - w) / 2);
            y = s.Top + (_config.PanelY ?? (s.Height - h) / 2);
            top = _config.PanelTopmost;
        }

        Native.SetWindowPos(_hwnd, top ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST, x, y, w, h, Native.SWP_NOACTIVATE);
    }

    /// <summary>Raises the fullscreen panel over a taskbar that came up above it; called every second.</summary>
    public void KeepAboveTaskbar()
    {
        if (_hwnd == IntPtr.Zero || _screen == null || !IsVisible || _inMove) return;
        if (!_config.PanelFullscreen && !_config.PanelTopmost) return;
        if (!Native.TaskbarAbove(_hwnd)) return;
        Log.Write("экран", "панель задач оказалась над панелью, панель поднята наверх");
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOMOVE | Native.SWP_NOSIZE);
    }

    /// <summary>
    /// Starts dragging the window with the mouse, on the page's request while moving is allowed.
    /// Runs after the page's message handler, not inside it: the move loop is a nested message
    /// loop, which WebView2 event handlers must not run. If the button is already up, nothing
    /// starts: the system move without a held button waits for the arrow keys instead.
    /// </summary>
    public void BeginDrag()
    {
        if (_config.PanelFullscreen || _hwnd == IntPtr.Zero) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!Native.LeftButtonDown()) return;
            Native.ReleaseCapture();
            Native.SendMessage(_hwnd, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
        });
    }
}

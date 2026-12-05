using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MonitoringDisplay;

/// <summary>
/// The panel on its screen: a borderless window over the whole chosen screen with the page in it.
/// It never takes activation, so clicking the panel does not pull the keyboard out of a game.
/// </summary>
public sealed class PanelWindow : Window
{
    readonly bool _sandbox;
    MonitorInfo? _screen;
    IntPtr _hwnd;

    public PanelView View { get; }

    public PanelWindow(bool sandbox, string? panelDir)
    {
        _sandbox = sandbox;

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
            Place();
        };

        // при переезде между экранами с разным масштабом WPF подгоняет размер сам, а нужен экран целиком
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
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

    void Place()
    {
        if (_screen == null || _hwnd == IntPtr.Zero) return;
        Native.SetWindowPos(_hwnd, IntPtr.Zero, _screen.Left, _screen.Top, _screen.Width, _screen.Height,
                            Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
    }
}

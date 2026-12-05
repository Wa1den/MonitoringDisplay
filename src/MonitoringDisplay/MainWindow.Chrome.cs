using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace MonitoringDisplay;

/// <summary>
/// The window frame as in CaseLight: the content extended over the title bar, on a backdrop
/// material drawn by the system (Docs/Интерфейс.md, «Заголовок окна»).
///
/// The caption buttons are left to DWM: buttons of our own would have to answer WM_NCHITTEST
/// by hand for the snap layouts flyout to appear over maximise (dotnet/wpf#4825).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Height of the title bar row; the system caption buttons stay at its top edge.</summary>
    const double TitleHeight = 48;

    /// <summary>Space between the canvas tools and the caption buttons.</summary>
    const double CaptionGap = 8;

    WindowChrome _chrome = null!;
    IntPtr _hwnd;

    /// <summary>Width of the three caption buttons; an estimate until DWM has been asked.</summary>
    double _captionWidth = 138;

    void SetupChrome()
    {
        _chrome = new WindowChrome
        {
            CaptionHeight = TitleHeight,
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = SystemParameters.WindowResizeBorderThickness,
            UseAeroCaptionButtons = true,
            CornerRadius = new CornerRadius(0)
        };
        WindowChrome.SetWindowChrome(this, _chrome);
        Background = Brushes.Transparent;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_hwnd)?.AddHook(ChromeHook);
            ApplyBackdrop();
            UpdateChromeMetrics();
        };

        StateChanged += (_, _) => UpdateChromeMetrics();
        DpiChanged += (_, _) => UpdateChromeMetrics();
    }

    /// <summary>The program name over the section rail: the logo where the section glyphs stand, the name where their captions begin.</summary>
    StackPanel BuildTitleName()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(18, 0, 12, 0)   // поле рейла 6 плюс отступ пункта списка 12
        };
        row.Children.Add(new Image { Source = Logo(32), Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock
        {
            Text = "MonitoringDisplay",
            Foreground = Ui.Fg,
            FontSize = 12,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        return row;
    }

    /// <summary>
    /// The program's mark, drawn rather than loaded: a small screen with a chart line, the
    /// same picture as the tray icon.
    /// </summary>
    public static BitmapSource Logo(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double s = size / 16.0;
            var body = new Rect(1 * s, 3 * s, 14 * s, 10 * s);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(235, 238, 242)),
                                    new Pen(new SolidColorBrush(Color.FromRgb(30, 30, 34)), Math.Max(1, s)), body, 2 * s, 2 * s);
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(new Point(3.5 * s, 10 * s), false, false);
                g.PolyLineTo(new[] { new Point(6 * s, 7.5 * s), new Point(8.5 * s, 9 * s), new Point(12.5 * s, 5.5 * s) }, true, true);
            }
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(57, 135, 229)), 1.6 * s) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>
    /// Mica Alt under the window. The Fluent theme sets Mica itself when it styles the window,
    /// so the choice is written after it: once the handle exists and after every theme or
    /// colour change, queued behind whatever the theme does with the same message.
    /// </summary>
    void ApplyBackdrop()
    {
        if (_hwnd == IntPtr.Zero) return;
        int type = DWMSBT_TABBEDWINDOW;
        DwmSetWindowAttribute(_hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));

        // с включённым в Windows цветом заголовков DWM заливает им полосу заголовка поверх содержимого
        int none = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(_hwnd, DWMWA_CAPTION_COLOR, ref none, sizeof(int));
    }

    IntPtr ChromeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is WM_SETTINGCHANGE or WM_THEMECHANGED or WM_DWMCOLORIZATIONCOLORCHANGED)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ApplyBackdrop));
        return IntPtr.Zero;
    }

    /// <summary>
    /// Keeps the title bar clear of the caption buttons, and the content on screen while
    /// maximised: a maximised window hangs its resize frame past the screen edges, 8 px at 100 %.
    /// </summary>
    void UpdateChromeMetrics()
    {
        if (_hwnd == IntPtr.Zero || WindowState == WindowState.Minimized) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        if (DwmGetWindowAttribute(_hwnd, DWMWA_CAPTION_BUTTON_BOUNDS, out var bounds, Marshal.SizeOf<RECT>()) == 0
            && bounds.Right > bounds.Left)
            _captionWidth = (bounds.Right - bounds.Left) / dpi.DpiScaleX;

        double frame = 0;
        if (WindowState == WindowState.Maximized)
        {
            uint dpiValue = (uint)Math.Round(96 * dpi.DpiScaleX);
            frame = (GetSystemMetricsForDpi(SM_CXSIZEFRAME, dpiValue) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpiValue)) / dpi.DpiScaleX;
        }

        _root.Margin = new Thickness(frame);
        _chrome.CaptionHeight = TitleHeight + frame;
        _canvasTools.Margin = new Thickness(0, 0, _captionWidth + CaptionGap, 0);
    }

    const int WM_SETTINGCHANGE = 0x001A;
    const int WM_THEMECHANGED = 0x031A;
    const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
    const int DWMWA_CAPTION_BUTTON_BOUNDS = 5;
    const int DWMWA_CAPTION_COLOR = 35;
    const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    const int DWMSBT_TABBEDWINDOW = 4;   // Mica Alt
    const int SM_CXSIZEFRAME = 32;
    const int SM_CXPADDEDBORDER = 92;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

    [DllImport("user32.dll")]
    static extern int GetSystemMetricsForDpi(int index, uint dpi);
}

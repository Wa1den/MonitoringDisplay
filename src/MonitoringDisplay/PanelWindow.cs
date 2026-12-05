using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MonitoringDisplay;

/// <summary>
/// The panel: a borderless window over the whole chosen screen with the page in WebView2.
///
/// The page lives inside the exe and is served from resources under https://panel.local, so
/// a single-file build carries it and nothing is listening on a port. With --panel-dir the
/// files are read from that folder instead, for editing the page without a rebuild.
/// </summary>
public sealed class PanelWindow : Window
{
    const string Origin = "https://panel.local/";

    readonly WebView2 _web = new();
    readonly bool _sandbox;
    readonly string? _panelDir;
    MonitorInfo? _screen;
    IntPtr _hwnd;

    /// <summary>A string message from the page, on the UI thread.</summary>
    public event Action<string>? Message;

    public bool Ready { get; private set; }

    public PanelWindow(bool sandbox, string? panelDir)
    {
        _sandbox = sandbox;
        _panelDir = panelDir;

        Title = "MonitoringDisplay";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Black;

        _web.DefaultBackgroundColor = System.Drawing.Color.Black;   // без белой вспышки до загрузки страницы
        _web.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                          "MonitoringDisplay", sandbox ? "WebView2-sandbox" : "WebView2")
        };
        Content = _web;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeNonActivating(_hwnd);
            if (_sandbox) Native.Cloak(_hwnd);
            Place();
        };

        // при переезде между экранами с разным масштабом WPF подгоняет размер сам, а нужен экран целиком
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        Loaded += async (_, _) => await InitWebAsync();
    }

    /// <summary>Puts the panel on a screen, or hides it when the screen is gone.</summary>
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

    async Task InitWebAsync()
    {
        try
        {
            await _web.EnsureCoreWebView2Async();
        }
        catch (Exception ex)
        {
            Log.Write("панель", "WebView2 не запустился: " + ex.Message);
            return;
        }

        var core = _web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDevToolsEnabled = _sandbox || _panelDir != null;

        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            string path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
            if (path.Length == 0) path = "index.html";
            var stream = OpenAsset(path);
            e.Response = stream == null
                ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : core.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: " + Mime(path) + "\nCache-Control: no-store");
        };

        core.WebMessageReceived += (_, e) =>
        {
            string? text = null;
            try { text = e.TryGetWebMessageAsString(); } catch (ArgumentException) { }
            if (text != null) Message?.Invoke(text);
        };

        core.NavigationStarting += (_, _) => Ready = false;
        core.ProcessFailed += (_, e) =>
        {
            Log.Write("панель", "процесс WebView2 упал: " + e.ProcessFailedKind + ", страница перезагружается");
            Ready = false;
            Dispatcher.BeginInvoke(() => { try { _web.CoreWebView2?.Reload(); } catch { } });
        };

        core.Navigate(Origin + "index.html");
    }

    /// <summary>Called by the host once the page has said it is ready.</summary>
    public void MarkReady() => Ready = true;

    public void Reload()
    {
        Ready = false;
        _web.CoreWebView2?.Reload();
    }

    public void Post(string json)
    {
        if (!Ready || _web.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(json); }
        catch (Exception ex) { Log.Write("панель", "сообщение странице: " + ex.Message); }
    }

    /// <summary>The page as a PNG, for checking a sandbox run without looking at the screen.</summary>
    public async Task SnapshotAsync(string file)
    {
        if (_web.CoreWebView2 == null) return;
        using var fs = File.Create(file);
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
    }

    Stream? OpenAsset(string path)
    {
        if (path.Contains("..")) return null;
        if (_panelDir != null)
        {
            string file = Path.Combine(_panelDir, path.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(file) ? new MemoryStream(File.ReadAllBytes(file)) : null;
        }

        var asm = Assembly.GetExecutingAssembly();
        return asm.GetManifestResourceStream("panel/" + path) ?? asm.GetManifestResourceStream("panel/" + path.Replace('/', '\\'));
    }

    static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".woff2" => "font/woff2",
        _ => "application/octet-stream"
    };
}

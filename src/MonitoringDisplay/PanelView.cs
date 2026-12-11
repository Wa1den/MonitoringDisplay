using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MonitoringDisplay;

/// <summary>
/// The panel page in a WebView2: on its own screen, and as the canvas of the settings window.
///
/// The page lives inside the exe and is served from resources under https://panel.local, so
/// a single-file build carries it and nothing listens on a port. With --panel-dir the files
/// are read from that folder instead, for editing the page without a rebuild.
/// </summary>
public sealed class PanelView : WebView2
{
    const string Origin = "https://panel.local/";

    readonly string? _panelDir;
    readonly bool _devTools;

    /// <summary>The canvas copy: clicks on cards are reported, the screen and selection come from the window.</summary>
    public bool IsPreview { get; }

    /// <summary>A message from the page, on the UI thread.</summary>
    public event Action<PanelView, string>? Message;

    public bool Ready { get; private set; }

    /// <summary>The browser process is gone: this control cannot come back and must be replaced by a new one.</summary>
    public event Action<PanelView>? BrowserLost;

    /// <summary>The cover of the playing track by its key, for https://panel.local/cover?k=…</summary>
    public static Func<string, (byte[] Data, string Mime)?>? Covers { get; set; }

    /// <summary>Icons of the programs in the process top by key, for https://panel.local/icon?k=…</summary>
    public static Func<string, (byte[] Data, string Mime)?>? Icons { get; set; }

    public PanelView(bool preview, bool devTools, string? panelDir, bool sandbox)
    {
        IsPreview = preview;
        _devTools = devTools;
        _panelDir = panelDir;

        DefaultBackgroundColor = System.Drawing.Color.Black;   // без белой вспышки до загрузки страницы

        // Обе копии страницы живут в одном окружении WebView2 и в одной папке данных. Песочница
        // держит её в своей папке: с общей папкой проба цеплялась к процессу браузера
        // предыдущей пробы и теряла страницу, когда тот завершался.
        CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = sandbox
                ? Path.Combine(Config.Folder, "WebView2")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MonitoringDisplay", "WebView2")
        };

        Loaded += async (_, _) => await InitAsync();
        SizeChanged += (_, _) => QueueCorners();
        Loaded += (_, _) => QueueCorners();
        DpiChanged += (_, _) => QueueCorners();
    }

    /// <summary>
    /// Radius of the rounded corners, in device-independent units; 0 leaves the view square.
    /// The view is a window of its own over WPF, so neither a rounded border nor a clip of WPF
    /// reaches it: its window gets a rounded region instead, the card radius of the settings
    /// window for the canvas. The region has no smoothing, which at 8 units is not seen.
    /// </summary>
    public double Corners { get; set; }

    void QueueCorners()
    {
        if (Corners <= 0) return;
        // окно браузера получает новый размер при раскладке, после события: регион ставится за ней
        Dispatcher.BeginInvoke(ApplyCorners, System.Windows.Threading.DispatcherPriority.Render);
    }

    void ApplyCorners()
    {
        if (Handle == IntPtr.Zero || !GetClientRect(Handle, out var r) || r.Right <= 0 || r.Bottom <= 0) return;
        int d = (int)Math.Round(2 * Corners * System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX);
        // регион переходит окну; прежний система освобождает сама
        SetWindowRgn(Handle, CreateRoundRectRgn(0, 0, r.Right + 1, r.Bottom + 1, d, d), true);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    async Task InitAsync()
    {
        if (CoreWebView2 != null) return;
        try
        {
            await EnsureCoreWebView2Async();
        }
        catch (Exception ex)
        {
            Log.Write("панель", "WebView2 не запустился: " + ex.Message);
            return;
        }

        var core = CoreWebView2!;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDevToolsEnabled = _devTools;

        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var uri = new Uri(e.Request.Uri);
            string path = uri.AbsolutePath.TrimStart('/');
            if (path.Length == 0) path = "index.html";

            if (path is "cover" or "icon")
            {
                string key = System.Web.HttpUtility.ParseQueryString(uri.Query)["k"] ?? "";
                var cover = (path == "cover" ? Covers : Icons)?.Invoke(key);
                e.Response = cover is { } c
                    ? core.Environment.CreateWebResourceResponse(new MemoryStream(c.Data), 200, "OK", "Content-Type: " + c.Mime)
                    : core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }

            var stream = OpenAsset(path);
            e.Response = stream == null
                ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : core.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: " + Mime(path) + "\nCache-Control: no-store");
        };

        core.WebMessageReceived += (_, e) =>
        {
            string? text = null;
            try { text = e.TryGetWebMessageAsString(); } catch (ArgumentException) { }
            if (text == null) return;
            if (text == "ready") Ready = true;
            Message?.Invoke(this, text);
        };

        core.NavigationStarting += (_, _) => Ready = false;
        core.ProcessFailed += (_, e) =>
        {
            Ready = false;
            // Упал процесс браузера: ядро мёртвое, Reload ничего не делает, и WebView2 требует
            // новый элемент. 07.12.2026 так панель и холст рабочей копии остались чёрными:
            // дамп показал хук RivaTuner (RTSSHooks64.dll) в новом процессе msedgewebview2.
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                Log.Write("панель", "процесс браузера WebView2 завершился, " + (IsPreview ? "холст" : "панель") + " создаётся заново");
                Dispatcher.BeginInvoke(() => BrowserLost?.Invoke(this));
                return;
            }
            Log.Write("панель", "процесс WebView2 упал: " + e.ProcessFailedKind + ", страница перезагружается");
            Dispatcher.BeginInvoke(() => { try { CoreWebView2?.Reload(); } catch { } });
        };

        core.Navigate(Origin + (IsPreview ? "index.html?preview" : "index.html"));
    }

    /// <summary>Reloads the page; the history comes back with the page's next "ready".</summary>
    public new void Reload()
    {
        Ready = false;
        CoreWebView2?.Reload();
    }

    /// <summary>
    /// Puts a hidden page to sleep: no scripts, no timers, no drawing. WebView2 wakes it by
    /// itself when the control is shown again.
    ///
    /// TrySuspend refuses while the browser still counts itself visible, and the control tells
    /// it so in its own handler of the same visibility change, which may run after ours. So the
    /// call waits for the dispatcher to finish the change. The refusal comes back with the
    /// misleading message "members cannot be accessed after the control is disposed".
    /// </summary>
    public async Task SuspendAsync()
    {
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        if (CoreWebView2 == null || IsVisible) return;
        try { await CoreWebView2.TrySuspendAsync(); }
        catch (Exception ex) { Log.Write("панель", (IsPreview ? "холст" : "панель") + " не усыплена: " + ex.Message); }
    }

    /// <summary>Wakes a page put to sleep by <see cref="SuspendAsync"/>, not waiting for WebView2 to notice it is shown.</summary>
    public void Resume()
    {
        try { if (CoreWebView2 is { IsSuspended: true } core) core.Resume(); }
        catch (Exception ex) { Log.Write("панель", (IsPreview ? "холст" : "панель") + " не разбужена: " + ex.Message); }
    }

    public void Post(string json)
    {
        if (!Ready || CoreWebView2 == null) return;
        try { CoreWebView2.PostWebMessageAsJson(json); }
        catch (Exception ex) { Log.Write("панель", "сообщение странице: " + ex.Message); }
    }

    /// <summary>
    /// The page as a PNG, for checking a sandbox run without looking at the screen. After the
    /// browser process is gone the capture never completes, so it is given up after a few seconds:
    /// otherwise the sandbox loop would hang and --exit-after would never fire.
    /// </summary>
    public async Task SnapshotAsync(string file)
    {
        if (CoreWebView2 == null) return;
        var png = new MemoryStream();   // без using: брошенный снимок может дописать в поток позже
        await CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png).WaitAsync(TimeSpan.FromSeconds(4));
        // через временный файл: снимок окна настроек читает canvas.png с тем же шагом в 5 с и
        // попадал на недописанный файл, холста на снимке не было
        File.WriteAllBytes(file + ".tmp", png.ToArray());
        File.Move(file + ".tmp", file, overwrite: true);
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

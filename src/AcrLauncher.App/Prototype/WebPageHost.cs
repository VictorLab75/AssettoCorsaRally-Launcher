using System.Runtime.InteropServices;
using AcrLauncher.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;

namespace AcrLauncher.App.Prototype;

/// <summary>
/// A web page inside the window (ACR Launcher Prototype): WebView2, the Edge runtime Windows ships, in a child window.
/// Every request of the page (https://&lt;host&gt;/...) is answered in-process by <see cref="Answer"/>: files from
/// <see cref="Folder"/>, anything else by the page's API. Nothing listens on a port.
/// </summary>
public sealed class WebPageHost : NativeControlHost
{
    public required string Host { get; init; }
    public required string Folder { get; init; }
    /// <summary>(method, path, query, body) → (status, content type, bytes); runs on a worker thread.</summary>
    public required Func<string, string, IReadOnlyDictionary<string, string>, string?, (int Status, string Type, byte[] Body)> Answer { get; init; }
    /// <summary>Shown in the host when WebView2 can't start (no runtime).</summary>
    public event Action<string>? Failed;

    IntPtr _hwnd;
    CoreWebView2Controller? _controller;
    CoreWebView2Environment? _env;
    bool _loaded;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(int exStyle, string cls, string? name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        _hwnd = CreateWindowExW(0, "STATIC", null, WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN, 0, 0, 100, 100, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Dispatcher.UIThread.Post(() => _ = StartAsync());
        return new PlatformHandle(_hwnd, "HWND");
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        try { _controller?.Close(); } catch { }
        _controller = null;
        DestroyWindow(control.Handle);
        _hwnd = IntPtr.Zero;
    }

    async Task StartAsync()
    {
        try
        {
            // the browser profile next to the launcher's other data
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "webview2");
            _env ??= await CoreWebView2Environment.CreateAsync(null, data);
            if (_hwnd == IntPtr.Zero) return;
            _controller = await _env.CreateCoreWebView2ControllerAsync(_hwnd);
            _controller.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 11, 12, 14);
            var wv = _controller.CoreWebView2;
            wv.Settings.AreDevToolsEnabled = true;
            wv.Settings.IsStatusBarEnabled = false;
            wv.Settings.AreDefaultContextMenusEnabled = true;
            wv.AddWebResourceRequestedFilter($"https://{Host}/*", CoreWebView2WebResourceContext.All);
            wv.WebResourceRequested += OnRequest;
            Fit();
            wv.Navigate($"https://{Host}/index.html");
            _loaded = true;
        }
        catch (Exception e)
        {
            Failed?.Invoke(e is WebView2RuntimeNotFoundException
                ? L.T("The Microsoft Edge WebView2 runtime isn't installed: get it from Microsoft (WebView2 Runtime) to use this page.")
                : e.Message);
        }
    }

    /// <summary>Loads the page again (after the mods changed).</summary>
    public void Reload()
    {
        if (_loaded && _controller != null) _controller.CoreWebView2.Navigate($"https://{Host}/index.html");
    }

    void OnRequest(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = _env!;
        var uri = new Uri(e.Request.Uri);
        var method = e.Request.Method;
        string? body = null;
        if (e.Request.Content is { } st)
            using (var r = new StreamReader(st)) body = r.ReadToEnd();
        var query = new Dictionary<string, string>();
        foreach (var kv in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = kv.IndexOf('=');
            query[Uri.UnescapeDataString(i < 0 ? kv : kv[..i])] = i < 0 ? "" : Uri.UnescapeDataString(kv[(i + 1)..].Replace('+', ' '));
        }
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        var deferral = e.GetDeferral();
        Task.Run(() =>
        {
            (int Status, string Type, byte[] Body) res;
            try { res = path.StartsWith("/api/", StringComparison.Ordinal) || path == "/img" ? Answer(method, path, query, body) : File(path); }
            catch (Exception x) { res = (500, "text/plain", System.Text.Encoding.UTF8.GetBytes(x.Message)); }
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    e.Response = env.CreateWebResourceResponse(new MemoryStream(res.Body), res.Status, res.Status == 200 ? "OK" : "Error",
                        $"Content-Type: {res.Type}\r\nCache-Control: no-store");
                }
                catch { }
                finally { deferral.Complete(); }
            });
        });
    }

    (int, string, byte[]) File(string path)
    {
        var rel = path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(Folder, rel));
        if (!full.StartsWith(Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(full))
            return (404, "text/plain", []);
        var type = Path.GetExtension(full).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8", ".js" => "text/javascript", ".css" => "text/css", ".json" => "application/json",
            ".png" => "image/png", ".svg" => "image/svg+xml", _ => "application/octet-stream",
        };
        return (200, type, System.IO.File.ReadAllBytes(full));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var s = base.ArrangeOverride(finalSize);
        Dispatcher.UIThread.Post(Fit, DispatcherPriority.Render);
        return s;
    }

    void Fit()
    {
        if (_controller == null) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        _controller.Bounds = new System.Drawing.Rectangle(0, 0, (int)Math.Ceiling(Bounds.Width * scale), (int)Math.Ceiling(Bounds.Height * scale));
        _controller.IsVisible = IsEffectivelyVisible;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) Dispatcher.UIThread.Post(Fit);
    }
}

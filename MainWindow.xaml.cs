using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace WindowsPlay;

public partial class MainWindow : Window
{
    private readonly LandscapeService _landscapeService = new();
    private LocalAppServer? _server;
    private bool _isFullscreen;
    private WindowState _previousState = WindowState.Normal;
    private WindowStyle _previousStyle = WindowStyle.SingleBorderWindow;
    private ResizeMode _previousResizeMode = ResizeMode.CanResize;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => EnableDarkTitleBar();
    }

    private void EnableDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int useDarkMode = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE (20 on Windows 10 20H1+ / Windows 11)
            DwmSetWindowAttribute(hwnd, 20, ref useDarkMode, sizeof(int));
        }
        catch
        {
            // Ignore on older OS versions.
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            _server = new LocalAppServer(webRoot, _landscapeService);
            _server.Start();

            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WindowsPlay",
                "WebView2Profile");
            Directory.CreateDirectory(userDataFolder);

            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
            await Browser.EnsureCoreWebView2Async(env);

            var settings = Browser.CoreWebView2.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.AreDevToolsEnabled = true;

            Browser.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
            Browser.CoreWebView2.NewWindowRequested += CoreWebView2_NewWindowRequested;
            Browser.CoreWebView2.ContainsFullScreenElementChanged += CoreWebView2_ContainsFullScreenElementChanged;
            Browser.CoreWebView2.Navigate(_server.BaseUrl);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"No se pudo iniciar el reproductor de video.\n\nDetalles: {ex.Message}",
                "WindowsPlay",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void CoreWebView2_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        OpenExternalUrl(e.Uri);
    }

    private void CoreWebView2_ContainsFullScreenElementChanged(object? sender, object e)
    {
        if (Browser.CoreWebView2.ContainsFullScreenElement != _isFullscreen)
        {
            ToggleFullscreen();
        }
    }

    private void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (!doc.RootElement.TryGetProperty("action", out var actionEl))
                return;

            var action = actionEl.GetString();
            switch (action)
            {
                case "toggleFullscreen":
                    Dispatcher.Invoke(ToggleFullscreen);
                    break;
                case "exitFullscreen":
                    if (_isFullscreen)
                        Dispatcher.Invoke(ToggleFullscreen);
                    break;
                case "openExternal":
                    if (doc.RootElement.TryGetProperty("url", out var urlEl))
                        OpenExternalUrl(urlEl.GetString());
                    break;
                case "setTitle":
                    if (doc.RootElement.TryGetProperty("title", out var titleEl))
                    {
                        var t = titleEl.GetString();
                        if (!string.IsNullOrWhiteSpace(t))
                            Dispatcher.Invoke(() => Title = t);
                    }
                    break;
            }
        }
        catch
        {
            // Ignore malformed messages.
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _isFullscreen)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
    }

    public void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _previousStyle = WindowStyle;
            _previousState = WindowState;
            _previousResizeMode = ResizeMode;

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            _isFullscreen = true;
        }
        else
        {
            WindowStyle = _previousStyle;
            ResizeMode = _previousResizeMode;
            WindowState = _previousState;
            _isFullscreen = false;
        }

        try
        {
            Browser.CoreWebView2?.PostWebMessageAsJson(
                JsonSerializer.Serialize(new { @event = "fullscreenChanged", isFullscreen = _isFullscreen }));
        }
        catch { }
    }

    private static void OpenExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
        }
        catch { }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _server?.Dispose();
        _landscapeService.Dispose();
    }
}

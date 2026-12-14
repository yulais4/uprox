using System.Security.Cryptography.X509Certificates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using UProx.Core;
using UProx.Localization;
using UProx.Services;

namespace UProx.Views;

/// <summary>
/// Proxmox's own noVNC / xterm.js console page in WebView2.
/// The session ticket is passed as the PVEAuthCookie cookie, so no second login is needed.
/// </summary>
public sealed class ConsoleView : UserControl
{
    private readonly WebView2 _web = new();
    private readonly ProgressRing _ring = new() { IsActive = true, Width = 40, Height = 40 };
    private readonly InfoBar _error = new() { IsOpen = false, Severity = InfoBarSeverity.Error, Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Top };
    private readonly ProxmoxClient _client;
    private bool _closed;

    public Uri Uri { get; }

    /// <summary>Title reported by the console page.</summary>
    public event EventHandler<string>? TitleChanged;

    public ConsoleView(ProxmoxClient client, Uri uri)
    {
        _client = client;
        Uri = uri;
        var grid = new Grid();
        grid.Children.Add(_web);
        grid.Children.Add(_ring);
        grid.Children.Add(_error);
        Content = grid;
        _ = InitializeAsync();
    }

    /// <summary>Reloads the console page (e.g. after the guest was started).</summary>
    public void Reload()
    {
        if (_web.CoreWebView2 is { } core)
        {
            _error.IsOpen = false;
            core.Navigate(Uri.ToString());
        }
    }

    /// <summary>Closes the browser and the connection to the server.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        try
        {
            _web.Close();
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 close failed", ex);
        }
    }

    private async Task InitializeAsync()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.WebViewDataDir);
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, AppPaths.WebViewDataDir, new CoreWebView2EnvironmentOptions());
            await _web.EnsureCoreWebView2Async(env);
            if (_closed) return;
            var core = _web.CoreWebView2;

            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            core.ServerCertificateErrorDetected += OnCertificateError;
            core.NewWindowRequested += (sender, e) =>
            {
                // Links from the console page open in the default browser.
                e.Handled = true;
                _ = Windows.System.Launcher.LaunchUriAsync(new Uri(e.Uri));
            };
            core.DocumentTitleChanged += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(core.DocumentTitle) && !core.DocumentTitle.StartsWith("http", StringComparison.Ordinal))
                    TitleChanged?.Invoke(this, core.DocumentTitle);
            };
            _web.NavigationCompleted += (_, e) =>
            {
                _ring.IsActive = false;
                _ring.Visibility = Visibility.Collapsed;
                if (!e.IsSuccess)
                {
                    _error.Title = L.T("Не удалось открыть консоль", "Cannot open the console");
                    _error.Message = e.WebErrorStatus.ToString();
                    _error.IsOpen = true;
                }
            };

            if (_client.Ticket != null)
            {
                var cookie = core.CookieManager.CreateCookie("PVEAuthCookie", Uri.EscapeDataString(_client.Ticket), Uri.Host, "/");
                cookie.IsSecure = true;
                core.CookieManager.AddOrUpdateCookie(cookie);
            }

            core.Navigate(Uri.ToString());
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 init failed", ex);
            _ring.IsActive = false;
            _error.Title = L.T("Не удалось запустить WebView2", "Cannot start WebView2");
            _error.Message = ex.Message + L.T("\nУстановите Microsoft Edge WebView2 Runtime.", "\nInstall the Microsoft Edge WebView2 Runtime.");
            _error.IsOpen = true;
        }
    }

    private void OnCertificateError(CoreWebView2 sender, CoreWebView2ServerCertificateErrorDetectedEventArgs e)
    {
        // Accept only the certificate the user already trusted at login (pinned fingerprint).
        try
        {
            using var cert = X509Certificate2.CreateFromPem(e.ServerCertificate.ToPemEncoding());
            var fp = ProxmoxClient.ComputeFingerprint(cert);
            e.Action = _client.PinnedFingerprint != null && string.Equals(fp, _client.PinnedFingerprint, StringComparison.OrdinalIgnoreCase)
                ? CoreWebView2ServerCertificateErrorAction.AlwaysAllow
                : CoreWebView2ServerCertificateErrorAction.Cancel;
        }
        catch (Exception ex)
        {
            Log.Error("Certificate check in console failed", ex);
            e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        }
    }
}

/// <summary>Console in a separate window.</summary>
public sealed class ConsoleWindow : Window
{
    private static readonly List<ConsoleWindow> Open = new();
    private readonly ConsoleView _view;

    private ConsoleWindow(ProxmoxClient client, Uri uri, string title)
    {
        Title = title;
        _view = new ConsoleView(client, uri);
        _view.TitleChanged += (_, t) => Title = t;
        Content = _view;
        // Follow the app theme, not only the system one.
        _view.RequestedTheme = App.MainWindow.AppTheme;
        AppWindow.TitleBar.PreferredTheme = App.MainWindow.AppTheme == ElementTheme.Dark
            ? Microsoft.UI.Windowing.TitleBarTheme.Dark
            : Microsoft.UI.Windowing.TitleBarTheme.Light;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1120, 820));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "UProx.ico"));
        Closed += (_, _) =>
        {
            Open.Remove(this);
            _view.Close();
        };
    }

    public static void Show(ProxmoxClient client, Uri uri, string title)
    {
        var existing = Open.FirstOrDefault(w => w._view.Uri == uri);
        if (existing != null)
        {
            existing.Activate();
            return;
        }
        var window = new ConsoleWindow(client, uri, title);
        Open.Add(window);
        window.Activate();
    }
}

/// <summary>"Console" tab content: the embedded console plus a toolbar (reload / open in a window).</summary>
public sealed class ConsoleTab : UserControl
{
    private readonly Func<Uri> _uri;
    private readonly string _title;
    private readonly Grid _host = new();
    private ConsoleView? _view;

    public ConsoleTab(Func<Uri> uri, string title)
    {
        _uri = uri;
        _title = title;

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        var reload = new Button { Content = Icon("", L.T("Переподключить", "Reconnect")) };
        reload.Click += (_, _) => Restart();
        var popout = new Button { Content = Icon("", L.T("Открыть в отдельном окне", "Open in a separate window")) };
        popout.Click += (_, _) => PopOut();
        bar.Children.Add(reload);
        bar.Children.Add(popout);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(bar);
        var frame = new Border { Child = _host, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        frame.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);
        Content = root;

        if (Session.Current is not { } s || !s.CanUseWebConsole)
        {
            _host.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = L.T("Консоль недоступна", "Console unavailable"),
                Message = L.T("Встроенная консоль работает только при входе по паролю: для API-токена Proxmox не выдаёт билет для noVNC/xterm.js.",
                    "The embedded console needs a password login: Proxmox does not issue a noVNC/xterm.js ticket for API tokens."),
                Margin = new Thickness(16),
            });
            reload.IsEnabled = popout.IsEnabled = false;
        }
    }

    private static StackPanel Icon(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        sp.Children.Add(new TextBlock { Text = text });
        return sp;
    }

    /// <summary>Connects on first display.</summary>
    public void Activate()
    {
        if (_view is null && Session.Current is { CanUseWebConsole: true }) Restart();
    }

    private void Restart()
    {
        if (Session.Current is not { } s) return;
        Shutdown();
        _view = new ConsoleView(s.Client, _uri());
        _host.Children.Add(_view);
    }

    private void PopOut()
    {
        if (Session.Current is not { } s) return;
        Shutdown();
        ConsoleWindow.Show(s.Client, _uri(), _title);
    }

    /// <summary>Disconnects (the tab connects again when shown).</summary>
    public void Shutdown()
    {
        if (_view is null) return;
        _view.Close();
        _host.Children.Remove(_view);
        _view = null;
    }
}

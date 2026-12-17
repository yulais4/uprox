using System.Security.Cryptography.X509Certificates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using UProx.Core;
using UProx.Core.Models;
using UProx.Localization;
using UProx.Services;

namespace UProx.Views;

/// <summary>
/// Proxmox's own noVNC / xterm.js console page in WebView2.
/// The session ticket is passed as the PVEAuthCookie cookie, so no second login is needed.
/// </summary>
public sealed class WebConsoleView : UserControl, IConsoleSurface
{
    private readonly WebView2 _web = new();
    private readonly ProgressRing _ring = new() { IsActive = true, Width = 40, Height = 40 };
    private readonly InfoBar _error = new() { IsOpen = false, Severity = InfoBarSeverity.Error, Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Top };
    private readonly ProxmoxClient _client;
    private bool _closed;

    public Uri Uri { get; }

    /// <summary>Title reported by the console page.</summary>
    public event EventHandler<string>? TitleChanged;

    public WebConsoleView(ProxmoxClient client, Uri uri)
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

/// <summary>What a console connects to: a guest (Kind set) or a node shell.</summary>
/// <param name="Command">Node shell only: "upgrade" runs the package upgrade instead of a login shell.</param>
public sealed record ConsoleTarget(string Node, GuestKind? Kind, int? VmId, string? Name, string Title, string? Command = null)
{
    public Uri WebUri(ProxmoxClient client)
        => client.GetConsoleUri(Node, Kind, VmId, Name, Kind is null || (Kind == GuestKind.Lxc && SettingsService.Current.PreferXtermForLxc), Command);
}

public interface IConsoleSurface
{
    event EventHandler<string>? TitleChanged;
    void Close();
}

/// <summary>Chooses between the WebView2 console (noVNC/xterm.js page) and the built-in VNC client.</summary>
public static class ConsoleModes
{
    private static bool? _webView2;

    /// <summary>True when the Microsoft Edge WebView2 Runtime is installed.</summary>
    public static bool WebView2Available
    {
        get
        {
            if (_webView2 is { } known) return known;
            try
            {
                _webView2 = !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (Exception)
            {
                _webView2 = false;
            }
            return _webView2.Value;
        }
    }

    /// <summary>True: use WebView2; false: use the built-in VNC client.</summary>
    public static bool UseWebView(Session session)
    {
        if (!WebView2Available || !session.CanUseWebConsole) return false;
        return SettingsService.Current.ConsoleMode != "vnc";
    }
}

/// <summary>Console content with its own toolbar for VNC actions. Picks the console kind on creation.</summary>
public sealed class ConsoleView : UserControl
{
    private readonly IConsoleSurface _surface;

    public event EventHandler<string>? TitleChanged;

    public ConsoleView(Session session, ConsoleTarget target)
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        UIElement content;
        if (ConsoleModes.UseWebView(session))
        {
            var web = new WebConsoleView(session.Client, target.WebUri(session.Client));
            _surface = web;
            content = web;
        }
        else
        {
            var vnc = new VncConsoleView(session.Client, target);
            _surface = vnc;
            content = vnc;

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Padding = new Thickness(4) };
            var cad = new Button { Content = "Ctrl+Alt+Del", Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            cad.Click += (_, _) => vnc.SendCtrlAltDel();
            var paste = new Button { Content = ConsoleTab.Icon("\uE77F", L.T("Ввести текст из буфера обмена", "Type text from the clipboard")), Style = cad.Style };
            paste.Click += async (_, _) =>
            {
                var data = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
                    vnc.TypeText(await data.GetTextAsync());
            };
            bar.Children.Add(cad);
            bar.Children.Add(paste);
            bar.Children.Add(new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                Opacity = 0.7,
                Text = L.T("Встроенный VNC-клиент (без браузера)", "Built-in VNC client (no browser)"),
            });
            root.Children.Add(bar);
        }
        _surface.TitleChanged += (s, t) => TitleChanged?.Invoke(this, t);
        Grid.SetRow((FrameworkElement)content, 1);
        root.Children.Add(content);
        Content = root;
    }

    public void Close() => _surface.Close();
}

/// <summary>Console in a separate window.</summary>
public sealed class ConsoleWindow : Window
{
    private static readonly List<ConsoleWindow> Open = new();
    private readonly ConsoleView _view;
    private readonly ConsoleTarget _target;

    private ConsoleWindow(Session session, ConsoleTarget target)
    {
        _target = target;
        Title = target.Title;
        _view = new ConsoleView(session, target);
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

    /// <summary>Closes every console window (automatic disconnect).</summary>
    public static int OpenCount => Open.Count;

    public static void CloseAll()
    {
        foreach (var window in Open.ToList()) window.Close();
    }

    public static void Show(Session session, ConsoleTarget target)
    {
        var existing = Open.FirstOrDefault(w => w._target == target);
        if (existing != null)
        {
            existing.Activate();
            return;
        }
        var window = new ConsoleWindow(session, target);
        Open.Add(window);
        window.Activate();
    }
}

/// <summary>"Console" tab content: the embedded console plus a toolbar (reload / open in a window).</summary>
public sealed class ConsoleTab : UserControl
{
    private readonly Func<ConsoleTarget> _target;
    private readonly Grid _host = new();
    private ConsoleView? _view;

    public ConsoleTab(Func<ConsoleTarget> target)
    {
        _target = target;

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        var reload = new Button { Content = Icon("\uE72C", L.T("Переподключить", "Reconnect")) };
        reload.Click += (_, _) => Restart();
        var popout = new Button { Content = Icon("\uE8A7", L.T("Открыть в отдельном окне", "Open in a separate window")) };
        popout.Click += (_, _) => PopOut();
        bar.Children.Add(reload);
        bar.Children.Add(popout);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(bar);
        var frame = new Border { Child = _host, CornerRadius = new CornerRadius(8), Style = (Style)Application.Current.Resources["CardFrameStyle"] };
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);
        Content = root;
    }

    internal static StackPanel Icon(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        sp.Children.Add(new TextBlock { Text = text });
        return sp;
    }

    /// <summary>Connects on first display.</summary>
    public void Activate()
    {
        if (_view is null) Restart();
    }

    private void Restart()
    {
        if (Session.Current is not { } s) return;
        Shutdown();
        _view = new ConsoleView(s, _target());
        _host.Children.Add(_view);
    }

    private void PopOut()
    {
        if (Session.Current is not { } s) return;
        Shutdown();
        ConsoleWindow.Show(s, _target());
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

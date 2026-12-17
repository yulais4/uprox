using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using UProx.Pages;
using UProx.Services;

namespace UProx;

public sealed partial class MainWindow : Window
{
    private const string NewConnectionTag = "new";

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "UProx.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 920));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = 960;
            p.PreferredMinimumHeight = 600;
        }
        RootGrid.ActualThemeChanged += (_, _) => UpdateCaptionButtons();
        // A closed InfoBar still takes its margin: keep the gap under it only while it is shown.
        UpdateBar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty,
            (_, _) => UpdateBar.Margin = new Thickness(12, 0, 12, UpdateBar.IsOpen ? 8 : 0));
        // The settings item exists only once the template is applied.
        Nav.Loaded += (_, _) =>
        {
            LocalizeSettingsItem();
            FixPaneToggleToolTip();
        };
        // NavigationView sets a new tooltip on the menu button whenever the pane opens or closes.
        Nav.PaneOpened += (_, _) => FixPaneToggleToolTip();
        Nav.PaneClosed += (_, _) => FixPaneToggleToolTip();
    }

    /// <summary>
    /// The menu button sits right under the title bar, and its tooltip opened above it, over the button itself,
    /// in the system language. Show it below the button, in the app language.
    /// </summary>
    private void FixPaneToggleToolTip()
    {
        if (FindByName(Nav, "TogglePaneButton") is not Button button) return;
        var text = Nav.IsPaneOpen ? L.T("Закрыть меню", "Close navigation") : L.T("Открыть меню", "Open navigation");
        ToolTipService.SetToolTip(button, new ToolTip { Content = text, Placement = Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom });
        AutomationProperties.SetName(button, text);
    }

    private static FrameworkElement? FindByName(DependencyObject root, string name)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement { Name: var n } fe && n == name) return fe;
            if (FindByName(child, name) is { } found) return found;
        }
        return null;
    }

    private void LocalizeSettingsItem()
    {
        if (Nav.SettingsItem is NavigationViewItem settings)
        {
            settings.Content = L.T("Параметры", "Settings");
            AutomationProperties.SetName(settings, L.T("Параметры", "Settings"));
        }
    }

    /// <summary>Called by App after <see cref="App.MainWindow"/> is assigned (pages use it).</summary>
    public void Start()
    {
        ApplyTheme(SettingsService.Current.Theme);
        SessionGuard.Start(DispatcherQueue);
        StartUpdates();
        RefreshConnections();
        RootFrame.Navigate(typeof(LoginPage), new LoginRequest(SettingsService.Current.LastServerId));
    }

    /// <summary>Theme the app content is shown in (dialogs and extra windows follow it).</summary>
    public ElementTheme AppTheme => RootGrid.ActualTheme;

    public void SetSubtitle(string? text) => TitleSubtitle.Text = string.IsNullOrEmpty(text) ? "" : "—  " + text;

    #region Navigation

    public void NavigateToShell()
    {
        RootFrame.Navigate(typeof(ShellPage));
        RootFrame.BackStack.Clear();
    }

    /// <summary>
    /// Closes the connection and shows the login page: "Log out" in the shell, or the automatic
    /// disconnect (<see cref="SessionGuard"/>), which also closes the console windows.
    /// </summary>
    public void EndSession(string? message = null, bool closeConsoles = false)
    {
        (RootFrame.Content as ShellPage)?.Shutdown();
        if (closeConsoles) Views.ConsoleWindow.CloseAll();
        var session = Session.Current;
        Session.Current = null;
        session?.Client.Logout();
        session?.Dispose();
        NavigateToLogin(message);
    }

    /// <summary>Login page; with no profile id the last used server is shown.</summary>
    public void NavigateToLogin(string? message = null, string? profileId = null)
    {
        SetSubtitle(null);
        RefreshConnections();
        RootFrame.Navigate(typeof(LoginPage), new LoginRequest(profileId ?? SettingsService.Current.LastServerId, Message: message));
        RootFrame.BackStack.Clear();
    }

    /// <summary>Rebuilds the connection items of the menu (after login, removal, language change).</summary>
    public void RefreshConnections()
    {
        Nav.MenuItems.Clear();
        Nav.MenuItems.Add(new NavigationViewItemHeader { Content = L.T("Подключения", "Connections") });
        var activeId = Session.Current?.Profile.Id;
        foreach (var p in SettingsService.Current.Servers.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = new NavigationViewItem
            {
                Content = p.DisplayName,
                Tag = p.Id,
                Icon = new FontIcon { Glyph = "" },
            };
            ToolTipService.SetToolTip(item, p.Subtitle);
            if (p.Id == activeId)
                item.InfoBadge = new InfoBadge { Style = (Style)Application.Current.Resources["SuccessDotInfoBadgeStyle"] };
            Nav.MenuItems.Add(item);
        }
        Nav.MenuItems.Add(new NavigationViewItem
        {
            Content = L.T("Новое подключение", "New connection"),
            Tag = NewConnectionTag,
            Icon = new FontIcon { Glyph = "" },
        });
        LocalizeSettingsItem();
        SyncSelection();
    }

    private void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            if (RootFrame.Content is not SettingsPage) RootFrame.Navigate(typeof(SettingsPage));
            return;
        }
        if (args.InvokedItemContainer?.Tag is not string tag) return;
        if (tag == NewConnectionTag)
        {
            SetSubtitle(null);
            RootFrame.Navigate(typeof(LoginPage), new LoginRequest(null, New: true));
        }
        else if (Session.Current?.Profile.Id == tag)
        {
            if (RootFrame.Content is not ShellPage) NavigateToShell();
        }
        else
        {
            // Another server: sign in to it (immediately when its password is remembered).
            SetSubtitle(null);
            RootFrame.Navigate(typeof(LoginPage), new LoginRequest(tag, AutoConnect: true));
        }
    }

    // Navigated comes before the page's OnNavigatedTo, so sync once the page has set itself up.
    private void RootFrame_Navigated(object sender, NavigationEventArgs e) => DispatcherQueue.TryEnqueue(SyncSelection);

    /// <summary>Highlights the menu item that matches the current page.</summary>
    private void SyncSelection()
    {
        object? selected = RootFrame.Content switch
        {
            SettingsPage => Nav.SettingsItem,
            ShellPage => FindItem(Session.Current?.Profile.Id),
            LoginPage lp => FindItem(lp.ProfileId ?? NewConnectionTag),
            _ => null,
        };
        Nav.SelectedItem = selected;
    }

    private NavigationViewItem? FindItem(string? tag)
        => tag is null ? null : Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (i.Tag as string) == tag);

    #endregion

    #region Language and theme

    /// <summary>Switches the UI language: pages read their strings when created, so the menu and the page are recreated.</summary>
    public void SetLanguage(string language)
    {
        if (SettingsService.Current.Language == language) return;
        SettingsService.Current.Language = language;
        SettingsService.Save();
        L.Apply(language);
        GlobalError.Title = L.T("Ошибка", "Error");
        RefreshConnections();
        RootFrame.Navigate(typeof(SettingsPage));
        RootFrame.BackStack.Clear();
    }

    /// <summary>"system", "light" or "dark".</summary>
    public void ApplyTheme(string? theme)
    {
        RootGrid.RequestedTheme = theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        UpdateCaptionButtons();
    }

    public void SetTheme(string theme)
    {
        SettingsService.Current.Theme = theme;
        SettingsService.Save();
        ApplyTheme(theme);
    }

    /// <summary>The caption buttons are drawn by the system: match them to the app theme.</summary>
    private void UpdateCaptionButtons()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        var tb = AppWindow.TitleBar;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        tb.ButtonInactiveForegroundColor = dark ? Windows.UI.Color.FromArgb(255, 160, 160, 160) : Windows.UI.Color.FromArgb(255, 110, 110, 110);
        tb.ButtonHoverBackgroundColor = dark ? Windows.UI.Color.FromArgb(25, 255, 255, 255) : Windows.UI.Color.FromArgb(25, 0, 0, 0);
        tb.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        tb.ButtonPressedBackgroundColor = dark ? Windows.UI.Color.FromArgb(40, 255, 255, 255) : Windows.UI.Color.FromArgb(40, 0, 0, 0);
        tb.ButtonPressedForegroundColor = dark ? Colors.White : Colors.Black;
    }

    #endregion

    public void ShowError(string message)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            GlobalError.Message = message;
            GlobalError.IsOpen = true;
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => ShowError(message));
        }
    }
}

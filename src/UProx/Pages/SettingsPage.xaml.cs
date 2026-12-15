using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Services;

namespace UProx.Pages;

/// <summary>Application settings: language, theme, refresh interval, console.</summary>
public sealed partial class SettingsPage : Page
{
    private readonly bool _ready;

    public SettingsPage()
    {
        InitializeComponent();
        var s = SettingsService.Current;
        Select(LanguageRadios, s.Language);
        Select(ThemeRadios, s.Theme);
        RefreshBox.Value = s.RefreshSeconds;
        XtermSwitch.IsOn = s.PreferXtermForLxc;
        Select(ConsoleRadios, s.ConsoleMode);
        WebViewStatusText.Text = Views.ConsoleModes.WebView2Available
            ? L.T("Microsoft Edge WebView2 Runtime установлен.", "Microsoft Edge WebView2 Runtime is installed.")
            : L.T("Microsoft Edge WebView2 Runtime не найден: консоль работает через встроенный VNC-клиент.", "Microsoft Edge WebView2 Runtime not found: the console uses the built-in VNC client.");
        VersionText.Text = L.T("Версия ", "Version ") + (typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?")
                           + (AppPaths.IsPortable ? L.T(" · переносная", " · portable") : "");
        DataDirText.Text = AppPaths.DataDir;
        _ready = true;
    }

    private static void Select(RadioButtons radios, string? tag)
    {
        var items = radios.Items.OfType<RadioButton>().ToList();
        radios.SelectedItem = items.FirstOrDefault(r => (r.Tag as string) == tag) ?? items[0];
    }

    private static string? SelectedTag(RadioButtons radios) => (radios.SelectedItem as RadioButton)?.Tag as string;

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && SelectedTag(LanguageRadios) is { } lang) App.MainWindow.SetLanguage(lang);
    }

    private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && SelectedTag(ThemeRadios) is { } theme) App.MainWindow.SetTheme(theme);
    }

    private void Refresh_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_ready || double.IsNaN(args.NewValue)) return;
        SettingsService.Current.RefreshSeconds = (int)Math.Clamp(args.NewValue, 2, 300);
        SettingsService.Save();
    }

    private void Console_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || SelectedTag(ConsoleRadios) is not { } mode) return;
        SettingsService.Current.ConsoleMode = mode;
        SettingsService.Save();
    }

    private void Xterm_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        SettingsService.Current.PreferXtermForLxc = XtermSwitch.IsOn;
        SettingsService.Save();
    }

    private async void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        await Windows.System.Launcher.LaunchFolderPathAsync(AppPaths.DataDir);
    }
}

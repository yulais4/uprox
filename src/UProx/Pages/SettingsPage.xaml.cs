using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Services;

namespace UProx.Pages;

/// <summary>Application settings: language, theme, refresh interval, console, tree tags, automatic disconnect.</summary>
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
        Select(TagShapeBox, s.TreeTagShape);
        Select(TagSizeBox, s.TreeTagSize);
        Select(TagPositionRadios, s.TreeTagPosition);
        IdleBox.Value = s.IdleDisconnectMinutes;
        OfflineBox.Value = s.OfflineDisconnectMinutes;
        UpdateTagPreview();
        WebViewStatusText.Text = Views.ConsoleModes.WebView2Available
            ? L.T("Microsoft Edge WebView2 Runtime установлен.", "Microsoft Edge WebView2 Runtime is installed.")
            : L.T("Microsoft Edge WebView2 Runtime не найден: консоль работает через встроенный VNC-клиент.", "Microsoft Edge WebView2 Runtime not found: the console uses the built-in VNC client.");
        VersionText.Text = L.T("Версия ", "Version ") + (typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?")
                           + (AppPaths.IsPortable ? L.T(" · переносная", " · portable") : "");
        DataDirText.Text = AppPaths.DataDir;
        InitUpdates();
        _ready = true;
    }

    private static void Select(RadioButtons radios, string? tag)
    {
        var items = radios.Items.OfType<RadioButton>().ToList();
        radios.SelectedItem = items.FirstOrDefault(r => (r.Tag as string) == tag) ?? items[0];
    }

    private static string? SelectedTag(RadioButtons radios) => (radios.SelectedItem as RadioButton)?.Tag as string;

    private static void Select(ComboBox box, string? tag)
    {
        var items = box.Items.OfType<ComboBoxItem>().ToList();
        box.SelectedItem = items.FirstOrDefault(i => (i.Tag as string) == tag) ?? items[0];
    }

    private static string? SelectedTag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private void TagShape_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || SelectedTag(TagShapeBox) is not { } shape) return;
        SettingsService.Current.TreeTagShape = shape;
        SaveTagSettings();
    }

    private void TagSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || SelectedTag(TagSizeBox) is not { } size) return;
        SettingsService.Current.TreeTagSize = size;
        SaveTagSettings();
    }

    private void TagPosition_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || SelectedTag(TagPositionRadios) is not { } position) return;
        SettingsService.Current.TreeTagPosition = position;
        SaveTagSettings();
    }

    private void SaveTagSettings()
    {
        SettingsService.Save();
        UpdateTagPreview();
    }

    /// <summary>A tree row with sample tags, drawn with the current settings (and server colours when connected).</summary>
    private void UpdateTagPreview()
    {
        var s = SettingsService.Current;
        var chips = ViewModels.TagChip.Build("prod;web;backup", ViewModels.ResourceItem.TreeTagShape(Session.Current),
            scale: ViewModels.TagChip.Scale(s.TreeTagSize));
        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in chips)
        {
            var chip = new Border
            {
                Width = c.Width, Height = c.Height, Padding = c.Padding, CornerRadius = c.CornerRadius,
                Background = c.Background, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = c.Text, FontSize = c.FontSize, Foreground = c.Foreground, Visibility = c.TextVisibility },
            };
            ToolTipService.SetToolTip(chip, c.Text);
            tags.Children.Add(chip);
        }
        TagPreview.Children.Clear();
        TagPreview.Children.Add(new FontIcon { Glyph = "\uE7F4", FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        if (chips.Count > 0 && s.TreeTagPosition == "left") TagPreview.Children.Add(tags);
        TagPreview.Children.Add(new TextBlock { Text = "100 (web-01)", VerticalAlignment = VerticalAlignment.Center });
        if (chips.Count > 0 && s.TreeTagPosition != "left") TagPreview.Children.Add(tags);
    }

    private void Idle_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_ready || double.IsNaN(args.NewValue)) return;
        SettingsService.Current.IdleDisconnectMinutes = (int)Math.Clamp(args.NewValue, 0, 1440);
        SettingsService.Save();
    }

    private void Offline_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_ready || double.IsNaN(args.NewValue)) return;
        SettingsService.Current.OfflineDisconnectMinutes = (int)Math.Clamp(args.NewValue, 0, 1440);
        SettingsService.Save();
    }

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

    #region Updates

    private void InitUpdates()
    {
        var s = SettingsService.Current;
        Select(UpdateModeBox, s.UpdateMode);
        foreach (var h in Updates.IntervalHours)
        {
            var text = h switch
            {
                1 => L.T("Каждый час", "Every hour"),
                < 24 => L.T($"Каждые {h} ч", $"Every {h} hours"),
                24 => L.T("Раз в день", "Once a day"),
                168 => L.T("Раз в неделю", "Once a week"),
                _ => L.T($"Раз в {h / 24} дня", $"Every {h / 24} days"),
            };
            UpdateIntervalBox.Items.Add(new ComboBoxItem { Content = text, Tag = h.ToString() });
        }
        var nearest = Updates.IntervalHours.OrderBy(h => Math.Abs(h - s.UpdateCheckHours)).First();
        Select(UpdateIntervalBox, nearest.ToString());
        UpdateHintText.Text = (Updates.Kind switch
        {
            InstallKind.Portable => L.T("Переносная версия: файлы рядом с UProx.exe заменяются новыми, папка Data остаётся. ",
                                        "Portable build: the files next to UProx.exe are replaced, the Data folder stays. "),
            InstallKind.PerMachine => L.T("UProx установлен для всех пользователей: при установке Windows попросит права администратора. ",
                                          "UProx is installed for all users: Windows asks for administrator rights during the update. "),
            InstallKind.PerUser => L.T("UProx установлен только для вас: права администратора не нужны. ",
                                       "UProx is installed just for you: no administrator rights needed. "),
            _ => L.T("Эта копия запущена не из установленной программы: новую версию нужно скачать со страницы выпуска. ",
                     "This copy does not run from an installation: download new versions from the release page. "),
        }) + L.T("Обновления берутся из выпусков UProx на GitHub, скачанный файл сверяется по контрольной сумме SHA-256.",
                 "Updates come from the UProx releases on GitHub; the downloaded file is checked against its SHA-256 checksum.");
        Updates.Changed += OnUpdatesChanged;
        Unloaded += (_, _) => Updates.Changed -= OnUpdatesChanged;
        ShowUpdateState();
    }

    private void OnUpdatesChanged() => DispatcherQueue.TryEnqueue(ShowUpdateState);

    private void ShowUpdateState()
    {
        var s = SettingsService.Current;
        UpdateIntervalBox.IsEnabled = s.UpdateMode != "off";
        UpdateRing.IsActive = Updates.Checking;
        CheckUpdatesButton.IsEnabled = !Updates.Checking;
        var last = s.UpdateLastCheck is { } t
            ? L.T("Последняя проверка: ", "Last check: ") + Helpers.Fmt.UnixTime(new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)).ToUnixTimeSeconds()) + "."
            : L.T("Проверок ещё не было.", "Not checked yet.");
        if (Updates.Available is { } r)
        {
            UpdateStatusText.Text = L.T($"Доступна версия {r.Version}, установлена {Updates.Current}. ", $"Version {r.Version} is available, installed: {Updates.Current}. ") + last;
            InstallUpdateButton.Content = Updates.Kind == InstallKind.None ? L.T("Открыть страницу выпуска", "Open the release page") : L.T($"Обновить до {r.Version}", $"Update to {r.Version}");
            InstallUpdateButton.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateStatusText.Text = (Updates.LastError is { } err
                ? L.T($"Не удалось проверить обновления: {err} ", $"Could not check for updates: {err} ")
                : s.UpdateLastCheck is null ? "" : L.T($"Установлена последняя версия ({Updates.Current}). ", $"You have the latest version ({Updates.Current}). ")) + last;
            InstallUpdateButton.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || SelectedTag(UpdateModeBox) is not { } mode) return;
        SettingsService.Current.UpdateMode = mode;
        SettingsService.Save();
        ShowUpdateState();
    }

    private void UpdateInterval_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || !int.TryParse(SelectedTag(UpdateIntervalBox), out var hours)) return;
        SettingsService.Current.UpdateCheckHours = hours;
        SettingsService.Save();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        // A version skipped earlier is offered again when the user asks.
        SettingsService.Current.UpdateSkippedVersion = null;
        await Updates.CheckAsync();
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e) => await App.MainWindow.UpdateNowAsync();

    #endregion

    private async void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        await Windows.System.Launcher.LaunchFolderPathAsync(AppPaths.DataDir);
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Services;
using UProx.Helpers;
using UProx.Views;

namespace UProx;

/// <summary>The bar about a newer UProx release and the one-button update (see <see cref="Updates"/>).</summary>
public sealed partial class MainWindow
{
    private Version? _dismissedUpdate;
    private bool _updating;
    private bool _installingUpdate;
    // The bar shows the outcome of the update installed before this start.
    private bool _showingResult;

    private void StartUpdates()
    {
        Updates.Changed += () => DispatcherQueue.TryEnqueue(RefreshUpdateBar);
        Updates.Start(DispatcherQueue);
        Closed += (_, _) =>
        {
            // "auto": the downloaded update goes in once UProx (with its console windows) has closed.
            if (_installingUpdate || SettingsService.Current.UpdateMode != "auto" || Updates.Downloaded is null) return;
            try
            {
                Updates.InstallAfterExit(relaunch: false);
            }
            catch (Exception ex)
            {
                Log.Error("Update on exit", ex);
            }
        };

        if (Updates.TakeLastResult() is { } result)
        {
            _showingResult = true;
            ShowUpdateButtons(false);
            UpdateBar.Severity = result.Ok ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            UpdateBar.Title = result.Ok ? L.T("Обновление установлено", "Update installed") : L.T("Обновление не установлено", "Update not installed");
            UpdateBar.Message = result.Message;
            UpdateBar.IsOpen = true;
        }
    }

    private void ShowUpdateButtons(bool show)
    {
        var v = show ? Visibility.Visible : Visibility.Collapsed;
        UpdateNowButton.Visibility = v;
        UpdateNotesButton.Visibility = v;
        UpdateSkipButton.Visibility = v;
    }

    /// <summary>Shows or hides the bar after a check. A skipped or closed version gets no bar; a newer one does.</summary>
    private void RefreshUpdateBar()
    {
        if (_updating || _showingResult) return;
        var s = SettingsService.Current;
        if (Updates.Available is not { } release || s.UpdateMode == "off"
            || release.Version == _dismissedUpdate || release.Version.ToString() == s.UpdateSkippedVersion)
        {
            UpdateBar.IsOpen = false;
            return;
        }

        ShowUpdateButtons(true);
        UpdateProgress.Visibility = Visibility.Collapsed;
        UpdateBar.Severity = InfoBarSeverity.Informational;
        UpdateBar.Title = L.T($"Доступна версия UProx {release.Version}", $"UProx {release.Version} is available");
        var ready = s.UpdateMode == "auto" && Updates.Downloaded != null;
        UpdateBar.Message = Updates.Kind switch
        {
            InstallKind.None => L.T($"Установлена {Updates.Current}. Эта копия запущена не из установленной программы: новую версию можно скачать со страницы выпуска.",
                                    $"Installed: {Updates.Current}. This copy does not run from an installation: download the new version from the release page."),
            _ when ready => L.T($"Установлена {Updates.Current}. Новая версия скачана и установится, когда вы закроете UProx.",
                                $"Installed: {Updates.Current}. The new version is downloaded and will be installed when you close UProx."),
            InstallKind.PerMachine => L.T($"Установлена {Updates.Current}. UProx установлен для всех пользователей: Windows попросит права администратора.",
                                          $"Installed: {Updates.Current}. UProx is installed for all users: Windows will ask for administrator rights."),
            _ => L.T($"Установлена {Updates.Current}.", $"Installed: {Updates.Current}."),
        };
        UpdateNowButton.Content = Updates.Kind == InstallKind.None
            ? L.T("Открыть страницу выпуска", "Open the release page")
            : ready ? L.T("Обновить сейчас", "Update now") : L.T("Обновить", "Update");
        UpdateNowButton.IsEnabled = UpdateNotesButton.IsEnabled = UpdateSkipButton.IsEnabled = true;
        UpdateBar.IsOpen = true;
    }

    /// <summary>
    /// One button: download (with the checksum check), close UProx, install, start the new version.
    /// Not an installed copy: opens the release page instead.
    /// </summary>
    public async Task UpdateNowAsync()
    {
        if (_updating || Updates.Available is not { } release) return;
        if (Updates.Kind == InstallKind.None)
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(release.PageUrl));
            return;
        }
        if (ConsoleWindow.OpenCount > 0 && !await Dialogs.ConfirmAsync(RootGrid.XamlRoot,
                L.T("Обновить UProx?", "Update UProx?"),
                L.T("UProx закроется и откроется снова уже новой версией. Открытые окна консоли закроются.",
                    "UProx will close and open again in the new version. Open console windows will close."),
                L.T("Обновить", "Update")))
            return;

        _updating = true;
        UpdateNowButton.IsEnabled = UpdateNotesButton.IsEnabled = UpdateSkipButton.IsEnabled = false;
        UpdateBar.Severity = InfoBarSeverity.Informational;
        UpdateBar.Title = L.T($"Скачивание UProx {release.Version}…", $"Downloading UProx {release.Version}…");
        UpdateBar.Message = "";
        UpdateProgress.Value = 0;
        UpdateProgress.IsIndeterminate = true;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateBar.IsOpen = true;
        try
        {
            await Updates.DownloadAsync(new Progress<double>(p =>
            {
                UpdateProgress.IsIndeterminate = false;
                UpdateProgress.Value = p;
            }));
            UpdateBar.Title = L.T($"Установка UProx {release.Version}…", $"Installing UProx {release.Version}…");
            UpdateProgress.IsIndeterminate = true;
            Updates.InstallAfterExit(relaunch: true);
        }
        catch (Exception ex)
        {
            Log.Error("Update", ex);
            _updating = false;
            RefreshUpdateBar();
            UpdateBar.Severity = InfoBarSeverity.Error;
            UpdateBar.Title = L.T("Не удалось скачать обновление", "Could not download the update");
            UpdateBar.Message = ex.Message;
            UpdateNowButton.Content = L.T("Повторить", "Retry");
            return;
        }

        _installingUpdate = true;
        ConsoleWindow.CloseAll();
        Application.Current.Exit();
    }

    private async void UpdateNow_Click(object sender, RoutedEventArgs e) => await UpdateNowAsync();

    private async void UpdateNotes_Click(object sender, RoutedEventArgs e)
    {
        if (Updates.Available is not { } release) return;
        await ShowReleaseNotesAsync(release);
    }

    public async Task ShowReleaseNotesAsync(UpdateRelease release)
    {
        var notes = string.IsNullOrWhiteSpace(release.Notes)
            ? L.T("Описание выпуска пустое.", "The release has no description.")
            : release.Notes;
        var dialog = new ContentDialog
        {
            Title = $"UProx {release.Version}",
            Content = new ScrollViewer { MaxHeight = 460, Content = Controls.MarkdownView.Render(notes) },
            PrimaryButtonText = Updates.Kind == InstallKind.None ? L.T("Открыть страницу выпуска", "Open the release page") : L.T("Обновить", "Update"),
            SecondaryButtonText = Updates.Kind == InstallKind.None ? "" : L.T("Открыть на GitHub", "Open on GitHub"),
            CloseButtonText = L.T("Закрыть", "Close"),
            DefaultButton = ContentDialogButton.Primary,
        };
        var result = await Dialogs.ShowAsync(dialog, RootGrid.XamlRoot);
        if (result == ContentDialogResult.Primary) await UpdateNowAsync();
        else if (result == ContentDialogResult.Secondary) await Windows.System.Launcher.LaunchUriAsync(new Uri(release.PageUrl));
    }

    private void UpdateSkip_Click(object sender, RoutedEventArgs e)
    {
        if (Updates.Available is not { } release) return;
        SettingsService.Current.UpdateSkippedVersion = release.Version.ToString();
        SettingsService.Save();
        UpdateBar.IsOpen = false;
    }

    /// <summary>"Later": no bar for this version until UProx is started again.</summary>
    private void UpdateBar_CloseButtonClick(InfoBar sender, object args)
    {
        if (_showingResult)
        {
            // After the outcome, a newer release found meanwhile may still be offered.
            _showingResult = false;
            DispatcherQueue.TryEnqueue(RefreshUpdateBar);
            return;
        }
        _dismissedUpdate = Updates.Available?.Version;
    }
}

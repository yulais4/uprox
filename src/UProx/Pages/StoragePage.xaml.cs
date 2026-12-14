using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using UProx.Controls;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;
using UProx.ViewModels;
using Windows.Storage.Pickers;

namespace UProx.Pages;

public sealed partial class StoragePage : Page
{
    private static Dictionary<string, string> ContentNames => new()
    {
        ["images"] = L.T("Диски VM", "VM disks"),
        ["rootdir"] = L.T("Диски контейнеров", "CT volumes"),
        ["iso"] = L.T("ISO-образы", "ISO images"),
        ["vztmpl"] = L.T("Шаблоны контейнеров", "CT templates"),
        ["backup"] = L.T("Резервные копии", "Backups"),
        ["snippets"] = L.T("Сниппеты", "Snippets"),
        ["import"] = L.T("Импорт", "Import"),
    };

    private sealed record FilterOption(string? Content, string Text)
    {
        public override string ToString() => Text;
    }

    private Session? _session;
    private string _node = "";
    private string _storage = "";
    private List<VolumeRow> _all = new();
    private bool _uploading;

    public StoragePage()
    {
        InitializeComponent();
        TimeframeBox.ItemsSource = TimeframeOption.All;
        TimeframeBox.SelectedIndex = 1;
    }

    private ClusterResource? Resource => _session?.FindResource($"storage/{_node}/{_storage}");

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _session = Session.Current;
        // id: storage/{node}/{storage}
        var parts = (e.Parameter as string ?? "").Split('/', 3);
        _node = parts.Length > 1 ? parts[1] : "";
        _storage = parts.Length > 2 ? parts[2] : "";
        TitleText.Text = L.T($"Хранилище {_storage} ({_node})", $"Storage {_storage} ({_node})");
        if (_session is null) return;

        _session.ResourcesUpdated += OnResourcesUpdated;
        UpdateSummary();

        var types = (Resource?.Content ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var filters = new List<FilterOption> { new(null, L.T("Всё содержимое", "All content")) };
        filters.AddRange(types.Select(t => new FilterOption(t, ContentNames.GetValueOrDefault(t, t))));
        ContentFilter.ItemsSource = filters;
        ContentFilter.SelectedIndex = 0;
        UploadButton.IsEnabled = types.Contains("iso") || types.Contains("vztmpl");

        await Task.WhenAll(LoadContentAsync(), LoadRrdAsync());
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_session != null) _session.ResourcesUpdated -= OnResourcesUpdated;
    }

    private void OnResourcesUpdated(object? sender, EventArgs e) => UpdateSummary();

    private void UpdateSummary()
    {
        var r = Resource;
        StatusText.Text = Fmt.GuestStatus(r?.Status ?? "unknown");
        StatusDot.Fill = StatusBrushes.ForStatus(r?.Status ?? "unknown");
        UsageText.Text = Fmt.UsedOf(r?.Disk, r?.MaxDisk);
        UsageBar.Value = Fmt.Ratio(r?.Disk, r?.MaxDisk) * 100;
        TypeText.Text = r?.PluginType ?? Fmt.Dash;
        ContentText.Text = string.Join(", ", (r?.Content ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(c => ContentNames.GetValueOrDefault(c, c)));
        SharedText.Text = r?.Shared == true ? L.T("Да", "Yes") : L.T("Нет", "No");
        NodeText.Text = _node;
    }

    private async Task LoadRrdAsync()
    {
        if (_session is null) return;
        try
        {
            var tf = (TimeframeBox.SelectedItem as TimeframeOption)?.Value ?? RrdTimeframe.Day;
            var points = await _session.Client.GetStorageRrdAsync(_node, _storage, tf);
            UsageChart.SetData(points.Select(p => p.Time).ToList(), new[]
            {
                new ChartSeries(L.T("Всего", "Total"), LineChart.Gray, points.Select(p => p.Total).ToArray(), Fill: false),
                new ChartSeries(L.T("Занято", "Used"), LineChart.Blue, points.Select(p => p.Used).ToArray()),
            }, ChartFormat.Bytes);
        }
        catch (Exception ex)
        {
            Log.Info("Storage RRD: " + ex.Message);
        }
    }

    private async Task LoadContentAsync()
    {
        if (_session is null) return;
        Busy.IsActive = true;
        try
        {
            var items = await _session.Client.GetStorageContentAsync(_node, _storage);
            _all = items.OrderBy(i => i.Content).ThenBy(i => i.VolId).Select(i => new VolumeRow(i, _storage)).ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось загрузить содержимое хранилища", "Cannot load storage content"), ex);
        }
        finally
        {
            Busy.IsActive = false;
        }
    }

    private void ApplyFilter()
    {
        var content = (ContentFilter.SelectedItem as FilterOption)?.Content;
        var rows = content is null ? _all : _all.Where(r => r.Item.Content == content).ToList();
        ContentList.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ContentFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void ContentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Disks of existing guests are removed from the guest's hardware, not from here.
        DeleteButton.IsEnabled = ContentList.SelectedItem is VolumeRow { Item.Content: "iso" or "vztmpl" or "backup" or "snippets" or "import" };
    }

    private async void Timeframe_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await LoadRrdAsync();
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadContentAsync();

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || ContentList.SelectedItem is not VolumeRow row) return;
        if (row.Item.Protected)
        {
            await Dialogs.ConfirmAsync(XamlRoot, L.T("Защищено", "Protected"), L.T("Этот файл защищён от удаления.", "This file is protected from removal."), "OK");
            return;
        }
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.T("Удалить?", "Remove?"), L.T($"«{row.Name}» будет удалён с хранилища {_storage} без возможности восстановления.", $"\"{row.Name}\" will be permanently removed from storage {_storage}."), L.T("Удалить", "Remove"), destructive: true))
            return;
        try
        {
            Busy.IsActive = true;
            var upid = await _session.Client.DeleteVolumeAsync(_node, _storage, row.Item.VolId);
            _session.NotifyTaskStarted(upid);
            await Task.Delay(1500);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось удалить", "Remove failed"), ex);
        }
        await LoadContentAsync();
    }

    private async void Upload_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _uploading) return;
        var types = (Resource?.Content ?? "").Split(',');

        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        if (types.Contains("iso"))
        {
            picker.FileTypeFilter.Add(".iso");
            picker.FileTypeFilter.Add(".img");
        }
        if (types.Contains("vztmpl"))
        {
            picker.FileTypeFilter.Add(".gz");
            picker.FileTypeFilter.Add(".xz");
            picker.FileTypeFilter.Add(".zst");
        }
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        var isIso = file.FileType is ".iso" or ".img";
        var content = isIso ? "iso" : "vztmpl";
        if (!types.Contains(content))
        {
            await Dialogs.ConfirmAsync(XamlRoot, L.T("Неподходящий файл", "Unsupported file"), L.T("Это хранилище не принимает файлы такого типа.", "This storage does not accept files of this type."), "OK");
            return;
        }

        _uploading = true;
        UploadButton.IsEnabled = false;
        UploadPanel.Visibility = Visibility.Visible;
        UploadBar.Value = 0;
        UploadText.Text = L.T($"Загрузка {file.Name}…", $"Uploading {file.Name}…");
        var progress = new Progress<double>(p =>
        {
            UploadBar.Value = p * 100;
            UploadText.Text = L.T($"Загрузка {file.Name}: {p * 100:0} %", $"Uploading {file.Name}: {p * 100:0} %");
        });
        try
        {
            await using var stream = await Task.Run(() => File.OpenRead(file.Path));
            var upid = await Task.Run(() => _session.Client.UploadToStorageAsync(_node, _storage, content, file.Name, stream, progress));
            UploadText.Text = L.T($"{file.Name}: копирование на хранилище…", $"{file.Name}: copying to the storage…");
            _session.NotifyTaskStarted(upid);
            await Task.Delay(1500);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось загрузить файл", "Upload failed"), ex);
        }
        finally
        {
            _uploading = false;
            UploadButton.IsEnabled = true;
            UploadPanel.Visibility = Visibility.Collapsed;
        }
        await LoadContentAsync();
    }
}

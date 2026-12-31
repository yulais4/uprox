using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using UProx.Controls;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;
using UProx.ViewModels;
using UProx.Views;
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
        UploadButton.IsEnabled = types.Any(t => t is "iso" or "vztmpl" or "import" or "backup");
        DownloadUrlButton.IsEnabled = types.Any(t => t is "iso" or "vztmpl" or "import");
        TemplatesButton.IsEnabled = types.Contains("vztmpl");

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
        foreach (var row in _all)
        {
            row.PropertyChanged -= Row_PropertyChanged;
            row.IsChecked = false;
        }
        foreach (var row in rows) row.PropertyChanged += Row_PropertyChanged;
        ContentList.ItemsSource = rows;
        UpdateAllCheck();
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ContentFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private List<VolumeRow> Selected => ContentList.SelectedItems.OfType<VolumeRow>().ToList();

    // Disks of existing guests are removed from the guest's hardware, not from here.
    private static bool Deletable(VolumeRow row) => row.Item.Content is "iso" or "vztmpl" or "backup" or "snippets" or "import";

    // Selection works as in File Explorer: a click selects only that row, Ctrl/Shift+click extend it,
    // and the check box of a row adds or removes just that row.
    private void Row_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not VolumeRow row || e.PropertyName != nameof(VolumeRow.IsChecked)) return;
        var selected = ContentList.SelectedItems.Contains(row);
        if (row.IsChecked && !selected) ContentList.SelectedItems.Add(row);
        else if (!row.IsChecked && selected) ContentList.SelectedItems.Remove(row);
    }

    private void AllCheck_Click(object sender, RoutedEventArgs e)
    {
        var count = (ContentList.ItemsSource as List<VolumeRow>)?.Count ?? 0;
        if (count > 0 && ContentList.SelectedItems.Count == count) ContentList.DeselectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(0, (uint)count));
        else if (count > 0) ContentList.SelectAll();
        UpdateAllCheck();
    }

    private void UpdateAllCheck()
    {
        var count = (ContentList.ItemsSource as List<VolumeRow>)?.Count ?? 0;
        var selected = ContentList.SelectedItems.Count;
        AllCheck.IsEnabled = count > 0;
        AllCheck.IsChecked = count > 0 && selected == count ? true : selected == 0 ? false : null;
    }

    private void ContentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var row in e.AddedItems.OfType<VolumeRow>()) row.IsChecked = true;
        foreach (var row in e.RemovedItems.OfType<VolumeRow>()) row.IsChecked = false;
        UpdateAllCheck();
        var rows = Selected;
        DeleteButton.IsEnabled = rows.Count > 0 && rows.All(Deletable);
        SaveButton.IsEnabled = rows.Count == 1;
    }

    private async void Timeframe_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await LoadRrdAsync();
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadContentAsync();

    private async void Delete_Click(object sender, RoutedEventArgs e) => await DeleteAsync(Selected);

    private async Task DeleteAsync(List<VolumeRow> rows)
    {
        if (_session is null || rows.Count == 0) return;
        var locked = rows.Where(r => r.Item.Protected).ToList();
        rows = rows.Except(locked).ToList();
        if (rows.Count == 0)
        {
            await Dialogs.ConfirmAsync(XamlRoot, L.T("Защищено", "Protected"), L.T("Выбранные файлы защищены от удаления. Снимите защиту в меню файла.", "The selected files are protected from removal. Remove the protection from the file menu."), "OK");
            return;
        }
        var names = string.Join("\n", rows.Take(8).Select(r => "• " + r.Name)) + (rows.Count > 8 ? L.T($"\n… и ещё {rows.Count - 8}", $"\n… and {rows.Count - 8} more") : "");
        var skipped = locked.Count > 0 ? L.T($"\n\nЗащищённые файлы ({locked.Count}) будут пропущены.", $"\n\nProtected files ({locked.Count}) will be skipped.") : "";
        var title = rows.Count == 1 ? L.T("Удалить файл?", "Remove file?") : L.T($"Удалить файлы ({rows.Count})?", $"Remove {rows.Count} files?");
        if (!await Dialogs.ConfirmAsync(XamlRoot, title,
                L.T($"С хранилища {_storage} без возможности восстановления будут удалены:\n", $"These will be permanently removed from storage {_storage}:\n") + names + skipped,
                L.T("Удалить", "Remove"), destructive: true))
            return;
        Busy.IsActive = true;
        foreach (var row in rows)
        {
            try
            {
                _session.NotifyTaskStarted(await _session.Client.DeleteVolumeAsync(_node, _storage, row.Item.VolId));
            }
            catch (Exception ex)
            {
                await Dialogs.ErrorAsync(XamlRoot, L.T($"Не удалось удалить {row.Name}", $"Cannot remove {row.Name}"), ex);
            }
        }
        await Task.Delay(1500);
        await LoadContentAsync();
    }

    #region Row menu

    private void ContentList_ContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
    {
        var dep = args.OriginalSource as DependencyObject;
        while (dep != null && dep is not ListViewItem) dep = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(dep);
        if (dep is not ListViewItem item || ContentList.ItemFromContainer(item) is not VolumeRow row) return;
        args.Handled = true;
        var menu = new MenuFlyout();
        BuildRowMenu(menu.Items, row);
        if (args.TryGetPosition(item, out var point)) menu.ShowAt(item, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else menu.ShowAt(item);
    }

    /// <summary>Everything that can be done with one file, by its content type.</summary>
    private void BuildRowMenu(IList<MenuFlyoutItemBase> items, VolumeRow row)
    {
        MenuFlyoutItem Item(string text, string glyph, Func<Task> action, bool enabled = true)
        {
            var mi = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            mi.Click += async (_, _) => await action();
            return mi;
        }
        var it = row.Item;
        var fileName = row.Name.Contains('/') ? row.Name[(row.Name.LastIndexOf('/') + 1)..] : row.Name;
        items.Add(ResourceActions.MenuHeader(fileName));
        switch (it.Content)
        {
            case "backup":
                items.Add(Item(L.T("Восстановить…", "Restore…"), "\uE777", () => RestoreAsync(row)));
                items.Add(Item(L.T("Показать конфигурацию", "Show configuration"), "\uE8A5", () => ShowConfigAsync(row)));
                items.Add(Item(L.T("Изменить заметки…", "Edit notes…"), "\uE70F", () => EditNotesAsync(row)));
                items.Add(Item(it.Protected ? L.T("Снять защиту", "Remove protection") : L.T("Защитить от удаления", "Protect from removal"),
                    it.Protected ? "\uE785" : "\uE72E", () => ToggleProtectionAsync(row)));
                items.Add(new MenuFlyoutSeparator());
                break;
            case "iso":
                items.Add(Item(L.T("Создать VM с этим образом…", "Create VM with this image…"), "\uE7F4", () => CreateGuestDialog.ShowAsync(XamlRoot, GuestKind.Qemu, _node, it.VolId)));
                items.Add(new MenuFlyoutSeparator());
                break;
            case "vztmpl":
                items.Add(Item(L.T("Создать контейнер из шаблона…", "Create CT from template…"), Glyphs.Container, () => CreateGuestDialog.ShowAsync(XamlRoot, GuestKind.Lxc, _node, it.VolId)));
                items.Add(new MenuFlyoutSeparator());
                break;
            case "images" or "rootdir" when it.VmId is { } vmid:
                var owner = _session?.Resources.FirstOrDefault(r => r.IsGuest && r.VmId == vmid);
                if (owner?.Id is { } id)
                {
                    items.Add(Item(L.T($"Открыть {ResourceActions.GuestTitle(owner)}", $"Open {ResourceActions.GuestTitle(owner)}"), "\uE8A7",
                        () => { ShellPage.Current?.SelectResource(id); return Task.CompletedTask; }));
                    items.Add(new MenuFlyoutSeparator());
                }
                break;
        }
        items.Add(Item(L.T("Сохранить на компьютер…", "Save to computer…"), "\uE896", () => SaveAsync(row)));
        items.Add(Item(L.T("Копировать имя тома", "Copy volume ID"), "\uE8C8", () =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(it.VolId);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            return Task.CompletedTask;
        }));
        if (Deletable(row))
        {
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item(L.T("Удалить…", "Remove…"), "\uE74D", () => DeleteAsync(new List<VolumeRow> { row }), !it.Protected));
        }
    }

    private static GuestKind? BackupKind(StorageContentItem it)
    {
        var f = it.Format ?? "";
        if (f.StartsWith("pbs-vm", StringComparison.Ordinal) || it.VolId.Contains("vzdump-qemu-", StringComparison.Ordinal)) return GuestKind.Qemu;
        if (f.StartsWith("pbs-ct", StringComparison.Ordinal) || it.VolId.Contains("vzdump-lxc-", StringComparison.Ordinal) || it.VolId.Contains("vzdump-openvz-", StringComparison.Ordinal)) return GuestKind.Lxc;
        return null;
    }

    private async Task RestoreAsync(VolumeRow row)
    {
        if (_session is null) return;
        if (BackupKind(row.Item) is not { } kind)
        {
            await Dialogs.ConfirmAsync(XamlRoot, L.T("Неизвестный тип", "Unknown type"), L.T("Не удалось понять, VM это или контейнер.", "Cannot tell whether this is a VM or a container."), "OK");
            return;
        }
        var qemu = kind == GuestKind.Qemu;
        int vmid;
        if (row.Item.VmId is { } orig && !_session.Resources.Any(r => r.IsGuest && r.VmId == orig)) vmid = orig;
        else
        {
            try
            {
                vmid = await _session.Client.GetNextIdAsync();
            }
            catch
            {
                vmid = row.Item.VmId ?? 100;
            }
        }
        var idBox = FormLayout.Number(qemu ? "VM ID" : "CT ID", vmid, 100, 999_999_999);
        var storages = new List<Opt> { new("", L.T("Как в резервной копии", "As in the backup")) };
        try
        {
            storages.AddRange((await _session.Client.GetNodeStoragesAsync(_node, qemu ? "images" : "rootdir"))
                .Where(st => st.Active && st.Enabled).OrderBy(st => st.Storage, StringComparer.Ordinal).Select(st => new Opt(st.Storage, st.Storage)));
        }
        catch (Exception ex)
        {
            Log.Info("Restore storages: " + ex.Message);
        }
        var storageBox = FormLayout.Combo(L.T("Хранилище для дисков", "Storage for disks"), storages, "");
        var start = new CheckBox { Content = L.T("Запустить после восстановления", "Start after restore") };
        var panel = new StackPanel { Spacing = 12, Width = 420 };
        panel.Children.Add(new TextBlock { Text = row.Name, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["LabelTextStyle"] });
        panel.Children.Add(idBox);
        panel.Children.Add(storageBox);
        panel.Children.Add(start);
        var dialog = FormLayout.Dialog(qemu ? L.T("Восстановить VM", "Restore VM") : L.T("Восстановить контейнер", "Restore container"), panel, L.T("Восстановить", "Restore"));
        if (await Dialogs.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return;
        if (FormLayout.Int(idBox) is not { } idText || !int.TryParse(idText, out vmid)) return;

        var existing = _session.Resources.FirstOrDefault(r => r.IsGuest && r.VmId == vmid);
        if (existing != null && !await Dialogs.ConfirmAsync(XamlRoot, L.T("Перезаписать?", "Overwrite?"),
                L.T($"{ResourceActions.GuestTitle(existing)} уже существует. Его диски и настройки будут заменены данными из резервной копии.",
                    $"{ResourceActions.GuestTitle(existing)} already exists. Its disks and settings will be replaced with the backup."),
                L.T("Перезаписать", "Overwrite"), destructive: true))
            return;
        try
        {
            var storage = FormLayout.Value(storageBox);
            _session.NotifyTaskStarted(await _session.Client.RestoreBackupAsync(_node, kind, vmid, row.Item.VolId,
                storage.Length > 0 ? storage : null, force: existing != null, start: start.IsChecked == true));
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось восстановить", "Restore failed"), ex);
        }
    }

    private async Task ShowConfigAsync(VolumeRow row)
    {
        if (_session is null) return;
        string text;
        try
        {
            Busy.IsActive = true;
            text = await _session.Client.GetBackupConfigAsync(_node, row.Item.VolId);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось прочитать конфигурацию", "Cannot read the configuration"), ex);
            return;
        }
        finally
        {
            Busy.IsActive = false;
        }
        var view = new ScrollViewer
        {
            Width = 560,
            Height = 380,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            Content = new TextBlock
            {
                Text = text.TrimEnd('\n'),
                IsTextSelectionEnabled = true,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                TextWrapping = TextWrapping.NoWrap,
            },
        };
        await Dialogs.ShowAsync(new ContentDialog { Title = L.T("Конфигурация", "Configuration"), Content = view, CloseButtonText = L.T("Закрыть", "Close") }, XamlRoot);
    }

    private async Task EditNotesAsync(VolumeRow row)
    {
        if (_session is null) return;
        var box = new TextBox { Text = ToBox(row.Item.Notes ?? ""), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Width = 440, Height = 160 };
        var dialog = FormLayout.Dialog(L.T("Заметки", "Notes"), box, L.T("Сохранить", "Save"));
        if (await Dialogs.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return;
        try
        {
            await _session.Client.UpdateVolumeAsync(_node, _storage, row.Item.VolId, notes: box.Text.Replace("\r", "\n"));
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось сохранить заметки", "Cannot save the notes"), ex);
        }
        await LoadContentAsync();
    }

    private static string ToBox(string text) => text.Replace("\r\n", "\n").Replace('\n', '\r');

    private async Task ToggleProtectionAsync(VolumeRow row)
    {
        if (_session is null) return;
        try
        {
            await _session.Client.UpdateVolumeAsync(_node, _storage, row.Item.VolId, isProtected: !row.Item.Protected);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось изменить защиту", "Cannot change the protection"), ex);
        }
        await LoadContentAsync();
    }

    #endregion

    private string[] ContentTypes => (Resource?.Content ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Content types a file may be uploaded as, most likely first.</summary>
    private static List<string> Candidates(string name)
    {
        var n = name.ToLowerInvariant();
        var list = new List<string>();
        if (FileTransfer.BackupName().IsMatch(name)) list.Add("backup");
        if (n.EndsWith(".iso")) list.Add("iso");
        if (n.EndsWith(".img")) list.AddRange(new[] { "iso", "import" });
        if (n.EndsWith(".qcow2") || n.EndsWith(".raw") || n.EndsWith(".vmdk") || n.EndsWith(".ova")) list.Add("import");
        if (!list.Contains("backup") && (n.EndsWith(".tar.gz") || n.EndsWith(".tar.xz") || n.EndsWith(".tar.zst") || n.EndsWith(".tgz") || n.EndsWith(".tar.bz2")))
            list.Add("vztmpl");
        return list;
    }

    private static string Accepts(IEnumerable<string> types) => string.Join("\n", types.Select(t => t switch
    {
        "iso" => L.T("• ISO-образы: .iso, .img", "• ISO images: .iso, .img"),
        "vztmpl" => L.T("• шаблоны контейнеров: .tar.gz, .tar.xz, .tar.zst", "• container templates: .tar.gz, .tar.xz, .tar.zst"),
        "import" => L.T("• образы для импорта VM: .qcow2, .raw, .vmdk, .img, .ova", "• VM import images: .qcow2, .raw, .vmdk, .img, .ova"),
        "backup" => L.T("• резервные копии: vzdump-….vma.zst, vzdump-….tar.zst и т. п.", "• backups: vzdump-….vma.zst, vzdump-….tar.zst etc."),
        _ => null,
    }).Where(t => t != null));

    private async void Upload_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || Transfer.IsBusy) return;
        var types = ContentTypes.Where(t => t is "iso" or "vztmpl" or "import" or "backup").ToList();

        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        var options = Candidates(file.Name).Where(types.Contains).ToList();
        if (options.Count == 0)
        {
            await Dialogs.ConfirmAsync(XamlRoot, L.T("Неподходящий файл", "Unsupported file"),
                L.T($"Хранилище {_storage} принимает:\n", $"Storage {_storage} accepts:\n") + Accepts(types), "OK");
            return;
        }
        var content = options[0];
        if (options.Count > 1)
        {
            var box = new ComboBox
            {
                Header = L.T("Загрузить как", "Upload as"),
                ItemsSource = options.Select(o => new FilterOption(o, ContentNames.GetValueOrDefault(o, o))).ToList(),
                SelectedIndex = 0,
                MinWidth = 260,
            };
            var dialog = new ContentDialog
            {
                Title = file.Name,
                Content = box,
                PrimaryButtonText = L.T("Загрузить", "Upload"),
                CloseButtonText = L.T("Отмена", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await Dialogs.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return;
            content = (box.SelectedItem as FilterOption)?.Content ?? content;
        }

        bool ok;
        if (content == "backup")
        {
            ok = await FileTransfer.UploadBackupAsync(XamlRoot, _session, _node, _storage, file.Path, Transfer);
        }
        else
        {
            ok = await Transfer.RunAsync(L.T($"Загрузка {file.Name}", $"Uploading {file.Name}"), async (progress, ct) =>
            {
                await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
                var total = stream.Length;
                Transfer.Total = total;
                var upid = await Task.Run(() => _session.Client.UploadToStorageAsync(_node, _storage, content, file.Name, stream,
                    new Ratio(progress, total), ct), ct);
                _session.NotifyTaskStarted(upid);
            });
        }
        if (ok)
        {
            await Task.Delay(1500);
            await LoadContentAsync();
        }
    }

    /// <summary>Turns the 0..1 upload ratio into bytes for the transfer bar.</summary>
    private sealed class Ratio(IProgress<long> bytes, long total) : IProgress<double>
    {
        public void Report(double value) => bytes.Report((long)(value * total));
    }

    private async void DownloadUrl_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        var types = ContentTypes.Where(t => t is "iso" or "vztmpl" or "import").ToList();
        if (types.Count == 0)
        {
            await Dialogs.ConfirmAsync(XamlRoot, L.T("Нельзя скачать", "Cannot download"),
                L.T($"Хранилище {_storage} не хранит ISO-образы, шаблоны контейнеров или образы для импорта.", $"Storage {_storage} does not hold ISO images, container templates or import images."), "OK");
            return;
        }
        var started = await DownloadUrlDialog.ShowAsync(XamlRoot, _session, _node, _storage, types.Select(t => new Opt(t, ContentNames.GetValueOrDefault(t, t))).ToList());
        if (started != null) await FollowDownloadAsync(started);
    }

    private async void Templates_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        if (await TemplateCatalog.ShowAsync(XamlRoot, _session, _node, _storage) is { } started) await FollowDownloadAsync(started);
    }

    /// <summary>Shows the progress of a download the node has started, then the new file.</summary>
    private async Task FollowDownloadAsync(DownloadUrlDialog.Started started)
    {
        if (_session is null) return;
        if (started.Upid != null && !Transfer.IsBusy)
            await Transfer.RunAsync(L.T($"Узел {_node} скачивает {started.FileName}", $"Node {_node} is downloading {started.FileName}"),
                (progress, ct) => FileTransfer.TrackDownloadTaskAsync(_session, started.Upid, started.Size, Transfer, progress, ct));
        else await Task.Delay(1500);
        await LoadContentAsync();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is [var row]) await SaveAsync(row);
    }

    private async Task SaveAsync(VolumeRow row)
    {
        if (_session is null) return;
        await FileTransfer.DownloadVolumeAsync(XamlRoot, _session, _node, _storage, row.Item.VolId, Transfer);
    }
}

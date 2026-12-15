using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using UProx.Controls;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;
using UProx.ViewModels;
using UProx.Views;

namespace UProx.Pages;

/// <summary>Virtual machine (qemu) or container (lxc).</summary>
public sealed partial class GuestPage : Page
{
    private Session? _session;
    private string _id = "";
    private GuestKind _kind;
    private int _vmid;
    private DispatcherQueueTimer? _timer;
    private DateTime _lastRrd = DateTime.MinValue;
    private DateTime _lastIps = DateTime.MinValue;
    private bool _loading;
    private string _tab = "summary";
    private Dictionary<string, string> _config = new();
    private GuestStatus? _status;

    public GuestPage()
    {
        InitializeComponent();
        Unloaded += (_, _) => _console?.Shutdown();
        TimeframeBox.ItemsSource = TimeframeOption.All;
        TimeframeBox.SelectedIndex = 0;
    }

    private ClusterResource? Resource => _session?.FindResource(_id);
    private string Node => Resource?.Node ?? "";
    private bool IsQemu => _kind == GuestKind.Qemu;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _session = Session.Current;
        _id = e.Parameter as string ?? "";
        var parts = _id.Split('/');
        _kind = parts[0] == "lxc" ? GuestKind.Lxc : GuestKind.Qemu;
        _vmid = parts.Length > 1 && int.TryParse(parts[1], out var v) ? v : 0;

        KindIcon.Glyph = IsQemu ? "" : "";
        DiskLabel.Text = IsQemu ? L.T("Загрузочный диск", "Boot disk") : L.T("Корневой диск", "Root disk");
        PauseButton.Visibility = ResumeButton.Visibility = ResetButton.Visibility = IsQemu ? Visibility.Visible : Visibility.Collapsed;
        DnsButton.Visibility = IsQemu ? Visibility.Collapsed : Visibility.Visible;
        if (_session is null) return;

        _session.ResourcesUpdated += OnResourcesUpdated;
        UpdateHeader();
        NotesPanel.DialogTitle = L.T($"Заметки: {_vmid}", $"Notes: {_vmid}");
        NotesPanel.Save = async text =>
        {
            await _session.Client.UpdateGuestConfigAsync(Node, _kind, _vmid, new Dictionary<string, string?> { ["description"] = text.Length > 0 ? text : null });
            _config["description"] = text;
        };

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(Math.Max(2, SettingsService.Current.RefreshSeconds));
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();

        await LoadConfigAsync(showErrors: false);
        await RefreshAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _timer?.Stop();
        _console?.Shutdown();
        if (_session != null) _session.ResourcesUpdated -= OnResourcesUpdated;
    }

    private void OnResourcesUpdated(object? sender, EventArgs e) => UpdateHeader();

    private void UpdateHeader()
    {
        var r = Resource;
        if (r is null)
        {
            TitleText.Text = $"{(IsQemu ? "VM" : "CT")} {_vmid}";
            StatusText.Text = L.T("Не найдена (удалена?)", "Not found (removed?)");
            StatusDot.Fill = StatusBrushes.Error;
            return;
        }

        var kindText = r.Template ? L.T("Шаблон", "Template") : IsQemu ? L.T("Виртуальная машина", "Virtual machine") : L.T("Контейнер", "Container");
        TitleText.Text = $"{kindText} {r.VmId}{(string.IsNullOrEmpty(r.Name) ? "" : $" ({r.Name})")}";
        if (r.Template) KindIcon.Glyph = "";
        var lxcIcon = !IsQemu && !r.Template;
        LxcKindIcon.Visibility = lxcIcon ? Visibility.Visible : Visibility.Collapsed;
        KindIcon.Visibility = lxcIcon ? Visibility.Collapsed : Visibility.Visible;

        var qmp = _status?.QmpStatus;
        var status = r.IsRunning && qmp is "paused" or "suspended" ? qmp : r.Status;
        StatusText.Text = Fmt.GuestStatus(status) + (r.Lock != null ? L.T($" · блокировка: {r.Lock}", $" · lock: {r.Lock}") : "");
        StatusDot.Fill = StatusBrushes.ForStatus(status);
        NodeText.Text = r.Node ?? Fmt.Dash;
        HaText.Text = string.IsNullOrEmpty(r.HaState) ? L.T("Не управляется", "Not managed") : r.HaState;

        UpdateTags(r.Tags);

        var running = r.IsRunning;
        var paused = qmp is "paused" or "suspended";
        var tpl = r.Template;
        StartButton.IsEnabled = !running && !tpl;
        ShutdownButton.IsEnabled = running;
        RebootButton.IsEnabled = running;
        StopButton.IsEnabled = running;
        ConsoleButton.IsEnabled = !tpl;
        PauseButton.IsEnabled = running && !paused;
        ResumeButton.IsEnabled = running && paused;
        ResetButton.IsEnabled = running;
        DeleteButton.IsEnabled = !running;
    }

    private string? _lastTags;

    private void UpdateTags(string? tags)
    {
        var key = $"{tags}|{_session?.TagStyleVersion}";
        if (key == _lastTags) return;
        _lastTags = key;
        TagsPanel.Children.Clear();
        foreach (var chip in TagChip.Build(tags, "full", small: false))
        {
            TagsPanel.Children.Add(new Border
            {
                Padding = chip.Padding,
                CornerRadius = chip.CornerRadius,
                Background = chip.Background,
                Child = new TextBlock { Text = chip.Text, FontSize = 12, Foreground = chip.Foreground },
            });
        }
    }

    #region Refresh

    private async Task RefreshAsync()
    {
        if (_loading || _session is null || string.IsNullOrEmpty(Node)) return;
        _loading = true;
        try
        {
            if (_tab == "summary")
            {
                await LoadStatusAsync();
                if (DateTime.Now - _lastIps > TimeSpan.FromSeconds(30)) await LoadAddressesAsync();
                if (DateTime.Now - _lastRrd > TimeSpan.FromSeconds(60)) await LoadRrdAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Guest {_id} refresh: {ex.Message}");
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task LoadStatusAsync()
    {
        var s = await _session!.Client.GetGuestStatusAsync(Node, _kind, _vmid);
        _status = s;
        UpdateHeader();

        var running = s.IsRunning;
        UptimeText.Text = running ? Fmt.Uptime(s.Uptime) : Fmt.Dash;
        CpuText.Text = running ? L.T($"{Fmt.Percent(s.Cpu)} из {s.Cpus:0.##} CPU", $"{Fmt.Percent(s.Cpu)} of {s.Cpus:0.##} CPU(s)") : $"{s.Cpus:0.##} CPU";
        CpuBar.Value = running ? (s.Cpu ?? 0) * 100 : 0;
        MemText.Text = running ? Fmt.UsedOf(s.Mem, s.MaxMem) : Fmt.Bytes(s.MaxMem);
        MemBar.Value = running ? Fmt.Ratio(s.Mem, s.MaxMem) * 100 : 0;
        DiskText.Text = !IsQemu && running ? Fmt.UsedOf(s.Disk, s.MaxDisk) : Fmt.Bytes(s.MaxDisk);

        if (IsQemu)
        {
            ExtraLabel.Text = "QEMU";
            ExtraText.Text = running
                ? L.T($"{s.RunningQemu ?? Fmt.Dash}, машина {s.RunningMachine ?? Fmt.Dash}{(s.Agent ? ", гостевой агент включён" : "")}",
                    $"{s.RunningQemu ?? Fmt.Dash}, machine {s.RunningMachine ?? Fmt.Dash}{(s.Agent ? ", guest agent enabled" : "")}")
                : s.Agent ? L.T("Гостевой агент включён", "Guest agent enabled") : L.T("Гостевой агент выключен", "Guest agent disabled");
        }
        else
        {
            ExtraLabel.Text = L.T("Подкачка", "Swap");
            ExtraText.Text = running ? Fmt.UsedOf(s.Swap, s.MaxSwap) : Fmt.Bytes(s.MaxSwap);
        }
    }

    private async Task LoadAddressesAsync()
    {
        _lastIps = DateTime.Now;
        if (_status?.IsRunning != true)
        {
            IpText.Text = Fmt.Dash;
            return;
        }
        var ips = await _session!.Client.GetGuestAddressesAsync(Node, _kind, _vmid);
        IpText.Text = ips.Count > 0
            ? string.Join("\n", ips)
            : IsQemu ? L.T("Нет данных (нужен запущенный QEMU Guest Agent)", "No data (requires a running QEMU Guest Agent)") : L.T("Нет данных", "No data");
    }

    private async Task LoadRrdAsync()
    {
        _lastRrd = DateTime.Now;
        var tf = (TimeframeBox.SelectedItem as TimeframeOption)?.Value ?? RrdTimeframe.Hour;
        var points = await _session!.Client.GetGuestRrdAsync(Node, _kind, _vmid, tf);
        var times = points.Select(p => p.Time).ToList();

        CpuChart.SetData(times, new[]
        {
            new ChartSeries("CPU", LineChart.Blue, points.Select(p => p.Cpu * 100).ToArray()),
        }, ChartFormat.Percent);
        MemChart.SetData(times, new[]
        {
            new ChartSeries(L.T("Выделено", "Allocated"), LineChart.Gray, points.Select(p => p.MaxMem).ToArray(), Fill: false),
            new ChartSeries(L.T("Использовано", "Used"), LineChart.Green, points.Select(p => p.Mem).ToArray()),
        }, ChartFormat.Bytes);
        NetChart.SetData(times, new[]
        {
            new ChartSeries(L.T("Входящий", "In"), LineChart.Blue, points.Select(p => p.NetIn).ToArray()),
            new ChartSeries(L.T("Исходящий", "Out"), LineChart.Orange, points.Select(p => p.NetOut).ToArray()),
        }, ChartFormat.Rate);
        DiskChart.SetData(times, new[]
        {
            new ChartSeries(L.T("Чтение", "Read"), LineChart.Purple, points.Select(p => p.DiskRead).ToArray()),
            new ChartSeries(L.T("Запись", "Write"), LineChart.Orange, points.Select(p => p.DiskWrite).ToArray()),
        }, ChartFormat.Rate);
    }

    private async void Timeframe_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_session is null || !IsLoaded || string.IsNullOrEmpty(Node)) return;
        try
        {
            await LoadRrdAsync();
        }
        catch (Exception ex)
        {
            Log.Info("RRD: " + ex.Message);
        }
    }

    private async void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        _tab = sender.SelectedItem?.Tag as string ?? "summary";
        SummaryPanel.Visibility = _tab == "summary" ? Visibility.Visible : Visibility.Collapsed;
        ConfigPanel.Visibility = _tab == "config" ? Visibility.Visible : Visibility.Collapsed;
        SnapshotsPanel.Visibility = _tab == "snapshots" ? Visibility.Visible : Visibility.Collapsed;
        BackupsPanel.Visibility = _tab == "backups" ? Visibility.Visible : Visibility.Collapsed;
        ConsolePanel.Visibility = _tab == "console" ? Visibility.Visible : Visibility.Collapsed;
        if (_session is null) return;

        switch (_tab)
        {
            case "config": await LoadConfigAsync(showErrors: true); break;
            case "snapshots": await LoadSnapshotsAsync(); break;
            case "backups": await LoadBackupsAsync(); break;
            case "console": ShowConsole(); break;
            default:
                _lastRrd = DateTime.MinValue;
                await RefreshAsync();
                break;
        }
    }

    #endregion

    #region Actions

    private async void Action_Click(object sender, RoutedEventArgs e)
    {
        if (Resource is not { } r || (sender as FrameworkElement)?.Tag is not string action) return;
        if (await ResourceActions.GuestActionAsync(XamlRoot, r, action))
        {
            await Task.Delay(1500);
            await RefreshAsync();
        }
    }

    private void Console_Click(object sender, RoutedEventArgs e)
    {
        Tabs.SelectedItem = Tabs.Items.First(i => (i.Tag as string) == "console");
    }

    private ConsoleTab? _console;

    private void ShowConsole()
    {
        if (Resource is not { } r) return;
        _console ??= new ConsoleTab(() => ResourceActions.GuestConsoleTarget(Resource ?? r));
        ConsolePanel.Content ??= _console;
        _console.Activate();
    }

    private async void Clone_Click(object sender, RoutedEventArgs e)
    {
        if (Resource is { } r) await ResourceActions.CloneAsync(XamlRoot, r);
    }

    private async void Migrate_Click(object sender, RoutedEventArgs e)
    {
        if (Resource is { } r) await ResourceActions.MigrateAsync(XamlRoot, r);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Resource is { } r && await ResourceActions.DeleteGuestAsync(XamlRoot, r))
            ShellPage.Current?.SelectResource($"node/{r.Node}");
    }

    /// <summary>Waits until a task finishes (polling), so lists can be reloaded afterwards.</summary>
    private async Task<bool> WaitForTaskAsync(string? upid)
    {
        if (upid is null || _session is null) return true;
        for (var i = 0; i < 600; i++)
        {
            await Task.Delay(1000);
            try
            {
                var st = await _session.Client.GetTaskStatusAsync(upid);
                if (!st.IsRunning)
                {
                    if (st.ExitStatus != "OK" && st.ExitStatus?.StartsWith("WARNINGS", StringComparison.Ordinal) != true)
                    {
                        await Dialogs.ConfirmAsync(XamlRoot, L.T("Задача завершилась с ошибкой", "Task failed"), st.ExitStatus ?? L.T("Неизвестная ошибка", "Unknown error"), "OK");
                        return false;
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Info("Task wait: " + ex.Message);
            }
        }
        return true;
    }

    #endregion

    #region Config

    private static Dictionary<string, string> ConfigLabels => new()
    {
        ["name"] = L.T("Имя", "Name"),
        ["hostname"] = L.T("Имя хоста", "Hostname"),
        ["memory"] = L.T("Память, МиБ", "Memory, MiB"),
        ["balloon"] = L.T("Минимум памяти (balloon), МиБ", "Minimum memory (balloon), MiB"),
        ["swap"] = L.T("Подкачка, МиБ", "Swap, MiB"),
        ["cores"] = L.T("Ядра", "Cores"),
        ["sockets"] = L.T("Сокеты", "Sockets"),
        ["vcpus"] = "vCPU",
        ["cpu"] = L.T("Тип процессора", "CPU type"),
        ["cpulimit"] = L.T("Лимит CPU", "CPU limit"),
        ["cpuunits"] = L.T("Вес CPU", "CPU units"),
        ["numa"] = "NUMA",
        ["bios"] = "BIOS",
        ["machine"] = L.T("Тип машины", "Machine type"),
        ["ostype"] = L.T("Тип ОС", "OS type"),
        ["arch"] = L.T("Архитектура", "Architecture"),
        ["boot"] = L.T("Порядок загрузки", "Boot order"),
        ["bootdisk"] = L.T("Загрузочный диск", "Boot disk"),
        ["onboot"] = L.T("Автозапуск", "Start at boot"),
        ["startup"] = L.T("Порядок запуска", "Start/Shutdown order"),
        ["agent"] = "QEMU Guest Agent",
        ["scsihw"] = L.T("SCSI-контроллер", "SCSI controller"),
        ["vga"] = L.T("Видеоадаптер", "Display"),
        ["protection"] = L.T("Защита от удаления", "Protection"),
        ["tablet"] = L.T("Указатель-планшет", "Use tablet for pointer"),
        ["hotplug"] = L.T("Горячее подключение", "Hotplug"),
        ["efidisk0"] = L.T("EFI-диск", "EFI disk"),
        ["tpmstate0"] = "TPM",
        ["rootfs"] = L.T("Корневой диск", "Root disk"),
        ["unprivileged"] = L.T("Непривилегированный", "Unprivileged"),
        ["features"] = L.T("Возможности", "Features"),
        ["nameserver"] = L.T("DNS-серверы", "DNS servers"),
        ["searchdomain"] = L.T("DNS-домен", "DNS domain"),
        ["tags"] = L.T("Теги", "Tags"),
        ["template"] = L.T("Шаблон", "Template"),
        ["kvm"] = L.T("Аппаратная виртуализация", "KVM hardware virtualization"),
        ["localtime"] = L.T("Локальное время в RTC", "Use local time for RTC"),
        ["cmode"] = L.T("Режим консоли", "Console mode"),
        ["tty"] = L.T("Число TTY", "TTY count"),
        ["console"] = L.T("Консоль", "Console"),
        ["smbios1"] = "SMBIOS",
        ["audio0"] = L.T("Аудио", "Audio"),
        ["rng0"] = L.T("Генератор случайных чисел", "VirtIO RNG"),
        ["watchdog"] = "Watchdog",
        ["hookscript"] = L.T("Hook-скрипт", "Hookscript"),
        ["lock"] = L.T("Блокировка", "Lock"),
        ["parent"] = L.T("Текущий снапшот", "Current snapshot"),
    };

    private static readonly string[] Order =
    {
        "name", "hostname", "memory", "balloon", "swap", "sockets", "cores", "vcpus", "cpu", "cpulimit", "cpuunits", "numa",
        "bios", "machine", "efidisk0", "tpmstate0", "scsihw", "vga", "rootfs",
    };

    private static readonly Regex DeviceKey = new(@"^(scsi|virtio|sata|ide|mp|unused|net|usb|hostpci|serial|parallel)(\d+)$", RegexOptions.Compiled);

    private static string LabelFor(string key)
    {
        if (ConfigLabels.TryGetValue(key, out var label)) return label;
        var m = DeviceKey.Match(key);
        if (!m.Success) return key;
        var n = m.Groups[2].Value;
        return m.Groups[1].Value switch
        {
            "scsi" => L.T($"Диск SCSI {n}", $"SCSI disk {n}"),
            "virtio" => L.T($"Диск VirtIO {n}", $"VirtIO disk {n}"),
            "sata" => L.T($"Диск SATA {n}", $"SATA disk {n}"),
            "ide" => L.T($"Диск IDE {n}", $"IDE disk {n}"),
            "mp" => L.T($"Точка монтирования {n}", $"Mount point {n}"),
            "unused" => L.T($"Неиспользуемый диск {n}", $"Unused disk {n}"),
            "net" => L.T($"Сетевой адаптер {n}", $"Network device {n}"),
            "usb" => L.T($"USB-устройство {n}", $"USB device {n}"),
            "hostpci" => L.T($"PCI-устройство {n}", $"PCI device {n}"),
            "serial" => L.T($"Последовательный порт {n}", $"Serial port {n}"),
            "parallel" => L.T($"Параллельный порт {n}", $"Parallel port {n}"),
            _ => key,
        };
    }

    private static int SortRank(string key)
    {
        var i = Array.IndexOf(Order, key);
        if (i >= 0) return i;
        return DeviceKey.IsMatch(key) ? 100 : 200;
    }

    private async Task LoadConfigAsync(bool showErrors)
    {
        if (_session is null || string.IsNullOrEmpty(Node)) return;
        try
        {
            _config = await _session.Client.GetGuestConfigAsync(Node, _kind, _vmid);
            var skip = new HashSet<string> { "digest", "description", "vmgenid", "meta" };
            var selectedKey = (ConfigList.SelectedItem as KeyValueRow)?.Key;
            var rows = _config
                .Where(kv => !skip.Contains(kv.Key))
                .OrderBy(kv => SortRank(kv.Key))
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new KeyValueRow(kv.Key, LabelFor(kv.Key), FormatValue(kv.Key, kv.Value)))
                .ToList();
            ConfigList.ItemsSource = rows;
            ConfigList.SelectedItem = rows.FirstOrDefault(r => r.Key == selectedKey);
            NotesPanel.SetText(_config.GetValueOrDefault("description"));
        }
        catch (Exception ex)
        {
            if (showErrors) await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось загрузить конфигурацию", "Cannot load the configuration"), ex);
        }
    }

    private static string FormatValue(string key, string value) => key switch
    {
        "onboot" or "protection" or "template" or "unprivileged" or "numa" or "tablet" or "kvm" or "localtime"
            => value == "1" ? L.T("Да", "Yes") : value == "0" ? L.T("Нет", "No") : value,
        _ => value,
    };

    private async void ReloadConfig_Click(object sender, RoutedEventArgs e) => await LoadConfigAsync(showErrors: true);

    #region Network devices

    private string? SelectedNetKey => ConfigList.SelectedItem is KeyValueRow { Key: var k } && Regex.IsMatch(k, @"^net\d+$") ? k : null;

    private void ConfigList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => EditNetButton.IsEnabled = RemoveNetButton.IsEnabled = SelectedNetKey != null;

    private async void ConfigList_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (SelectedNetKey != null) await EditNetAsync(SelectedNetKey);
    }

    private async void AddNet_Click(object sender, RoutedEventArgs e) => await EditNetAsync(null);

    private async void EditNet_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedNetKey is { } key) await EditNetAsync(key);
    }

    private async Task EditNetAsync(string? key)
    {
        if (_session is null || string.IsNullOrEmpty(Node)) return;
        await LoadConfigAsync(showErrors: true);
        if (await NetDeviceDialog.ShowAsync(XamlRoot, Node, _kind, _vmid, _config, key))
            await LoadConfigAsync(showErrors: true);
    }

    private async void RemoveNet_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || SelectedNetKey is not { } key) return;
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.T("Удалить сетевое устройство?", "Remove network device?"),
                L.T($"Устройство {key} будет удалено из конфигурации.", $"Device {key} will be removed from the configuration."), L.T("Удалить", "Remove"), destructive: true))
            return;
        try
        {
            await _session.Client.UpdateGuestConfigAsync(Node, _kind, _vmid, new Dictionary<string, string?> { [key] = null });
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось удалить", "Remove failed"), ex);
        }
        await LoadConfigAsync(showErrors: true);
    }

    private async void Dns_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || string.IsNullOrEmpty(Node)) return;
        await LoadConfigAsync(showErrors: true);
        if (await NetDeviceDialog.ShowDnsAsync(XamlRoot, Node, _vmid, _config))
            await LoadConfigAsync(showErrors: true);
    }

    #endregion

    private async void EditConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || string.IsNullOrEmpty(Node)) return;
        await LoadConfigAsync(showErrors: true);

        var nameKey = IsQemu ? "name" : "hostname";
        string Get(string k, string def = "") => _config.TryGetValue(k, out var v) ? v : def;
        double Num(string k, double def) => double.TryParse(Get(k), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : def;

        var name = new TextBox { Header = IsQemu ? L.T("Имя", "Name") : L.T("Имя хоста", "Hostname"), Text = Get(nameKey) };
        var cores = new NumberBox { Header = L.T("Ядра", "Cores"), Value = Num("cores", 1), Minimum = 1, Maximum = 512, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var memory = new NumberBox { Header = L.T("Память, МиБ", "Memory, MiB"), Value = Num("memory", 512), Minimum = 16, Maximum = 4 * 1024 * 1024, SmallChange = 256, LargeChange = 1024, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var onboot = new ToggleSwitch { Header = L.T("Запускать при загрузке узла", "Start at node boot"), IsOn = Get("onboot") == "1" };
        var protection = new ToggleSwitch { Header = L.T("Защита от удаления", "Protection"), IsOn = Get("protection") == "1" };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(cores);
        Grid.SetColumn(memory, 1);
        grid.Children.Add(memory);

        var panel = new StackPanel { Spacing = 12, Width = 440 };
        panel.Children.Add(name);
        panel.Children.Add(grid);
        ComboBox? cpuBox = null;
        var currentCpu = CpuModels.TypeOf(Get("cpu"));
        if (IsQemu)
        {
            cpuBox = FormLayout.Combo(L.T("Тип процессора", "CPU type"), CpuModels.Builtin(), currentCpu, editable: true);
            if (cpuBox.SelectedItem is Opt o && o.Value != currentCpu) cpuBox.Text = currentCpu;
            panel.Children.Add(cpuBox);
            _ = LoadCpuModelsAsync(cpuBox, currentCpu);
        }
        panel.Children.Add(onboot);
        panel.Children.Add(protection);
        if (Resource?.IsRunning == true)
            panel.Children.Add(new TextBlock { Text = L.T("Часть изменений (ядра, память) может вступить в силу только после перезапуска.", "Some changes (cores, memory) may take effect only after a restart."), TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["LabelTextStyle"] });

        var dialog = new ContentDialog
        {
            Title = L.T("Основные параметры", "Main options"),
            Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = L.T("Сохранить", "Save"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return;

        var changes = new Dictionary<string, string?>();
        void Change(string key, string value, string current)
        {
            if (value != current) changes[key] = value;
        }
        Change(nameKey, name.Text.Trim(), Get(nameKey));
        if (!double.IsNaN(cores.Value)) Change("cores", ((int)cores.Value).ToString(CultureInfo.InvariantCulture), Get("cores", "1"));
        if (!double.IsNaN(memory.Value)) Change("memory", ((int)memory.Value).ToString(CultureInfo.InvariantCulture), Get("memory"));
        if (cpuBox != null && FormLayout.Value(cpuBox) is { Length: > 0 } cpu && cpu != currentCpu)
            changes["cpu"] = CpuModels.WithType(Get("cpu"), cpu);
        Change("onboot", onboot.IsOn ? "1" : "0", Get("onboot", "0"));
        Change("protection", protection.IsOn ? "1" : "0", Get("protection", "0"));

        if (changes.Count == 0) return;
        try
        {
            await _session.Client.UpdateGuestConfigAsync(Node, _kind, _vmid, changes);
            await LoadConfigAsync(showErrors: true);
            await (ShellPage.Current?.RefreshAsync() ?? Task.CompletedTask);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось сохранить параметры", "Cannot save the options"), ex);
        }
    }

    #endregion

    private async Task LoadCpuModelsAsync(ComboBox box, string current)
    {
        if (_session is null || string.IsNullOrEmpty(Node)) return;
        var list = await CpuModels.LoadAsync(_session.Client, Node);
        if (list.All(o => o.Value != current)) list.Insert(0, new Opt(current, current));
        FormLayout.SetOptions(box, list, current);
    }

    #region Snapshots

    private async Task LoadSnapshotsAsync()
    {
        if (_session is null || string.IsNullOrEmpty(Node)) return;
        SnapshotsBusy.IsActive = true;
        try
        {
            var list = await _session.Client.GetSnapshotsAsync(Node, _kind, _vmid);
            var snaps = list.Where(s => s.Name != "current").ToList();
            var names = snaps.Select(s => s.Name).ToHashSet();
            var children = snaps
                .GroupBy(s => s.Parent != null && names.Contains(s.Parent) ? s.Parent : "")
                .ToDictionary(g => g.Key, g => g.OrderBy(s => s.SnapTime).ToList());
            var rows = new List<SnapshotRow>();

            void Walk(string parent, int depth)
            {
                if (!children.TryGetValue(parent, out var list)) return;
                foreach (var s in list)
                {
                    rows.Add(new SnapshotRow(s, depth));
                    if (depth < 64) Walk(s.Name, depth + 1);
                }
            }
            Walk("", 0);

            SnapshotsList.ItemsSource = rows;
            NoSnapshotsText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось загрузить снапшоты", "Cannot load snapshots"), ex);
        }
        finally
        {
            SnapshotsBusy.IsActive = false;
        }
    }

    private void SnapshotsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var has = SnapshotsList.SelectedItem is SnapshotRow;
        RollbackButton.IsEnabled = DeleteSnapshotButton.IsEnabled = has;
    }

    private async void CreateSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        var name = new TextBox { Header = L.T("Имя", "Name"), PlaceholderText = "before_update", Text = $"snap_{DateTime.Now:yyyyMMdd_HHmm}" };
        var desc = new TextBox { Header = L.T("Описание", "Description"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80 };
        var ram = new CheckBox { Content = L.T("Включить состояние ОЗУ", "Include RAM"), IsChecked = false, IsEnabled = Resource?.IsRunning == true };
        var panel = new StackPanel { Spacing = 12, Width = 400 };
        panel.Children.Add(name);
        panel.Children.Add(desc);
        if (IsQemu) panel.Children.Add(ram);

        var dialog = new ContentDialog
        {
            Title = L.T("Создать снапшот", "Take snapshot"),
            Content = panel,
            PrimaryButtonText = L.T("Создать", "Create"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        var valid = new Regex("^[A-Za-z][A-Za-z0-9_\\-]{1,39}$");
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = valid.IsMatch(name.Text.Trim());
        if (await Dialogs.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return;

        try
        {
            SnapshotsBusy.IsActive = true;
            var upid = await _session.Client.CreateSnapshotAsync(Node, _kind, _vmid, name.Text.Trim(), desc.Text, ram.IsChecked == true);
            _session.NotifyTaskStarted(upid);
            await WaitForTaskAsync(upid);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось создать снапшот", "Cannot take the snapshot"), ex);
        }
        await LoadSnapshotsAsync();
    }

    private async void Rollback_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || SnapshotsList.SelectedItem is not SnapshotRow row) return;
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.T("Откатить к снапшоту?", "Rollback to snapshot?"),
                L.T($"Текущее состояние будет заменено снапшотом «{row.Name}». Все изменения после него будут потеряны.", $"The current state will be replaced with snapshot \"{row.Name}\". All changes made after it will be lost."), L.T("Откатить", "Rollback"), destructive: true))
            return;
        try
        {
            SnapshotsBusy.IsActive = true;
            var upid = await _session.Client.RollbackSnapshotAsync(Node, _kind, _vmid, row.Name);
            _session.NotifyTaskStarted(upid);
            await WaitForTaskAsync(upid);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось откатить снапшот", "Cannot rollback the snapshot"), ex);
        }
        await LoadSnapshotsAsync();
    }

    private async void DeleteSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || SnapshotsList.SelectedItem is not SnapshotRow row) return;
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.T("Удалить снапшот?", "Remove snapshot?"), L.T($"Снапшот «{row.Name}» будет удалён.", $"Snapshot \"{row.Name}\" will be removed."), L.T("Удалить", "Remove"), destructive: true))
            return;
        try
        {
            SnapshotsBusy.IsActive = true;
            var upid = await _session.Client.DeleteSnapshotAsync(Node, _kind, _vmid, row.Name);
            _session.NotifyTaskStarted(upid);
            await WaitForTaskAsync(upid);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось удалить снапшот", "Cannot remove the snapshot"), ex);
        }
        await LoadSnapshotsAsync();
    }

    #endregion

    #region Backups

    private List<ClusterResource> BackupStorages() => _session?.Resources
        .Where(r => r.Type == "storage" && r.Node == Node && r.Status == "available" && (r.Content ?? "").Split(',').Contains("backup"))
        .OrderBy(r => r.Storage)
        .ToList() ?? new List<ClusterResource>();

    private async Task LoadBackupsAsync()
    {
        if (_session is null || string.IsNullOrEmpty(Node)) return;
        BackupsBusy.IsActive = true;
        try
        {
            var rows = new List<VolumeRow>();
            foreach (var s in BackupStorages())
            {
                try
                {
                    var items = await _session.Client.GetStorageContentAsync(Node, s.Storage!, "backup", _vmid);
                    rows.AddRange(items.Select(i => new VolumeRow(i, s.Storage!)));
                }
                catch (Exception ex)
                {
                    Log.Info($"Backups on {s.Storage}: {ex.Message}");
                }
            }
            BackupsList.ItemsSource = rows.OrderByDescending(r => r.Item.CTime).ToList();
            NoBackupsText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            BackupsBusy.IsActive = false;
        }
    }

    private void BackupsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var has = BackupsList.SelectedItem is VolumeRow;
        RestoreButton.IsEnabled = DeleteBackupButton.IsEnabled = DownloadBackupButton.IsEnabled = has;
    }

    private async void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        var storages = BackupStorages().Select(s => s.Storage!).ToList();
        if (storages.Count == 0)
        {
            await Dialogs.ConfirmAsync(XamlRoot, L.T("Нет хранилища", "No storage"), L.T($"На узле {Node} нет доступного хранилища с типом содержимого «Резервные копии».", $"Node {Node} has no available storage with the \"Backup\" content type."), "OK");
            return;
        }

        var storage = new ComboBox { Header = L.T("Хранилище", "Storage"), ItemsSource = storages, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var modes = new List<(string Value, string Text)> { ("snapshot", L.T("Снапшот (без остановки)", "Snapshot (no downtime)")), ("suspend", L.T("Приостановка", "Suspend")), ("stop", L.T("Остановка", "Stop")) };
        var mode = new ComboBox { Header = L.T("Режим", "Mode"), ItemsSource = modes.Select(m => m.Text).ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var comps = new List<string> { "zstd", "lzo", "gzip", "0" };
        var compress = new ComboBox { Header = L.T("Сжатие", "Compression"), ItemsSource = new List<string> { L.T("ZSTD (быстро и хорошо)", "ZSTD (fast and good)"), L.T("LZO (быстро)", "LZO (fast)"), L.T("GZIP (хорошо)", "GZIP (good)"), L.T("Без сжатия", "None") }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var notes = new TextBox { Header = L.T("Заметки", "Notes"), Text = "{{guestname}}" };
        var panel = new StackPanel { Spacing = 12, Width = 400 };
        panel.Children.Add(storage);
        panel.Children.Add(mode);
        panel.Children.Add(compress);
        panel.Children.Add(notes);

        var dialog = new ContentDialog
        {
            Title = L.T("Резервное копирование", "Backup"),
            Content = panel,
            PrimaryButtonText = L.T("Создать", "Create"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return;

        try
        {
            var upid = await _session.Client.BackupGuestAsync(Node, _vmid, (string)storage.SelectedItem,
                modes[mode.SelectedIndex].Value, comps[compress.SelectedIndex], notes.Text);
            _session.NotifyTaskStarted(upid);
            BackupsBusy.IsActive = true;
            await WaitForTaskAsync(upid);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось запустить резервное копирование", "Cannot start the backup"), ex);
        }
        await LoadBackupsAsync();
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || BackupsList.SelectedItem is not VolumeRow row) return;
        if (Resource?.IsRunning == true)
        {
            await Dialogs.ConfirmAsync(XamlRoot, L.T("Нужно остановить", "Stop required"), L.T("Перед восстановлением остановите гостевую систему.", "Stop the guest before restoring."), "OK");
            return;
        }
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.T("Восстановить из резервной копии?", "Restore from backup?"),
                L.T($"Текущая конфигурация и диски {(IsQemu ? "VM" : "CT")} {_vmid} будут перезаписаны содержимым «{row.Name}». Отменить это нельзя.",
                    $"The current configuration and disks of {(IsQemu ? "VM" : "CT")} {_vmid} will be overwritten with \"{row.Name}\". This cannot be undone."), L.T("Восстановить", "Restore"), destructive: true))
            return;
        try
        {
            BackupsBusy.IsActive = true;
            var upid = await _session.Client.RestoreBackupAsync(Node, _kind, _vmid, row.Item.VolId, null, force: true, start: false);
            _session.NotifyTaskStarted(upid);
            await WaitForTaskAsync(upid);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось восстановить", "Restore failed"), ex);
        }
        finally
        {
            BackupsBusy.IsActive = false;
        }
        await LoadConfigAsync(showErrors: false);
    }

    private async void DownloadBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || BackupsList.SelectedItem is not VolumeRow row) return;
        await FileTransfer.DownloadVolumeAsync(XamlRoot, _session, Node, row.Storage, row.Item.VolId, BackupTransfer);
    }

    private async void DeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || BackupsList.SelectedItem is not VolumeRow row) return;
        if (row.Item.Protected)
        {
            await Dialogs.ConfirmAsync(XamlRoot, L.T("Копия защищена", "Backup is protected"), L.T("Эта резервная копия защищена от удаления. Снимите защиту в Proxmox.", "This backup is protected from removal. Remove the protection in Proxmox first."), "OK");
            return;
        }
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.T("Удалить резервную копию?", "Remove backup?"), L.T($"Файл «{row.Name}» будет удалён с хранилища {row.Storage} без возможности восстановления.", $"File \"{row.Name}\" will be permanently removed from storage {row.Storage}."), L.T("Удалить", "Remove"), destructive: true))
            return;
        try
        {
            BackupsBusy.IsActive = true;
            var upid = await _session.Client.DeleteVolumeAsync(Node, row.Storage, row.Item.VolId);
            _session.NotifyTaskStarted(upid);
            await WaitForTaskAsync(upid);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось удалить", "Remove failed"), ex);
        }
        await LoadBackupsAsync();
    }

    #endregion
}

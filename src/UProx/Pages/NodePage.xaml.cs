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

public sealed partial class NodePage : Page
{
    private Session? _session;
    private string _node = "";
    private DispatcherQueueTimer? _timer;
    private DateTime _lastRrd = DateTime.MinValue;
    private DateTime _lastNotes = DateTime.MinValue;
    private bool _loading;
    private string _tab = "summary";

    public NodePage()
    {
        InitializeComponent();
        Unloaded += (_, _) => _console?.Shutdown();
        TimeframeBox.ItemsSource = TimeframeOption.All;
        TimeframeBox.SelectedIndex = 0;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _session = Session.Current;
        var id = e.Parameter as string ?? "";
        _node = id.StartsWith("node/", StringComparison.Ordinal) ? id[5..] : id;
        TitleText.Text = L.T($"Узел {_node}", $"Node {_node}");
        if (_session is null) return;

        _session.ResourcesUpdated += OnResourcesUpdated;
        UpdateHeader();

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(Math.Max(2, SettingsService.Current.RefreshSeconds));
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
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

    private ClusterResource? Resource => _session?.FindResource($"node/{_node}");

    private void UpdateHeader()
    {
        var r = Resource;
        StatusText.Text = Fmt.GuestStatus(r?.Status ?? "unknown");
        StatusDot.Fill = StatusBrushes.ForStatus(r?.Status ?? "unknown");
        var online = r?.IsOnline == true;
        ShellButton.IsEnabled = online;
        RebootButton.IsEnabled = online;
        ShutdownButton.IsEnabled = online;
    }

    private async Task RefreshAsync()
    {
        if (_loading || _session is null) return;
        _loading = true;
        try
        {
            switch (_tab)
            {
                case "summary":
                    await LoadStatusAsync();
                    if (DateTime.Now - _lastNotes > TimeSpan.FromSeconds(60)) await LoadNotesAsync();
                    if (DateTime.Now - _lastRrd > TimeSpan.FromSeconds(60)) await LoadRrdAsync();
                    break;
                case "services":
                    await LoadServicesAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Node {_node} refresh: {ex.Message}");
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task LoadStatusAsync()
    {
        var s = await _session!.Client.GetNodeStatusAsync(_node);
        CpuText.Text = L.T($"Процессор: {Fmt.Percent(s.Cpu)}", $"CPU: {Fmt.Percent(s.Cpu)}");
        CpuBar.Value = s.Cpu * 100;
        MemText.Text = L.T($"Память: {Fmt.UsedOf(s.Memory?.Used, s.Memory?.Total)}", $"Memory: {Fmt.UsedOf(s.Memory?.Used, s.Memory?.Total)}");
        MemBar.Value = Fmt.Ratio(s.Memory?.Used, s.Memory?.Total) * 100;
        SwapText.Text = L.T($"Подкачка: {Fmt.UsedOf(s.Swap?.Used, s.Swap?.Total)}", $"Swap: {Fmt.UsedOf(s.Swap?.Used, s.Swap?.Total)}");
        SwapBar.Value = Fmt.Ratio(s.Swap?.Used, s.Swap?.Total) * 100;
        RootText.Text = L.T($"Корневой раздел: {Fmt.UsedOf(s.RootFs?.Used, s.RootFs?.Total)}", $"Root filesystem: {Fmt.UsedOf(s.RootFs?.Used, s.RootFs?.Total)}");
        RootBar.Value = Fmt.Ratio(s.RootFs?.Used, s.RootFs?.Total) * 100;

        UptimeText.Text = Fmt.Uptime(s.Uptime);
        LoadText.Text = s.LoadAvg is { Count: > 0 } la ? string.Join("  ", la) : Fmt.Dash;
        IoWaitText.Text = Fmt.Percent(s.Wait);
        var ci = s.CpuInfo;
        CpuModelText.Text = ci is null ? Fmt.Dash : L.T($"{ci.Cpus} × {ci.Model} ({ci.Sockets} сокет.)", $"{ci.Cpus} × {ci.Model} ({ci.Sockets} socket(s))");
        KernelText.Text = s.KVersion ?? Fmt.Dash;
        PveText.Text = s.PveVersion ?? Fmt.Dash;
        BootText.Text = s.BootInfo is { } b ? (b.Mode == "efi" ? "EFI" : "Legacy BIOS") + (b.SecureBoot ? ", Secure Boot" : "") : Fmt.Dash;
    }

    private async Task LoadNotesAsync()
    {
        _lastNotes = DateTime.Now;
        NotesPanel.DialogTitle = L.T($"Заметки узла {_node}", $"Notes of node {_node}");
        NotesPanel.Save = async text => await _session!.Client.PutAsync($"nodes/{Uri.EscapeDataString(_node)}/config", text.Length > 0
            ? new[] { new KeyValuePair<string, string>("description", text) }
            : new[] { new KeyValuePair<string, string>("delete", "description") });
        try
        {
            var o = await _session!.Client.GetAsync<System.Text.Json.JsonElement>($"nodes/{Uri.EscapeDataString(_node)}/config");
            NotesPanel.SetText(UProx.Datacenter.J.S(o, "description"));
        }
        catch (Exception ex)
        {
            NotesPanel.SetError(Dialogs.Describe(ex));
        }
    }

    private async Task LoadRrdAsync()
    {
        _lastRrd = DateTime.Now;
        var tf = (TimeframeBox.SelectedItem as TimeframeOption)?.Value ?? RrdTimeframe.Hour;
        var points = await _session!.Client.GetNodeRrdAsync(_node, tf);
        var times = points.Select(p => p.Time).ToList();

        CpuChart.SetData(times, new[]
        {
            new ChartSeries("CPU", LineChart.Blue, points.Select(p => p.Cpu * 100).ToArray()),
            new ChartSeries(L.T("Ожидание IO", "IO delay"), LineChart.Orange, points.Select(p => p.IoWait * 100).ToArray()),
        }, ChartFormat.Percent);
        LoadChart.SetData(times, new[]
        {
            new ChartSeries(L.T("Средняя загрузка", "Load average"), LineChart.Purple, points.Select(p => p.LoadAvg).ToArray()),
        }, ChartFormat.Number);
        MemChart.SetData(times, new[]
        {
            new ChartSeries(L.T("Всего", "Total"), LineChart.Gray, points.Select(p => p.MemTotal ?? p.MaxMem).ToArray(), Fill: false),
            new ChartSeries(L.T("Использовано", "Used"), LineChart.Green, points.Select(p => p.MemUsed ?? p.Mem).ToArray()),
        }, ChartFormat.Bytes);
        NetChart.SetData(times, new[]
        {
            new ChartSeries(L.T("Входящий", "In"), LineChart.Blue, points.Select(p => p.NetIn).ToArray()),
            new ChartSeries(L.T("Исходящий", "Out"), LineChart.Orange, points.Select(p => p.NetOut).ToArray()),
        }, ChartFormat.Rate);
    }

    private async Task LoadNetworkAsync()
    {
        try
        {
            var list = await _session!.Client.GetNodeNetworkAsync(_node);
            NetworkList.ItemsSource = list.OrderBy(n => n.Iface).Select(n => new NetworkRow(n)).ToList();
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось загрузить сетевые интерфейсы", "Cannot load network interfaces"), ex);
        }
    }

    private async Task LoadServicesAsync()
    {
        var selected = (ServicesList.SelectedItem as ServiceRow)?.Service.Service;
        var list = await _session!.Client.GetNodeServicesAsync(_node);
        var rows = list.OrderBy(s => s.Name ?? s.Service).Select(s => new ServiceRow(s)).ToList();
        ServicesList.ItemsSource = rows;
        ServicesList.SelectedItem = rows.FirstOrDefault(r => r.Service.Service == selected);
    }

    private async void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        _tab = sender.SelectedItem?.Tag as string ?? "summary";
        SummaryPanel.Visibility = _tab == "summary" ? Visibility.Visible : Visibility.Collapsed;
        NetworkPanel.Visibility = _tab == "network" ? Visibility.Visible : Visibility.Collapsed;
        ServicesPanel.Visibility = _tab == "services" ? Visibility.Visible : Visibility.Collapsed;
        ConsolePanel.Visibility = _tab == "console" ? Visibility.Visible : Visibility.Collapsed;
        if (_session is null) return;
        if (_tab == "console")
        {
            _console ??= new ConsoleTab(() => ResourceActions.NodeShellTarget(_node));
            ConsolePanel.Content ??= _console;
            _console.Activate();
        }
        else if (_tab == "network") await LoadNetworkAsync();
        else
        {
            _lastRrd = DateTime.MinValue;
            await RefreshAsync();
        }
    }

    private async void Timeframe_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_session is null || !IsLoaded) return;
        try
        {
            await LoadRrdAsync();
        }
        catch (Exception ex)
        {
            Log.Info("RRD: " + ex.Message);
        }
    }

    private void ServicesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var has = ServicesList.SelectedItem is ServiceRow;
        ServiceStart.IsEnabled = ServiceStop.IsEnabled = ServiceRestart.IsEnabled = has;
    }

    private async void ServiceAction_Click(object sender, RoutedEventArgs e)
    {
        if (ServicesList.SelectedItem is not ServiceRow row || sender is not Button { Tag: string action }) return;
        var verb = action switch { "start" => L.T("Запустить", "Start"), "stop" => L.T("Остановить", "Stop"), _ => L.T("Перезапустить", "Restart") };
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.T($"{verb} службу?", $"{verb} service?"), L.T($"{verb} службу {row.Name} на узле {_node}?", $"{verb} service {row.Name} on node {_node}?"), verb, action == "stop"))
            return;
        try
        {
            var upid = await _session!.Client.NodeServiceActionAsync(_node, row.Service.Service, action);
            _session.NotifyTaskStarted(upid);
            await Task.Delay(1500);
            await LoadServicesAsync();
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось выполнить действие", "Action failed"), ex);
        }
    }

    private ConsoleTab? _console;

    private void Shell_Click(object sender, RoutedEventArgs e)
        => Tabs.SelectedItem = Tabs.Items.First(i => (i.Tag as string) == "console");

    private async void Reboot_Click(object sender, RoutedEventArgs e) => await ResourceActions.NodePowerAsync(XamlRoot, _node, "reboot");

    private async void Shutdown_Click(object sender, RoutedEventArgs e) => await ResourceActions.NodePowerAsync(XamlRoot, _node, "shutdown");

    private async void StartAll_Click(object sender, RoutedEventArgs e) => await ResourceActions.NodeBulkAsync(XamlRoot, _node, "startall");

    private async void StopAll_Click(object sender, RoutedEventArgs e) => await ResourceActions.NodeBulkAsync(XamlRoot, _node, "stopall");
}

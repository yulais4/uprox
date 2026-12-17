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

    // The open section is remembered while the app runs (as on the datacenter page).
    private static string _lastMain = "summary";
    private static readonly Dictionary<string, string> LastSub = new();
    private List<Datacenter.Section> _sections = new();
    private Datacenter.Section? _current;
    private bool _building;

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
        BuildMenu();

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

    private ConsoleTab? _console;

    private void Shell_Click(object sender, RoutedEventArgs e)
        => MainMenu.SelectedItem = MainMenu.Items.First(i => (i.Tag as Datacenter.Section)?.Key == Datacenter.Sections.NodeShellKey);

    #region Menu

    private void BuildMenu()
    {
        _building = true;
        _sections = Datacenter.Sections.BuildNode(_node);
        MainMenu.Items.Clear();
        foreach (var s in _sections)
        {
            var item = new SelectorBarItem { Text = s.Title, Tag = s };
            if (!string.IsNullOrEmpty(s.Glyph)) item.Icon = new FontIcon { Glyph = s.Glyph };
            MainMenu.Items.Add(item);
        }
        _building = false;
        var selected = MainMenu.Items.FirstOrDefault(i => (i.Tag as Datacenter.Section)?.Key == _lastMain) ?? MainMenu.Items[1];
        MainMenu.SelectedItem = selected;
        selected.StartBringIntoView();
    }

    private void MainMenu_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_building || sender.SelectedItem?.Tag is not Datacenter.Section s) return;
        _lastMain = s.Key;
        if (s.Children.Count > 0)
        {
            _building = true;
            SubMenu.Items.Clear();
            foreach (var c in s.Children) SubMenu.Items.Add(new SelectorBarItem { Text = c.Title, Tag = c });
            _building = false;
            SubMenuScroll.Visibility = Visibility.Visible;
            var key = LastSub.GetValueOrDefault(s.Key);
            SubMenu.SelectedItem = SubMenu.Items.FirstOrDefault(i => (i.Tag as Datacenter.Section)?.Key == key) ?? SubMenu.Items[0];
        }
        else
        {
            SubMenuScroll.Visibility = Visibility.Collapsed;
            Show(s);
        }
    }

    private void SubMenu_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_building || sender.SelectedItem?.Tag is not Datacenter.Section s) return;
        LastSub[_lastMain] = s.Key;
        Show(s);
    }

    /// <summary>Summary and Shell are panels of this page; every other section is created on demand.</summary>
    private async void Show(Datacenter.Section s)
    {
        if (_current == s) return;
        _current = s;
        _tab = s.Key;
        var isSummary = s.Key == "summary";
        var isShell = s.Key == Datacenter.Sections.NodeShellKey;
        SummaryPanel.Visibility = isSummary ? Visibility.Visible : Visibility.Collapsed;
        ConsolePanel.Visibility = isShell ? Visibility.Visible : Visibility.Collapsed;
        SectionHost.Visibility = !isSummary && !isShell ? Visibility.Visible : Visibility.Collapsed;
        SectionHost.Content = null;
        if (_session is null) return;

        if (isShell)
        {
            _console ??= new ConsoleTab(() => ResourceActions.NodeShellTarget(_node));
            ConsolePanel.Content ??= _console;
            _console.Activate();
        }
        else if (isSummary)
        {
            _lastRrd = DateTime.MinValue;
            await RefreshAsync();
        }
        else if (s.Create != null)
        {
            try
            {
                SectionHost.Content = s.Create();
            }
            catch (Exception ex)
            {
                Log.Error($"Node section {s.Key}", ex);
                SectionHost.Content = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Error, Message = ex.Message };
            }
        }
    }

    /// <summary>Mouse wheel scrolls the menu horizontally.</summary>
    private void MenuScroll_PointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.ScrollableWidth <= 0) return;
        var delta = e.GetCurrentPoint(sv).Properties.MouseWheelDelta;
        sv.ChangeView(sv.HorizontalOffset - delta, null, null, false);
        e.Handled = true;
    }

    #endregion

    private async void Reboot_Click(object sender, RoutedEventArgs e) => await ResourceActions.NodePowerAsync(XamlRoot, _node, "reboot");

    private async void Shutdown_Click(object sender, RoutedEventArgs e) => await ResourceActions.NodePowerAsync(XamlRoot, _node, "shutdown");

    private async void StartAll_Click(object sender, RoutedEventArgs e) => await ResourceActions.NodeBulkAsync(XamlRoot, _node, "startall");

    private async void StopAll_Click(object sender, RoutedEventArgs e) => await ResourceActions.NodeBulkAsync(XamlRoot, _node, "stopall");
}

using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using UProx.Datacenter;
using UProx.Helpers;
using UProx.Localization;
using UProx.Services;
using UProx.ViewModels;

namespace UProx.Pages;

public sealed partial class DatacenterPage : Page
{
    // Remember the open section while the app runs.
    private static string _lastMain = "summary";
    private static readonly Dictionary<string, string> LastSub = new();

    public ObservableCollection<NodeRow> Nodes { get; } = new();
    public ObservableCollection<GuestRow> Guests { get; } = new();

    private readonly List<Section> _sections = Sections.Build();
    private Session? _session;
    private DateTime _lastClusterStatus = DateTime.MinValue;
    private Section? _current;
    private bool _building;

    public DatacenterPage()
    {
        InitializeComponent();
        _building = true;
        foreach (var s in _sections)
        {
            var item = new SelectorBarItem { Text = s.Title, Tag = s };
            if (!string.IsNullOrEmpty(s.Glyph)) item.Icon = new FontIcon { Glyph = s.Glyph };
            MainMenu.Items.Add(item);
        }
        _building = false;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _session = Session.Current;
        if (_session is null) return;
        _session.ResourcesUpdated += OnResourcesUpdated;
        UpdateSummary();

        var item = MainMenu.Items.FirstOrDefault(i => (i.Tag as Section)?.Key == _lastMain) ?? MainMenu.Items[1];
        MainMenu.SelectedItem = item;
        item.StartBringIntoView();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_session != null) _session.ResourcesUpdated -= OnResourcesUpdated;
    }

    #region Menu

    private void MainMenu_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_building || sender.SelectedItem?.Tag is not Section s) return;
        _lastMain = s.Key;

        if (s.Children.Count > 0)
        {
            _building = true;
            SubMenu.Items.Clear();
            foreach (var c in s.Children) SubMenu.Items.Add(new SelectorBarItem { Text = c.Title, Tag = c });
            _building = false;
            SubMenuScroll.Visibility = Visibility.Visible;
            var key = LastSub.GetValueOrDefault(s.Key);
            SubMenu.SelectedItem = SubMenu.Items.FirstOrDefault(i => (i.Tag as Section)?.Key == key) ?? SubMenu.Items[0];
        }
        else
        {
            SubMenuScroll.Visibility = Visibility.Collapsed;
            Show(s);
        }
    }

    private void SubMenu_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_building || sender.SelectedItem?.Tag is not Section s) return;
        LastSub[_lastMain] = s.Key;
        Show(s);
    }

    private void Show(Section s)
    {
        if (_current == s) return;
        _current = s;
        if (s.Create is null)
        {
            SectionHost.Content = null;
            SectionHost.Visibility = Visibility.Collapsed;
            SummaryPanel.Visibility = Visibility.Visible;
            UpdateSummary();
            return;
        }
        SummaryPanel.Visibility = Visibility.Collapsed;
        SectionHost.Visibility = Visibility.Visible;
        try
        {
            SectionHost.Content = s.Create();
        }
        catch (Exception ex)
        {
            Log.Error($"Section {s.Key}", ex);
            SectionHost.Content = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Error, Message = ex.Message };
        }
    }

    /// <summary>Mouse wheel scrolls the menu horizontally.</summary>
    private void MenuScroll_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.ScrollableWidth <= 0) return;
        var delta = e.GetCurrentPoint(sv).Properties.MouseWheelDelta;
        sv.ChangeView(sv.HorizontalOffset - delta, null, null, false);
        e.Handled = true;
    }

    #endregion

    #region Summary

    private void OnResourcesUpdated(object? sender, EventArgs e)
    {
        if (SummaryPanel.Visibility == Visibility.Visible) UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_session is null) return;
        var res = _session.Resources;
        var nodes = res.Where(r => r.Type == "node").OrderBy(r => r.Node).ToList();
        var guests = res.Where(r => r.IsGuest).OrderBy(r => r.VmId).ToList();

        CollectionSync.Sync(Nodes, nodes.Select(n => new NodeRow(n)).ToList(), n => n.Name, (a, b) => a.Update(nodes.First(n => n.Node == b.Name)));
        var byId = guests.ToDictionary(g => g.Id);
        CollectionSync.Sync(Guests, guests.Select(g => new GuestRow(g)).ToList(), g => g.Id, (a, b) => a.Update(byId[b.Id]));

        var vms = guests.Where(g => g.Type == "qemu" && !g.Template).ToList();
        var cts = guests.Where(g => g.Type == "lxc" && !g.Template).ToList();
        VmRunning.Text = vms.Count(g => g.IsRunning).ToString();
        VmStopped.Text = vms.Count(g => !g.IsRunning).ToString();
        CtRunning.Text = cts.Count(g => g.IsRunning).ToString();
        CtStopped.Text = cts.Count(g => !g.IsRunning).ToString();

        var online = nodes.Where(n => n.IsOnline).ToList();
        var cpuTotal = online.Sum(n => n.MaxCpu ?? 0);
        var cpuUsed = online.Sum(n => (n.Cpu ?? 0) * (n.MaxCpu ?? 0));
        CpuText.Text = L.T($"Процессор: {Fmt.Percent(cpuTotal > 0 ? cpuUsed / cpuTotal : 0)} из {cpuTotal:0} CPU",
            $"CPU: {Fmt.Percent(cpuTotal > 0 ? cpuUsed / cpuTotal : 0)} of {cpuTotal:0} CPU(s)");
        CpuBar.Value = cpuTotal > 0 ? cpuUsed / cpuTotal * 100 : 0;

        double memUsed = online.Sum(n => n.Mem ?? 0), memTotal = online.Sum(n => n.MaxMem ?? 0);
        MemText.Text = L.T("Память: ", "Memory: ") + Fmt.UsedOf(memUsed, memTotal);
        MemBar.Value = Fmt.Ratio(memUsed, memTotal) * 100;

        // Shared storages are reported once per node — count them once.
        var storages = res.Where(r => r.Type == "storage" && r.Status == "available")
            .GroupBy(r => r.Shared ? r.Storage : r.Id)
            .Select(g => g.First())
            .ToList();
        double diskUsed = storages.Sum(s => s.Disk ?? 0), diskTotal = storages.Sum(s => s.MaxDisk ?? 0);
        DiskText.Text = L.T("Хранилища: ", "Storage: ") + Fmt.UsedOf(diskUsed, diskTotal);
        DiskBar.Value = Fmt.Ratio(diskUsed, diskTotal) * 100;

        NodesCountText.Text = L.T($"Узлов в сети: {online.Count} из {nodes.Count}", $"Nodes online: {online.Count} of {nodes.Count}");

        if (DateTime.Now - _lastClusterStatus > TimeSpan.FromSeconds(15))
        {
            _lastClusterStatus = DateTime.Now;
            _ = LoadClusterStatusAsync();
            _ = LoadNotesAsync();
        }
    }

    private async Task LoadNotesAsync()
    {
        if (_session is null) return;
        NotesPanel.DialogTitle = L.T("Заметки датацентра", "Datacenter notes");
        NotesPanel.Save = NotesView.SaveAsync;
        try
        {
            NotesPanel.SetText(await NotesView.LoadAsync());
        }
        catch (Exception ex)
        {
            NotesPanel.SetError(Dialogs.Describe(ex));
        }
    }

    private async Task LoadClusterStatusAsync()
    {
        if (_session is null) return;
        try
        {
            var status = await _session.Client.GetClusterStatusAsync();
            var cluster = status.FirstOrDefault(s => s.Type == "cluster");
            if (cluster is null)
            {
                TitleText.Text = L.T("Датацентр", "Datacenter");
                QuorumText.Text = L.T("Отдельный узел (без кластера)", "Standalone node (no cluster)");
                QuorumDot.Fill = StatusBrushes.Running;
                ClusterNameText.Text = "";
            }
            else
            {
                TitleText.Text = L.T($"Датацентр ({cluster.Name})", $"Datacenter ({cluster.Name})");
                QuorumText.Text = cluster.Quorate ? L.T("Кворум есть", "Quorate") : L.T("Нет кворума", "Not quorate");
                QuorumDot.Fill = cluster.Quorate ? StatusBrushes.Running : StatusBrushes.Error;
                ClusterNameText.Text = L.T($"Кластер «{cluster.Name}», версия конфигурации {cluster.Version}", $"Cluster \"{cluster.Name}\", config version {cluster.Version}");
            }
        }
        catch (Exception ex)
        {
            QuorumText.Text = L.T("Статус кластера недоступен", "Cluster status unavailable");
            ClusterNameText.Text = Dialogs.Describe(ex);
        }
    }

    private void Nodes_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is NodeRow n) ShellPage.Current?.SelectResource($"node/{n.Name}");
    }

    private void Guests_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is GuestRow g) ShellPage.Current?.SelectResource(g.Id);
    }

    #endregion
}

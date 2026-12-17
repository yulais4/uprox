using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using UProx.Core;
using UProx.Core.Models;
using UProx.Views;
using UProx.Helpers;
using UProx.Services;
using UProx.ViewModels;

namespace UProx.Pages;

/// <summary>Main screen: resource tree on the left, details on the right, task log at the bottom.</summary>
public sealed partial class ShellPage : Page
{
    public static ShellPage? Current { get; private set; }

    public ObservableCollection<ResourceItem> RootItems { get; } = new();
    public ObservableCollection<TaskItem> Tasks { get; } = new();

    private readonly ResourceItem _datacenter = ResourceItem.Datacenter(null);
    private DispatcherQueueTimer? _refreshTimer;
    private DispatcherQueueTimer? _renewTimer;
    private bool _refreshing;
    private bool _active;
    private string _filter = "";
    private string? _contentId;
    private IReadOnlyList<ClusterResource> _lastResources = Array.Empty<ClusterResource>();

    public ShellPage()
    {
        InitializeComponent();
        RootItems.Add(_datacenter);

        TreeSplitter.Dragged += (_, d) => TreeColumn.Width = new GridLength(Math.Clamp(TreeColumn.ActualWidth + d, 200, 640));
        TreeSplitter.DragCompleted += (_, _) =>
        {
            SettingsService.Current.TreeWidth = TreeColumn.ActualWidth;
            SettingsService.Save();
        };
        TasksSplitter.Dragged += (_, d) => TasksBody.Height = Math.Clamp(TasksBody.Height - d, 90, 700);
        RowOpen.Attach(TasksList, item => item is TaskItem task ? TaskLogDialog.ShowAsync(XamlRoot, task.Upid, task.Description) : Task.CompletedTask,
            L.T("Журнал задачи", "View task log"));
    }

    private static Session S => Session.Current!;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (Session.Current is null)
        {
            App.MainWindow.NavigateToLogin();
            return;
        }

        Current = this;
        _active = true;
        var profile = S.Profile;
        ServerTitle.Text = profile.DisplayName;
        VersionText.Text = $"Proxmox VE {S.Version?.Version}";
        UserText.Text = S.Client.Username ?? "";
        App.MainWindow.SetSubtitle(profile.DisplayName);

        TreeColumn.Width = new GridLength(Math.Clamp(SettingsService.Current.TreeWidth, 200, 640));
        ShowSortSelection();
        SetTasksPanel(SettingsService.Current.TasksPanelOpen);

        S.TaskStarted += OnTaskStarted;

        var dq = DispatcherQueue;
        _refreshTimer = dq.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromSeconds(Math.Max(2, SettingsService.Current.RefreshSeconds));
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        _refreshTimer.Start();

        if (S.Client.Mode == AuthMode.Ticket)
        {
            _renewTimer = dq.CreateTimer();
            _renewTimer.Interval = TimeSpan.FromMinutes(15);
            _renewTimer.Tick += async (_, _) => await RenewTicketAsync();
            _renewTimer.Start();
        }

        _ = LoadClusterNameAsync();
        await ReloadTagStyleAsync();
        await RefreshAsync();
        SelectResource(ResourceItem.DatacenterId);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Shutdown();
    }

    /// <summary>Stops the timers and drops the page content; also called by <see cref="MainWindow.EndSession"/>.</summary>
    public void Shutdown()
    {
        _active = false;
        _refreshTimer?.Stop();
        _renewTimer?.Stop();
        if (Session.Current != null) Session.Current.TaskStarted -= OnTaskStarted;
        ContentFrame.Content = null;
        if (Current == this) Current = null;
    }

    private async Task LoadClusterNameAsync()
    {
        try
        {
            var status = await S.Client.GetClusterStatusAsync();
            _datacenter.SetDatacenterName(status.FirstOrDefault(s => s.Type == "cluster")?.Name);
        }
        catch (Exception ex)
        {
            Log.Info("cluster/status: " + ex.Message);
        }
    }

    /// <summary>Reads datacenter.cfg tag-style (tag colours and shape) and redraws the tags.</summary>
    public async Task ReloadTagStyleAsync()
    {
        try
        {
            var options = await S.Client.GetAsync<System.Text.Json.JsonElement>("cluster/options");
            var value = options.ValueKind == System.Text.Json.JsonValueKind.Object && options.TryGetProperty("tag-style", out var ts)
                ? ProxmoxStyle(ts)
                : null;
            S.SetTagStyle(TagStyle.Parse(value));
        }
        catch (Exception ex)
        {
            // Users without Sys.Audit cannot read cluster options: automatic colours still work.
            Log.Info("cluster/options: " + ex.Message);
            S.SetTagStyle(TagStyle.Default);
        }
        if (_active) UpdateTree();
    }

    /// <summary>tag-style comes as a property string, or as an object from some API versions.</summary>
    private static string? ProxmoxStyle(System.Text.Json.JsonElement e)
    {
        if (e.ValueKind == System.Text.Json.JsonValueKind.String) return e.GetString();
        if (e.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        return string.Join(',', e.EnumerateObject().Select(p => $"{p.Name}={(p.Value.ValueKind == System.Text.Json.JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText())}"));
    }

    private async Task RenewTicketAsync()
    {
        try
        {
            await S.Client.RenewTicketAsync();
        }
        catch (ProxmoxApiException ex) when (ex.IsUnauthorized)
        {
            SessionExpired();
        }
        catch (Exception ex)
        {
            Log.Error("Ticket renewal failed", ex);
        }
    }

    public async Task RefreshAsync()
    {
        if (_refreshing || !_active || Session.Current is null) return;
        _refreshing = true;
        RefreshRing.IsActive = true;
        try
        {
            var client = S.Client;
            var resourcesTask = client.GetClusterResourcesAsync();
            var tasksTask = client.GetClusterTasksAsync();

            var resources = await resourcesTask;
            if (!_active) return;
            _lastResources = resources;
            UpdateTree();
            S.PublishResources(resources);
            ConnectionBar.IsOpen = false;
            SessionGuard.ReportOnline();

            try
            {
                UpdateTasks(await tasksTask);
            }
            catch (ProxmoxApiException ex) when (!ex.IsUnauthorized)
            {
                // Users without Sys.Audit cannot list cluster tasks; the tree still works.
            }
        }
        catch (ProxmoxApiException ex) when (ex.IsUnauthorized)
        {
            SessionExpired();
        }
        catch (Exception ex)
        {
            SessionGuard.ReportOffline();
            var left = SessionGuard.OfflineMinutesLeft();
            ConnectionBar.Message = Dialogs.Describe(ex) + L.T(" Повторная попытка через несколько секунд…", " Retrying in a few seconds…")
                + (left is { } m ? L.T($" Если связь не появится, подключение закроется через {m} мин.", $" Without a connection, UProx disconnects in {m} min.") : "");
            ConnectionBar.IsOpen = true;
        }
        finally
        {
            _refreshing = false;
            RefreshRing.IsActive = false;
        }
    }

    private void SessionExpired()
    {
        if (!_active) return;
        Shutdown();
        Session.Current?.Dispose();
        Session.Current = null;
        App.MainWindow.NavigateToLogin(L.T("Сессия истекла или была отозвана. Войдите снова.", "The session has expired or was revoked. Please log in again."));
    }

    private void OnTaskStarted(object? sender, string? upid)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (TasksToggle.IsChecked != true) SetTasksPanel(true);
            await RefreshAsync();
        });
    }

    #region Tree

    private void UpdateTree()
    {
        var resources = _lastResources;
        var filtering = _filter.Length > 0;
        var desired = new List<ResourceItem>();

        foreach (var node in resources.Where(r => r.Type == "node").OrderBy(r => r.Node, StringComparer.OrdinalIgnoreCase))
        {
            var nodeItem = ResourceItem.FromResource(node);
            var nodeMatches = !filtering || nodeItem.Matches(_filter);

            foreach (var g in SortGuests(resources.Where(r => r.IsGuest && r.Node == node.Node)))
            {
                var item = ResourceItem.FromResource(g);
                if (nodeMatches || item.Matches(_filter)) nodeItem.Children.Add(item);
            }
            foreach (var s in resources.Where(r => r.Type == "storage" && r.Node == node.Node).OrderBy(r => r.Storage, StringComparer.OrdinalIgnoreCase))
            {
                var item = ResourceItem.FromResource(s);
                if (nodeMatches || item.Matches(_filter)) nodeItem.Children.Add(item);
            }

            if (nodeMatches || nodeItem.Children.Count > 0) desired.Add(nodeItem);
        }

        SyncLevel(_datacenter.Children, desired, filtering);
    }

    /// <summary>Guest order in the tree: by VMID, name or type (VMs, containers, then templates).</summary>
    private static IEnumerable<ClusterResource> SortGuests(IEnumerable<ClusterResource> guests)
    {
        var s = SettingsService.Current;
        IOrderedEnumerable<ClusterResource> sorted = s.TreeSort switch
        {
            "name" => guests.OrderBy(g => string.IsNullOrEmpty(g.Name) ? 1 : 0)
                .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            "type" => guests.OrderBy(g => g.Template ? 2 : g.Type == "qemu" ? 0 : 1),
            _ => guests.OrderBy(g => 0),
        };
        sorted = sorted.ThenBy(g => g.VmId);
        return s.TreeSortDescending ? sorted.Reverse() : sorted;
    }

    private void ShowSortSelection()
    {
        var mode = SettingsService.Current.TreeSort;
        SortVmid.IsChecked = mode is not ("name" or "type");
        SortName.IsChecked = mode == "name";
        SortType.IsChecked = mode == "type";
        SortDescending.IsChecked = SettingsService.Current.TreeSortDescending;
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var s = SettingsService.Current;
        if (sender is RadioMenuFlyoutItem { Tag: string mode }) s.TreeSort = mode;
        s.TreeSortDescending = SortDescending.IsChecked;
        SettingsService.Save();
        ShowSortSelection();
        UpdateTree();
    }

    private static void SyncLevel(ObservableCollection<ResourceItem> target, IReadOnlyList<ResourceItem> desired, bool expand)
    {
        CollectionSync.Sync(target, desired, i => i.Id, (existing, fresh) =>
        {
            existing.Apply(fresh);
            if (expand && existing.Children.Count + fresh.Children.Count > 0) existing.IsExpanded = true;
            SyncLevel(existing.Children, fresh.Children.ToList(), expand);
        });
    }

    private ResourceItem? FindItem(string id)
    {
        if (id == ResourceItem.DatacenterId) return _datacenter;
        foreach (var node in _datacenter.Children)
        {
            if (node.Id == id) return node;
            var child = node.Children.FirstOrDefault(c => c.Id == id);
            if (child != null)
            {
                node.IsExpanded = true;
                return child;
            }
        }
        return null;
    }

    /// <summary>Selects a resource in the tree and shows its page.</summary>
    public void SelectResource(string id)
    {
        var item = FindItem(id);
        if (item != null)
        {
            try
            {
                Tree.SelectedItem = item;
            }
            catch (Exception ex)
            {
                // The container may not be realized yet; the page still opens below.
                Log.Info("Tree selection: " + ex.Message);
            }
        }
        OpenContent(id, item?.Kind ?? KindFromId(id));
    }

    private static ResourceKind KindFromId(string id) => id switch
    {
        ResourceItem.DatacenterId => ResourceKind.Datacenter,
        _ when id.StartsWith("node/", StringComparison.Ordinal) => ResourceKind.Node,
        _ when id.StartsWith("qemu/", StringComparison.Ordinal) => ResourceKind.Qemu,
        _ when id.StartsWith("lxc/", StringComparison.Ordinal) => ResourceKind.Lxc,
        _ => ResourceKind.Storage,
    };

    private void OpenContent(string id, ResourceKind kind)
    {
        if (id == _contentId) return;
        _contentId = id;
        var page = kind switch
        {
            ResourceKind.Datacenter => typeof(DatacenterPage),
            ResourceKind.Node => typeof(NodePage),
            ResourceKind.Qemu or ResourceKind.Lxc => typeof(GuestPage),
            _ => typeof(StoragePage),
        };
        ContentFrame.Navigate(page, id, new EntranceNavigationTransitionInfo());
        ContentFrame.BackStack.Clear();
    }

    private void Tree_SelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (args.AddedItems.FirstOrDefault() is ResourceItem item) OpenContent(item.Id, item.Kind);
    }

    private void ItemMenu_Opening(object sender, object e)
    {
        var flyout = (MenuFlyout)sender;
        flyout.Items.Clear();
        var item = flyout.Target is TreeViewItem tvi ? Tree.ItemFromContainer(tvi) as ResourceItem : null;
        item ??= flyout.Target?.DataContext as ResourceItem;
        if (item?.Resource is { } r)
            ResourceActions.BuildMenu(flyout.Items, r, XamlRoot);
        if (flyout.Items.Count == 0)
            flyout.Items.Add(new MenuFlyoutItem { Text = L.T("Нет действий", "No actions"), IsEnabled = false });
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        _filter = sender.Text.Trim();
        UpdateTree();
    }

    private void FocusSearch_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SearchBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    #endregion

    #region Tasks

    private void UpdateTasks(List<TaskInfo> tasks)
    {
        var items = tasks
            .OrderByDescending(t => t.IsRunning)
            .ThenByDescending(t => t.StartTime)
            .Take(100)
            .Select(t => new TaskItem(t))
            .ToList();
        CollectionSync.Sync(Tasks, items, t => t.Upid, (existing, fresh) => existing.Update(fresh.Info));

        var running = tasks.Count(t => t.IsRunning);
        RunningTasksText.Text = running > 0 ? L.T($"выполняется: {running}", $"running: {running}") : "";
    }

    private void TasksToggle_Click(object sender, RoutedEventArgs e)
    {
        var open = TasksToggle.IsChecked == true;
        SetTasksPanel(open);
        SettingsService.Current.TasksPanelOpen = open;
        SettingsService.Save();
    }

    private void SetTasksPanel(bool open)
    {
        TasksToggle.IsChecked = open;
        TasksBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        TasksSplitter.Visibility = TasksBody.Visibility;
        TasksChevron.Glyph = open ? "" : "";
    }

    #endregion

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void OpenWebUi_Click(object sender, RoutedEventArgs e)
        => await Windows.System.Launcher.LaunchUriAsync(S.Client.WebUri);

    /// <summary>Node of the item selected in the tree (default node for new guests).</summary>
    private string? SelectedNode => (Tree.SelectedItem as ResourceItem)?.Resource?.Node;

    private async void CreateVm_Click(object sender, RoutedEventArgs e)
        => await CreateGuestDialog.ShowAsync(XamlRoot, GuestKind.Qemu, SelectedNode);

    private async void CreateCt_Click(object sender, RoutedEventArgs e)
        => await CreateGuestDialog.ShowAsync(XamlRoot, GuestKind.Lxc, SelectedNode);

    private void Logout_Click(object sender, RoutedEventArgs e) => App.MainWindow.EndSession();
}

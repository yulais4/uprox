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

        // The rows mark these events as handled.
        Tree.AddHandler(PointerPressedEvent, new PointerEventHandler(Tree_PointerPressed), true);
        Tree.AddHandler(PointerMovedEvent, new PointerEventHandler(Tree_PointerMoved), true);
        Tree.AddHandler(PointerReleasedEvent, new PointerEventHandler(Tree_PointerReleased), true);
        Tree.AddHandler(PointerCanceledEvent, new PointerEventHandler((_, _) => _press = null), true);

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
        GuestFolders.Changed += OnFoldersChanged;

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
        GuestFolders.Changed -= OnFoldersChanged;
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

        GuestFolders.ForgetGone(resources);

        // Folders first, across all nodes. A guest in a folder is not listed under its node; a favorite stays where it is.
        foreach (var id in GuestFolders.ChildrenOf(null).Prepend(GuestFolders.FavoritesId))
            if (BuildFolder(id, parentMatches: !filtering) is { } folder) desired.Add(folder);

        foreach (var node in resources.Where(r => r.Type == "node").OrderBy(r => r.Node, StringComparer.OrdinalIgnoreCase))
        {
            var nodeItem = ResourceItem.FromResource(node);
            var nodeMatches = !filtering || nodeItem.Matches(_filter);

            foreach (var g in SortGuests(resources.Where(r => r.IsGuest && r.Node == node.Node && GuestFolders.FolderOf(r.VmId) is null)))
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

        var selected = Tree.SelectedItem as ResourceItem;
        var before = TreeRows();
        _syncingTree = true;
        SyncLevel(_datacenter.Children, desired, filtering);
        // The selected guest went to another folder, or the search hid it.
        if (selected != null && !InTree(selected)) _reselect = true;

        // The tree view creates, reuses and drops rows after this, and mixes up their open state and the selection.
        var rowsChanged = TreeRows() != before;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            RestoreTreeState();
            if (rowsChanged)
            {
                // New rows may not exist yet at this point.
                await Task.Delay(150);
                RestoreTreeState();
            }
            _syncingTree = false;
        });
    }

    /// <summary>A folder row with the folders and guests in it; null when the search finds nothing there.</summary>
    private ResourceItem? BuildFolder(string id, bool parentMatches)
    {
        var folder = ResourceItem.Folder(id, _lastResources.Where(r => r.IsGuest && GuestFolders.ContainsDeep(id, r.VmId)).ToList());
        // A folder that matches the search shows everything in it.
        var matches = parentMatches || folder.Matches(_filter);
        foreach (var child in GuestFolders.ChildrenOf(id))
            if (BuildFolder(child, matches) is { } inner) folder.Children.Add(inner);
        foreach (var g in SortGuests(_lastResources.Where(r => r.IsGuest && GuestFolders.Contains(id, r.VmId))))
        {
            var item = ResourceItem.FromResource(g, id);
            if (matches || item.Matches(_filter)) folder.Children.Add(item);
        }
        if (_filter.Length > 0) folder.IsExpanded = true;
        return matches || folder.Children.Count > 0 ? folder : null;
    }

    private string TreeRows() => string.Join('|', AllRows().Select(c => c.Id + ":" + string.Join(',', c.Children.Select(g => g.Id))));

    /// <summary>Every row under the datacenter, at any depth.</summary>
    private IEnumerable<ResourceItem> AllRows()
    {
        static IEnumerable<ResourceItem> Under(ResourceItem item) => item.Children.SelectMany(c => Under(c).Prepend(c));
        return Under(_datacenter);
    }

    // Nodes closed by the user (folders keep this in the settings).
    private readonly HashSet<string> _collapsedNodes = new();
    private bool _syncingTree;
    private bool _reselect;

    private void RestoreTreeState()
    {
        if (!_active) return;
        foreach (var item in AllRows().Where(c => c.Children.Count > 0).ToList())
        {
            var closed = item.Kind == ResourceKind.Folder ? GuestFolders.IsCollapsed(item.Id) : _collapsedNodes.Contains(item.Id);
            var open = _filter.Length > 0 || !closed;
            item.IsExpanded = open;
            if (Tree.ContainerFromItem(item) is TreeViewItem row && row.IsExpanded != open) row.IsExpanded = open;
        }

        // Select the row that shows the open page. The page itself stays as it is.
        if (_reselect && _contentId is { } id && FindItem(id) is { } moved)
        {
            _reselect = false;
            Select(moved);
        }
    }

    private bool InTree(ResourceItem item)
        => item == _datacenter || AllRows().Contains(item);

    private void Select(ResourceItem item)
    {
        try
        {
            Tree.SelectedItem = item;
        }
        catch (Exception ex)
        {
            // The container may not be realized yet.
            Log.Info("Tree selection: " + ex.Message);
        }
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
        // Favorites last: a guest is shown at its own place when it can be.
        foreach (var top in _datacenter.Children.OrderBy(c => c.Id == GuestFolders.FavoritesId))
            if (Search(top) is { } found) return found;
        return null;

        ResourceItem? Search(ResourceItem row)
        {
            if (row.Id == id) return row;
            foreach (var child in row.Children)
            {
                if (Search(child) is not { } hit) continue;
                // Open the way to it, for good: the next refresh must not close it again.
                row.IsExpanded = true;
                SetClosed(row, false);
                return hit;
            }
            return null;
        }
    }

    /// <summary>Selects a resource in the tree and shows its page.</summary>
    public void SelectResource(string id)
    {
        // Already selected, maybe in Favorites: leave the selection where it is.
        var item = Tree.SelectedItem is ResourceItem selected && selected.Id == id ? selected : FindItem(id);
        if (item != null) Select(item);
        OpenContent(id, item?.Kind ?? KindFromId(id));
    }

    private static ResourceKind KindFromId(string id) => id switch
    {
        ResourceItem.DatacenterId => ResourceKind.Datacenter,
        _ when id.StartsWith("node/", StringComparison.Ordinal) => ResourceKind.Node,
        _ when id.StartsWith("qemu/", StringComparison.Ordinal) => ResourceKind.Qemu,
        _ when id.StartsWith("lxc/", StringComparison.Ordinal) => ResourceKind.Lxc,
        _ when GuestFolders.IsFolder(id) => ResourceKind.Folder,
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
            ResourceKind.Folder => typeof(FolderPage),
            _ => typeof(StoragePage),
        };
        ContentFrame.Navigate(page, id, new EntranceNavigationTransitionInfo());
        ContentFrame.BackStack.Clear();
    }

    private void Tree_SelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (args.AddedItems.FirstOrDefault() is not ResourceItem item) return;
        _reselect = false;
        OpenContent(item.Id, item.Kind);
    }

    private void ItemMenu_Opening(object sender, object e)
    {
        var flyout = (MenuFlyout)sender;
        flyout.Items.Clear();
        var item = flyout.Target is TreeViewItem tvi ? Tree.ItemFromContainer(tvi) as ResourceItem : null;
        item ??= flyout.Target?.DataContext as ResourceItem;
        if (item?.Resource is { } r)
            ResourceActions.BuildMenu(flyout.Items, r, XamlRoot);
        else if (item?.Kind is ResourceKind.Folder or ResourceKind.Datacenter)
            FolderDialogs.AddFolderItems(flyout.Items, item.Kind == ResourceKind.Folder ? item.Id : null, XamlRoot);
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

    #region Folders

    private ResourceItem? _dragged;

    private void OnFoldersChanged(object? sender, EventArgs e)
    {
        if (!_active) return;
        UpdateTree();
        // The page of a removed folder has nothing to show.
        if (_contentId is { } open && GuestFolders.IsFolder(open) && !GuestFolders.Exists(open)) SelectResource(ResourceItem.DatacenterId);
    }

    private async void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        if (await FolderDialogs.CreateAsync(XamlRoot, null) is { } id) SelectResource(id);
    }

    private void Tree_Expanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        SaveCollapsed(args.Item, false);
        // Closing the node dropped the selection of the row in it, while its page stayed open: highlight the row again.
        if (args.Item is ResourceItem parent)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_active && Tree.SelectedItem is null && OpenRow(parent) is { } row) Select(row);
            });
    }

    /// <summary>The row of the open page under an opened row, when no closed row hides it.</summary>
    private ResourceItem? OpenRow(ResourceItem parent)
        => parent.Children.FirstOrDefault(c => c.Id == _contentId)
           ?? parent.Children.Where(c => c.IsExpanded).Select(OpenRow).FirstOrDefault(r => r != null);

    private void Tree_Collapsed(TreeView sender, TreeViewCollapsedEventArgs args) => SaveCollapsed(args.Item, true);

    private void SaveCollapsed(object? item, bool collapsed)
    {
        // Only what the user does counts: the tree view closes rows by itself while they are being rebuilt,
        // and the search opens them.
        if (!_active || _syncingTree || _filter.Length > 0 || item is not ResourceItem { Children.Count: > 0 } row) return;
        SetClosed(row, collapsed);
    }

    private void SetClosed(ResourceItem row, bool closed)
    {
        if (row.Kind == ResourceKind.Folder) GuestFolders.SetCollapsed(row.Id, closed);
        else if (row.Kind == ResourceKind.Node && closed) _collapsedNodes.Add(row.Id);
        else if (row.Kind == ResourceKind.Node) _collapsedNodes.Remove(row.Id);
    }

    // Pixels the mouse has to move with the button down to drag a row.
    private const double DragDistance = 12;
    private (ResourceItem Item, UIElement Row, Windows.Foundation.Point At)? _press;

    private void Tree_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _press = null;
        var point = e.GetCurrentPoint(Tree);
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse || !point.Properties.IsLeftButtonPressed) return;
        // Only the content of a row counts, not its arrow.
        for (var at = e.OriginalSource as DependencyObject; at != null && at != Tree; at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at))
        {
            if (at is not Grid { Tag: "row", DataContext: ResourceItem item } row) continue;
            _press = (item, row, point.Position);
            return;
        }
    }

    /// <summary>
    /// Starts dragging a row. UIElement.CanDrag does it after a few pixels, and then a click with a slightly
    /// moving mouse did nothing.
    /// </summary>
    private async void Tree_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_press is not { } press) return;
        var point = e.GetCurrentPoint(Tree);
        if (!point.Properties.IsLeftButtonPressed)
        {
            _press = null;
            return;
        }
        if (!IsFar(press.At, point.Position)) return;
        _press = null;
        if (!press.Item.CanDrag) return;
        try
        {
            await press.Row.StartDragAsync(e.GetCurrentPoint(press.Row));
        }
        catch (Exception ex)
        {
            // Dropped nowhere, or the row left the tree meanwhile.
            Log.Info("Tree drag: " + ex.Message);
        }
        finally
        {
            _dragged = null;
        }
    }

    /// <summary>
    /// A click selects the row it started on, also when the rows moved under the mouse (a node opening or closing)
    /// and the tree view ignored the click.
    /// </summary>
    private void Tree_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_press is not { } press) return;
        _press = null;
        if (IsFar(press.At, e.GetCurrentPoint(Tree).Position)) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_active && Tree.SelectedItem != press.Item && InTree(press.Item)) Select(press.Item);
        });
    }

    private static bool IsFar(Windows.Foundation.Point a, Windows.Foundation.Point b)
        => Math.Abs(a.X - b.X) > DragDistance || Math.Abs(a.Y - b.Y) > DragDistance;

    private void Row_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        _dragged = (sender as FrameworkElement)?.DataContext as ResourceItem;
        if (_dragged is not { CanDrag: true })
        {
            args.Cancel = true;
            return;
        }
        args.Data.SetText(_dragged.Title);
        args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        args.AllowedOperations = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
    }

    private void Row_DropCompleted(UIElement sender, DropCompletedEventArgs args) => _dragged = null;

    /// <summary>
    /// What dropping the dragged row on another one does: a folder (or a guest in it) takes it; a node, the datacenter
    /// or a guest outside folders takes it out of the folder it was in. Null when nothing would change.
    /// </summary>
    private (string Caption, Action Apply)? DropAction(object sender)
    {
        if (_dragged is null || (sender as FrameworkElement)?.DataContext is not ResourceItem target) return null;
        if (target.Kind == ResourceKind.Storage) return null;
        var to = target.Kind == ResourceKind.Folder ? target.Id : target.FolderId;
        var caption = L.T($"В каталог «{GuestFolders.NameOf(to)}»", $"To \"{GuestFolders.NameOf(to)}\"");

        if (_dragged.Kind == ResourceKind.Folder)
        {
            var id = _dragged.Id;
            if (!GuestFolders.CanMove(id, to)) return null;
            return (to is null ? L.T("На верхний уровень", "To the top level") : caption, () => GuestFolders.Move(id, to));
        }

        if (_dragged.Resource?.VmId is not { } vmid) return null;
        if (to != null) return GuestFolders.Contains(to, vmid) ? null : (caption, () => GuestFolders.Add(to, vmid));
        if (_dragged.FolderId is not { } from) return null;
        return (L.T($"Убрать из каталога «{GuestFolders.NameOf(from)}»", $"Remove from \"{GuestFolders.NameOf(from)}\""), () => GuestFolders.Remove(from, vmid));
    }

    private void Row_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var action = DropAction(sender);
        e.AcceptedOperation = action is null
            ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.None
            : Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        if (action is { } a) e.DragUIOverride.Caption = a.Caption;
    }

    private void Row_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var action = DropAction(sender);
        _dragged = null;
        // Changing the tree inside the drop handler would remove the row being dragged.
        if (action is { } a) DispatcherQueue.TryEnqueue(() => a.Apply());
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
        SetTasksPanel(open, animate: true);
        SettingsService.Current.TasksPanelOpen = open;
        SettingsService.Save();
    }

    private Storyboard? _tasksSlide;

    private void SetTasksPanel(bool open, bool animate = false)
    {
        TasksToggle.IsChecked = open;
        var from = _tasksSlide != null || TasksBody.Visibility == Visibility.Visible ? TasksBody.ActualHeight : 0;
        // Stopping gives the panel its own height back (the one set with the splitter).
        _tasksSlide?.Stop();
        _tasksSlide = null;
        TasksBody.Visibility = open || animate ? Visibility.Visible : Visibility.Collapsed;
        TasksSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (animate) SlideTasksPanel(from, open);
        TasksChevron.Glyph = open ? "" : "";
    }

    private void SlideTasksPanel(double from, bool open)
    {
        var height = new DoubleAnimation
        {
            From = from,
            To = open ? TasksBody.Height : 0,
            // Windows → Accessibility → Animation effects.
            Duration = TimeSpan.FromMilliseconds(new Windows.UI.ViewManagement.UISettings().AnimationsEnabled ? 200 : 0),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(height, TasksBody);
        Storyboard.SetTargetProperty(height, "Height");
        var slide = new Storyboard { Children = { height } };
        slide.Completed += (_, _) =>
        {
            if (_tasksSlide != slide) return;
            _tasksSlide = null;
            if (!open) TasksBody.Visibility = Visibility.Collapsed;
            slide.Stop();
        };
        _tasksSlide = slide;
        slide.Begin();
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

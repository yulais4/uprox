using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;

namespace UProx.ViewModels;

public enum ResourceKind
{
    Datacenter,
    Node,
    Qemu,
    Lxc,
    Storage,
}

/// <summary>A node of the resource tree (the "Server View" of the web UI).</summary>
public sealed class ResourceItem : Observable
{
    public const string DatacenterId = "root";

    private string _title = "";
    private string _status = "";
    private Brush _statusBrush = StatusBrushes.Stopped;
    private string _glyph = "";
    private string _tooltip = "";
    private bool _isExpanded;
    private double _opacity = 1;
    private List<TagChip> _leftTagChips = new();
    private List<TagChip> _rightTagChips = new();
    private string? _tagsKey;

    public string Id { get; }
    public ResourceKind Kind { get; }
    public ClusterResource? Resource { get; private set; }
    public ObservableCollection<ResourceItem> Children { get; } = new();

    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public string Glyph { get => _glyph; private set => Set(ref _glyph, value); }
    public string Tooltip { get => _tooltip; private set => Set(ref _tooltip, value); }
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public double ContentOpacity { get => _opacity; private set => Set(ref _opacity, value); }

    /// <summary>Tags drawn before the VMID and name (Settings → Tags in the tree → left).</summary>
    public List<TagChip> LeftTagChips { get => _leftTagChips; private set => Set(ref _leftTagChips, value); }

    /// <summary>Tags drawn after the VMID and name (the default, as in the web UI).</summary>
    public List<TagChip> RightTagChips { get => _rightTagChips; private set => Set(ref _rightTagChips, value); }

    private Visibility _leftTagsVisibility = Visibility.Collapsed;
    private Visibility _rightTagsVisibility = Visibility.Collapsed;
    public Visibility LeftTagsVisibility { get => _leftTagsVisibility; private set => Set(ref _leftTagsVisibility, value); }
    public Visibility RightTagsVisibility { get => _rightTagsVisibility; private set => Set(ref _rightTagsVisibility, value); }

    /// <summary>Tag shape in the tree: the app setting, or the datacenter tag-style when it is "server".</summary>
    public static string TreeTagShape(Session? s)
    {
        var setting = SettingsService.Current.TreeTagShape;
        if (setting != "server" && Core.TagStyle.Shapes.Contains(setting)) return setting;
        // Old Proxmox versions show no tags in the tree.
        return s is null || !s.TagColorsSupported ? "none" : s.TagStyle.Shape;
    }

    private void UpdateTagChips(string? tags)
    {
        var s = Session.Current;
        var settings = SettingsService.Current;
        var shape = TreeTagShape(s);
        var left = settings.TreeTagPosition == "left";
        var key = $"{tags}|{shape}|{settings.TreeTagSize}|{left}|{s?.TagStyleVersion}";
        if (key == _tagsKey) return;
        _tagsKey = key;
        var chips = TagChip.Build(tags, shape, scale: TagChip.Scale(settings.TreeTagSize));
        LeftTagChips = left ? chips : new();
        RightTagChips = left ? new() : chips;
        // An empty list would still take the row's spacing.
        LeftTagsVisibility = left && chips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RightTagsVisibility = !left && chips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }


    /// <summary>Running/online status dot is hidden for the datacenter row.</summary>
    public Visibility DotVisibility => Kind == ResourceKind.Datacenter ? Visibility.Collapsed : Visibility.Visible;

    private ResourceItem(string id, ResourceKind kind)
    {
        Id = id;
        Kind = kind;
    }

    public static ResourceItem Datacenter(string? clusterName)
    {
        var item = new ResourceItem(DatacenterId, ResourceKind.Datacenter) { IsExpanded = true };
        item.Glyph = "";
        item.SetDatacenterName(clusterName);
        return item;
    }

    public void SetDatacenterName(string? clusterName)
    {
        Title = string.IsNullOrEmpty(clusterName) ? L.T("Датацентр", "Datacenter") : L.T($"Датацентр ({clusterName})", $"Datacenter ({clusterName})");
        Tooltip = Title;
    }

    public static ResourceItem FromResource(ClusterResource r)
    {
        var kind = r.Type switch
        {
            "node" => ResourceKind.Node,
            "qemu" => ResourceKind.Qemu,
            "lxc" => ResourceKind.Lxc,
            _ => ResourceKind.Storage,
        };
        var item = new ResourceItem(r.Id, kind) { IsExpanded = kind == ResourceKind.Node };
        item.Apply(r);
        return item;
    }

    public void Apply(ResourceItem fresh)
    {
        if (fresh.Resource != null) Apply(fresh.Resource);
    }

    public void Apply(ClusterResource r)
    {
        Resource = r;
        switch (Kind)
        {
            case ResourceKind.Node:
                Title = r.Node ?? r.Name ?? r.Id;
                Glyph = "";
                Status = r.Status ?? "";
                StatusBrush = StatusBrushes.ForStatus(r.Status);
                Tooltip = L.T($"Узел {Title}: {Fmt.GuestStatus(r.Status)}", $"Node {Title}: {Fmt.GuestStatus(r.Status)}");
                ContentOpacity = r.IsOnline ? 1 : 0.6;
                break;

            case ResourceKind.Qemu:
            case ResourceKind.Lxc:
                Title = string.IsNullOrEmpty(r.Name) ? $"{r.VmId}" : $"{r.VmId} ({r.Name})";
                Glyph = r.Template ? "\uE8A5" : Kind == ResourceKind.Qemu ? "\uE7F4" : Glyphs.Container;
                UpdateTagChips(r.Tags);
                Status = r.Status ?? "";
                StatusBrush = r.Lock != null ? StatusBrushes.Paused : StatusBrushes.ForStatus(r.Status);
                var kindText = r.Template ? L.T("Шаблон", "Template") : Kind == ResourceKind.Qemu ? "VM" : "CT";
                Tooltip = $"{kindText} {Title}: {Fmt.GuestStatus(r.Status)}{(r.Lock != null ? $", блокировка: {r.Lock}" : "")}";
                ContentOpacity = r.IsRunning || r.Template ? 1 : 0.65;
                break;

            default:
                Title = $"{r.Storage} ({r.Node})";
                Glyph = "";
                Status = r.Status ?? "";
                StatusBrush = StatusBrushes.ForStatus(r.Status);
                Tooltip = L.T($"Хранилище {r.Storage} на {r.Node}: {Fmt.UsedOf(r.Disk, r.MaxDisk)}", $"Storage {r.Storage} on {r.Node}: {Fmt.UsedOf(r.Disk, r.MaxDisk)}");
                ContentOpacity = r.Status == "available" ? 1 : 0.6;
                break;
        }
    }

    /// <summary>Used by screen readers / UI Automation as the item name.</summary>
    public override string ToString() => Tooltip;

    public bool Matches(string filter)
    {
        if (Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)) return true;
        var tags = Resource?.Tags;
        return tags != null && tags.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }
}

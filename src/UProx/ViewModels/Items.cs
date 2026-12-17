using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using UProx.Core.Models;
using UProx.Helpers;

namespace UProx.ViewModels;

public sealed class TaskItem : Observable
{
    private string _end = "";
    private string _statusText = "";
    private Brush _statusBrush = StatusBrushes.Stopped;
    private bool _isRunning;

    public string Upid { get; }
    public string Node { get; }
    public string User { get; }
    public string Description { get; }
    public string Start { get; }
    public TaskInfo Info { get; private set; }

    public string End { get => _end; private set => Set(ref _end, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public bool IsRunning { get => _isRunning; private set { if (Set(ref _isRunning, value)) Raise(nameof(RunningVisibility)); } }
    public Visibility RunningVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;

    public TaskItem(TaskInfo t)
    {
        Info = t;
        Upid = t.Upid;
        Node = t.Node ?? "";
        User = t.TokenId != null ? $"{t.User}!{t.TokenId}" : t.User ?? "";
        Description = Fmt.TaskDescription(t.Type, t.Id);
        Start = Fmt.UnixTime(t.StartTime);
        Update(t);
    }

    public override string ToString() => $"{Start} {Description}: {StatusText}";

    public void Update(TaskInfo t)
    {
        Info = t;
        End = Fmt.UnixTime(t.EndTime);
        IsRunning = t.IsRunning;
        StatusText = Fmt.TaskStatus(t.Status, t.IsRunning);
        StatusBrush = t.IsRunning ? StatusBrushes.Paused
            : t.IsOk ? StatusBrushes.Running
            : t.IsWarning ? StatusBrushes.Paused
            : StatusBrushes.Error;
    }
}

public sealed class NodeRow : Observable
{
    private string _status = "";
    private Brush _statusBrush = StatusBrushes.Stopped;
    private string _cpu = "";
    private double _cpuRatio;
    private string _mem = "";
    private double _memRatio;
    private string _uptime = "";

    public string Name { get; }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public string Cpu { get => _cpu; private set => Set(ref _cpu, value); }
    public double CpuRatio { get => _cpuRatio; private set => Set(ref _cpuRatio, value); }
    public string Mem { get => _mem; private set => Set(ref _mem, value); }
    public double MemRatio { get => _memRatio; private set => Set(ref _memRatio, value); }
    public string Uptime { get => _uptime; private set => Set(ref _uptime, value); }

    public NodeRow(ClusterResource r)
    {
        Name = r.Node ?? r.Id;
        Update(r);
    }

    public void Update(ClusterResource r)
    {
        Status = Fmt.GuestStatus(r.Status);
        StatusBrush = StatusBrushes.ForStatus(r.Status);
        Cpu = r.IsOnline ? L.T($"{Fmt.Percent(r.Cpu)} из {r.MaxCpu:0} CPU", $"{Fmt.Percent(r.Cpu)} of {r.MaxCpu:0} CPU(s)") : Fmt.Dash;
        CpuRatio = r.IsOnline ? (r.Cpu ?? 0) * 100 : 0;
        Mem = r.IsOnline ? Fmt.UsedOf(r.Mem, r.MaxMem) : Fmt.Dash;
        MemRatio = r.IsOnline ? Fmt.Ratio(r.Mem, r.MaxMem) * 100 : 0;
        Uptime = r.IsOnline ? Fmt.Uptime(r.Uptime) : Fmt.Dash;
    }
}

/// <summary>
/// A row of "All guests". Updated in place on every refresh (see <see cref="Helpers.CollectionSync"/>), so the
/// list keeps its rows instead of rebuilding them, which made it jump.
/// </summary>
public sealed class GuestRow : Observable
{
    private string _title = "";
    private string _kind = "";
    private string _node = "";
    private string _status = "";
    private Brush _statusBrush = StatusBrushes.Stopped;
    private string _cpu = "";
    private string _mem = "";
    private string _uptime = "";

    public string Id { get; }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Kind { get => _kind; private set => Set(ref _kind, value); }
    public string Node { get => _node; private set => Set(ref _node, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public string Cpu { get => _cpu; private set => Set(ref _cpu, value); }
    public string Mem { get => _mem; private set => Set(ref _mem, value); }
    public string Uptime { get => _uptime; private set => Set(ref _uptime, value); }

    public GuestRow(ClusterResource r)
    {
        Id = r.Id;
        Update(r);
    }

    public void Update(ClusterResource r)
    {
        Title = string.IsNullOrEmpty(r.Name) ? $"{r.VmId}" : $"{r.VmId} ({r.Name})";
        Kind = r.Template ? L.T("Шаблон", "Template") : r.Type == "qemu" ? "VM" : "CT";
        Node = r.Node ?? "";
        Status = Fmt.GuestStatus(r.Status);
        StatusBrush = StatusBrushes.ForStatus(r.Status);
        Cpu = r.IsRunning ? Fmt.Percent(r.Cpu) : Fmt.Dash;
        Mem = r.IsRunning ? Fmt.UsedOf(r.Mem, r.MaxMem) : Fmt.Bytes(r.MaxMem);
        Uptime = r.IsRunning ? Fmt.Uptime(r.Uptime) : Fmt.Dash;
    }
}

/// <summary>A row of the guest "Hardware and options" list. Key is a config key or a composite id such as "#cpu".</summary>
public sealed class ConfigRow
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    /// <summary>Config keys behind the row, shown under the label.</summary>
    public required string Keys { get; init; }
    public required string Value { get; init; }
    /// <summary>Value after a restart, or empty when nothing is pending.</summary>
    public string Pending { get; init; } = "";
    public Visibility PendingVisibility => Pending.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>A section of the guest config list (Hardware, Options, …).</summary>
public sealed class ConfigGroup : List<ConfigRow>
{
    public string Title { get; }

    public ConfigGroup(string title, IEnumerable<ConfigRow> rows) : base(rows)
    {
        Title = title;
    }
}

public sealed class SnapshotRow
{
    public Snapshot Snapshot { get; }
    public string Name => Snapshot.Name;
    public string Description { get; }
    public string Date { get; }
    public string Ram { get; }
    public string Indent { get; }

    public SnapshotRow(Snapshot s, int depth)
    {
        Snapshot = s;
        Description = s.Description?.Trim() ?? "";
        Date = Fmt.UnixTime(s.SnapTime);
        Ram = s.VmState ? L.T("Да", "Yes") : "";
        Indent = new string(' ', depth * 3) + (depth > 0 ? "└ " : "");
    }
}

public sealed class VolumeRow : Observable
{
    private bool _isChecked;

    /// <summary>State of the row's check box; kept in step with the list selection.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }

    public StorageContentItem Item { get; }
    public string Storage { get; }
    public string Name { get; }
    public string Content { get; }
    public string Format { get; }
    public string Size { get; }
    public string Date { get; }
    public string Notes { get; }

    public VolumeRow(StorageContentItem item, string storage)
    {
        Item = item;
        Storage = storage;
        var colon = item.VolId.IndexOf(':');
        Name = colon >= 0 ? item.VolId[(colon + 1)..] : item.VolId;
        Content = item.Content switch
        {
            "images" => L.T("Диск VM", "VM disk"),
            "rootdir" => L.T("Диск CT", "CT volume"),
            "iso" => L.T("ISO-образ", "ISO image"),
            "vztmpl" => L.T("Шаблон CT", "CT template"),
            "backup" => L.T("Резервная копия", "Backup"),
            "snippets" => L.T("Сниппет", "Snippet"),
            "import" => L.T("Импорт", "Import"),
            var c => c ?? "",
        };
        Format = item.Format ?? "";
        Size = Fmt.Bytes(item.Size);
        Date = Fmt.UnixTime(item.CTime);
        Notes = item.Notes?.Split('\n').FirstOrDefault() ?? "";
    }
}

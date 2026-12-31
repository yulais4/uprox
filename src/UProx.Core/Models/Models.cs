using System.Text.Json.Serialization;

namespace UProx.Core.Models;

public enum GuestKind
{
    Qemu,
    Lxc,
}

public static class GuestKindExtensions
{
    public static string ApiSegment(this GuestKind kind) => kind == GuestKind.Qemu ? "qemu" : "lxc";

    public static GuestKind? ParseGuestKind(string? type) => type switch
    {
        "qemu" => GuestKind.Qemu,
        "lxc" => GuestKind.Lxc,
        _ => null,
    };
}

/// <summary>Item of GET /cluster/resources.</summary>
public sealed class ClusterResource
{
    public string Id { get; set; } = "";
    /// <summary>node, qemu, lxc, storage, pool, sdn, openvz.</summary>
    public string Type { get; set; } = "";
    public string? Node { get; set; }
    public string? Name { get; set; }
    public string? Status { get; set; }
    public string? Storage { get; set; }
    public string? Pool { get; set; }
    public string? Tags { get; set; }
    public string? HaState { get; set; }
    public string? PluginType { get; set; }
    public string? Content { get; set; }
    public string? Lock { get; set; }
    public string? Level { get; set; }
    public int? VmId { get; set; }
    public bool Template { get; set; }
    public bool Shared { get; set; }
    public double? Cpu { get; set; }
    public double? MaxCpu { get; set; }
    public long? Mem { get; set; }
    public long? MaxMem { get; set; }
    public long? Disk { get; set; }
    public long? MaxDisk { get; set; }
    public long? Uptime { get; set; }
    public long? NetIn { get; set; }
    public long? NetOut { get; set; }
    public long? DiskRead { get; set; }
    public long? DiskWrite { get; set; }

    [JsonIgnore] public GuestKind? GuestKind => GuestKindExtensions.ParseGuestKind(Type);
    [JsonIgnore] public bool IsGuest => GuestKind.HasValue;
    [JsonIgnore] public bool IsRunning => Status == "running";
    [JsonIgnore] public bool IsStopped => Status == "stopped";
    [JsonIgnore] public bool IsOnline => Status == "online";
}

public sealed class VersionInfo
{
    public string? Version { get; set; }
    public string? Release { get; set; }
    public string? RepoId { get; set; }
}

/// <summary>Item of GET /cluster/status.</summary>
public sealed class ClusterStatusItem
{
    /// <summary>"cluster" or "node".</summary>
    public string Type { get; set; } = "";
    public string? Id { get; set; }
    public string? Name { get; set; }
    public bool Online { get; set; }
    public bool Quorate { get; set; }
    public bool Local { get; set; }
    public int? Nodes { get; set; }
    public int? NodeId { get; set; }
    public int? Version { get; set; }
    public string? Ip { get; set; }
    public string? Level { get; set; }
}

public sealed class AccessDomain
{
    public string Realm { get; set; } = "";
    public string? Type { get; set; }
    public string? Comment { get; set; }
    public bool Default { get; set; }

    public override string ToString() => string.IsNullOrEmpty(Comment) ? Realm : $"{Comment} ({Realm})";
}

public sealed class MemoryUsage
{
    public long Total { get; set; }
    public long Used { get; set; }
    public long Free { get; set; }
    public long? Avail { get; set; }
}

public sealed class CpuInfo
{
    public string? Model { get; set; }
    public int? Cpus { get; set; }
    public int? Sockets { get; set; }
    public int? Cores { get; set; }
    public string? Mhz { get; set; }
}

/// <summary>GET /nodes/{node}/status.</summary>
public sealed class NodeStatus
{
    public double Cpu { get; set; }
    public double? Wait { get; set; }
    public long Uptime { get; set; }
    public List<string>? LoadAvg { get; set; }
    public CpuInfo? CpuInfo { get; set; }
    public MemoryUsage? Memory { get; set; }
    public MemoryUsage? Swap { get; set; }
    public MemoryUsage? RootFs { get; set; }
    public string? KVersion { get; set; }
    public string? PveVersion { get; set; }

    [JsonPropertyName("boot-info")]
    public BootInfo? BootInfo { get; set; }

    /// <summary>Running kernel (PVE 8 and later).</summary>
    [JsonPropertyName("current-kernel")]
    public KernelInfo? CurrentKernel { get; set; }
}

public sealed class KernelInfo
{
    /// <summary>Hardware name as in "uname -m": x86_64, aarch64.</summary>
    public string? Machine { get; set; }
}

public sealed class BootInfo
{
    public string? Mode { get; set; }
    public bool SecureBoot { get; set; }
}

/// <summary>GET /nodes/{node}/{qemu|lxc}/{vmid}/status/current.</summary>
public sealed class GuestStatus
{
    public string? Status { get; set; }
    public string? QmpStatus { get; set; }
    public string? Name { get; set; }
    public int? VmId { get; set; }
    public string? Lock { get; set; }
    public string? Tags { get; set; }
    public double? Cpu { get; set; }
    public double? Cpus { get; set; }
    public long? Mem { get; set; }
    public long? MaxMem { get; set; }
    public long? Disk { get; set; }
    public long? MaxDisk { get; set; }
    public long? Swap { get; set; }
    public long? MaxSwap { get; set; }
    public long? Uptime { get; set; }
    public long? NetIn { get; set; }
    public long? NetOut { get; set; }
    public long? DiskRead { get; set; }
    public long? DiskWrite { get; set; }
    public bool Agent { get; set; }
    public bool Template { get; set; }
    public int? Pid { get; set; }

    [JsonPropertyName("running-qemu")]
    public string? RunningQemu { get; set; }

    [JsonPropertyName("running-machine")]
    public string? RunningMachine { get; set; }

    public GuestHa? Ha { get; set; }

    [JsonIgnore] public bool IsRunning => Status == "running";
    [JsonIgnore] public bool IsPaused => QmpStatus is "paused" or "suspended" or "prelaunch";
}

public sealed class GuestHa
{
    public bool Managed { get; set; }
    public string? State { get; set; }
}

/// <summary>One sample of rrddata. Field set differs between node and guest.</summary>
public sealed class RrdPoint
{
    public long Time { get; set; }
    public double? Cpu { get; set; }
    public double? MaxCpu { get; set; }
    public double? IoWait { get; set; }
    public double? LoadAvg { get; set; }
    public double? Mem { get; set; }
    public double? MaxMem { get; set; }
    public double? MemUsed { get; set; }
    public double? MemTotal { get; set; }
    public double? SwapUsed { get; set; }
    public double? SwapTotal { get; set; }
    public double? RootUsed { get; set; }
    public double? RootTotal { get; set; }
    public double? Disk { get; set; }
    public double? MaxDisk { get; set; }
    public double? NetIn { get; set; }
    public double? NetOut { get; set; }
    public double? DiskRead { get; set; }
    public double? DiskWrite { get; set; }
    /// <summary>Storage RRD.</summary>
    public double? Used { get; set; }
    /// <summary>Storage RRD.</summary>
    public double? Total { get; set; }
}

public enum RrdTimeframe
{
    Hour,
    Day,
    Week,
    Month,
    Year,
}

/// <summary>Item of GET /cluster/tasks or /nodes/{node}/tasks.</summary>
public sealed class TaskInfo
{
    public string Upid { get; set; } = "";
    public string? Node { get; set; }
    public string? Type { get; set; }
    public string? Id { get; set; }
    public string? User { get; set; }
    public string? TokenId { get; set; }
    public string? Status { get; set; }
    public long StartTime { get; set; }
    public long? EndTime { get; set; }

    [JsonIgnore] public bool IsRunning => EndTime is null && Status is null or "running";
    [JsonIgnore] public bool IsOk => Status == "OK";
    [JsonIgnore] public bool IsWarning => Status?.StartsWith("WARNINGS", StringComparison.Ordinal) == true;
    [JsonIgnore] public bool IsError => !IsRunning && !IsOk && !IsWarning;
}

/// <summary>GET /nodes/{node}/tasks/{upid}/status.</summary>
public sealed class TaskStatusInfo
{
    public string Upid { get; set; } = "";
    public string? Node { get; set; }
    public string? Type { get; set; }
    public string? Id { get; set; }
    public string? User { get; set; }
    /// <summary>"running" or "stopped".</summary>
    public string? Status { get; set; }
    public string? ExitStatus { get; set; }
    public long StartTime { get; set; }

    [JsonIgnore] public bool IsRunning => Status == "running";
}

public sealed class TaskLogLine
{
    [JsonPropertyName("n")] public int N { get; set; }
    [JsonPropertyName("t")] public string? T { get; set; }
}

public sealed class Snapshot
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Parent { get; set; }
    public long? SnapTime { get; set; }
    public bool VmState { get; set; }
    public bool Running { get; set; }
}

/// <summary>GET /nodes/{node}/storage/{storage}/status.</summary>
public sealed class StorageStatus
{
    public string? Type { get; set; }
    public string? Content { get; set; }
    public long? Total { get; set; }
    public long? Used { get; set; }
    public long? Avail { get; set; }
    public bool Active { get; set; }
    public bool Enabled { get; set; }
    public bool Shared { get; set; }
}

/// <summary>Item of GET /nodes/{node}/storage/{storage}/content.</summary>
public sealed class StorageContentItem
{
    public string VolId { get; set; } = "";
    public string? Content { get; set; }
    public string? Format { get; set; }
    public long? Size { get; set; }
    public long? Used { get; set; }
    public int? VmId { get; set; }
    public long? CTime { get; set; }
    public string? Notes { get; set; }
    public string? Parent { get; set; }
    public bool Protected { get; set; }
}

/// <summary>Item of GET /nodes/{node}/storage (storages available on a node).</summary>
public sealed class NodeStorage
{
    public string Storage { get; set; } = "";
    public string? Type { get; set; }
    public string? Content { get; set; }
    public bool Active { get; set; }
    public bool Enabled { get; set; }
    public bool Shared { get; set; }
    public long? Total { get; set; }
    public long? Used { get; set; }
    public long? Avail { get; set; }

    public override string ToString() => Storage;
}

/// <summary>Item of GET /nodes/{node}/network.</summary>
public sealed class NetworkInterface
{
    public string Iface { get; set; } = "";
    public string? Type { get; set; }
    public bool Active { get; set; }
    public bool Autostart { get; set; }
    public string? Method { get; set; }
    public string? Cidr { get; set; }
    public string? Address { get; set; }
    public string? Gateway { get; set; }
    public string? Cidr6 { get; set; }

    [JsonPropertyName("bridge_ports")]
    public string? BridgePorts { get; set; }

    public string? Comments { get; set; }
}

/// <summary>Item of GET /nodes/{node}/services.</summary>
public sealed class NodeService
{
    public string Service { get; set; } = "";
    public string? Name { get; set; }
    public string? Desc { get; set; }
    public string? State { get; set; }

    [JsonPropertyName("active-state")]
    public string? ActiveState { get; set; }

    [JsonPropertyName("unit-state")]
    public string? UnitState { get; set; }
}

/// <summary>Result of POST .../vncproxy or /nodes/{node}/vncshell with websocket=1.</summary>
public sealed class VncProxyInfo
{
    public int Port { get; set; }
    public string? Ticket { get; set; }
    public string? User { get; set; }
    public string? Password { get; set; }
    public string? Upid { get; set; }
    public string? Cert { get; set; }

    /// <summary>API path of the matching vncwebsocket (filled in by the client).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string WebSocketPath { get; set; } = "";

    /// <summary>Password for the VNC protocol: the generated one, else the ticket.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string VncPassword => Password ?? Ticket ?? "";
}

/// <summary>GET /nodes/{node}/storage/{storage}/content/{volume}.</summary>
public sealed class VolumeInfo
{
    public string? Path { get; set; }
    public string? Format { get; set; }
    public long? Size { get; set; }
    public long? Used { get; set; }
}

/// <summary>GET /storage/{storage}.</summary>
public sealed class StorageConfig
{
    public string? Storage { get; set; }
    public string? Type { get; set; }
    public string? Path { get; set; }
    public string? Content { get; set; }
}

/// <summary>GET /nodes/{node}/query-url-metadata.</summary>
public sealed class UrlMetadata
{
    public string? Filename { get; set; }
    public long? Size { get; set; }
    public string? Mimetype { get; set; }
}

/// <summary>Container template of the Proxmox catalog, item of GET /nodes/{node}/aplinfo.</summary>
public sealed class ApplianceTemplate
{
    /// <summary>File name, also the ID to download it by.</summary>
    public string Template { get; set; } = "";
    public string? Type { get; set; }
    public string? Package { get; set; }
    public string? Version { get; set; }
    /// <summary>Debian name: amd64, arm64. Absent in some records.</summary>
    public string? Architecture { get; set; }
    public string? Headline { get; set; }
    public string? Section { get; set; }
}

/// <summary>An option with a change waiting for a restart: current value, new value, or removal.</summary>
public sealed record PendingOption(string Key, string? Value, string? Pending, bool Delete);

using System.Globalization;
using System.Text.RegularExpressions;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.ViewModels;

namespace UProx.Views;

/// <summary>
/// Rows of the guest "Hardware and options" tab in the order of the Proxmox web UI:
/// VM — Hardware, Options; CT — Resources, Network, DNS, Options. Options are listed with their defaults even when not set.
/// </summary>
public static class GuestConfigLayout
{
    /// <summary>Keys never listed.</summary>
    private static readonly HashSet<string> Hidden = new() { "digest", "description", "vmgenid", "meta", "template", "pending" };

    private static readonly Regex DeviceKey = new(@"^(ide|sata|scsi|virtio|efidisk|tpmstate|net|rng|usb|hostpci|serial|parallel|audio|mp|unused)(\d+)$", RegexOptions.Compiled);

    private delegate string? Formatter(IReadOnlyDictionary<string, string> c);

    private sealed record RowDef(string Key, string Label, string Keys, Formatter Format);

    /// <param name="config">Configuration with pending values applied (what GET …/config returns).</param>
    public static List<ConfigGroup> Build(GuestKind kind, int vmid, IReadOnlyDictionary<string, string> config, IReadOnlyList<PendingOption> pending)
    {
        // Values in effect now and after a restart.
        var next = new Dictionary<string, string>(config);
        var current = new Dictionary<string, string>(config);
        foreach (var p in pending)
        {
            if (p.Delete) next.Remove(p.Key);
            else if (p.Pending != null) next[p.Key] = p.Pending;
            if (p.Value != null) current[p.Key] = p.Value;
            else if (p.Pending != null) current.Remove(p.Key);
        }
        var all = current.Keys.Union(next.Keys).Where(k => !Hidden.Contains(k)).ToHashSet();

        var groups = kind == GuestKind.Qemu ? QemuGroups(all, vmid) : LxcGroups(all, vmid);
        var used = groups.SelectMany(g => g.Rows).SelectMany(r => r.Keys.Split(", ")).ToHashSet();
        var other = all.Where(k => !used.Contains(k)).OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => new RowDef(k, OtherLabel(k), k, c => c.GetValueOrDefault(k)))
            .ToList();
        if (other.Count > 0) groups.Add((L.T("Прочее", "Other"), other));

        var result = new List<ConfigGroup>();
        foreach (var (title, defs) in groups)
        {
            var rows = new List<ConfigRow>();
            foreach (var d in defs)
            {
                var now = d.Format(current);
                var later = d.Format(next);
                if (now is null && later is null) continue;
                var pendingText = now == later ? ""
                    : later is null ? L.T("Будет удалено после перезапуска", "Will be removed after a restart")
                    : L.T($"После перезапуска: {later}", $"After a restart: {later}");
                var label = DeviceKey.IsMatch(d.Key) ? LabelFor(d.Key, current.GetValueOrDefault(d.Key) ?? next.GetValueOrDefault(d.Key)) : d.Label;
                rows.Add(new ConfigRow { Key = d.Key, Label = label, Keys = d.Keys, Value = now ?? Fmt.Dash, Pending = pendingText });
            }
            if (rows.Count > 0) result.Add(new ConfigGroup(title, rows));
        }
        return result;
    }

    #region VM

    private static List<(string Title, List<RowDef> Rows)> QemuGroups(HashSet<string> keys, int vmid)
    {
        var hardware = new List<RowDef>
        {
            new("#memory", L.T("Память", "Memory"), "memory, balloon", QemuMemory),
            new("#cpu", L.T("Процессоры", "Processors"), "sockets, cores, cpu, vcpus, cpulimit, cpuunits, numa, affinity", QemuCpu),
            new("bios", "BIOS", "bios", c => c.GetValueOrDefault("bios") switch
            {
                null => Default("SeaBIOS"),
                "ovmf" => "OVMF (UEFI)",
                "seabios" => "SeaBIOS",
                var v => v,
            }),
            new("vga", L.T("Дисплей", "Display"), "vga", c => c.GetValueOrDefault("vga") is { } v ? VgaText(v) : L.T("По умолчанию", "Default")),
            new("machine", L.T("Тип машины", "Machine"), "machine", c => c.GetValueOrDefault("machine") ?? Default("i440fx")),
            new("scsihw", L.T("SCSI-контроллер", "SCSI controller"), "scsihw", c => c.GetValueOrDefault("scsihw") is { } v ? ScsiText(v) : Default("LSI 53C895A")),
        };
        hardware.AddRange(Devices(keys, "ide", "sata", "scsi", "virtio"));
        hardware.AddRange(Devices(keys, "efidisk", "tpmstate", "net", "rng", "usb", "hostpci", "serial", "parallel", "audio", "unused"));

        var options = new List<RowDef>
        {
            new("name", L.T("Имя", "Name"), "name", c => c.GetValueOrDefault("name") ?? $"VM {vmid}"),
            new("onboot", L.T("Запуск при загрузке узла", "Start at boot"), "onboot", c => YesNo(c, "onboot", false)),
            new("startup", L.T("Порядок запуска и остановки", "Start/Shutdown order"), "startup", c => StartupText(c.GetValueOrDefault("startup"))),
            new("ostype", L.T("Тип ОС", "OS type"), "ostype", c => GuestConfigEditor.OsText(GuestKind.Qemu, c.GetValueOrDefault("ostype") ?? "other")),
            new("boot", L.T("Порядок загрузки", "Boot order"), "boot, bootdisk", c => BootText(c)),
            new("tablet", L.T("Указатель-планшет", "Use tablet for pointer"), "tablet", c => YesNo(c, "tablet", true)),
            new("hotplug", L.T("Горячее подключение", "Hotplug"), "hotplug", c => HotplugText(c.GetValueOrDefault("hotplug"))),
            new("acpi", L.T("Поддержка ACPI", "ACPI support"), "acpi", c => YesNo(c, "acpi", true)),
            new("kvm", L.T("Аппаратная виртуализация KVM", "KVM hardware virtualization"), "kvm", c => YesNo(c, "kvm", true)),
            new("freeze", L.T("Заморозить CPU при запуске", "Freeze CPU at startup"), "freeze", c => YesNo(c, "freeze", false)),
            new("localtime", L.T("Локальное время в RTC", "Use local time for RTC"), "localtime",
                c => c.ContainsKey("localtime") ? YesNo(c, "localtime", false) : L.T("По умолчанию (включено для Windows)", "Default (enabled for Windows)")),
            new("startdate", L.T("Начальная дата RTC", "RTC start date"), "startdate", c => c.GetValueOrDefault("startdate") ?? "now"),
            new("smbios1", L.T("Параметры SMBIOS (тип 1)", "SMBIOS settings (type1)"), "smbios1", c => c.GetValueOrDefault("smbios1") is { } v ? SmbiosText(v) : Fmt.Dash),
            new("agent", "QEMU Guest Agent", "agent", c => AgentText(c.GetValueOrDefault("agent"))),
            new("protection", L.T("Защита от удаления", "Protection"), "protection", c => YesNo(c, "protection", false)),
            new("spice_enhancements", L.T("Улучшения SPICE", "Spice Enhancements"), "spice_enhancements",
                c => c.GetValueOrDefault("spice_enhancements") is { Length: > 0 } v ? v : L.T("Нет", "None")),
            new("vmstatestorage", L.T("Хранилище состояния VM", "VM State storage"), "vmstatestorage",
                c => c.GetValueOrDefault("vmstatestorage") ?? L.T("Автоматически", "Automatic")),
            new("hookscript", L.T("Hook-скрипт", "Hookscript"), "hookscript", c => c.GetValueOrDefault("hookscript") ?? L.T("Нет", "None")),
            new("tags", L.T("Теги", "Tags"), "tags", c => TagsText(c.GetValueOrDefault("tags"))),
        };

        return new()
        {
            (L.T("Оборудование", "Hardware"), hardware),
            (L.T("Параметры", "Options"), options),
        };
    }

    private static string QemuMemory(IReadOnlyDictionary<string, string> c)
    {
        var mem = Int(c, "memory") ?? 512;
        var text = MiB(mem);
        if (c.GetValueOrDefault("balloon") is { } b)
        {
            text += b == "0"
                ? L.T(" [ballooning выключен]", " [ballooning off]")
                : L.T($" [минимум {MiB(long.TryParse(b, out var v) ? v : 0)}]", $" [minimum {MiB(long.TryParse(b, out var w) ? w : 0)}]");
        }
        return text;
    }

    private static string QemuCpu(IReadOnlyDictionary<string, string> c)
    {
        var sockets = Int(c, "sockets") ?? 1;
        var cores = Int(c, "cores") ?? 1;
        var text = L.T($"{sockets * cores} (сокеты: {sockets}, ядра: {cores})", $"{sockets * cores} ({sockets} sockets, {cores} cores)");
        var cpu = c.GetValueOrDefault("cpu");
        text += $" [{(cpu is null ? "kvm64" : CpuModels.TypeOf(cpu))}]";
        var extra = new List<string>();
        foreach (var k in new[] { "vcpus", "cpulimit", "cpuunits", "affinity" })
        {
            if (c.GetValueOrDefault(k) is { Length: > 0 } v) extra.Add($"{k}={v}");
        }
        if (c.GetValueOrDefault("numa") == "1") extra.Add("numa=1");
        return extra.Count > 0 ? $"{text} [{string.Join(", ", extra)}]" : text;
    }

    private static string VgaText(string value)
    {
        var parts = GuestConfigEditor.Options(value, "type");
        var type = parts.GetValueOrDefault("type", "std");
        var name = GuestConfigEditor.VgaTypes().FirstOrDefault(o => o.Value == type)?.Text ?? type;
        var rest = parts.Where(p => p.Key != "type").Select(p => $"{p.Key}={p.Value}").ToList();
        return rest.Count > 0 ? $"{name} [{string.Join(", ", rest)}]" : name;
    }

    private static string ScsiText(string value) => GuestConfigEditor.ScsiControllers().FirstOrDefault(o => o.Value == value)?.Text ?? value;

    private static string BootText(IReadOnlyDictionary<string, string> c)
    {
        var boot = c.GetValueOrDefault("boot");
        if (boot is null) return L.T("По умолчанию", "Default");
        var order = GuestConfigEditor.Options(boot, "legacy").GetValueOrDefault("order");
        return order is null ? boot : order.Length == 0 ? L.T("Нет", "None") : string.Join(", ", order.Split(';'));
    }

    private static string HotplugText(string? value) => value switch
    {
        null or "1" => L.T("Диск, сеть, USB", "Disk, Network, USB"),
        "0" or "" => L.T("Выключено", "Disabled"),
        _ => string.Join(", ", value.Split(',').Select(v => GuestConfigEditor.HotplugItems().FirstOrDefault(o => o.Value == v)?.Text ?? v)),
    };

    private static string AgentText(string? value)
    {
        if (value is null) return Default(L.T("выключен", "disabled"));
        var o = GuestConfigEditor.Options(value, "enabled");
        var on = o.GetValueOrDefault("enabled") == "1";
        var rest = o.Where(p => p.Key != "enabled").Select(p => $"{p.Key}={p.Value}").ToList();
        var text = on ? L.T("Включён", "Enabled") : L.T("Выключен", "Disabled");
        return rest.Count > 0 ? $"{text} [{string.Join(", ", rest)}]" : text;
    }

    private static string SmbiosText(string value)
    {
        var o = GuestConfigEditor.Smbios(value);
        return string.Join(", ", o.Where(p => p.Value.Length > 0).Select(p => $"{p.Key}={p.Value}"));
    }

    #endregion

    #region CT

    private static List<(string Title, List<RowDef> Rows)> LxcGroups(HashSet<string> keys, int vmid)
    {
        var resources = new List<RowDef>
        {
            new("memory", L.T("Память", "Memory"), "memory", c => MiB(Int(c, "memory") ?? 512)),
            new("swap", L.T("Подкачка", "Swap"), "swap", c => MiB(Int(c, "swap") ?? 512)),
            new("cores", L.T("Ядра", "Cores"), "cores, cpulimit, cpuunits", LxcCores),
            new("rootfs", L.T("Корневой диск", "Root Disk"), "rootfs", c => c.GetValueOrDefault("rootfs")),
        };
        resources.AddRange(Devices(keys, "mp", "unused"));

        var dns = new List<RowDef>
        {
            new("hostname", L.T("Имя хоста", "Hostname"), "hostname", c => c.GetValueOrDefault("hostname") ?? $"CT{vmid}"),
            new("searchdomain", L.T("DNS-домен", "DNS domain"), "searchdomain", c => c.GetValueOrDefault("searchdomain") ?? L.T("Как на узле", "Use host settings")),
            new("nameserver", L.T("DNS-серверы", "DNS servers"), "nameserver", c => c.GetValueOrDefault("nameserver") ?? L.T("Как на узле", "Use host settings")),
        };

        var options = new List<RowDef>
        {
            new("onboot", L.T("Запуск при загрузке узла", "Start at boot"), "onboot", c => YesNo(c, "onboot", false)),
            new("startup", L.T("Порядок запуска и остановки", "Start/Shutdown order"), "startup", c => StartupText(c.GetValueOrDefault("startup"))),
            new("ostype", L.T("Тип ОС", "OS type"), "ostype", c => GuestConfigEditor.OsText(GuestKind.Lxc, c.GetValueOrDefault("ostype") ?? "unmanaged")),
            new("arch", L.T("Архитектура", "Architecture"), "arch", c => c.GetValueOrDefault("arch") ?? "amd64"),
            new("console", "/dev/console", "console", c => c.GetValueOrDefault("console") == "0" ? L.T("Выключена", "Disabled") : L.T("Включена", "Enabled")),
            new("tty", L.T("Число TTY", "TTY count"), "tty", c => c.GetValueOrDefault("tty") ?? "2"),
            new("cmode", L.T("Режим консоли", "Console mode"), "cmode", c => GuestConfigEditor.ConsoleModes().FirstOrDefault(o => o.Value == (c.GetValueOrDefault("cmode") ?? "tty"))?.Text ?? c["cmode"]),
            new("protection", L.T("Защита от удаления", "Protection"), "protection", c => YesNo(c, "protection", false)),
            new("unprivileged", L.T("Непривилегированный контейнер", "Unprivileged container"), "unprivileged", c => YesNo(c, "unprivileged", false)),
            new("features", L.T("Возможности", "Features"), "features", c => c.GetValueOrDefault("features") is { Length: > 0 } v ? v : L.T("Нет", "None")),
            new("hookscript", L.T("Hook-скрипт", "Hookscript"), "hookscript", c => c.GetValueOrDefault("hookscript") ?? L.T("Нет", "None")),
            new("tags", L.T("Теги", "Tags"), "tags", c => TagsText(c.GetValueOrDefault("tags"))),
        };

        return new()
        {
            (L.T("Ресурсы", "Resources"), resources),
            (L.T("Сеть", "Network"), Devices(keys, "net").ToList()),
            ("DNS", dns),
            (L.T("Параметры", "Options"), options),
        };
    }

    private static string LxcCores(IReadOnlyDictionary<string, string> c)
    {
        var text = c.GetValueOrDefault("cores") ?? L.T("Без ограничений", "Unlimited");
        var extra = new[] { "cpulimit", "cpuunits" }.Where(k => c.GetValueOrDefault(k) is { Length: > 0 }).Select(k => $"{k}={c[k]}").ToList();
        return extra.Count > 0 ? $"{text} [{string.Join(", ", extra)}]" : text;
    }

    #endregion

    #region Devices

    /// <summary>Device rows of the given buses, in bus order and then by number.</summary>
    private static IEnumerable<RowDef> Devices(HashSet<string> keys, params string[] buses)
    {
        foreach (var bus in buses)
        {
            var list = keys
                .Select(k => DeviceKey.Match(k))
                .Where(m => m.Success && m.Groups[1].Value == bus)
                .OrderBy(m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
                .Select(m => m.Value);
            foreach (var key in list)
            {
                var k = key;
                yield return new RowDef(k, DeviceLabel(k, null), k, c => c.GetValueOrDefault(k));
            }
        }
    }

    /// <summary>"Hard Disk (scsi0)", "CD/DVD Drive (ide2)", "Network Device (net0)"…</summary>
    public static string DeviceLabel(string key, string? value)
    {
        var m = DeviceKey.Match(key);
        if (!m.Success) return OtherLabel(key);
        return m.Groups[1].Value switch
        {
            "ide" or "sata" or "scsi" or "virtio" => L.T($"Жёсткий диск ({key})", $"Hard Disk ({key})"),
            "efidisk" => L.T("EFI-диск", "EFI Disk"),
            "tpmstate" => L.T("Состояние TPM", "TPM State"),
            "net" => L.T($"Сетевое устройство ({key})", $"Network Device ({key})"),
            "rng" => L.T("Генератор случайных чисел VirtIO", "VirtIO RNG"),
            "usb" => L.T($"USB-устройство ({key})", $"USB Device ({key})"),
            "hostpci" => L.T($"PCI-устройство ({key})", $"PCI Device ({key})"),
            "serial" => L.T($"Последовательный порт ({key})", $"Serial Port ({key})"),
            "parallel" => L.T($"Параллельный порт ({key})", $"Parallel Port ({key})"),
            "audio" => L.T("Аудиоустройство", "Audio Device"),
            "mp" => L.T($"Точка монтирования ({key})", $"Mount Point ({key})"),
            "unused" => L.T($"Неиспользуемый диск {m.Groups[2].Value}", $"Unused Disk {m.Groups[2].Value}"),
            _ => key,
        };
    }

    /// <summary>Label with the drive type: CD/DVD drives are told apart from hard disks by media=cdrom.</summary>
    public static string LabelFor(string key, string? value)
        => value != null && Regex.IsMatch(key, @"^(ide|sata|scsi)\d+$") && GuestConfigEditor.IsCdrom(value)
            ? L.T($"CD/DVD-привод ({key})", $"CD/DVD Drive ({key})")
            : DeviceLabel(key, value);

    private static string OtherLabel(string key) => key switch
    {
        "lock" => L.T("Блокировка", "Lock"),
        "parent" => L.T("Текущий снапшот", "Current snapshot"),
        "watchdog" => "Watchdog",
        "args" => L.T("Аргументы QEMU", "QEMU arguments"),
        "timezone" => L.T("Часовой пояс", "Time zone"),
        "cicustom" or "ciuser" or "cipassword" or "citype" or "ciupgrade" or "ipconfig0" or "sshkeys" => "Cloud-Init: " + key,
        _ => key,
    };

    #endregion

    #region Helpers

    private static long? Int(IReadOnlyDictionary<string, string> c, string key)
        => c.TryGetValue(key, out var v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static string MiB(long mib) => Fmt.Bytes(mib * 1024.0 * 1024.0);

    private static string Default(string value) => L.T($"По умолчанию ({value})", $"Default ({value})");

    private static string YesNo(IReadOnlyDictionary<string, string> c, string key, bool def)
    {
        var on = c.TryGetValue(key, out var v) ? v == "1" : def;
        return on ? L.T("Да", "Yes") : L.T("Нет", "No");
    }

    private static string StartupText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return L.T("порядок: любой", "order=any");
        var o = GuestConfigEditor.Options(value, "order");
        var parts = new List<string>();
        if (o.TryGetValue("order", out var order)) parts.Add(L.T($"порядок: {order}", $"order={order}"));
        if (o.TryGetValue("up", out var up)) parts.Add(L.T($"задержка запуска: {up} с", $"up={up}"));
        if (o.TryGetValue("down", out var down)) parts.Add(L.T($"тайм-аут остановки: {down} с", $"down={down}"));
        return parts.Count > 0 ? string.Join(", ", parts) : value;
    }

    private static string TagsText(string? value)
    {
        var tags = (value ?? "").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        return tags.Length > 0 ? string.Join(", ", tags) : L.T("Нет", "None");
    }

    #endregion
}

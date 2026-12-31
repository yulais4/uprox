using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>The guest whose configuration is edited.</summary>
public sealed class GuestConfigTarget
{
    public required XamlRoot Root { get; init; }
    public required string Node { get; init; }
    public required GuestKind Kind { get; init; }
    public required int Vmid { get; init; }
    public required IReadOnlyDictionary<string, string> Config { get; init; }
    public bool Running { get; init; }

    public bool Qemu => Kind == GuestKind.Qemu;
    public string Get(string key, string def = "") => Config.TryGetValue(key, out var v) ? v : def;
    public string? Find(string key) => Config.TryGetValue(key, out var v) ? v : null;

    /// <summary>
    /// Records a change: an empty value, or the default, removes the option (only if it is set); an unchanged value is skipped.
    /// </summary>
    public void Set(Dictionary<string, string?> changes, string key, string? value, string? def = null)
    {
        var current = Find(key);
        if (string.IsNullOrEmpty(value) || value == def)
        {
            if (current != null) changes[key] = null;
            return;
        }
        if (value != current) changes[key] = value;
    }
}

/// <summary>Editors for every row of the guest "Hardware and options" tab, as in the Proxmox web UI.</summary>
public static class GuestConfigEditor
{
    private static readonly Regex DriveKey = new(@"^(ide|sata|scsi|virtio)(\d+)$", RegexOptions.Compiled);
    private static readonly Regex CtDiskKey = new(@"^(rootfs|mp\d+)$", RegexOptions.Compiled);
    private static readonly Regex HostName = new(@"^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$", RegexOptions.Compiled);

    /// <summary>Options shown but not changeable (as in Proxmox).</summary>
    private static string? ReadOnlyReason(GuestConfigTarget t, string key) => key switch
    {
        "unprivileged" => L.T("Тип контейнера (привилегированный или нет) задаётся только при создании. Чтобы сменить его, восстановите контейнер из резервной копии с другим значением.",
            "The container type (privileged or not) is set only at creation. To change it, restore the container from a backup with another value."),
        "lock" => L.T($"Блокировку ставит Proxmox на время операции (резервное копирование, миграция, снапшот). Если операция прервалась, снимите её на узле командой «{(t.Qemu ? "qm" : "pct")} unlock {t.Vmid}».",
            $"Proxmox sets the lock for the duration of an operation (backup, migration, snapshot). If the operation was interrupted, remove it on the node with \"{(t.Qemu ? "qm" : "pct")} unlock {t.Vmid}\"."),
        "parent" => L.T("Текущий снапшот меняется на вкладке «Снапшоты» (откат к снапшоту).", "The current snapshot changes on the Snapshots tab (rollback)."),
        _ => null,
    };

    #region Entry points

    /// <summary>Opens the editor of a row. Returns true when the configuration was changed.</summary>
    public static async Task<bool> EditAsync(GuestConfigTarget t, string key)
    {
        if (ReadOnlyReason(t, key) is { } reason)
        {
            await InfoAsync(t.Root, L.T("Параметр не изменяется", "Read-only option"), reason);
            return false;
        }

        if (t.Qemu)
        {
            switch (key)
            {
                case "#memory": return await QemuMemoryAsync(t);
                case "#cpu": return await QemuCpuAsync(t);
                case "bios":
                    return await ComboAsync(t, key, "BIOS", new[] { new Opt("", L.T("По умолчанию (SeaBIOS)", "Default (SeaBIOS)")), new Opt("seabios", "SeaBIOS"), new Opt("ovmf", "OVMF (UEFI)") },
                        hint: t.Find("efidisk0") is null ? L.T("Для OVMF нужен EFI-диск, иначе настройки UEFI (порядок загрузки, Secure Boot) не сохраняются между запусками.", "OVMF needs an EFI disk, otherwise UEFI settings (boot order, Secure Boot) are not kept between starts.") : null);
                case "vga": return await VgaAsync(t);
                case "machine": return await MachineAsync(t);
                case "scsihw":
                    return await ComboAsync(t, key, L.T("SCSI-контроллер", "SCSI controller"),
                        ScsiControllers().Prepend(new Opt("", L.T("По умолчанию (LSI 53C895A)", "Default (LSI 53C895A)"))));
                case "name": return await NameAsync(t, key);
                case "boot": return await BootOrderAsync(t);
                case "hotplug": return await HotplugAsync(t);
                case "startdate": return await StartDateAsync(t);
                case "smbios1": return await SmbiosAsync(t);
                case "agent": return await AgentAsync(t);
                case "spice_enhancements": return await SpiceAsync(t);
                case "vmstatestorage": return await VmStateStorageAsync(t);
                case "tablet" or "acpi" or "kvm": return await ToggleAsync(t, key, true);
                case "freeze" or "numa": return await ToggleAsync(t, key, false);
                case "localtime": return await LocalTimeAsync(t);
            }
            if (DriveKey.IsMatch(key) && t.Find(key) is { } drive)
                return IsCdrom(drive) ? await CdromAsync(t, key) : await QemuDiskAsync(t, key);
        }
        else
        {
            switch (key)
            {
                case "memory" or "swap": return await LxcMemoryAsync(t);
                case "cores": return await LxcCoresAsync(t);
                case "hostname": return await NameAsync(t, key);
                case "searchdomain" or "nameserver": return await NetDeviceDialog.ShowDnsAsync(t.Root, t.Node, t.Vmid, t.Config);
                case "arch":
                    return await ComboAsync(t, key, L.T("Архитектура", "Architecture"),
                        new[] { "amd64", "i386", "arm64", "armhf", "riscv32", "riscv64" }.Select(a => new Opt(a, a)), def: "amd64");
                case "console": return await ToggleAsync(t, key, true, "/dev/console");
                case "tty": return await NumberAsync(t, key, L.T("Число TTY", "TTY count"), 2, 0, 6);
                case "cmode": return await ComboAsync(t, key, L.T("Режим консоли", "Console mode"), ConsoleModes(), def: "tty");
                case "features": return await FeaturesAsync(t);
            }
            if (CtDiskKey.IsMatch(key) && t.Find(key) is not null) return await LxcDiskAsync(t, key);
        }

        switch (key)
        {
            case "onboot" or "protection": return await ToggleAsync(t, key, false);
            case "startup": return await StartupAsync(t);
            case "ostype":
                return await ComboAsync(t, key, L.T("Тип ОС", "OS type"), OsTypes(t.Kind), def: t.Qemu ? "other" : null);
            case "hookscript": return await HookscriptAsync(t);
            case "tags": return await TagsAsync(t);
        }
        if (Regex.IsMatch(key, @"^net\d+$") && t.Find(key) is not null)
            return await NetDeviceDialog.ShowAsync(t.Root, t.Node, t.Kind, t.Vmid, t.Config, key);
        if (Regex.IsMatch(key, @"^unused\d+$") && t.Find(key) is not null)
            return await UnusedDiskAsync(t, key);
        return await RawAsync(t, key);
    }

    /// <summary>What "Remove" does for a row: button text, or null when the row cannot be removed or reset.</summary>
    public static string? RemoveText(GuestConfigTarget t, string key)
    {
        if (key.StartsWith('#') || ReadOnlyReason(t, key) != null || key is "rootfs" or "hostname" or "name") return null;
        if (t.Find(key) is not { } value) return null;
        if (Regex.IsMatch(key, @"^unused\d+$")) return L.T("Удалить диск", "Remove disk");
        if (DriveKey.IsMatch(key) && !IsCdrom(value) || Regex.IsMatch(key, @"^mp\d+$")) return L.T("Отключить диск", "Detach disk");
        if (Regex.IsMatch(key, @"^(ide|sata|scsi|net|usb|hostpci|serial|parallel|audio|rng|efidisk|tpmstate)\d+$")) return L.T("Удалить", "Remove");
        return L.T("Сбросить", "Reset to default");
    }

    /// <summary>Removes a device or resets an option to its default, after a confirmation.</summary>
    public static async Task<bool> RemoveAsync(GuestConfigTarget t, string key, string label)
    {
        if (RemoveText(t, key) is not { } action || Session.Current is not { } s) return false;
        string title, text;
        var destructive = true;
        if (Regex.IsMatch(key, @"^unused\d+$"))
        {
            title = L.T("Удалить диск?", "Remove disk?");
            text = L.T($"Образ {t.Get(key)} будет удалён с хранилища вместе с данными. Отменить это нельзя.",
                $"Image {t.Get(key)} will be removed from the storage with all its data. This cannot be undone.");
        }
        else if (action == L.T("Отключить диск", "Detach disk"))
        {
            title = L.T("Отключить диск?", "Detach disk?");
            text = L.T($"Диск {key} будет отключён и станет «неиспользуемым диском». Данные останутся на хранилище; удалить их можно отдельно.",
                $"Disk {key} will be detached and become an \"unused disk\". The data stays on the storage and can be removed separately.");
        }
        else if (action == L.T("Удалить", "Remove"))
        {
            title = L.T($"Удалить «{label}»?", $"Remove \"{label}\"?");
            text = key is "efidisk0" or "tpmstate0"
                ? L.T("Устройство и его образ будут удалены. Сохранённые в нём настройки UEFI или ключи TPM пропадут.", "The device and its image will be removed. UEFI settings or TPM keys stored in it will be lost.")
                : L.T($"Устройство {key} будет удалено из конфигурации.", $"Device {key} will be removed from the configuration.");
        }
        else
        {
            title = L.T($"Сбросить «{label}»?", $"Reset \"{label}\"?");
            text = L.T("Параметр будет удалён из конфигурации, и Proxmox будет использовать значение по умолчанию.", "The option will be removed from the configuration and Proxmox will use the default value.");
            destructive = false;
        }
        if (t.Running && t.Qemu && destructive)
            text += L.T(" У работающей VM изменение может примениться только после перезапуска.", " For a running VM the change may apply only after a restart.");
        if (!await Dialogs.ConfirmAsync(t.Root, title, text, action, destructive)) return false;
        await s.Client.UpdateGuestConfigAsync(t.Node, t.Kind, t.Vmid, new Dictionary<string, string?> { [key] = null });
        return true;
    }

    #endregion

    #region Dialog plumbing

    private sealed class Form
    {
        public readonly StackPanel Panel = new() { Spacing = 10, Width = 520 };
        public readonly InfoBar Error = new() { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = false };

        public Form()
        {
            Panel.Children.Add(Error);
        }

        public T Add<T>(T element) where T : UIElement
        {
            Panel.Children.Add(element);
            return element;
        }

        public void Hint(string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["LabelTextStyle"] });
        }

        public void Fail(string text)
        {
            Error.Message = text;
            Error.IsOpen = true;
        }
    }

    /// <summary>
    /// Shows the form; on Save calls <paramref name="collect"/>, which fills the changes or returns an error text,
    /// and sends the changes. Errors stay in the dialog.
    /// </summary>
    private static async Task<bool> ShowAsync(GuestConfigTarget t, string title, Form f, Func<Dictionary<string, string?>, Task<string?>> collect,
        Func<Task>? opened = null, Func<Task<bool>>? after = null)
    {
        var s = Session.Current;
        if (s is null) return false;
        if (t.Running && t.Qemu)
            f.Hint(L.T("VM работает: часть изменений применится только после перезапуска — такие строки будут отмечены.", "The VM is running: some changes apply only after a restart; such rows will be marked."));
        var dialog = FormLayout.Dialog(title, f.Panel, L.T("Сохранить", "Save"));
        var changed = false;
        if (opened != null)
        {
            dialog.Opened += async (_, _) =>
            {
                try
                {
                    await opened();
                }
                catch (Exception ex)
                {
                    f.Fail(Dialogs.Describe(ex));
                }
            };
        }
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                f.Error.IsOpen = false;
                var changes = new Dictionary<string, string?>();
                if (await collect(changes) is { } fail)
                {
                    f.Fail(fail);
                    args.Cancel = true;
                    return;
                }
                if (changes.Count > 0)
                {
                    await s.Client.UpdateGuestConfigAsync(t.Node, t.Kind, t.Vmid, changes);
                    changed = true;
                }
                if (after != null && await after()) changed = true;
            }
            catch (Exception ex)
            {
                f.Fail(Dialogs.Describe(ex));
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await Dialogs.ShowAsync(dialog, t.Root);
        return changed;
    }

    private static async Task InfoAsync(XamlRoot root, string title, string text)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            CloseButtonText = "OK",
        };
        await Dialogs.ShowAsync(dialog, root);
    }

    private static NumberBox Number(string header, string? value, double min, double max, string? placeholder = null)
    {
        var box = FormLayout.Number(header, double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN, min, max);
        box.PlaceholderText = placeholder ?? "";
        return box;
    }

    private static string? Num(NumberBox box)
        => double.IsNaN(box.Value) ? null : box.Value.ToString(CultureInfo.InvariantCulture);

    private static CheckBox Check(string text, bool on) => new() { Content = text, IsChecked = on };

    private static string On(CheckBox box) => box.IsChecked == true ? "1" : "0";

    #endregion

    #region Option strings

    /// <summary>"a=1,b=2" → ordered dictionary. A bare first token is stored under <paramref name="firstKey"/>.</summary>
    public static Dictionary<string, string> Options(string value, string firstKey)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var first = true;
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 1)
            {
                if (first) result[firstKey] = kv[0].Trim();
                else result[kv[0].Trim()] = "";
            }
            else
            {
                result[kv[0].Trim()] = kv[1].Trim();
            }
            first = false;
        }
        return result;
    }

    /// <summary>"type[,k=v…]" for vga / machine; empty when nothing is set (the option is then removed).</summary>
    private static string WithType(string type, Dictionary<string, string> o)
    {
        var parts = new List<string>();
        if (type.Length > 0) parts.Add(type);
        parts.AddRange(o.Where(p => p.Key != "type" && p.Value.Length > 0).Select(p => $"{p.Key}={p.Value}"));
        return string.Join(',', parts);
    }

    /// <summary>Replaces some options of a device string, keeping the rest (and the bare volume) in place. Null removes an option.</summary>
    private static string Merge(string original, IReadOnlyDictionary<string, string?> set)
    {
        var result = new List<string>();
        var done = new HashSet<string>();
        foreach (var p in NetDeviceDialog.Parse(original))
        {
            if (set.TryGetValue(p.Key, out var nv))
            {
                done.Add(p.Key);
                if (nv != null) result.Add($"{p.Key}={nv}");
            }
            else
            {
                result.Add(p.Value.Length > 0 ? $"{p.Key}={p.Value}" : p.Key);
            }
        }
        result.AddRange(set.Where(p => !done.Contains(p.Key) && p.Value != null).Select(p => $"{p.Key}={p.Value}"));
        return string.Join(',', result);
    }

    /// <summary>Same options regardless of order; empty (and, if asked, "0") values count as unset.</summary>
    private static bool SameOptions(string a, string b, string firstKey, bool zeroIsUnset = true)
    {
        IEnumerable<string> Norm(Dictionary<string, string> o)
            => o.Where(p => p.Value.Length > 0 && !(zeroIsUnset && p.Value == "0")).Select(p => $"{p.Key}={p.Value}").OrderBy(x => x, StringComparer.Ordinal);
        return Norm(Options(a, firstKey)).SequenceEqual(Norm(Options(b, firstKey)));
    }

    public static bool IsCdrom(string drive)
    {
        var o = Options(drive, "file");
        return o.GetValueOrDefault("media") == "cdrom";
    }

    #endregion

    #region Lists

    public static List<Opt> OsTypes(GuestKind kind) => kind == GuestKind.Qemu
        ? new()
        {
            new("l26", LinuxL26Text()), new("l24", "Linux 2.4"),
            new("win11", "Windows 11 / 2022 / 2025"), new("win10", "Windows 10 / 2016 / 2019"), new("win8", "Windows 8.x / 2012 / 2012 R2"),
            new("win7", "Windows 7 / 2008 R2"), new("wvista", "Windows Vista / 2008"), new("wxp", "Windows XP / 2003"), new("w2k", "Windows 2000"),
            new("solaris", "Solaris"), new("other", L.T("Другая", "Other")),
        }
        : new()
        {
            new("alpine", "Alpine"), new("archlinux", "Arch Linux"), new("centos", "CentOS / Rocky / Alma"), new("debian", "Debian"),
            new("devuan", "Devuan"), new("fedora", "Fedora"), new("gentoo", "Gentoo"), new("nixos", "NixOS"), new("opensuse", "openSUSE"),
            new("ubuntu", "Ubuntu"), new("unmanaged", L.T("Не управляется", "Unmanaged")),
        };

    /// <summary>
    /// Label of the "l26" OS type. The value is the same on every server, but the newest kernel named in the
    /// PVE web UI follows the release: 4.x on PVE 5, 5.x on PVE 6 and 7, 6.x on PVE 8, 7.x on PVE 9 and later.
    /// </summary>
    public static string LinuxL26Text(string? pveVersion = null) => $"Linux {LinuxKernelText(pveVersion)}";

    /// <summary>"7.x – 2.6": the kernel range of "l26" for this server's PVE version.</summary>
    public static string LinuxKernelText(string? pveVersion = null)
    {
        pveVersion ??= Session.Current?.Version?.Version;
        var major = int.TryParse(pveVersion?.Split('.', '-')[0], out var m) ? m : 9;
        var newest = major switch { <= 5 => "4.x", <= 7 => "5.x", 8 => "6.x", _ => "7.x" };
        return $"{newest} – 2.6";
    }

    public static string OsText(GuestKind kind, string value) => OsTypes(kind).FirstOrDefault(o => o.Value == value)?.Text ?? value;

    public static List<Opt> VgaTypes() => new()
    {
        new("std", L.T("Стандартный VGA", "Standard VGA")), new("virtio", "VirtIO-GPU"), new("virtio-gl", "VirGL GPU"),
        new("qxl", "SPICE"), new("qxl2", L.T("SPICE, два монитора", "SPICE dual monitor")), new("qxl3", L.T("SPICE, три монитора", "SPICE three monitors")),
        new("qxl4", L.T("SPICE, четыре монитора", "SPICE four monitors")), new("vmware", L.T("Совместимый с VMware", "VMware compatible")),
        new("cirrus", "Cirrus Logic GD5446"),
        new("serial0", L.T("Последовательный терминал 0", "Serial terminal 0")), new("serial1", L.T("Последовательный терминал 1", "Serial terminal 1")),
        new("serial2", L.T("Последовательный терминал 2", "Serial terminal 2")), new("serial3", L.T("Последовательный терминал 3", "Serial terminal 3")),
        new("none", L.T("Нет", "None")),
    };

    public static List<Opt> ScsiControllers() => new()
    {
        new("lsi", "LSI 53C895A"), new("lsi53c810", "LSI 53C810"), new("virtio-scsi-pci", "VirtIO SCSI"),
        new("virtio-scsi-single", "VirtIO SCSI single"), new("megasas", "MegaRAID SAS 8708EM2"), new("pvscsi", "VMware PVSCSI"),
    };

    public static List<Opt> HotplugItems() => new()
    {
        new("disk", L.T("Диск", "Disk")), new("network", L.T("Сеть", "Network")), new("usb", "USB"),
        new("memory", L.T("Память", "Memory")), new("cpu", "CPU"), new("cloudinit", "Cloud-Init"),
    };

    public static List<Opt> ConsoleModes() => new()
    {
        new("tty", "/dev/tty[N]"), new("console", "/dev/console"), new("shell", L.T("Оболочка (shell)", "Shell")),
    };

    public static List<Opt> CacheModes() => new()
    {
        new("", L.T("По умолчанию (без кэша)", "Default (No cache)")), new("directsync", "Direct sync"), new("writethrough", "Write through"),
        new("writeback", "Write back"), new("unsafe", L.T("Write back (небезопасно)", "Write back (unsafe)")), new("none", L.T("Без кэша", "No cache")),
    };

    #endregion

    #region Simple options

    private static async Task<bool> ToggleAsync(GuestConfigTarget t, string key, bool def, string? title = null)
    {
        var label = title ?? key switch
        {
            "onboot" => L.T("Запускать при загрузке узла", "Start at boot"),
            "protection" => L.T("Защита от удаления", "Protection"),
            "tablet" => L.T("Указатель-планшет", "Use tablet for pointer"),
            "acpi" => L.T("Поддержка ACPI", "ACPI support"),
            "kvm" => L.T("Аппаратная виртуализация KVM", "KVM hardware virtualization"),
            "freeze" => L.T("Заморозить CPU при запуске", "Freeze CPU at startup"),
            "numa" => "NUMA",
            _ => key,
        };
        var f = new Form();
        var current = t.Find(key) is { } v ? v == "1" : def;
        var toggle = f.Add(new ToggleSwitch { Header = label, IsOn = current });
        f.Hint(key switch
        {
            "protection" => L.T("Защищённую гостевую систему и её диски нельзя удалить.", "A protected guest and its disks cannot be removed."),
            "tablet" => L.T("Абсолютное позиционирование мыши в консоли VNC. Выключите для серверов без графики, чтобы сэкономить CPU.", "Absolute mouse positioning in the VNC console. Turn it off for headless servers to save CPU."),
            "kvm" => L.T("Без KVM VM работает в режиме эмуляции и намного медленнее.", "Without KVM the VM runs emulated and much slower."),
            "freeze" => L.T("VM запустится остановленной; продолжить выполнение можно кнопкой «Продолжить».", "The VM starts paused; resume it with the Resume button."),
            _ => null,
        });
        return await ShowAsync(t, label, f, ch =>
        {
            t.Set(ch, key, toggle.IsOn ? "1" : "0", def ? "1" : "0");
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> LocalTimeAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var box = f.Add(FormLayout.Combo(L.T("Локальное время в RTC", "Use local time for RTC"), new[]
        {
            new Opt("", L.T("По умолчанию (включено для Windows)", "Default (enabled for Windows)")), new Opt("1", L.T("Да", "Yes")), new Opt("0", L.T("Нет", "No")),
        }, t.Find("localtime") ?? ""));
        return await ShowAsync(t, L.T("Локальное время в RTC", "Use local time for RTC"), f, ch =>
        {
            t.Set(ch, "localtime", FormLayout.Value(box));
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> ComboAsync(GuestConfigTarget t, string key, string label, IEnumerable<Opt> options, string? def = null, string? hint = null)
    {
        var f = new Form();
        var list = options.ToList();
        var current = t.Find(key) ?? def ?? "";
        if (current.Length > 0 && list.All(o => o.Value != current)) list.Add(new Opt(current, current));
        var box = f.Add(FormLayout.Combo(label, list, current));
        f.Hint(hint);
        return await ShowAsync(t, label, f, ch =>
        {
            t.Set(ch, key, FormLayout.Value(box), def);
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> NumberAsync(GuestConfigTarget t, string key, string label, double def, double min, double max)
    {
        var f = new Form();
        var box = f.Add(Number(label, t.Find(key) ?? def.ToString(CultureInfo.InvariantCulture), min, max));
        return await ShowAsync(t, label, f, ch =>
        {
            t.Set(ch, key, FormLayout.Int(box), def.ToString(CultureInfo.InvariantCulture));
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> NameAsync(GuestConfigTarget t, string key)
    {
        var f = new Form();
        var label = t.Qemu ? L.T("Имя", "Name") : L.T("Имя хоста", "Hostname");
        var box = f.Add(new TextBox { Header = label, Text = t.Get(key) });
        if (!t.Qemu) f.Hint(L.T("Имя хоста внутри контейнера изменится при следующем запуске.", "The hostname inside the container changes on the next start."));
        return await ShowAsync(t, label, f, ch =>
        {
            var v = box.Text.Trim();
            if (v.Length > 0 && !HostName.IsMatch(v))
                return Task.FromResult<string?>(L.T("Допустимы латинские буквы, цифры, точка и дефис; имя не может начинаться или заканчиваться точкой или дефисом.", "Use Latin letters, digits, dots and hyphens; the name cannot start or end with a dot or hyphen."));
            t.Set(ch, key, v);
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> TagsAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var current = string.Join(' ', t.Get("tags").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries));
        var box = f.Add(new TextBox { Header = L.T("Теги через пробел", "Tags, space separated"), Text = current, PlaceholderText = "web prod" });
        f.Hint(L.T("Допустимы латинские буквы, цифры и символы - _ + .", "Use Latin letters, digits and - _ + ."));
        return await ShowAsync(t, L.T("Теги", "Tags"), f, ch =>
        {
            var tags = box.Text.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            if (tags.FirstOrDefault(x => !Regex.IsMatch(x, @"^[A-Za-z0-9_+.][A-Za-z0-9_+.\-]*$")) is { } bad)
                return Task.FromResult<string?>(L.T($"Недопустимый тег «{bad}».", $"Invalid tag \"{bad}\"."));
            t.Set(ch, "tags", string.Join(';', tags));
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> StartupAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var o = Options(t.Get("startup"), "order");
        var order = f.Add(Number(L.T("Порядок запуска (пусто — любой)", "Start/Shutdown order (empty = any)"), o.GetValueOrDefault("order"), 0, 100000));
        var up = Number(L.T("Задержка запуска, с", "Startup delay, s"), o.GetValueOrDefault("up"), 0, 100000, L.T("по умолчанию", "default"));
        var down = Number(L.T("Тайм-аут остановки, с", "Shutdown timeout, s"), o.GetValueOrDefault("down"), 0, 100000, L.T("по умолчанию", "default"));
        f.Add(FormLayout.Row(up, down));
        f.Hint(L.T("Гостевые системы запускаются по возрастанию порядка и останавливаются в обратном. Задержка — пауза перед запуском следующей.",
            "Guests start in ascending order and shut down in reverse order. The delay is the pause before the next guest starts."));
        return await ShowAsync(t, L.T("Порядок запуска и остановки", "Start/Shutdown order"), f, ch =>
        {
            var parts = new List<string>();
            if (FormLayout.Int(order) is { } a) parts.Add($"order={a}");
            if (FormLayout.Int(up) is { } b) parts.Add($"up={b}");
            if (FormLayout.Int(down) is { } c) parts.Add($"down={c}");
            t.Set(ch, "startup", string.Join(',', parts));
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> HookscriptAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var current = t.Get("hookscript");
        var box = f.Add(FormLayout.Combo(L.T("Скрипт (хранилище с типом «Сниппеты»)", "Script (storage with the Snippets content type)"),
            new[] { new Opt("", L.T("Нет", "None")) }, current, editable: true));
        if (current.Length > 0) box.Text = current;
        f.Hint(L.T("Скрипт вызывается при запуске и остановке гостевой системы. Пример значения: local:snippets/hook.pl", "The script runs when the guest starts and stops. Example: local:snippets/hook.pl"));
        return await ShowAsync(t, L.T("Hook-скрипт", "Hookscript"), f, ch =>
        {
            t.Set(ch, "hookscript", FormLayout.Value(box));
            return Task.FromResult<string?>(null);
        }, opened: async () =>
        {
            var s = Session.Current!;
            var list = new List<Opt> { new("", L.T("Нет", "None")) };
            foreach (var st in await s.Client.GetNodeStoragesAsync(t.Node, "snippets"))
            {
                if (!st.Active) continue;
                var items = await s.Client.GetStorageContentAsync(t.Node, st.Storage, "snippets");
                list.AddRange(items.Select(i => new Opt(i.VolId, i.VolId)));
            }
            if (current.Length > 0 && list.All(o => o.Value != current)) list.Add(new Opt(current, current));
            FormLayout.SetOptions(box, list, current);
        });
    }

    /// <summary>Fallback for options without a dedicated editor: the raw value.</summary>
    private static async Task<bool> RawAsync(GuestConfigTarget t, string key)
    {
        var f = new Form();
        var box = f.Add(new TextBox { Header = key, Text = t.Get(key), TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["MonoFontFamily"] });
        f.Hint(L.T("Значение в формате конфигурации Proxmox. Пустое значение удаляет параметр. Проверьте формат в документации, иначе Proxmox вернёт ошибку.",
            "The value in Proxmox configuration format. An empty value removes the option. Check the format in the documentation, otherwise Proxmox returns an error."));
        return await ShowAsync(t, GuestConfigLayout.LabelFor(key, t.Find(key)), f, ch =>
        {
            t.Set(ch, key, box.Text.Trim());
            return Task.FromResult<string?>(null);
        });
    }

    #endregion

    #region VM hardware

    private static async Task<bool> QemuMemoryAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var memValue = double.TryParse(t.Get("memory", "512"), NumberStyles.Float, CultureInfo.InvariantCulture, out var mv) ? mv : 512;
        var memory = Number(L.T("Память, МиБ", "Memory, MiB"), memValue.ToString(CultureInfo.InvariantCulture), 16, 64 * 1024 * 1024);
        memory.SmallChange = 256;
        memory.LargeChange = 1024;
        var balloonValue = t.Find("balloon");
        var ballooning = Check(L.T("Ballooning — VM может возвращать неиспользуемую память узлу", "Ballooning device — the VM can return unused memory to the host"), balloonValue != "0");
        var min = Number(L.T("Минимум памяти, МиБ", "Minimum memory, MiB"), balloonValue is null or "0" ? memValue.ToString(CultureInfo.InvariantCulture) : balloonValue, 0, 64 * 1024 * 1024);
        min.SmallChange = 256;
        f.Add(memory);
        f.Add(ballooning);
        f.Add(min);
        min.IsEnabled = ballooning.IsChecked == true;
        // Without an explicit minimum it equals the memory: keep following it until the user sets it.
        memory.ValueChanged += (_, args) =>
        {
            if (!double.IsNaN(args.OldValue) && min.Value == args.OldValue && !double.IsNaN(args.NewValue)) min.Value = args.NewValue;
        };
        ballooning.Checked += (_, _) => min.IsEnabled = true;
        ballooning.Unchecked += (_, _) => min.IsEnabled = false;
        f.Hint(L.T("Если минимум меньше памяти, узел при нехватке ОЗУ забирает у VM память вплоть до минимума (нужен драйвер balloon в гостевой ОС).",
            "If the minimum is below the memory, the host reclaims memory down to the minimum when it runs low (needs the balloon driver in the guest)."));
        return await ShowAsync(t, L.T("Память", "Memory"), f, ch =>
        {
            if (FormLayout.Int(memory) is not { } mem) return Task.FromResult<string?>(L.T("Укажите объём памяти.", "Enter the memory size."));
            t.Set(ch, "memory", mem);
            if (ballooning.IsChecked != true)
            {
                t.Set(ch, "balloon", "0", def: null);
            }
            else
            {
                var m = FormLayout.Int(min);
                if (m != null && long.Parse(m, CultureInfo.InvariantCulture) > long.Parse(mem, CultureInfo.InvariantCulture))
                    return Task.FromResult<string?>(L.T("Минимум не может быть больше объёма памяти.", "The minimum cannot exceed the memory."));
                t.Set(ch, "balloon", m == mem ? null : m);
            }
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> QemuCpuAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var sockets = Number(L.T("Сокеты", "Sockets"), t.Get("sockets", "1"), 1, 64);
        var cores = Number(L.T("Ядра на сокет", "Cores per socket"), t.Get("cores", "1"), 1, 1024);
        f.Add(FormLayout.Row(sockets, cores));
        var currentType = t.Find("cpu") is { } cpu ? CpuModels.TypeOf(cpu) : "kvm64";
        var type = f.Add(FormLayout.Combo(L.T("Тип процессора", "CPU type"), CpuModels.Builtin(), currentType, editable: true));
        if (type.SelectedItem is Opt o && o.Value != currentType) type.Text = currentType;
        var vcpus = Number(L.T("vCPU при запуске", "VCPUs at startup"), t.Find("vcpus"), 1, 4096, L.T("все", "all"));
        var limit = Number(L.T("Лимит CPU", "CPU limit"), t.Find("cpulimit"), 0, 128, L.T("без лимита", "unlimited"));
        limit.SmallChange = 0.5;
        var units = Number(L.T("Вес CPU", "CPU units"), t.Find("cpuunits"), 1, 10000, "100");
        f.Add(FormLayout.Row(vcpus, limit, units));
        var affinity = f.Add(new TextBox { Header = L.T("Привязка к ядрам узла", "CPU affinity"), Text = t.Get("affinity"), PlaceholderText = "0-3,8" });
        var numa = f.Add(Check(L.T("Включить NUMA", "Enable NUMA"), t.Get("numa") == "1"));
        var total = f.Add(new TextBlock { Style = (Style)Application.Current.Resources["LabelTextStyle"] });
        void Total()
        {
            var n = (double.IsNaN(sockets.Value) ? 1 : sockets.Value) * (double.IsNaN(cores.Value) ? 1 : cores.Value);
            total.Text = L.T($"Всего ядер: {n:0}", $"Total cores: {n:0}");
        }
        sockets.ValueChanged += (_, _) => Total();
        cores.ValueChanged += (_, _) => Total();
        Total();
        return await ShowAsync(t, L.T("Процессоры", "Processors"), f, ch =>
        {
            t.Set(ch, "sockets", FormLayout.Int(sockets), "1");
            t.Set(ch, "cores", FormLayout.Int(cores), "1");
            var newType = FormLayout.Value(type);
            if (newType.Length > 0 && newType != currentType) ch["cpu"] = CpuModels.WithType(t.Find("cpu"), newType);
            t.Set(ch, "vcpus", FormLayout.Int(vcpus));
            var l = Num(limit);
            t.Set(ch, "cpulimit", l is "0" ? null : l);
            t.Set(ch, "cpuunits", FormLayout.Int(units));
            t.Set(ch, "affinity", affinity.Text.Trim());
            t.Set(ch, "numa", On(numa), "0");
            return Task.FromResult<string?>(null);
        }, opened: async () =>
        {
            var list = await CpuModels.LoadAsync(Session.Current!.Client, t.Node);
            if (list.All(x => x.Value != currentType)) list.Insert(0, new Opt(currentType, currentType));
            FormLayout.SetOptions(type, list, currentType);
        });
    }

    private static async Task<bool> VgaAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var o = Options(t.Get("vga"), "type");
        var types = VgaTypes().Prepend(new Opt("", L.T("По умолчанию", "Default"))).ToList();
        var type = f.Add(FormLayout.Combo(L.T("Видеокарта", "Graphic card"), types, o.GetValueOrDefault("type", "")));
        var memory = f.Add(Number(L.T("Видеопамять, МиБ", "Memory, MiB"), o.GetValueOrDefault("memory"), 4, 512, L.T("по умолчанию", "default")));
        f.Hint(L.T("Для SPICE подключайтесь клиентом virt-viewer. «Последовательный терминал» отключает графику — консоль работает через xterm.js.",
            "Use virt-viewer for SPICE. \"Serial terminal\" disables graphics; the console uses xterm.js."));
        return await ShowAsync(t, L.T("Дисплей", "Display"), f, ch =>
        {
            o["memory"] = FormLayout.Int(memory) ?? "";
            t.Set(ch, "vga", WithType(FormLayout.Value(type), o));
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> MachineAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var o = Options(t.Get("machine"), "type");
        var current = o.GetValueOrDefault("type", "");
        var list = new List<Opt> { new("", L.T("По умолчанию (i440fx)", "Default (i440fx)")), new("q35", "q35") };
        if (current.Length > 0 && list.All(x => x.Value != current)) list.Add(new Opt(current, current));
        var box = f.Add(FormLayout.Combo(L.T("Тип машины", "Machine"), list, current, editable: true));
        var viommu = f.Add(FormLayout.Combo("vIOMMU", new[] { new Opt("", L.T("Нет", "None")), new Opt("intel", "Intel (AMD Compatible)"), new Opt("virtio", "VirtIO") }, o.GetValueOrDefault("viommu", "")));
        f.Hint(L.T("Можно указать конкретную версию, например pc-q35-9.0. Смена типа машины у установленной Windows может потребовать повторной активации.",
            "You can enter a specific version, e.g. pc-q35-9.0. Changing the machine type of an installed Windows may require reactivation."));
        return await ShowAsync(t, L.T("Тип машины", "Machine"), f, ch =>
        {
            o["viommu"] = FormLayout.Value(viommu);
            t.Set(ch, "machine", WithType(FormLayout.Value(box), o));
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> QemuDiskAsync(GuestConfigTarget t, string key)
    {
        var f = new Form();
        var value = t.Get(key);
        var o = Options(value, "file");
        var bus = DriveKey.Match(key).Groups[1].Value;
        f.Add(new TextBlock { Text = L.T($"Образ: {o.GetValueOrDefault("file")}    Размер: {o.GetValueOrDefault("size", "?")}", $"Image: {o.GetValueOrDefault("file")}    Size: {o.GetValueOrDefault("size", "?")}"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        var cache = FormLayout.Combo(L.T("Кэш", "Cache"), CacheModes(), o.GetValueOrDefault("cache", ""));
        var grow = Number(L.T("Увеличить на, ГиБ", "Grow by, GiB"), null, 0, 1_000_000, "0");
        f.Add(FormLayout.Row(cache, grow));
        var discard = Check("Discard", o.GetValueOrDefault("discard") == "on");
        var ssd = Check(L.T("Эмуляция SSD", "SSD emulation"), o.GetValueOrDefault("ssd") == "1");
        var iothread = Check("IO thread", o.GetValueOrDefault("iothread") == "1");
        var ro = Check(L.T("Только чтение", "Read-only"), o.GetValueOrDefault("ro") == "1");
        var backup = Check(L.T("Включать в резервную копию", "Backup"), o.GetValueOrDefault("backup") != "0");
        var replicate = Check(L.T("Реплицировать", "Replicate"), o.GetValueOrDefault("replicate") != "0");
        f.Add(FormLayout.Row(discard, bus == "virtio" ? new Grid() : ssd));
        f.Add(FormLayout.Row(bus is "scsi" or "virtio" ? iothread : new Grid(), bus is "scsi" or "virtio" ? ro : new Grid()));
        f.Add(FormLayout.Row(backup, replicate));
        f.Hint(L.T("Размер можно только увеличить; уменьшать диск Proxmox не умеет. После увеличения расширьте раздел и файловую систему внутри гостевой ОС.",
            "A disk can only grow; Proxmox cannot shrink it. After growing, extend the partition and file system inside the guest."));
        return await ShowAsync(t, GuestConfigLayout.LabelFor(key, value), f, ch =>
        {
            var set = new Dictionary<string, string?>
            {
                ["cache"] = FormLayout.Value(cache) is { Length: > 0 } c ? c : null,
                ["discard"] = discard.IsChecked == true ? "on" : null,
                ["backup"] = backup.IsChecked == true ? null : "0",
                ["replicate"] = replicate.IsChecked == true ? null : "0",
            };
            if (bus != "virtio") set["ssd"] = ssd.IsChecked == true ? "1" : null;
            if (bus is "scsi" or "virtio")
            {
                set["iothread"] = iothread.IsChecked == true ? "1" : null;
                set["ro"] = ro.IsChecked == true ? "1" : null;
            }
            var merged = Merge(value, set);
            if (merged != value) ch[key] = merged;
            return Task.FromResult<string?>(null);
        }, after: () => GrowAsync(t, key, grow));
    }

    private static async Task<bool> CdromAsync(GuestConfigTarget t, string key)
    {
        var f = new Form();
        var value = t.Get(key);
        var o = Options(value, "file");
        var file = o.GetValueOrDefault("file", "none");
        var mode = f.Add(new RadioButtons { Header = L.T("Носитель", "Media") });
        mode.Items.Add(L.T("Образ ISO", "ISO image"));
        mode.Items.Add(L.T("Физический привод узла", "Use physical CD/DVD drive"));
        mode.Items.Add(L.T("Без носителя", "Do not use any media"));
        mode.SelectedIndex = file == "cdrom" ? 1 : file == "none" ? 2 : 0;
        var storage = FormLayout.Combo(L.T("Хранилище", "Storage"));
        var image = FormLayout.Combo(L.T("Образ ISO", "ISO image"));
        f.Add(FormLayout.Row(storage, image));
        void Sync() => storage.IsEnabled = image.IsEnabled = mode.SelectedIndex == 0;
        mode.SelectionChanged += (_, _) => Sync();
        Sync();
        var currentStorage = file.Contains(':') ? file[..file.IndexOf(':')] : null;

        async Task LoadImagesAsync()
        {
            var st = FormLayout.Value(storage);
            if (st.Length == 0) return;
            var items = await Session.Current!.Client.GetStorageContentAsync(t.Node, st, "iso");
            var list = items.OrderBy(i => i.VolId, StringComparer.OrdinalIgnoreCase)
                .Select(i => new Opt(i.VolId, i.VolId.Contains('/') ? i.VolId[(i.VolId.IndexOf('/') + 1)..] : i.VolId)).ToList();
            if (file.Contains(':') && st == currentStorage && list.All(i => i.Value != file)) list.Insert(0, new Opt(file, file));
            FormLayout.SetOptions(image, list, file);
        }
        storage.SelectionChanged += async (_, _) =>
        {
            try
            {
                await LoadImagesAsync();
            }
            catch (Exception ex)
            {
                f.Fail(Dialogs.Describe(ex));
            }
        };

        return await ShowAsync(t, GuestConfigLayout.LabelFor(key, value), f, ch =>
        {
            string media;
            if (mode.SelectedIndex == 0)
            {
                media = FormLayout.Value(image);
                if (media.Length == 0) return Task.FromResult<string?>(L.T("Выберите образ ISO.", "Select an ISO image."));
            }
            else
            {
                media = mode.SelectedIndex == 1 ? "cdrom" : "none";
            }
            var rest = o.Where(p => p.Key != "file" && p.Key != "size").Select(p => p.Value.Length > 0 ? $"{p.Key}={p.Value}" : p.Key);
            var result = string.Join(',', new[] { media }.Concat(rest));
            if (result != value) ch[key] = result;
            return Task.FromResult<string?>(null);
        }, opened: async () =>
        {
            var list = (await Session.Current!.Client.GetNodeStoragesAsync(t.Node, "iso"))
                .Where(s => s.Active && s.Enabled).OrderBy(s => s.Storage, StringComparer.Ordinal).Select(s => new Opt(s.Storage, s.Storage)).ToList();
            FormLayout.SetOptions(storage, list, currentStorage);
            await LoadImagesAsync();
        });
    }

    #endregion

    #region VM options

    private static async Task<bool> BootOrderAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var devices = t.Config.Keys
            .Where(k => DriveKey.IsMatch(k) || Regex.IsMatch(k, @"^(net|hostpci|usb)\d+$"))
            .OrderBy(k => Regex.Match(k, @"^[a-z]+").Value switch { "ide" => 0, "sata" => 1, "scsi" => 2, "virtio" => 3, "net" => 4, "hostpci" => 5, _ => 6 })
            .ThenBy(k => int.Parse(Regex.Match(k, @"\d+$").Value, CultureInfo.InvariantCulture))
            .ToList();
        var order = Options(t.Get("boot"), "legacy").GetValueOrDefault("order")?.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (order is null)
        {
            // Not set or legacy: Proxmox boots from the boot disk, then CD-ROM, then the network.
            var disks = devices.Where(d => DriveKey.IsMatch(d) && !IsCdrom(t.Get(d))).ToList();
            var cds = devices.Where(d => DriveKey.IsMatch(d) && IsCdrom(t.Get(d))).ToList();
            var bootdisk = t.Find("bootdisk");
            order = (bootdisk != null && disks.Contains(bootdisk) ? new List<string> { bootdisk } : disks.Take(1).ToList())
                .Concat(cds).Concat(devices.Where(d => d.StartsWith("net", StringComparison.Ordinal)).Take(1)).ToList();
        }

        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 260, CanReorderItems = true, AllowDrop = true, CanDragItems = true, BorderThickness = new Thickness(1) };
        list.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        foreach (var d in order.Where(devices.Contains).Concat(devices.Where(d => !order.Contains(d))))
        {
            list.Items.Add(new CheckBox
            {
                Tag = d,
                IsChecked = order.Contains(d),
                Content = $"{d}: {Shorten(t.Get(d))}",
            });
        }
        void Move(int delta)
        {
            var i = list.SelectedIndex;
            var j = i + delta;
            if (i < 0 || j < 0 || j >= list.Items.Count) return;
            var item = list.Items[i];
            list.Items.RemoveAt(i);
            list.Items.Insert(j, item);
            list.SelectedIndex = j;
        }
        var upButton = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        var downButton = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        ToolTipService.SetToolTip(upButton, L.T("Выше", "Move up"));
        ToolTipService.SetToolTip(downButton, L.T("Ниже", "Move down"));
        upButton.Click += (_, _) => Move(-1);
        downButton.Click += (_, _) => Move(1);
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var buttons = new StackPanel { Spacing = 8 };
        buttons.Children.Add(upButton);
        buttons.Children.Add(downButton);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(list);
        grid.Children.Add(buttons);
        f.Add(grid);
        f.Hint(L.T("Отметьте устройства, с которых можно загружаться, и расставьте их по порядку (перетаскиванием или стрелками).",
            "Check the devices to boot from and put them in order (drag them or use the arrows)."));

        return await ShowAsync(t, L.T("Порядок загрузки", "Boot order"), f, ch =>
        {
            var selected = list.Items.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
            var value = $"order={string.Join(';', selected)}";
            if (selected.Count == 0) value = "order=";
            if (value != t.Find("boot")) ch["boot"] = value;
            return Task.FromResult<string?>(null);
        });
    }

    private static string Shorten(string value) => value.Length > 60 ? value[..57] + "…" : value;

    private static async Task<bool> HotplugAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var current = t.Find("hotplug") switch
        {
            null or "1" => new[] { "disk", "network", "usb" },
            "0" => Array.Empty<string>(),
            var v => v.Split(',', StringSplitOptions.RemoveEmptyEntries),
        };
        var boxes = HotplugItems().Select(o => (o.Value, Box: Check(o.Text, current.Contains(o.Value)))).ToList();
        foreach (var (_, box) in boxes) f.Add(box);
        f.Hint(L.T("Для памяти и CPU гостевая ОС должна поддерживать горячее подключение, а у памяти — ещё и включённый NUMA.", "Memory and CPU hotplug need guest support; memory hotplug also needs NUMA enabled."));
        return await ShowAsync(t, L.T("Горячее подключение", "Hotplug"), f, ch =>
        {
            var on = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Value).ToList();
            var value = on.Count == 0 ? "0" : string.Join(',', on);
            var isDefault = on.Count == 3 && on.Contains("disk") && on.Contains("network") && on.Contains("usb");
            if (isDefault) t.Set(ch, "hotplug", null);
            else t.Set(ch, "hotplug", value);
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> StartDateAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var box = f.Add(new TextBox { Header = L.T("Начальная дата RTC", "RTC start date"), Text = t.Get("startdate", "now"), PlaceholderText = "now" });
        f.Hint(L.T("«now» — текущее время узла, либо дата в формате 2006-06-17 или 2006-06-17T16:01:21.", "\"now\" for the host time, or a date like 2006-06-17 or 2006-06-17T16:01:21."));
        return await ShowAsync(t, L.T("Начальная дата RTC", "RTC start date"), f, ch =>
        {
            var v = box.Text.Trim();
            if (v.Length > 0 && v != "now" && !Regex.IsMatch(v, @"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}:\d{2})?$"))
                return Task.FromResult<string?>(L.T("Неверный формат даты.", "Invalid date format."));
            t.Set(ch, "startdate", v, "now");
            return Task.FromResult<string?>(null);
        });
    }

    private static readonly string[] SmbiosFields = { "uuid", "manufacturer", "product", "version", "serial", "sku", "family" };

    /// <summary>SMBIOS type 1 fields, decoded when stored in base64.</summary>
    public static Dictionary<string, string> Smbios(string value)
    {
        var o = Options(value, "uuid");
        var b64 = o.GetValueOrDefault("base64") == "1";
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var k in SmbiosFields)
        {
            var v = o.GetValueOrDefault(k, "");
            if (b64 && k != "uuid" && v.Length > 0)
            {
                try
                {
                    v = Encoding.UTF8.GetString(Convert.FromBase64String(v));
                }
                catch (FormatException)
                {
                }
            }
            result[k] = v;
        }
        return result;
    }

    private static async Task<bool> SmbiosAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var o = Smbios(t.Get("smbios1"));
        var boxes = SmbiosFields.ToDictionary(k => k, k => new TextBox { Header = k == "uuid" ? "UUID" : k[..1].ToUpperInvariant() + k[1..], Text = o[k] });
        f.Add(boxes["uuid"]);
        f.Add(FormLayout.Row(boxes["manufacturer"], boxes["product"]));
        f.Add(FormLayout.Row(boxes["version"], boxes["serial"]));
        f.Add(FormLayout.Row(boxes["sku"], boxes["family"]));
        f.Hint(L.T("Эти значения видит гостевая ОС (например, в dmidecode). Смена UUID может сбросить активацию Windows.", "The guest OS sees these values (e.g. in dmidecode). Changing the UUID may reset Windows activation."));
        return await ShowAsync(t, L.T("Параметры SMBIOS (тип 1)", "SMBIOS settings (type1)"), f, ch =>
        {
            var parts = new List<string>();
            var uuid = boxes["uuid"].Text.Trim();
            if (uuid.Length > 0)
            {
                if (!Guid.TryParse(uuid, out _)) return Task.FromResult<string?>(L.T("Неверный UUID.", "Invalid UUID."));
                parts.Add($"uuid={uuid}");
            }
            var text = SmbiosFields.Skip(1).Where(k => boxes[k].Text.Trim().Length > 0).ToList();
            foreach (var k in text) parts.Add($"{k}={Convert.ToBase64String(Encoding.UTF8.GetBytes(boxes[k].Text.Trim()))}");
            if (text.Count > 0) parts.Add("base64=1");
            var value = string.Join(',', parts);
            if (Smbios(value).SequenceEqual(Smbios(t.Get("smbios1")))) return Task.FromResult<string?>(null);
            t.Set(ch, "smbios1", value);
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> AgentAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var o = Options(t.Get("agent", "0"), "enabled");
        var enabled = f.Add(new ToggleSwitch { Header = L.T("Использовать QEMU Guest Agent", "Use QEMU Guest Agent"), IsOn = o.GetValueOrDefault("enabled") == "1" });
        var freeze = f.Add(Check(L.T("Замораживать ФС гостя при резервном копировании", "Freeze/thaw guest filesystems on backup for consistency"), o.GetValueOrDefault("freeze-fs-on-backup") != "0"));
        var trim = f.Add(Check(L.T("Выполнять TRIM после миграции или клонирования", "Run guest-trim after a disk move or VM migration"), o.GetValueOrDefault("fstrim_cloned_disks") == "1"));
        var type = f.Add(FormLayout.Combo(L.T("Тип канала", "Type"), new[] { new Opt("", L.T("По умолчанию (VirtIO)", "Default (VirtIO)")), new Opt("virtio", "VirtIO"), new Opt("isa", "ISA") }, o.GetValueOrDefault("type", "")));
        f.Hint(L.T("Агент нужно установить и в гостевой ОС (пакет qemu-guest-agent). Изменение вступит в силу после полной остановки и запуска VM.",
            "The agent must also be installed in the guest (qemu-guest-agent package). The change applies after the VM is fully stopped and started."));
        return await ShowAsync(t, "QEMU Guest Agent", f, ch =>
        {
            var parts = new List<string> { enabled.IsOn ? "1" : "0" };
            if (freeze.IsChecked != true) parts.Add("freeze-fs-on-backup=0");
            if (trim.IsChecked == true) parts.Add("fstrim_cloned_disks=1");
            if (FormLayout.Value(type) is { Length: > 0 } tp) parts.Add($"type={tp}");
            var value = parts.Count == 1 && !enabled.IsOn ? null : string.Join(',', parts);
            if (value is null) t.Set(ch, "agent", null);
            else if (!SameOptions(value, t.Get("agent", "0"), "enabled", zeroIsUnset: false)) ch["agent"] = value;
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> SpiceAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var o = Options(t.Get("spice_enhancements"), "foldersharing");
        var folders = f.Add(Check(L.T("Общие папки", "Folder sharing"), o.GetValueOrDefault("foldersharing") == "1"));
        var video = f.Add(FormLayout.Combo(L.T("Потоковое видео", "Video streaming"), new[] { new Opt("off", L.T("Выключено", "Off")), new Opt("all", L.T("Всё", "All")), new Opt("filter", L.T("Фильтр", "Filter")) },
            o.GetValueOrDefault("videostreaming", "off")));
        f.Hint(L.T("Работает только с дисплеем SPICE и установленным в гостевой ОС spice-vdagent / spice-webdavd.", "Works only with the SPICE display and spice-vdagent / spice-webdavd in the guest."));
        return await ShowAsync(t, L.T("Улучшения SPICE", "Spice Enhancements"), f, ch =>
        {
            var parts = new List<string>();
            if (folders.IsChecked == true) parts.Add("foldersharing=1");
            if (FormLayout.Value(video) is { Length: > 0 } v && v != "off") parts.Add($"videostreaming={v}");
            t.Set(ch, "spice_enhancements", string.Join(',', parts));
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> VmStateStorageAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var current = t.Get("vmstatestorage");
        var box = f.Add(FormLayout.Combo(L.T("Хранилище", "Storage"), new[] { new Opt("", L.T("Автоматически", "Automatic")) }, current));
        f.Hint(L.T("Куда сохранять состояние памяти при гибернации и снапшотах с ОЗУ.", "Where to save the memory state on hibernation and snapshots with RAM."));
        return await ShowAsync(t, L.T("Хранилище состояния VM", "VM State storage"), f, ch =>
        {
            t.Set(ch, "vmstatestorage", FormLayout.Value(box));
            return Task.FromResult<string?>(null);
        }, opened: async () =>
        {
            var list = new List<Opt> { new("", L.T("Автоматически", "Automatic")) };
            list.AddRange((await Session.Current!.Client.GetNodeStoragesAsync(t.Node, "images"))
                .Where(s => s.Active && s.Enabled).OrderBy(s => s.Storage, StringComparer.Ordinal).Select(s => new Opt(s.Storage, s.Storage)));
            if (current.Length > 0 && list.All(o => o.Value != current)) list.Add(new Opt(current, current));
            FormLayout.SetOptions(box, list, current);
        });
    }

    #endregion

    #region CT

    private static async Task<bool> LxcMemoryAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var memory = f.Add(Number(L.T("Память, МиБ", "Memory, MiB"), t.Get("memory", "512"), 16, 64 * 1024 * 1024));
        var swap = f.Add(Number(L.T("Подкачка, МиБ", "Swap, MiB"), t.Get("swap", "512"), 0, 64 * 1024 * 1024));
        memory.SmallChange = swap.SmallChange = 256;
        f.Hint(L.T("У работающего контейнера изменения применяются сразу.", "For a running container the change applies immediately."));
        return await ShowAsync(t, L.T("Память", "Memory"), f, ch =>
        {
            if (FormLayout.Int(memory) is not { } m) return Task.FromResult<string?>(L.T("Укажите объём памяти.", "Enter the memory size."));
            t.Set(ch, "memory", m);
            t.Set(ch, "swap", FormLayout.Int(swap) ?? "0");
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> LxcCoresAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var cores = f.Add(Number(L.T("Ядра (пусто — без ограничений)", "Cores (empty = unlimited)"), t.Find("cores"), 1, 8192, L.T("без ограничений", "unlimited")));
        var limit = Number(L.T("Лимит CPU", "CPU limit"), t.Find("cpulimit"), 0, 8192, L.T("без лимита", "unlimited"));
        limit.SmallChange = 0.5;
        var units = Number(L.T("Вес CPU", "CPU units"), t.Find("cpuunits"), 0, 500000, "100");
        f.Add(FormLayout.Row(limit, units));
        f.Hint(L.T("Ядра — сколько ядер видит контейнер; лимит — сколько процессорного времени он может занять (1 = одно ядро целиком).",
            "Cores is how many cores the container sees; the limit is how much CPU time it can use (1 = one full core)."));
        return await ShowAsync(t, L.T("Ядра", "Cores"), f, ch =>
        {
            t.Set(ch, "cores", FormLayout.Int(cores));
            var l = Num(limit);
            t.Set(ch, "cpulimit", l is "0" ? null : l);
            t.Set(ch, "cpuunits", FormLayout.Int(units));
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> FeaturesAsync(GuestConfigTarget t)
    {
        var f = new Form();
        var o = Options(t.Get("features"), "nesting");
        var unprivileged = t.Get("unprivileged") == "1";
        var mounts = o.GetValueOrDefault("mount", "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var nesting = f.Add(Check(L.T("Вложенность (nesting) — нужна для systemd и Docker", "Nesting — needed for systemd and Docker"), o.GetValueOrDefault("nesting") == "1"));
        var keyctl = f.Add(Check("keyctl", o.GetValueOrDefault("keyctl") == "1"));
        var fuse = f.Add(Check("FUSE", o.GetValueOrDefault("fuse") == "1"));
        var mknod = f.Add(Check(L.T("Создание устройств (mknod)", "Create device nodes (mknod)"), o.GetValueOrDefault("mknod") == "1"));
        var nfs = Check(L.T("Монтирование NFS", "NFS mount"), mounts.Contains("nfs"));
        var cifs = Check(L.T("Монтирование SMB/CIFS", "SMB/CIFS mount"), mounts.Contains("cifs"));
        f.Add(FormLayout.Row(nfs, cifs));
        if (unprivileged)
        {
            nfs.IsEnabled = cifs.IsEnabled = false;
            f.Hint(L.T("Монтирование NFS и SMB доступно только привилегированным контейнерам.", "NFS and SMB mounts are available only to privileged containers."));
        }
        else
        {
            keyctl.IsEnabled = false;
        }
        f.Hint(L.T("Некоторые возможности может менять только root@pam. Изменения применятся после перезапуска контейнера.", "Some features can be changed only by root@pam. Changes apply after the container restarts."));
        return await ShowAsync(t, L.T("Возможности", "Features"), f, ch =>
        {
            o["nesting"] = nesting.IsChecked == true ? "1" : "";
            o["keyctl"] = keyctl.IsChecked == true ? "1" : "";
            o["fuse"] = fuse.IsChecked == true ? "1" : "";
            o["mknod"] = mknod.IsChecked == true ? "1" : "";
            var m = mounts.Where(x => x is not ("nfs" or "cifs")).ToList();
            if (nfs.IsChecked == true) m.Add("nfs");
            if (cifs.IsChecked == true) m.Add("cifs");
            o["mount"] = string.Join(';', m);
            var value = string.Join(',', o.Where(p => p.Value.Length > 0 && p.Value != "0").Select(p => $"{p.Key}={p.Value}"));
            if (!SameOptions(value, t.Get("features"), "nesting")) t.Set(ch, "features", value);
            return Task.FromResult<string?>(null);
        });
    }

    private static async Task<bool> LxcDiskAsync(GuestConfigTarget t, string key)
    {
        var f = new Form();
        var value = t.Get(key);
        var o = Options(value, "volume");
        var isRoot = key == "rootfs";
        f.Add(new TextBlock { Text = L.T($"Том: {o.GetValueOrDefault("volume")}    Размер: {o.GetValueOrDefault("size", "?")}", $"Volume: {o.GetValueOrDefault("volume")}    Size: {o.GetValueOrDefault("size", "?")}"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        var path = new TextBox { Header = L.T("Путь в контейнере", "Path"), Text = o.GetValueOrDefault("mp", ""), PlaceholderText = "/mnt/data" };
        var grow = Number(L.T("Увеличить на, ГиБ", "Grow by, GiB"), null, 0, 1_000_000, "0");
        f.Add(isRoot ? (FrameworkElement)grow : FormLayout.Row(path, grow));
        var acl = FormLayout.Combo("ACL", new[] { new Opt("", L.T("По умолчанию", "Default")), new Opt("1", L.T("Включены", "On")), new Opt("0", L.T("Выключены", "Off")) }, o.GetValueOrDefault("acl", ""));
        f.Add(acl);
        var backup = Check(L.T("Включать в резервную копию", "Backup"), isRoot || o.GetValueOrDefault("backup") == "1");
        backup.IsEnabled = !isRoot;
        var replicate = Check(L.T("Реплицировать", "Replicate"), o.GetValueOrDefault("replicate") != "0");
        var ro = Check(L.T("Только чтение", "Read-only"), o.GetValueOrDefault("ro") == "1");
        f.Add(FormLayout.Row(backup, replicate));
        if (!isRoot) f.Add(ro);
        f.Add(FormLayout.Section(L.T("Параметры монтирования", "Mount options")));
        var mountOptions = o.GetValueOrDefault("mountoptions", "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var flags = new[] { "noatime", "nodev", "nosuid", "noexec", "lazytime", "discard" }.Select(m => (m, Box: Check(m, mountOptions.Contains(m)))).ToList();
        f.Add(FormLayout.Row(flags[0].Box, flags[1].Box, flags[2].Box));
        f.Add(FormLayout.Row(flags[3].Box, flags[4].Box, flags[5].Box));
        f.Hint(L.T("Размер можно только увеличить. Файловая система расширится автоматически.", "The size can only grow. The file system grows automatically."));
        return await ShowAsync(t, GuestConfigLayout.LabelFor(key, value), f, ch =>
        {
            var set = new Dictionary<string, string?>
            {
                ["acl"] = FormLayout.Value(acl) is { Length: > 0 } a ? a : null,
                ["replicate"] = replicate.IsChecked == true ? null : "0",
                ["mountoptions"] = flags.Any(x => x.Box.IsChecked == true) ? string.Join(';', flags.Where(x => x.Box.IsChecked == true).Select(x => x.m)) : null,
            };
            if (!isRoot)
            {
                var p = path.Text.Trim();
                if (!p.StartsWith('/')) return Task.FromResult<string?>(L.T("Путь должен начинаться с /.", "The path must start with /."));
                set["mp"] = p;
                set["backup"] = backup.IsChecked == true ? "1" : null;
                set["ro"] = ro.IsChecked == true ? "1" : null;
            }
            var merged = Merge(value, set);
            if (merged != value) ch[key] = merged;
            return Task.FromResult<string?>(null);
        }, after: () => GrowAsync(t, key, grow));
    }

    #endregion

    #region Disks

    /// <summary>Grows a disk by the number in <paramref name="grow"/> (GiB) and waits for the task. Throws when it fails, so the dialog shows the error.</summary>
    private static async Task<bool> GrowAsync(GuestConfigTarget t, string key, NumberBox grow)
    {
        if (Session.Current is not { } s || double.IsNaN(grow.Value) || grow.Value <= 0) return false;
        var size = $"+{grow.Value.ToString("0.###", CultureInfo.InvariantCulture)}G";
        var upid = await s.Client.ResizeGuestDiskAsync(t.Node, t.Kind, t.Vmid, key, size);
        // Started: a retry after a later error must not grow the disk twice.
        grow.Value = double.NaN;
        if (upid is null) return true;
        s.NotifyTaskStarted(upid);
        for (var i = 0; i < 600; i++)
        {
            await Task.Delay(1000);
            var st = await s.Client.GetTaskStatusAsync(upid);
            if (st.IsRunning) continue;
            if (st.ExitStatus != "OK" && st.ExitStatus?.StartsWith("WARNINGS", StringComparison.Ordinal) != true)
                throw new InvalidOperationException(L.T("Не удалось увеличить диск: ", "Cannot grow the disk: ") + (st.ExitStatus ?? L.T("неизвестная ошибка", "unknown error")));
            break;
        }
        return true;
    }

    private static async Task<bool> UnusedDiskAsync(GuestConfigTarget t, string key)
    {
        var s = Session.Current;
        if (s is null) return false;
        var volume = Options(t.Get(key), "volume").GetValueOrDefault("volume", "");
        var f = new Form();
        f.Add(new TextBlock { Text = L.T($"Образ: {volume}", $"Image: {volume}"), IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap });
        ComboBox? bus = null;
        TextBox? path = null;
        if (t.Qemu)
        {
            bus = f.Add(FormLayout.Combo(L.T("Подключить как", "Attach as"), new[] { new Opt("scsi", "SCSI"), new Opt("virtio", "VirtIO Block"), new Opt("sata", "SATA"), new Opt("ide", "IDE") }, "scsi"));
        }
        else
        {
            path = f.Add(new TextBox { Header = L.T("Путь в контейнере", "Path"), PlaceholderText = "/mnt/data" });
        }
        f.Hint(L.T("Неиспользуемый диск остаётся на хранилище, но не подключён к гостевой системе. Подключите его или удалите вместе с данными.",
            "An unused disk stays on the storage but is not attached to the guest. Attach it, or remove it with its data."));

        var dialog = FormLayout.Dialog(GuestConfigLayout.LabelFor(key, volume), f.Panel, L.T("Подключить", "Attach"));
        dialog.SecondaryButtonText = L.T("Удалить диск…", "Remove disk…");
        var result = 0;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                f.Error.IsOpen = false;
                string target, value;
                if (t.Qemu)
                {
                    var b = FormLayout.Value(bus!);
                    var max = b switch { "ide" => 4, "sata" => 6, "virtio" => 16, _ => 31 };
                    var n = Enumerable.Range(0, max).FirstOrDefault(i => !t.Config.ContainsKey($"{b}{i}"), -1);
                    if (n < 0)
                    {
                        f.Fail(L.T($"На шине {b.ToUpperInvariant()} нет свободных слотов.", $"No free slots on the {b.ToUpperInvariant()} bus."));
                        args.Cancel = true;
                        return;
                    }
                    target = $"{b}{n}";
                    value = volume;
                }
                else
                {
                    var p = path!.Text.Trim();
                    if (!p.StartsWith('/'))
                    {
                        f.Fail(L.T("Путь должен начинаться с /.", "The path must start with /."));
                        args.Cancel = true;
                        return;
                    }
                    target = Enumerable.Range(0, 256).Select(i => $"mp{i}").First(k => !t.Config.ContainsKey(k));
                    value = $"{volume},mp={p}";
                }
                await s.Client.UpdateGuestConfigAsync(t.Node, t.Kind, t.Vmid, new Dictionary<string, string?> { [target] = value });
                result = 1;
            }
            catch (Exception ex)
            {
                f.Fail(Dialogs.Describe(ex));
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        var answer = await Dialogs.ShowAsync(dialog, t.Root);
        if (answer == ContentDialogResult.Secondary)
            return await RemoveAsync(t, key, GuestConfigLayout.LabelFor(key, volume));
        return result == 1;
    }

    #endregion
}

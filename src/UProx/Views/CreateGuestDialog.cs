using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>Option of a combo box: value sent to the API and text shown.</summary>
public sealed record Opt(string Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>Small layout helpers for code-built dialogs.</summary>
internal static class FormLayout
{
    public static TextBlock Section(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        Margin = new Thickness(0, 10, 0, 0),
    };

    /// <summary>Puts controls side by side in equal columns.</summary>
    public static Grid Row(params FrameworkElement[] items)
    {
        var g = new Grid { ColumnSpacing = 12 };
        for (var i = 0; i < items.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(items[i], i);
            items[i].HorizontalAlignment = HorizontalAlignment.Stretch;
            g.Children.Add(items[i]);
        }
        return g;
    }

    public static ComboBox Combo(string header, IEnumerable<Opt>? items = null, string? selected = null, bool editable = false)
    {
        var list = items?.ToList() ?? new List<Opt>();
        var box = new ComboBox { Header = header, ItemsSource = list, IsEditable = editable, HorizontalAlignment = HorizontalAlignment.Stretch };
        box.SelectedItem = list.FirstOrDefault(o => o.Value == selected) ?? list.FirstOrDefault();
        return box;
    }

    public static NumberBox Number(string header, double value, double min = 0, double max = double.MaxValue) => new()
    {
        Header = header,
        Value = value,
        Minimum = min,
        Maximum = max,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    /// <summary>Selected value of a combo, or the typed text for an editable one.</summary>
    public static string Value(ComboBox box)
    {
        if (box.SelectedItem is Opt o) return o.Value;
        if (box.SelectedItem is string s) return s;
        return box.IsEditable ? (box.Text ?? "").Trim() : "";
    }

    public static void SetOptions(ComboBox box, IEnumerable<Opt> items, string? preferred = null)
    {
        var list = items.ToList();
        box.ItemsSource = list;
        box.SelectedItem = list.FirstOrDefault(o => o.Value == preferred) ?? list.FirstOrDefault();
    }

    public static string? Int(NumberBox box) => double.IsNaN(box.Value) ? null : ((long)Math.Round(box.Value)).ToString();

    public static ContentDialog Dialog(string title, UIElement content, string primary)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new ScrollViewer { Content = content, MaxHeight = 620, Padding = new Thickness(0, 0, 16, 0) },
            PrimaryButtonText = primary,
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 900.0;
        return dialog;
    }

    public static async Task<List<Opt>> BridgesAsync(string node)
    {
        var s = Session.Current!;
        var net = await s.Client.GetNodeNetworkAsync(node);
        return net.Where(n => n.Type is "bridge" or "OVSBridge").Select(n => n.Iface).OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => new Opt(n, n)).ToList();
    }
}

/// <summary>"Create VM" and "Create CT" wizards (POST /nodes/{node}/qemu|lxc).</summary>
public static class CreateGuestDialog
{
    private static readonly Regex DnsName = new(@"^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$", RegexOptions.Compiled);

    /// <param name="preferredVolume">ISO image (VM) or template (CT) to preselect, e.g. "local:iso/debian.iso".</param>
    public static async Task ShowAsync(XamlRoot root, GuestKind kind, string? preferredNode = null, string? preferredVolume = null)
    {
        var s = Session.Current;
        if (s is null) return;
        var qemu = kind == GuestKind.Qemu;
        var nodes = s.Resources.Where(r => r.Type == "node" && r.IsOnline).Select(r => r.Node!).OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (nodes.Count == 0)
        {
            await Dialogs.ConfirmAsync(root, L.T("Нет узлов", "No nodes"), L.T("Нет ни одного узла в сети.", "There is no online node."), "OK");
            return;
        }
        int nextId;
        try
        {
            nextId = await s.Client.GetNextIdAsync();
        }
        catch
        {
            nextId = 100;
        }

        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = false };
        var panel = new StackPanel { Spacing = 10, Width = 620 };
        panel.Children.Add(error);

        // General
        var nodeBox = FormLayout.Combo(L.T("Узел", "Node"), nodes.Select(n => new Opt(n, n)), preferredNode);
        var idBox = FormLayout.Number(qemu ? "VM ID" : "CT ID", nextId, 100, 999_999_999);
        var nameBox = new TextBox { Header = qemu ? L.T("Имя", "Name") : L.T("Имя хоста", "Hostname"), PlaceholderText = qemu ? "web01" : "dns" };
        var startBox = new CheckBox { Content = L.T("Запустить после создания", "Start after created") };
        panel.Children.Add(FormLayout.Section(L.T("Общее", "General")));
        panel.Children.Add(FormLayout.Row(nodeBox, idBox));
        panel.Children.Add(nameBox);

        // Shared resources
        var diskStorage = FormLayout.Combo(L.T("Хранилище", "Storage"));
        var diskSize = FormLayout.Number(L.T("Размер, ГиБ", "Size, GiB"), qemu ? 32 : 8, 1, 1_000_000);
        var cores = FormLayout.Number(L.T("Ядра", "Cores"), qemu ? 2 : 1, 1, 1024);
        var memory = FormLayout.Number(L.T("Память, МиБ", "Memory, MiB"), qemu ? 2048 : 512, 16, 64 * 1024 * 1024);
        var bridge = FormLayout.Combo(L.T("Мост", "Bridge"), editable: true);
        var vlan = FormLayout.Number(L.T("VLAN (пусто — нет)", "VLAN tag (empty = none)"), double.NaN, 1, 4094);
        var firewall = new CheckBox { Content = L.T("Брандмауэр", "Firewall"), IsChecked = true };

        // VM-only
        var isoStorage = FormLayout.Combo(L.T("Хранилище ISO", "ISO storage"));
        var isoBox = FormLayout.Combo(L.T("Образ ISO", "ISO image"));
        var osBox = FormLayout.Combo(L.T("Гостевая ОС", "Guest OS"), new[]
        {
            new Opt("l26", "Linux 6.x / 2.6"), new Opt("win11", "Windows 11 / 2022 / 2025"), new Opt("win10", "Windows 10 / 2016 / 2019"),
            new Opt("win8", "Windows 8 / 2012"), new Opt("win7", "Windows 7 / 2008 R2"), new Opt("solaris", "Solaris"), new Opt("other", L.T("Другая", "Other")),
        }, "l26");
        var biosBox = FormLayout.Combo("BIOS", new[] { new Opt("seabios", "SeaBIOS"), new Opt("ovmf", "OVMF (UEFI)") }, "seabios");
        var machineBox = FormLayout.Combo(L.T("Тип машины", "Machine"), new[] { new Opt("i440fx", "i440fx"), new Opt("q35", "q35") }, "i440fx");
        var agentBox = new CheckBox { Content = "QEMU Guest Agent", IsChecked = true };
        var busBox = FormLayout.Combo(L.T("Шина", "Bus"), new[] { new Opt("scsi", "SCSI"), new Opt("virtio", "VirtIO Block"), new Opt("sata", "SATA"), new Opt("ide", "IDE") }, "scsi");
        var sockets = FormLayout.Number(L.T("Сокеты", "Sockets"), 1, 1, 16);
        var cpuType = FormLayout.Combo(L.T("Тип процессора", "CPU type"), CpuModels.Builtin(), CpuModels.Default, editable: true);
        var model = FormLayout.Combo(L.T("Модель", "Model"), new[]
        {
            new Opt("virtio", "VirtIO (paravirtualized)"), new Opt("e1000", "Intel E1000"), new Opt("e1000e", "Intel E1000E"),
            new Opt("rtl8139", "Realtek RTL8139"), new Opt("vmxnet3", "VMware vmxnet3"),
        }, "virtio");
        var noNet = new CheckBox { Content = L.T("Без сетевого адаптера", "No network device") };

        // CT-only
        var password = new PasswordBox { Header = L.T("Пароль root", "Root password") };
        var password2 = new PasswordBox { Header = L.T("Повторите пароль", "Confirm password") };
        var sshKeys = new TextBox { Header = L.T("Открытые SSH-ключи (необязательно)", "SSH public keys (optional)"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 70 };
        var unprivileged = new CheckBox { Content = L.T("Непривилегированный контейнер", "Unprivileged container"), IsChecked = true };
        var nesting = new CheckBox { Content = L.T("Вложенность (nesting)", "Nesting"), IsChecked = true };
        var tmplStorage = FormLayout.Combo(L.T("Хранилище шаблонов", "Template storage"));
        var tmplBox = FormLayout.Combo(L.T("Шаблон", "Template"));
        var swap = FormLayout.Number(L.T("Подкачка, МиБ", "Swap, MiB"), 512, 0, 64 * 1024 * 1024);
        var ifName = new TextBox { Header = L.T("Имя интерфейса", "Interface name"), Text = "eth0" };
        var net = new CtNetFields();
        var dnsDomain = new TextBox { Header = L.T("DNS-домен (пусто — как на узле)", "DNS domain (empty = use host)") };
        var dnsServers = new TextBox { Header = L.T("DNS-серверы (пусто — как на узле)", "DNS servers (empty = use host)"), PlaceholderText = "1.1.1.1 8.8.8.8" };

        if (qemu)
        {
            panel.Children.Add(FormLayout.Section(L.T("ОС", "OS")));
            panel.Children.Add(FormLayout.Row(isoStorage, isoBox));
            panel.Children.Add(osBox);
            panel.Children.Add(FormLayout.Section(L.T("Система", "System")));
            panel.Children.Add(FormLayout.Row(biosBox, machineBox));
            panel.Children.Add(agentBox);
            panel.Children.Add(FormLayout.Section(L.T("Диск", "Disk")));
            panel.Children.Add(FormLayout.Row(busBox, diskStorage, diskSize));
            panel.Children.Add(FormLayout.Section(L.T("Процессор и память", "CPU and memory")));
            panel.Children.Add(FormLayout.Row(sockets, cores, cpuType));
            panel.Children.Add(memory);
            panel.Children.Add(FormLayout.Section(L.T("Сеть", "Network")));
            panel.Children.Add(noNet);
            panel.Children.Add(FormLayout.Row(bridge, model, vlan));
            panel.Children.Add(firewall);
        }
        else
        {
            panel.Children.Add(FormLayout.Row(password, password2));
            panel.Children.Add(sshKeys);
            panel.Children.Add(FormLayout.Row(unprivileged, nesting));
            panel.Children.Add(FormLayout.Section(L.T("Шаблон", "Template")));
            panel.Children.Add(FormLayout.Row(tmplStorage, tmplBox));
            panel.Children.Add(FormLayout.Section(L.T("Корневой диск", "Root disk")));
            panel.Children.Add(FormLayout.Row(diskStorage, diskSize));
            panel.Children.Add(FormLayout.Section(L.T("Процессор и память", "CPU and memory")));
            panel.Children.Add(FormLayout.Row(cores, memory, swap));
            panel.Children.Add(FormLayout.Section(L.T("Сеть", "Network")));
            panel.Children.Add(FormLayout.Row(ifName, bridge, vlan));
            panel.Children.Add(firewall);
            net.AddTo(panel);
            panel.Children.Add(FormLayout.Section("DNS"));
            panel.Children.Add(FormLayout.Row(dnsDomain, dnsServers));
        }
        panel.Children.Add(startBox);

        var dialog = FormLayout.Dialog(qemu ? L.T("Создать виртуальную машину", "Create Virtual Machine") : L.T("Создать контейнер LXC", "Create LXC Container"),
            panel, L.T("Создать", "Create"));

        string Node() => FormLayout.Value(nodeBox);

        void ShowError(string text)
        {
            error.Message = text;
            error.IsOpen = true;
        }

        async Task LoadNodeAsync()
        {
            var node = Node();
            if (node.Length == 0) return;
            try
            {
                async Task<List<Opt>> StoragesAsync(string content)
                    => (await s.Client.GetNodeStoragesAsync(node, content))
                        .Where(st => st.Active && st.Enabled)
                        .OrderBy(st => st.Storage, StringComparer.Ordinal)
                        .Select(st => new Opt(st.Storage, st.Avail is { } a ? $"{st.Storage} ({Fmt.Bytes(a)} {L.T("свободно", "free")})" : st.Storage))
                        .ToList();

                var disks = await StoragesAsync(qemu ? "images" : "rootdir");
                FormLayout.SetOptions(diskStorage, disks, disks.Any(d => d.Value == "local-lvm") ? "local-lvm" : null);
                var volStorage = preferredVolume?.Split(':')[0];
                if (qemu) FormLayout.SetOptions(isoStorage, await StoragesAsync("iso"), volStorage);
                else FormLayout.SetOptions(tmplStorage, await StoragesAsync("vztmpl"), volStorage);
                if (qemu)
                {
                    var current = FormLayout.Value(cpuType);
                    FormLayout.SetOptions(cpuType, await CpuModels.LoadAsync(s.Client, node), current.Length > 0 ? current : CpuModels.Default);
                }
                var bridges = await FormLayout.BridgesAsync(node);
                FormLayout.SetOptions(bridge, bridges, "vmbr0");
                error.IsOpen = false;
            }
            catch (Exception ex)
            {
                ShowError(Dialogs.Describe(ex));
            }
        }

        async Task LoadImagesAsync(ComboBox storageBox, ComboBox target, string content)
        {
            var node = Node();
            var storage = FormLayout.Value(storageBox);
            var list = new List<Opt>();
            if (qemu) list.Add(new Opt("", L.T("Без носителя", "Do not use any media")));
            if (node.Length > 0 && storage.Length > 0)
            {
                try
                {
                    var items = await s.Client.GetStorageContentAsync(node, storage, content);
                    list.AddRange(items.OrderBy(i => i.VolId, StringComparer.OrdinalIgnoreCase)
                        .Select(i => new Opt(i.VolId, i.VolId.Contains('/') ? i.VolId[(i.VolId.IndexOf('/') + 1)..] : i.VolId)));
                }
                catch (Exception ex)
                {
                    ShowError(Dialogs.Describe(ex));
                }
            }
            FormLayout.SetOptions(target, list, preferredVolume);
        }

        nodeBox.SelectionChanged += async (_, _) => await LoadNodeAsync();
        isoStorage.SelectionChanged += async (_, _) => await LoadImagesAsync(isoStorage, isoBox, "iso");
        tmplStorage.SelectionChanged += async (_, _) => await LoadImagesAsync(tmplStorage, tmplBox, "vztmpl");
        osBox.SelectionChanged += (_, _) =>
        {
            if (FormLayout.Value(osBox) == "win11")
            {
                biosBox.SelectedIndex = 1;
                machineBox.SelectedIndex = 1;
            }
        };
        noNet.Checked += (_, _) => bridge.IsEnabled = model.IsEnabled = vlan.IsEnabled = firewall.IsEnabled = false;
        noNet.Unchecked += (_, _) => bridge.IsEnabled = model.IsEnabled = vlan.IsEnabled = firewall.IsEnabled = true;

        dialog.Opened += async (_, _) =>
        {
            await LoadNodeAsync();
            if (qemu) await LoadImagesAsync(isoStorage, isoBox, "iso");
            else await LoadImagesAsync(tmplStorage, tmplBox, "vztmpl");
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                error.IsOpen = false;
                var node = Node();
                var vmid = FormLayout.Int(idBox);
                var name = nameBox.Text.Trim();
                var storage = FormLayout.Value(diskStorage);
                string? fail = null;
                if (node.Length == 0) fail = L.T("Выберите узел.", "Select a node.");
                else if (vmid is null) fail = L.T("Укажите ID.", "Enter the ID.");
                else if (!qemu && name.Length == 0) fail = L.T("Укажите имя хоста.", "Enter the hostname.");
                else if (name.Length > 0 && !DnsName.IsMatch(name)) fail = L.T("Имя может содержать только латинские буквы, цифры, точки и дефисы.", "The name may contain only letters, digits, dots and hyphens.");
                else if (storage.Length == 0) fail = L.T("Выберите хранилище для диска.", "Select a disk storage.");
                else if (!qemu && FormLayout.Value(tmplBox).Length == 0) fail = L.T("Выберите шаблон контейнера.", "Select a container template.");
                else if (!qemu && password.Password.Length == 0 && sshKeys.Text.Trim().Length == 0) fail = L.T("Задайте пароль root или SSH-ключ.", "Set a root password or an SSH key.");
                else if (!qemu && password.Password.Length is > 0 and < 5) fail = L.T("Пароль должен быть не короче 5 символов.", "The password must be at least 5 characters.");
                else if (!qemu && password.Password != password2.Password) fail = L.T("Пароли не совпадают.", "Passwords do not match.");
                else if (!qemu && net.Validate() is { } netError) fail = netError;
                if (fail != null)
                {
                    ShowError(fail);
                    args.Cancel = true;
                    return;
                }

                var p = new List<KeyValuePair<string, string>> { new("vmid", vmid!) };
                void Add(string k, string? v)
                {
                    if (!string.IsNullOrEmpty(v)) p.Add(new(k, v));
                }

                var size = FormLayout.Int(diskSize) ?? "8";
                var tag = FormLayout.Int(vlan);
                var br = FormLayout.Value(bridge);
                if (qemu)
                {
                    var bus = FormLayout.Value(busBox);
                    var ovmf = FormLayout.Value(biosBox) == "ovmf";
                    var iso = FormLayout.Value(isoBox);
                    Add("name", name);
                    Add("ostype", FormLayout.Value(osBox));
                    Add("memory", FormLayout.Int(memory));
                    Add("sockets", FormLayout.Int(sockets));
                    Add("cores", FormLayout.Int(cores));
                    Add("cpu", FormLayout.Value(cpuType));
                    Add("scsihw", "virtio-scsi-single");
                    if (ovmf)
                    {
                        Add("bios", "ovmf");
                        Add("efidisk0", $"{storage}:1,efitype=4m,pre-enrolled-keys=1");
                    }
                    if (FormLayout.Value(machineBox) == "q35") Add("machine", "q35");
                    if (FormLayout.Value(osBox) == "win11") Add("tpmstate0", $"{storage}:1,version=v2.0");
                    if (agentBox.IsChecked == true) Add("agent", "1");
                    Add($"{bus}0", $"{storage}:{size}" + (bus is "scsi" or "virtio" ? ",iothread=1" : ""));
                    Add("ide2", iso.Length > 0 ? $"{iso},media=cdrom" : "none,media=cdrom");
                    var boot = $"order={bus}0;ide2";
                    if (noNet.IsChecked != true && br.Length > 0)
                    {
                        Add("net0", $"{FormLayout.Value(model)},bridge={br}" + (firewall.IsChecked == true ? ",firewall=1" : "") + (tag != null ? $",tag={tag}" : ""));
                        boot += ";net0";
                    }
                    Add("boot", boot);
                }
                else
                {
                    Add("ostemplate", FormLayout.Value(tmplBox));
                    Add("hostname", name);
                    Add("password", password.Password);
                    Add("ssh-public-keys", sshKeys.Text.Trim());
                    Add("unprivileged", unprivileged.IsChecked == true ? "1" : "0");
                    if (nesting.IsChecked == true) Add("features", "nesting=1");
                    Add("rootfs", $"{storage}:{size}");
                    Add("cores", FormLayout.Int(cores));
                    Add("memory", FormLayout.Int(memory));
                    Add("swap", FormLayout.Int(swap) ?? "0");
                    if (br.Length > 0)
                    {
                        var parts = new List<string> { $"name={(ifName.Text.Trim().Length > 0 ? ifName.Text.Trim() : "eth0")}", $"bridge={br}" };
                        if (firewall.IsChecked == true) parts.Add("firewall=1");
                        if (tag != null) parts.Add($"tag={tag}");
                        parts.AddRange(net.Parts());
                        Add("net0", string.Join(',', parts));
                    }
                    Add("searchdomain", dnsDomain.Text.Trim());
                    Add("nameserver", dnsServers.Text.Trim());
                }
                if (startBox.IsChecked == true) Add("start", "1");

                var result = await s.Client.PostAsync($"nodes/{Uri.EscapeDataString(node)}/{(qemu ? "qemu" : "lxc")}", p);
                s.NotifyTaskStarted(result is { ValueKind: System.Text.Json.JsonValueKind.String } r ? r.GetString() : null);
            }
            catch (Exception ex)
            {
                ShowError(Dialogs.Describe(ex));
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        await Dialogs.ShowAsync(dialog, root);
    }
}

/// <summary>IPv4 / IPv6 settings of a container network device.</summary>
internal sealed class CtNetFields
{
    public readonly ComboBox Mode4 = FormLayout.Combo("IPv4", new[]
    {
        new Opt("dhcp", "DHCP"), new Opt("static", L.T("Статический", "Static")), new Opt("manual", L.T("Не настраивать", "Manual")),
    }, "dhcp");
    public readonly TextBox Ip4 = new() { Header = L.T("IPv4/CIDR", "IPv4/CIDR"), PlaceholderText = "192.168.1.50/24" };
    public readonly TextBox Gw4 = new() { Header = L.T("Шлюз IPv4", "Gateway (IPv4)"), PlaceholderText = "192.168.1.1" };
    public readonly ComboBox Mode6 = FormLayout.Combo("IPv6", new[]
    {
        new Opt("", L.T("Нет", "None")), new Opt("dhcp", "DHCPv6"), new Opt("auto", "SLAAC"), new Opt("static", L.T("Статический", "Static")), new Opt("manual", L.T("Не настраивать", "Manual")),
    }, "");
    public readonly TextBox Ip6 = new() { Header = L.T("IPv6/CIDR", "IPv6/CIDR"), PlaceholderText = "fd00::50/64" };
    public readonly TextBox Gw6 = new() { Header = L.T("Шлюз IPv6", "Gateway (IPv6)") };

    public CtNetFields()
    {
        Mode4.SelectionChanged += (_, _) => Update();
        Mode6.SelectionChanged += (_, _) => Update();
        Update();
    }

    public void AddTo(Panel panel)
    {
        panel.Children.Add(FormLayout.Row(Mode4, Ip4, Gw4));
        panel.Children.Add(FormLayout.Row(Mode6, Ip6, Gw6));
    }

    /// <summary>Fills the fields from "ip" / "gw" / "ip6" / "gw6" of an existing device.</summary>
    public void Load(IReadOnlyDictionary<string, string> o)
    {
        var ip = o.GetValueOrDefault("ip", "");
        Mode4.SelectedItem = ((List<Opt>)Mode4.ItemsSource).First(x => x.Value == (ip is "dhcp" or "manual" ? ip : ip.Length == 0 ? "manual" : "static"));
        if (ip.Contains('/')) Ip4.Text = ip;
        Gw4.Text = o.GetValueOrDefault("gw", "");
        var ip6 = o.GetValueOrDefault("ip6", "");
        Mode6.SelectedItem = ((List<Opt>)Mode6.ItemsSource).First(x => x.Value == (ip6 is "dhcp" or "auto" or "manual" or "" ? ip6 : "static"));
        if (ip6.Contains('/')) Ip6.Text = ip6;
        Gw6.Text = o.GetValueOrDefault("gw6", "");
        Update();
    }

    private void Update()
    {
        Ip4.IsEnabled = Gw4.IsEnabled = FormLayout.Value(Mode4) == "static";
        Ip6.IsEnabled = Gw6.IsEnabled = FormLayout.Value(Mode6) == "static";
    }

    public string? Validate()
    {
        if (FormLayout.Value(Mode4) == "static" && !Ip4.Text.Trim().Contains('/'))
            return L.T("Укажите IPv4-адрес с маской, например 192.168.1.50/24.", "Enter the IPv4 address with a prefix, e.g. 192.168.1.50/24.");
        if (FormLayout.Value(Mode6) == "static" && !Ip6.Text.Trim().Contains('/'))
            return L.T("Укажите IPv6-адрес с префиксом, например fd00::50/64.", "Enter the IPv6 address with a prefix, e.g. fd00::50/64.");
        return null;
    }

    /// <summary>"ip=…", "gw=…", "ip6=…", "gw6=…" parts.</summary>
    public IEnumerable<string> Parts()
    {
        var m4 = FormLayout.Value(Mode4);
        if (m4 == "static")
        {
            yield return $"ip={Ip4.Text.Trim()}";
            if (Gw4.Text.Trim().Length > 0) yield return $"gw={Gw4.Text.Trim()}";
        }
        else
        {
            yield return $"ip={m4}";
        }
        var m6 = FormLayout.Value(Mode6);
        if (m6 == "static")
        {
            yield return $"ip6={Ip6.Text.Trim()}";
            if (Gw6.Text.Trim().Length > 0) yield return $"gw6={Gw6.Text.Trim()}";
        }
        else if (m6.Length > 0)
        {
            yield return $"ip6={m6}";
        }
    }
}

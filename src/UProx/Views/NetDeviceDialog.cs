using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>Add / edit a network device (netN) of a VM or container, and container DNS.</summary>
public static class NetDeviceDialog
{
    private static readonly string[] QemuModels = { "virtio", "e1000", "e1000e", "rtl8139", "vmxnet3" };

    /// <summary>"a=1,b=2" → ordered pairs. A bare first token (VM "virtio") gets an empty value.</summary>
    public static List<KeyValuePair<string, string>> Parse(string value)
        => value.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Select(p => new KeyValuePair<string, string>(p[0].Trim(), p.Length > 1 ? p[1].Trim() : ""))
            .ToList();

    /// <summary>First free netN key.</summary>
    public static string FreeKey(IReadOnlyDictionary<string, string> config)
    {
        for (var i = 0; i < 32; i++)
        {
            if (!config.ContainsKey($"net{i}")) return $"net{i}";
        }
        return "net31";
    }

    /// <param name="key">netN to edit, or null to add a new device.</param>
    /// <returns>True when the configuration was changed.</returns>
    public static async Task<bool> ShowAsync(XamlRoot root, string node, GuestKind kind, int vmid, IReadOnlyDictionary<string, string> config, string? key)
    {
        var s = Session.Current;
        if (s is null) return false;
        var qemu = kind == GuestKind.Qemu;
        var adding = key is null;
        key ??= FreeKey(config);
        var pairs = Parse(config.GetValueOrDefault(key, ""));
        var o = pairs.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First().Value);

        // VM: the model is the first key, its value is the MAC ("virtio=BC:24:11:…").
        var curModel = qemu ? pairs.Select(p => p.Key).FirstOrDefault(QemuModels.Contains) ?? "virtio" : "";
        var curMac = qemu ? o.GetValueOrDefault(curModel, "") : o.GetValueOrDefault("hwaddr", "");

        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = false };
        var panel = new StackPanel { Spacing = 10, Width = 560 };
        panel.Children.Add(error);

        var name = new TextBox { Header = L.T("Имя интерфейса", "Name"), Text = o.GetValueOrDefault("name", adding ? $"eth{key[3..]}" : "") };
        var model = FormLayout.Combo(L.T("Модель", "Model"), new[]
        {
            new Opt("virtio", "VirtIO (paravirtualized)"), new Opt("e1000", "Intel E1000"), new Opt("e1000e", "Intel E1000E"),
            new Opt("rtl8139", "Realtek RTL8139"), new Opt("vmxnet3", "VMware vmxnet3"),
        }, curModel);
        var mac = new TextBox { Header = L.T("MAC-адрес (пусто — автоматически)", "MAC address (empty = auto)"), Text = curMac };
        var bridge = FormLayout.Combo(L.T("Мост", "Bridge"), editable: true);
        var vlan = FormLayout.Number(L.T("VLAN (пусто — нет)", "VLAN tag (empty = none)"), double.TryParse(o.GetValueOrDefault("tag"), out var t) ? t : double.NaN, 1, 4094);
        var firewall = new CheckBox { Content = L.T("Брандмауэр", "Firewall"), IsChecked = adding || o.GetValueOrDefault("firewall") == "1" };
        var linkDown = new CheckBox { Content = L.T("Отключён (link down)", "Disconnect (link down)"), IsChecked = o.GetValueOrDefault("link_down") == "1" };
        var rate = FormLayout.Number(L.T("Ограничение, МБ/с (пусто — нет)", "Rate limit, MB/s (empty = none)"),
            double.TryParse(o.GetValueOrDefault("rate"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : double.NaN, 0, 100000);
        var mtu = FormLayout.Number(L.T("MTU (пусто — как у моста)", "MTU (empty = same as bridge)"), double.TryParse(o.GetValueOrDefault("mtu"), out var m) ? m : double.NaN, 576, 65520);
        var ip = new CtNetFields();
        if (!adding && !qemu) ip.Load(o);

        if (qemu)
        {
            panel.Children.Add(FormLayout.Row(model, mac));
            panel.Children.Add(FormLayout.Row(bridge, vlan));
        }
        else
        {
            panel.Children.Add(FormLayout.Row(name, mac));
            panel.Children.Add(FormLayout.Row(bridge, vlan));
            ip.AddTo(panel);
        }
        panel.Children.Add(FormLayout.Row(rate, mtu));
        panel.Children.Add(FormLayout.Row(firewall, linkDown));
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["LabelTextStyle"],
            Text = qemu
                ? L.T("Для работающей VM изменения модели могут примениться только после перезапуска.", "For a running VM, a model change may apply only after a restart.")
                : L.T("У работающего контейнера изменения применяются сразу, сетевое соединение на интерфейсе прервётся.", "For a running container changes apply immediately; the interface will briefly go down."),
        });

        var title = adding
            ? L.T("Добавить сетевое устройство", "Add network device")
            : L.T($"Сетевое устройство {key}", $"Network device {key}");
        var dialog = FormLayout.Dialog(title, panel, adding ? L.T("Добавить", "Add") : L.T("Сохранить", "Save"));
        var changed = false;

        dialog.Opened += async (_, _) =>
        {
            try
            {
                var bridges = await FormLayout.BridgesAsync(node);
                var current = o.GetValueOrDefault("bridge", "");
                if (current.Length > 0 && bridges.All(b => b.Value != current)) bridges.Insert(0, new Opt(current, current));
                FormLayout.SetOptions(bridge, bridges, current.Length > 0 ? current : "vmbr0");
            }
            catch (Exception ex)
            {
                error.Message = Dialogs.Describe(ex);
                error.IsOpen = true;
            }
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                error.IsOpen = false;
                var br = FormLayout.Value(bridge);
                string? fail = null;
                if (br.Length == 0) fail = L.T("Выберите мост.", "Select a bridge.");
                else if (!qemu && name.Text.Trim().Length == 0) fail = L.T("Укажите имя интерфейса.", "Enter the interface name.");
                else if (!qemu && ip.Validate() is { } e) fail = e;
                if (fail != null)
                {
                    error.Message = fail;
                    error.IsOpen = true;
                    args.Cancel = true;
                    return;
                }

                // Keep options this dialog does not know about (queues, trunks, type, …).
                var managed = new HashSet<string>(QemuModels) { "name", "hwaddr", "bridge", "tag", "firewall", "link_down", "rate", "mtu", "ip", "gw", "ip6", "gw6" };
                var result = new List<string>();
                var macText = mac.Text.Trim();
                if (qemu)
                {
                    result.Add(macText.Length > 0 ? $"{FormLayout.Value(model)}={macText}" : FormLayout.Value(model));
                }
                else
                {
                    result.Add($"name={name.Text.Trim()}");
                    if (macText.Length > 0) result.Add($"hwaddr={macText}");
                }
                result.Add($"bridge={br}");
                if (FormLayout.Int(vlan) is { } tag) result.Add($"tag={tag}");
                if (firewall.IsChecked == true) result.Add("firewall=1");
                if (linkDown.IsChecked == true) result.Add("link_down=1");
                if (!double.IsNaN(rate.Value) && rate.Value > 0) result.Add($"rate={rate.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                if (FormLayout.Int(mtu) is { } mtuValue) result.Add($"mtu={mtuValue}");
                if (!qemu) result.AddRange(ip.Parts());
                result.AddRange(pairs.Where(p => !managed.Contains(p.Key)).Select(p => p.Value.Length > 0 ? $"{p.Key}={p.Value}" : p.Key));

                await s.Client.UpdateGuestConfigAsync(node, kind, vmid, new Dictionary<string, string?> { [key] = string.Join(',', result) });
                changed = true;
            }
            catch (Exception ex)
            {
                error.Message = Dialogs.Describe(ex);
                error.IsOpen = true;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        await Dialogs.ShowAsync(dialog, root);
        return changed;
    }

    /// <summary>Container DNS: searchdomain / nameserver (empty = use host settings).</summary>
    public static async Task<bool> ShowDnsAsync(XamlRoot root, string node, int vmid, IReadOnlyDictionary<string, string> config)
    {
        var s = Session.Current;
        if (s is null) return false;
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = false };
        var domain = new TextBox { Header = L.T("DNS-домен (пусто — как на узле)", "DNS domain (empty = use host)"), Text = config.GetValueOrDefault("searchdomain", "") };
        var servers = new TextBox { Header = L.T("DNS-серверы через пробел (пусто — как на узле)", "DNS servers, space separated (empty = use host)"), Text = config.GetValueOrDefault("nameserver", ""), PlaceholderText = "1.1.1.1 8.8.8.8" };
        var panel = new StackPanel { Spacing = 10, Width = 480 };
        panel.Children.Add(error);
        panel.Children.Add(domain);
        panel.Children.Add(servers);
        var dialog = FormLayout.Dialog("DNS", panel, L.T("Сохранить", "Save"));
        var changed = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                // Empty = delete the option, but only if it is set (deleting an unset key is pointless).
                var values = new Dictionary<string, string?>();
                foreach (var (k, box) in new[] { ("searchdomain", domain), ("nameserver", servers) })
                {
                    var v = box.Text.Trim();
                    if (v.Length > 0) values[k] = v;
                    else if (config.ContainsKey(k)) values[k] = null;
                }
                if (values.Count > 0) await s.Client.UpdateGuestConfigAsync(node, GuestKind.Lxc, vmid, values);
                changed = true;
            }
            catch (Exception ex)
            {
                error.Message = Dialogs.Describe(ex);
                error.IsOpen = true;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await Dialogs.ShowAsync(dialog, root);
        return changed;
    }
}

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
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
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

/// <summary>"Create VM" and "Create CT": the step-by-step wizards, as in the PVE web UI.</summary>
public static class CreateGuestDialog
{
    /// <param name="preferredVolume">ISO image (VM) or template (CT) to preselect, e.g. "local:iso/debian.iso".</param>
    public static Task ShowAsync(XamlRoot root, GuestKind kind, string? preferredNode = null, string? preferredVolume = null)
        => kind == GuestKind.Qemu
            ? CreateVmWizard.ShowAsync(root, preferredNode, preferredVolume)
            : CreateCtWizard.ShowAsync(root, preferredNode, preferredVolume);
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

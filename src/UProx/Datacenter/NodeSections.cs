using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Controls;
using UProx.Core;
using UProx.Helpers;
using UProx.Localization;
using UProx.Services;
using UProx.Views;
using static UProx.Datacenter.TableSpec;

namespace UProx.Datacenter;

/// <summary>
/// The node menu of the web UI (Search, Summary, Notes, Shell, System, Updates, Firewall, Disks, Ceph,
/// Replication, Task History, Subscription), shown as horizontal tabs on the node page.
/// </summary>
public static partial class Sections
{
    /// <summary>Key of the node shell section: the page shows its own console there.</summary>
    public const string NodeShellKey = "shell";

    public static List<Section> BuildNode(string node)
    {
        var b = $"nodes/{Seg(node)}";
        return new()
        {
            new() { Key = "search", Title = T("Поиск", "Search"), Glyph = "", Create = () => Table(Search(node)) },
            new() { Key = "summary", Title = T("Сводка", "Summary"), Glyph = "" },
            new() { Key = "notes", Title = T("Заметки", "Notes"), Glyph = "", Create = () => NodeNotes(node) },
            new() { Key = NodeShellKey, Title = "Shell", Glyph = "" },
            new()
            {
                Key = "system", Title = T("Система", "System"), Glyph = "",
                Children =
                {
                    new() { Key = "services", Title = T("Службы", "Services"), Create = () => Table(NodeServices(node)) },
                    new() { Key = "network", Title = T("Сеть", "Network"), Create = () => Table(NodeNetwork(node)) },
                    new() { Key = "certificates", Title = T("Сертификаты", "Certificates"), Create = () => Table(NodeCertificates(node)) },
                    new() { Key = "dns", Title = "DNS", Create = () => Table(NodeDns(b)) },
                    new() { Key = "hosts", Title = "Hosts", Create = () => NodeHosts(b) },
                    new() { Key = "node-options", Title = T("Параметры", "Options"), Create = () => Table(Options(NodeOptions(b))) },
                    new() { Key = "time", Title = T("Время", "Time"), Create = () => Table(NodeTime(b)) },
                    new() { Key = "syslog", Title = T("Системный журнал", "System Log"), Create = () => NodeSyslog(b) },
                },
            },
            new()
            {
                Key = "updates", Title = T("Обновления", "Updates"), Glyph = "",
                Children =
                {
                    new() { Key = "apt", Title = T("Обновления", "Updates"), Create = () => Table(NodeUpdates(node)) },
                    new() { Key = "repos", Title = T("Репозитории", "Repositories"), Create = () => Table(NodeRepositories(b)) },
                },
            },
            new()
            {
                Key = "fw", Title = T("Брандмауэр", "Firewall"), Glyph = "",
                Children =
                {
                    new() { Key = "fw-rules", Title = T("Правила", "Rules"), Create = () => Table(FirewallRules($"{b}/firewall")) },
                    new() { Key = "fw-options", Title = T("Параметры", "Options"), Create = () => Table(Options(NodeFirewallOptions(b))) },
                    new() { Key = "fw-log", Title = T("Журнал", "Log"), Create = () => LogView(async c => LinesText(await c.GetAsync<List<JsonElement>>($"{b}/firewall/log", Query(("limit", "1000"))))) },
                },
            },
            new()
            {
                Key = "disks", Title = T("Диски", "Disks"), Glyph = "",
                Children =
                {
                    new() { Key = "disk-list", Title = T("Диски", "Disks"), Create = () => Table(NodeDisks(b)) },
                    new() { Key = "lvm", Title = "LVM", Create = () => Table(NodeLvm(b)) },
                    new() { Key = "lvmthin", Title = "LVM-Thin", Create = () => Table(NodeLvmThin(b)) },
                    new() { Key = "directory", Title = T("Каталог", "Directory"), Create = () => Table(NodeDirectory(b)) },
                    new() { Key = "zfs", Title = "ZFS", Create = () => Table(NodeZfs(b)) },
                },
            },
            new()
            {
                Key = "ceph", Title = "Ceph", Glyph = "",
                Children =
                {
                    new() { Key = "ceph-status", Title = T("Статус", "Status"), Create = () => Table(Ceph($"{b}/ceph/status", CephMissing)) },
                    new() { Key = "ceph-mon", Title = T("Мониторы", "Monitor"), Create = () => Table(NodeCephMonitors(b)) },
                    new() { Key = "ceph-osd", Title = "OSD", Create = () => Table(NodeCephOsds(b)) },
                    new() { Key = "ceph-pools", Title = T("Пулы", "Pools"), Create = () => Table(NodeCephPools(b)) },
                },
            },
            new() { Key = "replication", Title = T("Репликация", "Replication"), Glyph = "", Create = () => Table(NodeReplication(b)) },
            new() { Key = "tasks", Title = T("Журнал задач", "Task History"), Glyph = "", Create = () => Table(NodeTasks(node)) },
            new() { Key = "subscription", Title = T("Подписка", "Subscription"), Glyph = "", Create = () => Table(NodeSubscription(b)) },
        };
    }

    #region Helpers

    private static IEnumerable<KeyValuePair<string, string>> Query(params (string Key, string Value)[] pairs)
        => pairs.Select(p => new KeyValuePair<string, string>(p.Key, p.Value));

    private static KeyValuePair<string, string> P(string key, string value) => new(key, value);

    /// <summary>Log lines as the API returns them: [{n, t}, …].</summary>
    private static string LinesText(IEnumerable<JsonElement> lines) => string.Join("\n", lines.Select(l => J.S(l, "t")));

    private static UIElement LogView(Func<ProxmoxClient, Task<string>> load) => new TextDocumentView(load, scrollToEnd: true);

    /// <summary>A started task: show it in the task panel right away and open its log.</summary>
    private static async Task FollowTaskAsync(XamlRoot root, JsonElement? data, string title)
    {
        if (data is { ValueKind: JsonValueKind.String } d && d.GetString() is { Length: > 0 } upid)
        {
            Session.Current?.NotifyTaskStarted(upid);
            await TaskLogDialog.ShowAsync(root, upid, title);
        }
    }

    /// <summary>Unused disks of the node for create forms (LVM, LVM-Thin, Directory, ZFS).</summary>
    private static Func<ProxmoxClient, Task<IReadOnlyList<(string, string)>>> UnusedDisks(string b)
        => async client =>
        {
            var list = await client.GetAsync<List<JsonElement>>($"{b}/disks/list", Query(("type", "unused")));
            return list.Select(d => (J.S(d, "devpath"), $"{J.S(d, "devpath")} — {J.S(d, "model")} {Fmt.Bytes(J.D(d, "size"))}".TrimEnd())).ToList();
        };

    private static Field AddStorage() => Bool("add_storage", T("Добавить как хранилище", "Add Storage"), true);

    private static UIElement NodeNotes(string node)
    {
        var path = $"nodes/{Seg(node)}/config";
        var card = new NotesCard
        {
            DialogTitle = T($"Заметки узла {node}", $"Notes of node {node}"),
            VerticalAlignment = VerticalAlignment.Top,
            Save = async text => await Session.Current!.Client.PutAsync(path, text.Length > 0
                ? new[] { P("description", text) }
                : new[] { P("delete", "description") }),
        };
        var view = new ScrollViewer { Content = card };
        view.Loaded += async (_, _) =>
        {
            try
            {
                card.SetText(J.S(await Session.Current!.Client.GetAsync<JsonElement>(path), "description"));
            }
            catch (Exception ex)
            {
                card.SetError(Dialogs.Describe(ex));
            }
        };
        return view;
    }

    #endregion

    #region System

    private static TableAction ServiceAction(string node, string action, string text, string glyph, bool confirm) => new()
    {
        Text = text,
        Glyph = glyph,
        Run = async ctx =>
        {
            var service = J.S(ctx.Row, "service");
            if (confirm && !await Dialogs.ConfirmAsync(ctx.XamlRoot, T($"{text}?", $"{text}?"),
                    T($"{text} службу {service} на узле {node}?", $"{text} service {service} on node {node}?"), text, action == "stop"))
                return;
            var upid = await ctx.Client.NodeServiceActionAsync(node, service, action);
            Session.Current?.NotifyTaskStarted(upid);
            await Task.Delay(1500);
        },
    };

    private static TableSpec NodeServices(string node) => new()
    {
        Load = ListOf($"nodes/{Seg(node)}/services", orderBy: r => J.S(r, "name")),
        Columns =
        {
            Col.F(T("Служба", "Name"), "name", 200),
            new(T("Состояние", "Status"), r => ServiceState(J.S(r, "active-state") is { Length: > 0 } a ? a : J.S(r, "state")), 120),
            Col.F(T("Автозапуск", "Unit state"), "unit-state", 120),
            Col.F(T("Описание", "Description"), "desc"),
        },
        Actions =
        {
            ServiceAction(node, "start", T("Запустить", "Start"), "", false),
            ServiceAction(node, "stop", T("Остановить", "Stop"), "", true),
            ServiceAction(node, "restart", T("Перезапустить", "Restart"), "", true),
            ServiceAction(node, "reload", T("Перечитать конфигурацию", "Reload"), "", false),
        },
    };

    private static string ServiceState(string state) => state switch
    {
        "active" or "running" => T("Работает", "Running"),
        "inactive" or "stopped" or "dead" => T("Остановлена", "Stopped"),
        "failed" => T("Сбой", "Failed"),
        _ => state,
    };

    private static string NetType(string type) => type switch
    {
        "bridge" => "Linux Bridge",
        "bond" => "Linux Bond",
        "eth" => T("Сетевая карта", "Network Device"),
        "vlan" => "Linux VLAN",
        "OVSBridge" => "OVS Bridge",
        "OVSBond" => "OVS Bond",
        "OVSPort" => "OVS Port",
        "OVSIntPort" => "OVS IntPort",
        "alias" => T("Псевдоним", "Alias"),
        _ => type,
    };

    private static List<Field> NetworkCommonFields() => new()
    {
        Text("cidr", "IPv4/CIDR", placeholder: "192.168.1.10/24"),
        Text("gateway", T("Шлюз IPv4", "Gateway (IPv4)")),
        Text("cidr6", "IPv6/CIDR"),
        Text("gateway6", T("Шлюз IPv6", "Gateway (IPv6)")),
        Bool("autostart", T("Автозапуск", "Autostart"), true),
        Text("comments", T("Комментарий", "Comment")),
    };

    private static List<Field> NetworkTypeFields(string type) => type switch
    {
        "bridge" or "OVSBridge" => new()
        {
            Text("bridge_ports", T("Порты моста", "Bridge ports"), placeholder: "enp3s0"),
            Bool("bridge_vlan_aware", T("Поддержка VLAN", "VLAN aware")),
        },
        "bond" or "OVSBond" => new()
        {
            Text("slaves", T("Подчинённые интерфейсы", "Slaves"), required: true, placeholder: "enp3s0 enp4s0"),
            Combo("bond_mode", T("Режим", "Mode"), Lookups.Pairs("balance-rr", "active-backup", "balance-xor", "broadcast", "802.3ad", "balance-tlb", "balance-alb"), def: "active-backup"),
        },
        "vlan" => new()
        {
            Text("vlan-raw-device", T("Базовый интерфейс", "VLAN raw device"), placeholder: "vmbr0"),
            new Field { Key = "vlan-id", Label = "VLAN ID", Kind = FieldKind.Number },
        },
        _ => new(),
    };

    private static FormSpec NetworkCreateForm(string node, string type, string title, string namePlaceholder) => new()
    {
        Title = title,
        MenuText = title,
        Fields = new List<Field> { Text("iface", T("Имя", "Name"), true, placeholder: namePlaceholder) }
            .Concat(NetworkTypeFields(type)).Concat(NetworkCommonFields()).ToList(),
        Submit = async ctx => await ctx.Client.PostAsync($"nodes/{Seg(node)}/network", ctx.Form.Pairs().Append(P("type", type))),
    };

    private static TableSpec NodeNetwork(string node) => new()
    {
        Load = ListOf($"nodes/{Seg(node)}/network", orderBy: r => J.S(r, "iface")),
        Columns =
        {
            Col.F(T("Имя", "Name"), "iface", 100), new(T("Тип", "Type"), r => NetType(J.S(r, "type")), 120), Col.Bool(T("Активен", "Active"), "active", 70),
            Col.Bool(T("Автозапуск", "Autostart"), "autostart", 90), Col.Bool("VLAN", "bridge_vlan_aware", 60),
            new(T("Порты", "Ports/Slaves"), r => J.S(r, "bridge_ports") is { Length: > 0 } p ? p : J.S(r, "slaves"), -1),
            Col.F(T("Режим bond", "Bond Mode"), "bond_mode", 100),
            new("CIDR", r => J.S(r, "cidr") is { Length: > 0 } c ? c : J.S(r, "address"), -2),
            Col.F(T("Шлюз", "Gateway"), "gateway", -1), Col.F(T("Комментарий", "Comment"), "comments", -1),
        },
        Create =
        {
            NetworkCreateForm(node, "bridge", T("Linux Bridge (мост)", "Linux Bridge"), "vmbr1"),
            NetworkCreateForm(node, "bond", "Linux Bond", "bond0"),
            NetworkCreateForm(node, "vlan", "Linux VLAN", "vmbr0.10"),
        },
        Edit = row => new FormSpec
        {
            Title = T($"Интерфейс {J.S(row, "iface")}", $"Interface {J.S(row, "iface")}"),
            Fields = NetworkTypeFields(J.S(row, "type")).Concat(NetworkCommonFields()).ToList(),
            // Like the web UI: send the whole interface, cleared values as "delete".
            Submit = async ctx =>
            {
                var pairs = ctx.Form.Pairs().Append(P("type", J.S(ctx.Row!.Value, "type"))).ToList();
                if (ctx.Form.Cleared.Count > 0) pairs.Add(P("delete", string.Join(',', ctx.Form.Cleared)));
                await ctx.Client.PutAsync($"nodes/{Seg(node)}/network/{Seg(J.S(ctx.Row!.Value, "iface"))}", pairs);
            },
        },
        Delete = DeleteAt(r => $"nodes/{Seg(node)}/network/{Seg(J.S(r, "iface"))}"),
        RowName = r => J.S(r, "iface"),
        Actions =
        {
            new TableAction
            {
                Text = T("Применить", "Apply Configuration"),
                Glyph = "",
                NeedsRow = false,
                Run = async ctx =>
                {
                    if (!await Dialogs.ConfirmAsync(ctx.XamlRoot, T("Применить настройки сети?", "Apply network configuration?"),
                            T($"Изменения сети узла {node} вступят в силу сразу (ifreload). Ошибка в настройках может оборвать связь с узлом.",
                                $"Network changes of node {node} take effect now (ifreload). A mistake can cut the connection to the node."),
                            T("Применить", "Apply")))
                        return;
                    await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.PutAsync($"nodes/{Seg(node)}/network"), T("Применение настроек сети", "Apply network configuration"));
                },
            },
            new TableAction
            {
                Text = T("Отменить изменения", "Revert"),
                Glyph = "",
                NeedsRow = false,
                Run = async ctx =>
                {
                    if (!await Dialogs.ConfirmAsync(ctx.XamlRoot, T("Отменить изменения?", "Revert changes?"),
                            T("Все неприменённые изменения сети будут отброшены.", "All pending network changes will be discarded."), T("Отменить изменения", "Revert")))
                        return;
                    await ctx.Client.DeleteAsync($"nodes/{Seg(node)}/network");
                },
            },
        },
        Info = T("Изменения сохраняются как ожидающие и вступают в силу кнопкой «Применить».", "Changes are saved as pending and take effect with Apply Configuration."),
    };

    private static TableSpec NodeCertificates(string node) => new()
    {
        Load = ListOf($"nodes/{Seg(node)}/certificates/info", orderBy: r => J.S(r, "filename")),
        Columns =
        {
            Col.F(T("Файл", "File"), "filename", 170), Col.F(T("Издатель", "Issuer"), "issuer", -2), Col.F(T("Субъект", "Subject"), "subject", -2),
            Col.Time(T("Действует до", "Expires"), "notafter", 150), Col.F(T("Имена (SAN)", "SAN"), "san", -2),
            Col.F(T("Отпечаток", "Fingerprint"), "fingerprint", -2),
        },
        Actions =
        {
            new TableAction
            {
                Text = T("Заказать сертификат ACME", "Order ACME Certificate"),
                Glyph = "",
                NeedsRow = false,
                Run = async ctx => await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.PostAsync($"nodes/{Seg(node)}/certificates/acme/certificate"),
                    T("Заказ сертификата ACME", "Order ACME certificate")),
            },
        },
        Info = T("Для заказа сертификата ACME нужны учётная запись ACME в датацентре и домены в «Параметрах» узла.",
            "Ordering an ACME certificate needs an ACME account in the datacenter and domains in the node Options."),
    };

    private static TableSpec NodeDns(string b) => new()
    {
        Load = async client => new TableData { Rows = { await client.GetAsync<JsonElement>($"{b}/dns") } },
        Columns = { Col.F(T("Домен поиска", "Search domain"), "search", -1), Col.F("DNS 1", "dns1", -1), Col.F("DNS 2", "dns2", -1), Col.F("DNS 3", "dns3", -1) },
        Edit = _ => new FormSpec
        {
            Title = "DNS",
            Fields = { Text("search", T("Домен поиска", "Search domain"), true), Text("dns1", "DNS 1"), Text("dns2", "DNS 2"), Text("dns3", "DNS 3") },
            // The node rewrites resolv.conf from exactly these values.
            Submit = async ctx => await ctx.Client.PutAsync($"{b}/dns", ctx.Form.Pairs()),
        },
    };

    private static UIElement NodeHosts(string b)
    {
        string? digest = null;
        return new TextDocumentView(
            async client =>
            {
                var o = await client.GetAsync<JsonElement>($"{b}/hosts");
                digest = J.S(o, "digest");
                return J.S(o, "data");
            },
            async (client, text) =>
            {
                var pairs = new List<KeyValuePair<string, string>> { P("data", text) };
                if (!string.IsNullOrEmpty(digest)) pairs.Add(P("digest", digest));
                await client.PostAsync($"{b}/hosts", pairs);
            },
            info: T("Файл /etc/hosts узла.", "The node's /etc/hosts file."));
    }

    private static OptionsSpec NodeOptions(string b) => new()
    {
        Path = $"{b}/config",
        Hidden = { "description", "digest" },
        Known = { "wakeonlan", "startall-onboot-delay", "ballooning-target", "acme" },
        Labels =
        {
            ["wakeonlan"] = T("MAC-адрес для Wake-on-LAN", "MAC address for Wake on LAN"),
            ["startall-onboot-delay"] = T("Задержка автозапуска гостей, с", "Start on boot delay (s)"),
            ["ballooning-target"] = T("Цель ballooning, % ОЗУ", "Ballooning target (% of RAM)"),
            ["acme"] = T("Учётная запись ACME", "ACME account"),
            ["acmedomain0"] = T("Домен ACME 0", "ACME domain 0"),
            ["acmedomain1"] = T("Домен ACME 1", "ACME domain 1"),
            ["acmedomain2"] = T("Домен ACME 2", "ACME domain 2"),
        },
    };

    private static string ZoneTime(JsonElement r, string key)
        => J.Long(r, key) is { } t ? DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime.ToString("dd.MM.yyyy HH:mm:ss") : "";

    private static TableSpec NodeTime(string b) => new()
    {
        Load = async client => new TableData { Rows = { await client.GetAsync<JsonElement>($"{b}/time") } },
        Columns =
        {
            Col.F(T("Часовой пояс", "Time zone"), "timezone", -1),
            new(T("Время сервера (местное)", "Server time (local)"), r => ZoneTime(r, "localtime"), -1),
            new("UTC", r => ZoneTime(r, "time"), -1),
        },
        Edit = _ => new FormSpec
        {
            Title = T("Часовой пояс", "Time zone"),
            Fields =
            {
                Combo("timezone", T("Часовой пояс", "Time zone"), Lookups.Pairs("UTC", "Europe/Moscow", "Europe/Kaliningrad", "Europe/Samara", "Asia/Yekaterinburg",
                    "Asia/Novosibirsk", "Asia/Krasnoyarsk", "Asia/Irkutsk", "Asia/Vladivostok", "Europe/Kyiv", "Europe/Minsk", "Europe/Berlin", "Europe/London",
                    "America/New_York", "America/Los_Angeles"), required: true, editable: true),
            },
            Submit = async ctx => await ctx.Client.PutAsync($"{b}/time", new[] { P("timezone", ctx.Form["timezone"]) }),
        },
    };

    private static UIElement NodeSyslog(string b) => LogView(async client =>
    {
        try
        {
            // The journal (PVE 6.1+) is what the web UI shows; syslog for older nodes.
            var lines = await client.GetAsync<List<string>>($"{b}/journal", Query(("lastentries", "1000")));
            return string.Join("\n", lines);
        }
        catch (ProxmoxApiException)
        {
            return LinesText(await client.GetAsync<List<JsonElement>>($"{b}/syslog", Query(("limit", "1000"))));
        }
    });

    #endregion

    #region Updates

    private static TableSpec NodeUpdates(string node) => new()
    {
        Load = async client =>
        {
            var rows = await client.GetAsync<List<JsonElement>>($"nodes/{Seg(node)}/apt/update");
            return new TableData
            {
                Rows = rows.OrderBy(r => J.S(r, "Package")).ToList(),
                Info = rows.Count == 0
                    ? T("Обновлений нет. Список обновляется кнопкой «Обновить список» (apt update).", "No updates. Refresh the list with Refresh (apt update).")
                    : T($"Доступно обновлений: {rows.Count}.", $"{rows.Count} updates available."),
            };
        },
        Columns =
        {
            Col.F(T("Пакет", "Package"), "Package", 220), Col.F(T("Установлена", "Current version"), "OldVersion", 160),
            Col.F(T("Новая версия", "New version"), "Version", 160), Col.F(T("Описание", "Description"), "Title"),
        },
        Actions =
        {
            new TableAction
            {
                Text = T("Обновить список", "Refresh"),
                Glyph = "",
                NeedsRow = false,
                Run = async ctx => await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.PostAsync($"nodes/{Seg(node)}/apt/update"), T("Обновление списка пакетов", "Update package database")),
            },
            new TableAction
            {
                Text = T("Установить обновления", "Upgrade"),
                Glyph = "",
                NeedsRow = false,
                Run = ctx =>
                {
                    if (Session.Current is { } s) ConsoleWindow.Show(s, ResourceActions.NodeUpgradeTarget(node));
                    return Task.CompletedTask;
                },
            },
            new TableAction
            {
                Text = T("Список изменений", "Changelog"),
                Glyph = "",
                Run = async ctx =>
                {
                    var pkg = J.S(ctx.Row, "Package");
                    var text = await ctx.Client.GetAsync<string>($"nodes/{Seg(node)}/apt/changelog", Query(("name", pkg), ("version", J.S(ctx.Row, "Version"))));
                    await TextDialog.ShowAsync(ctx.XamlRoot, T($"Изменения: {pkg}", $"Changelog: {pkg}"), text ?? "");
                },
            },
        },
    };

    private static TableSpec NodeRepositories(string b) => new()
    {
        Load = async client =>
        {
            var o = await client.GetAsync<JsonElement>($"{b}/apt/repositories");
            var digest = J.S(o, "digest");
            var rows = new List<JsonElement>();
            if (o.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in files.EnumerateArray())
                {
                    if (!f.TryGetProperty("repositories", out var repos) || repos.ValueKind != JsonValueKind.Array) continue;
                    var index = 0;
                    foreach (var r in repos.EnumerateArray())
                    {
                        rows.Add(J.Obj(("path", J.S(f, "path")), ("index", index++), ("enabled", J.B(r, "Enabled") ? "1" : "0"),
                            ("types", J.S(r, "Types").Replace(", ", " ")), ("uris", J.S(r, "URIs").Replace(", ", " ")),
                            ("suites", J.S(r, "Suites").Replace(", ", " ")), ("components", J.S(r, "Components").Replace(", ", " ")),
                            ("comment", J.S(r, "Comment")), ("digest", digest)));
                    }
                }
            }
            var warnings = o.TryGetProperty("infos", out var infos) && infos.ValueKind == JsonValueKind.Array
                ? infos.EnumerateArray().Where(i => J.S(i, "kind") is "warning" or "badge" && J.S(i, "message").Length > 0).Select(i => J.S(i, "message")).Distinct().ToList()
                : new List<string>();
            return new TableData { Rows = rows, Info = warnings.Count > 0 ? string.Join("\n", warnings) : null };
        },
        Columns =
        {
            Col.Bool(T("Вкл.", "Enabled"), "enabled", 60), Col.F(T("Типы", "Types"), "types", 90), Col.F("URI", "uris", -3),
            Col.F(T("Наборы", "Suites"), "suites", 140), Col.F(T("Компоненты", "Components"), "components", -2),
            Col.F(T("Файл", "File"), "path", -2), Col.F(T("Комментарий", "Comment"), "comment", -1),
        },
        Create =
        {
            new FormSpec
            {
                Title = T("Добавить стандартный репозиторий", "Add standard repository"),
                Fields =
                {
                    Combo("handle", T("Репозиторий", "Repository"), required: true, load: async client =>
                    {
                        var o = await client.GetAsync<JsonElement>($"{b}/apt/repositories");
                        return o.TryGetProperty("standard-repos", out var std) && std.ValueKind == JsonValueKind.Array
                            ? std.EnumerateArray().Select(s => (J.S(s, "handle"),
                                J.S(s, "name") + (J.Has(s, "status") ? T(J.B(s, "status") ? " (включён)" : " (выключен)", J.B(s, "status") ? " (enabled)" : " (disabled)") : ""))).ToList()
                            : new List<(string, string)>();
                    }),
                },
                Submit = async ctx =>
                {
                    var pairs = new List<KeyValuePair<string, string>> { P("handle", ctx.Form["handle"]) };
                    if (ctx.Rows.Count > 0 && J.S(ctx.Rows[0], "digest") is { Length: > 0 } d) pairs.Add(P("digest", d));
                    await ctx.Client.PutAsync($"{b}/apt/repositories", pairs);
                },
            },
        },
        Actions =
        {
            new TableAction
            {
                Glyph = "",
                Text = T("Вкл./выкл.", "Enable/Disable"),
                DynamicText = r => J.B(r, "enabled") ? T("Выключить", "Disable") : T("Включить", "Enable"),
                Run = async ctx =>
                {
                    var pairs = new List<KeyValuePair<string, string>>
                    {
                        P("path", J.S(ctx.Row, "path")), P("index", J.S(ctx.Row, "index")), P("enabled", J.B(ctx.Row, "enabled") ? "0" : "1"),
                    };
                    if (J.S(ctx.Row, "digest") is { Length: > 0 } d) pairs.Add(P("digest", d));
                    await ctx.Client.PostAsync($"{b}/apt/repositories", pairs);
                },
            },
        },
    };

    #endregion

    #region Firewall

    private static OptionsSpec NodeFirewallOptions(string b)
    {
        var yesNo = new[] { ("1", T("Да", "Yes")), ("0", T("Нет", "No")) };
        var levels = new[] { "nolog", "emerg", "alert", "crit", "err", "warning", "notice", "info", "debug" }.Select(l => (l, l)).ToArray();
        return new OptionsSpec
        {
            Path = $"{b}/firewall/options",
            Known = { "enable", "log_level_in", "log_level_out", "log_level_forward", "tcpflags", "tcp_flags_log_level", "nosmurfs", "smurf_log_level", "ndp", "nf_conntrack_max", "nf_conntrack_tcp_timeout_established", "protection_synflood", "nftables" },
            Labels =
            {
                ["enable"] = T("Брандмауэр включён", "Firewall"),
                ["log_level_in"] = T("Журнал входящих", "log_level_in"),
                ["log_level_out"] = T("Журнал исходящих", "log_level_out"),
                ["log_level_forward"] = T("Журнал транзитных", "log_level_forward"),
                ["tcpflags"] = T("Фильтр TCP-флагов", "TCP flags filter"),
                ["tcp_flags_log_level"] = T("Журнал TCP-флагов", "tcp_flags_log_level"),
                ["nosmurfs"] = T("Фильтр SMURFS", "SMURFS filter"),
                ["smurf_log_level"] = T("Журнал SMURFS", "smurf_log_level"),
                ["ndp"] = "NDP",
                ["nf_conntrack_max"] = "nf_conntrack_max",
                ["nf_conntrack_tcp_timeout_established"] = "nf_conntrack_tcp_timeout_established",
                ["protection_synflood"] = T("Защита от SYN flood", "SYN flood protection"),
                ["nftables"] = T("nftables (технологическое превью)", "nftables (tech preview)"),
            },
            Choices =
            {
                ["enable"] = yesNo, ["tcpflags"] = yesNo, ["nosmurfs"] = yesNo, ["ndp"] = yesNo, ["protection_synflood"] = yesNo, ["nftables"] = yesNo,
                ["log_level_in"] = levels, ["log_level_out"] = levels, ["log_level_forward"] = levels, ["tcp_flags_log_level"] = levels, ["smurf_log_level"] = levels,
            },
            Info = T("Брандмауэр узла действует, только если брандмауэр включён и в датацентре.", "The node firewall works only when the datacenter firewall is enabled too."),
        };
    }

    #endregion

    #region Disks

    private static TableSpec NodeDisks(string b) => new()
    {
        Load = ListOf($"{b}/disks/list", orderBy: r => J.S(r, "devpath")),
        Columns =
        {
            Col.F(T("Устройство", "Device"), "devpath", 130), Col.F(T("Тип", "Type"), "type", 70), Col.F(T("Использование", "Usage"), "used", 130),
            Col.Bytes(T("Размер", "Size"), "size", 100), Col.Bool("GPT", "gpt", 60), Col.F(T("Модель", "Model"), "model", -2),
            Col.F(T("Серийный номер", "Serial"), "serial", -1), Col.F("S.M.A.R.T.", "health", 90),
            new(T("Износ", "Wearout"), r => J.S(r, "wearout") is { Length: > 0 } w && w != "N/A" ? w + " %" : "", 70),
        },
        Actions =
        {
            new TableAction
            {
                Text = "S.M.A.R.T.",
                Glyph = "",
                Run = async ctx =>
                {
                    var disk = J.S(ctx.Row, "devpath");
                    var s = await ctx.Client.GetAsync<JsonElement>($"{b}/disks/smart", Query(("disk", disk)));
                    string text;
                    if (s.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Array)
                    {
                        var lines = attrs.EnumerateArray().Select(a => $"{J.S(a, "id"),4}  {J.S(a, "name"),-32} {J.S(a, "value"),5} {J.S(a, "worst"),5} {J.S(a, "threshold"),5}  {J.S(a, "raw")}");
                        text = T($"Состояние: {J.S(s, "health")}", $"Health: {J.S(s, "health")}") + "\n\n  ID  " + T("Атрибут", "Attribute").PadRight(32) + " Value Worst Thresh  Raw\n" + string.Join("\n", lines);
                    }
                    else
                    {
                        text = T($"Состояние: {J.S(s, "health")}", $"Health: {J.S(s, "health")}") + "\n\n" + J.S(s, "text");
                    }
                    await TextDialog.ShowAsync(ctx.XamlRoot, $"S.M.A.R.T. — {disk}", text);
                },
            },
            new TableAction
            {
                Text = T("Инициализировать GPT", "Initialize Disk with GPT"),
                Glyph = "",
                IsEnabled = r => !J.B(r, "gpt") && J.S(r, "used") is "" or "unused",
                Run = async ctx =>
                {
                    var disk = J.S(ctx.Row, "devpath");
                    if (!await Dialogs.ConfirmAsync(ctx.XamlRoot, T("Инициализировать диск?", "Initialize disk?"),
                            T($"Создать на {disk} пустую таблицу разделов GPT?", $"Create an empty GPT partition table on {disk}?"), T("Инициализировать", "Initialize")))
                        return;
                    await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.PostAsync($"{b}/disks/initgpt", new[] { P("disk", disk) }), T($"Инициализация {disk}", $"Initialize {disk}"));
                },
            },
            new TableAction
            {
                Text = T("Очистить диск", "Wipe Disk"),
                Glyph = "",
                Run = async ctx =>
                {
                    var disk = J.S(ctx.Row, "devpath");
                    if (!await Dialogs.ConfirmAsync(ctx.XamlRoot, T("Очистить диск?", "Wipe disk?"),
                            T($"Все данные и разделы на {disk} ({J.S(ctx.Row, "model")}) будут уничтожены. Это нельзя отменить.",
                                $"All data and partitions on {disk} ({J.S(ctx.Row, "model")}) will be destroyed. This cannot be undone."),
                            T("Очистить", "Wipe"), destructive: true))
                        return;
                    await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.PutAsync($"{b}/disks/wipedisk", new[] { P("disk", disk) }), T($"Очистка {disk}", $"Wipe {disk}"));
                },
            },
        },
    };

    private static TableSpec NodeLvm(string b) => new()
    {
        Load = async client =>
        {
            var o = await client.GetAsync<JsonElement>($"{b}/disks/lvm");
            var rows = o.TryGetProperty("children", out var vgs) && vgs.ValueKind == JsonValueKind.Array
                ? vgs.EnumerateArray().Select(vg => J.Obj(("name", J.S(vg, "name")), ("size", J.D(vg, "size")), ("free", J.D(vg, "free")),
                    ("pvs", vg.TryGetProperty("children", out var pvs) && pvs.ValueKind == JsonValueKind.Array ? string.Join(", ", pvs.EnumerateArray().Select(p => J.S(p, "name"))) : ""))).ToList()
                : new List<JsonElement>();
            return new TableData { Rows = rows };
        },
        Columns = { Col.F(T("Группа томов", "Volume Group"), "name", 200), Col.Bytes(T("Размер", "Size"), "size", 120), Col.Bytes(T("Свободно", "Free"), "free", 120), Col.F(T("Физические тома", "Physical volumes"), "pvs") },
        Create =
        {
            new FormSpec
            {
                Title = T("Создать группу томов LVM", "Create: Volume Group"),
                Fields = { Combo("device", T("Диск", "Disk"), load: UnusedDisks(b), required: true), Text("name", T("Имя", "Name"), true), AddStorage() },
                Submit = async ctx => await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.PostAsync($"{b}/disks/lvm", ctx.Form.Pairs()), T("Создание LVM", "Create LVM")),
            },
        },
        Delete = async ctx => await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.DeleteAsync($"{b}/disks/lvm/{Seg(J.S(ctx.Row, "name"))}"), T("Удаление LVM", "Remove LVM")),
        RowName = r => J.S(r, "name"),
    };

    private static TableSpec NodeLvmThin(string b) => new()
    {
        Load = ListOf($"{b}/disks/lvmthin", orderBy: r => J.S(r, "lv")),
        Columns =
        {
            Col.F(T("Пул", "Name"), "lv", 160), Col.F(T("Группа томов", "Volume Group"), "vg", 160), Col.Bytes(T("Размер", "Size"), "lv_size", 110),
            new(T("Занято", "Used"), r => Fmt.Percent(J.D(r, "lv_size") is > 0 and var s ? (J.D(r, "used") ?? 0) / s : null), 90),
            Col.Bytes(T("Метаданные", "Metadata Size"), "metadata_size", 120),
            new(T("Метаданные заняты", "Metadata Used"), r => Fmt.Percent(J.D(r, "metadata_size") is > 0 and var s ? (J.D(r, "metadata_used") ?? 0) / s : null), 140),
        },
        Create =
        {
            new FormSpec
            {
                Title = T("Создать пул LVM-Thin", "Create: Thinpool"),
                Fields = { Combo("device", T("Диск", "Disk"), load: UnusedDisks(b), required: true), Text("name", T("Имя", "Name"), true), AddStorage() },
                Submit = async ctx => await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.PostAsync($"{b}/disks/lvmthin", ctx.Form.Pairs()), T("Создание LVM-Thin", "Create LVM-Thin")),
            },
        },
        Delete = async ctx => await FollowTaskAsync(ctx.XamlRoot,
            await ctx.Client.DeleteAsync($"{b}/disks/lvmthin/{Seg(J.S(ctx.Row, "lv"))}", Query(("volume-group", J.S(ctx.Row, "vg")))), T("Удаление LVM-Thin", "Remove LVM-Thin")),
        RowName = r => J.S(r, "lv"),
    };

    private static TableSpec NodeDirectory(string b) => new()
    {
        Load = ListOf($"{b}/disks/directory", orderBy: r => J.S(r, "path")),
        Columns =
        {
            Col.F(T("Путь", "Path"), "path", -2), Col.F(T("Устройство", "Device"), "device", -2), Col.F(T("Тип", "Type"), "type", 80),
            Col.F(T("Параметры", "Options"), "options", -1), Col.F(T("Unit-файл", "Unit File"), "unitfile", -2),
        },
        Create =
        {
            new FormSpec
            {
                Title = T("Создать каталог", "Create: Directory"),
                Fields =
                {
                    Combo("device", T("Диск", "Disk"), load: UnusedDisks(b), required: true),
                    Combo("filesystem", T("Файловая система", "Filesystem"), Lookups.Pairs("ext4", "xfs"), def: "ext4"),
                    Text("name", T("Имя", "Name"), true), AddStorage(),
                },
                Submit = async ctx => await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.PostAsync($"{b}/disks/directory", ctx.Form.Pairs()), T("Создание каталога", "Create directory")),
            },
        },
        Delete = async ctx => await FollowTaskAsync(ctx.XamlRoot,
            await ctx.Client.DeleteAsync($"{b}/disks/directory/{Seg(System.IO.Path.GetFileName(J.S(ctx.Row, "path")))}"), T("Удаление каталога", "Remove directory")),
        RowName = r => J.S(r, "path"),
        Info = T("Каталог монтируется в /mnt/pve/<имя>.", "The directory is mounted at /mnt/pve/<name>."),
    };

    private static TableSpec NodeZfs(string b) => new()
    {
        Load = ListOf($"{b}/disks/zfs", orderBy: r => J.S(r, "name")),
        Columns =
        {
            Col.F(T("Пул", "Name"), "name", 160), Col.Bytes(T("Размер", "Size"), "size", 110), Col.Bytes(T("Занято", "Allocated"), "alloc", 110),
            Col.Bytes(T("Свободно", "Free"), "free", 110), new(T("Фрагментация", "Fragmentation"), r => J.Has(r, "frag") ? J.S(r, "frag") + " %" : "", 120),
            Col.F("Dedup", "dedup", 80), Col.F(T("Состояние", "Health"), "health", 110),
        },
        Create =
        {
            new FormSpec
            {
                Title = T("Создать пул ZFS", "Create: ZFS"),
                Fields =
                {
                    Text("name", T("Имя", "Name"), true),
                    Combo("devices", T("Диски (через запятую)", "Devices (comma separated)"), load: UnusedDisks(b), required: true, editable: true),
                    Combo("raidlevel", T("Уровень RAID", "RAID Level"), Lookups.Pairs("single", "mirror", "raid10", "raidz", "raidz2", "raidz3"), def: "single"),
                    Combo("compression", T("Сжатие", "Compression"), Lookups.Pairs("on", "off", "lz4", "zstd", "gzip", "lzjb", "zle"), def: "on"),
                    new Field { Key = "ashift", Label = "ashift", Kind = FieldKind.Number, Default = "12" },
                    AddStorage(),
                },
                Submit = async ctx => await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.PostAsync($"{b}/disks/zfs", ctx.Form.Pairs()), T("Создание ZFS", "Create ZFS")),
            },
        },
        Delete = async ctx => await FollowTaskAsync(ctx.XamlRoot, await ctx.Client.DeleteAsync($"{b}/disks/zfs/{Seg(J.S(ctx.Row, "name"))}"), T("Удаление ZFS", "Remove ZFS")),
        RowName = r => J.S(r, "name"),
    };

    #endregion

    #region Ceph

    private static string? CephMissing(ProxmoxApiException ex)
        => NotAvailable(ex, "Ceph не установлен или не настроен на этом узле.", "Ceph is not installed or not configured on this node.");

    private static TableSpec NodeCephMonitors(string b) => new()
    {
        Load = ListOf($"{b}/ceph/mon", orderBy: r => J.S(r, "name")),
        Columns =
        {
            Col.F(T("Имя", "Name"), "name", 140), Col.F(T("Узел", "Host"), "host", 140), Col.F(T("Адрес", "Address"), "addr", -1),
            Col.F(T("Состояние", "Status"), "state", 110), Col.Bool(T("В кворуме", "Quorum"), "quorum", 90), Col.F(T("Версия", "Version"), "ceph_version_short", 120),
        },
        MapError = CephMissing,
    };

    private static void CollectOsds(JsonElement n, string host, List<JsonElement> rows)
    {
        if (n.ValueKind != JsonValueKind.Object) return;
        var type = J.S(n, "type");
        if (type == "host") host = J.S(n, "name");
        if (type == "osd")
        {
            rows.Add(J.Obj(("id", J.S(n, "id")), ("name", J.S(n, "name")), ("host", host), ("status", J.S(n, "status")),
                ("in", J.D(n, "in") is > 0 ? "in" : "out"), ("class", J.S(n, "device_class")), ("weight", J.S(n, "crush_weight")),
                ("used", J.D(n, "percent_used") is { } p ? $"{p:0.##} %" : ""), ("total", J.D(n, "total_space"))));
        }
        if (n.TryGetProperty("children", out var ch) && ch.ValueKind == JsonValueKind.Array)
            foreach (var c in ch.EnumerateArray()) CollectOsds(c, host, rows);
    }

    private static TableSpec NodeCephOsds(string b) => new()
    {
        Load = async client =>
        {
            var o = await client.GetAsync<JsonElement>($"{b}/ceph/osd");
            var rows = new List<JsonElement>();
            if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty("root", out var root)) CollectOsds(root, "", rows);
            return new TableData { Rows = rows };
        },
        Columns =
        {
            Col.F("OSD", "name", 100), Col.F(T("Узел", "Host"), "host", 140), Col.F(T("Состояние", "Status"), "status", 80), Col.F("in/out", "in", 70),
            Col.F(T("Класс", "Class"), "class", 80), Col.F(T("Вес", "Weight"), "weight", 80), Col.F(T("Занято", "Used"), "used", 90), Col.Bytes(T("Объём", "Total"), "total", 110),
        },
        MapError = CephMissing,
    };

    private static TableSpec NodeCephPools(string b) => new()
    {
        Load = ListOf($"{b}/ceph/pool", orderBy: r => J.S(r, "pool_name")),
        Columns =
        {
            Col.F(T("Пул", "Name"), "pool_name", -2), Col.F(T("Размер/мин.", "Size/min"), "size", 100), Col.F("PG", "pg_num", 70),
            Col.F(T("Правило CRUSH", "CRUSH Rule"), "crush_rule_name", -1), Col.Bytes(T("Занято", "Used"), "bytes_used", 110),
            new("%", r => J.D(r, "percent_used") is { } p ? Fmt.Percent(p) : "", 80),
        },
        MapError = CephMissing,
    };

    #endregion

    #region Replication / Tasks / Subscription

    private static TableSpec NodeReplication(string b) => new()
    {
        Load = ListOf($"{b}/replication", orderBy: r => J.S(r, "id")),
        Columns =
        {
            Col.F(T("Гость", "Guest"), "guest", 80), Col.F(T("Задание", "Job"), "id", 100), Col.F(T("Целевой узел", "Target"), "target", 120),
            new(T("Состояние", "Status"), r => J.Has(r, "error") ? J.S(r, "error") : J.B(r, "disable") ? T("выключено", "disabled") : "OK", -2),
            Col.Time(T("Последняя", "Last Sync"), "last_sync", 150), Col.Time(T("Следующая", "Next Sync"), "next_sync", 150),
            new(T("Длительность", "Duration"), r => J.D(r, "duration") is { } d ? $"{d:0.#} s" : "", 100), Col.F(T("Ошибок", "Fail count"), "fail_count", 80),
        },
        Actions =
        {
            new TableAction
            {
                Text = T("Запустить сейчас", "Schedule now"),
                Glyph = "",
                Run = async ctx => await ctx.Client.PostAsync($"{b}/replication/{Seg(J.S(ctx.Row, "id"))}/schedule_now"),
            },
            new TableAction
            {
                Text = T("Журнал", "Log"),
                Glyph = "",
                Run = async ctx =>
                {
                    var id = J.S(ctx.Row, "id");
                    var lines = await ctx.Client.GetAsync<List<JsonElement>>($"{b}/replication/{Seg(id)}/log");
                    await TextDialog.ShowAsync(ctx.XamlRoot, T($"Журнал репликации {id}", $"Replication log {id}"), LinesText(lines));
                },
            },
        },
        EmptyText = T("На этом узле нет заданий репликации. Задания создаются в датацентре → «Репликация».", "No replication jobs on this node. Jobs are created in Datacenter → Replication."),
    };

    private static TableSpec NodeTasks(string node) => new()
    {
        Load = async client =>
        {
            var rows = await client.GetAsync<List<JsonElement>>($"nodes/{Seg(node)}/tasks", Query(("limit", "500"), ("source", "all")));
            return new TableData { Rows = rows.OrderByDescending(r => J.D(r, "starttime") ?? 0).ToList() };
        },
        Columns =
        {
            Col.Time(T("Начало", "Start Time"), "starttime", 160), Col.Time(T("Окончание", "End Time"), "endtime", 160),
            Col.F(T("Пользователь", "User name"), "user", 140),
            new(T("Описание", "Description"), r => Fmt.TaskDescription(J.S(r, "type"), J.S(r, "id")), -2),
            new(T("Статус", "Status"), r => Fmt.TaskStatus(J.S(r, "status"), !J.Has(r, "endtime")), -1),
        },
        Open = ctx => TaskLogDialog.ShowAsync(ctx.XamlRoot, J.S(ctx.Row, "upid")),
        Actions =
        {
            new TableAction { Text = T("Журнал задачи", "View task log"), Glyph = "", Run = ctx => TaskLogDialog.ShowAsync(ctx.XamlRoot, J.S(ctx.Row, "upid")) },
        },
        Info = T("Двойной щелчок открывает журнал задачи.", "Double-click opens the task log."),
    };

    private static string SubscriptionStatus(string status) => status.ToLowerInvariant() switch
    {
        "active" => T("Активна", "Active"),
        "notfound" => T("Нет ключа", "No subscription key"),
        "new" => T("Новый ключ, ещё не проверен", "New, not checked yet"),
        "invalid" => T("Недействительна", "Invalid"),
        "expired" => T("Истекла", "Expired"),
        "suspended" => T("Приостановлена", "Suspended"),
        _ => status,
    };

    private static TableSpec NodeSubscription(string b) => new()
    {
        Load = async client =>
        {
            var s = await client.GetAsync<JsonElement>($"{b}/subscription");
            var status = J.S(s, "status");
            var rows = new List<JsonElement>
            {
                J.Obj(("k", T("Статус", "Status")), ("v", SubscriptionStatus(status))),
                J.Obj(("k", T("Продукт", "Product")), ("v", J.S(s, "productname"))),
                J.Obj(("k", T("Ключ подписки", "Subscription Key")), ("v", J.S(s, "key"))),
                J.Obj(("k", T("Уровень", "Level")), ("v", J.S(s, "level"))),
                J.Obj(("k", T("ID сервера", "Server ID")), ("v", J.S(s, "serverid"))),
                J.Obj(("k", T("Сокетов", "Sockets")), ("v", J.S(s, "sockets"))),
                J.Obj(("k", T("Проверено", "Last checked")), ("v", J.Long(s, "checktime") is > 0 and var t ? Fmt.UnixTime(t) : "")),
                J.Obj(("k", T("Оплачено до", "Next due date")), ("v", J.S(s, "nextduedate"))),
            };
            return new TableData
            {
                Rows = rows.Where(r => J.Has(r, "v")).ToList(),
                Info = J.S(s, "message") is { Length: > 0 } m ? m : status == "active" ? null
                    : T("Подписки нет. Без неё узел работает полностью; подписка даёт доступ к enterprise-репозиторию и поддержке.",
                        "No subscription. The node is fully functional without it; a subscription gives access to the enterprise repository and support."),
            };
        },
        Columns = { Col.F(T("Параметр", "Item"), "k", 200), Col.F(T("Значение", "Value"), "v") },
        Actions =
        {
            new TableAction
            {
                Text = T("Ввести ключ…", "Upload Subscription Key"),
                Glyph = "",
                NeedsRow = false,
                Run = async ctx => await FormDialog.ShowAsync(ctx.XamlRoot, ctx.Client, new FormSpec
                {
                    Title = T("Ключ подписки", "Subscription key"),
                    Fields = { Text("key", T("Ключ", "Key"), true, placeholder: "pve2c-0123456789") },
                    Submit = async f => await f.Client.PutAsync($"{b}/subscription", new[] { P("key", f.Form["key"]) }),
                }, null, ctx.Rows),
            },
            new TableAction
            {
                Text = T("Проверить", "Check"),
                Glyph = "",
                NeedsRow = false,
                Run = async ctx => await ctx.Client.PostAsync($"{b}/subscription", new[] { P("force", "1") }),
            },
            new TableAction
            {
                Text = T("Удалить ключ", "Remove Subscription"),
                Glyph = "",
                NeedsRow = false,
                Run = async ctx =>
                {
                    if (!await Dialogs.ConfirmAsync(ctx.XamlRoot, T("Удалить ключ подписки?", "Remove subscription key?"),
                            T("Ключ будет удалён с узла. Позже его можно ввести снова.", "The key is removed from the node. You can enter it again later."), T("Удалить", "Remove"), destructive: true))
                        return;
                    await ctx.Client.DeleteAsync($"{b}/subscription");
                },
            },
        },
    };

    #endregion
}

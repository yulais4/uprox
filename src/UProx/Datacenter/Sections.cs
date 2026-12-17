using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Core;
using UProx.Helpers;
using UProx.Localization;
using UProx.Services;
using static UProx.Datacenter.TableSpec;

namespace UProx.Datacenter;

/// <summary>Item of the datacenter menu. A section with children shows a second row of tabs.</summary>
public sealed class Section
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Glyph { get; init; } = "";
    /// <summary>null = the page's built-in summary panel.</summary>
    public Func<UIElement>? Create { get; init; }
    public List<Section> Children { get; init; } = new();
}

/// <summary>The datacenter menu of the web UI (Search … Support) mapped to API views.</summary>
public static partial class Sections
{
    private static string T(string ru, string en) => L.T(ru, en);

    private static UIElement Table(TableSpec spec) => new DataTableView(spec);

    public static List<Section> Build() => new()
    {
        new() { Key = "search", Title = T("Поиск", "Search"), Glyph = "", Create = () => Table(Search()) },
        new() { Key = "summary", Title = T("Сводка", "Summary"), Glyph = "" },
        new() { Key = "notes", Title = T("Заметки", "Notes"), Glyph = "", Create = () => new NotesView() },
        new() { Key = "cluster", Title = T("Кластер", "Cluster"), Glyph = "", Create = () => Table(Cluster()) },
        new() { Key = "ceph", Title = "Ceph", Glyph = "", Create = () => Table(Ceph()) },
        new() { Key = "options", Title = T("Параметры", "Options"), Glyph = "", Create = () => Table(Options(ClusterOptions())) },
        new() { Key = "storage", Title = T("Хранилище", "Storage"), Glyph = "", Create = () => Table(Storage()) },
        new() { Key = "backup", Title = T("Резервное копирование", "Backup"), Glyph = "", Create = () => Table(Backup()) },
        new() { Key = "replication", Title = T("Репликация", "Replication"), Glyph = "", Create = () => Table(Replication()) },
        new()
        {
            Key = "perm", Title = T("Права доступа", "Permissions"), Glyph = "",
            Children =
            {
                new() { Key = "acl", Title = T("Права", "Permissions"), Create = () => Table(Acl()) },
                new() { Key = "users", Title = T("Пользователи", "Users"), Create = () => Table(Users()) },
                new() { Key = "tokens", Title = T("API-токены", "API Tokens"), Create = () => Table(Tokens()) },
                new() { Key = "tfa", Title = T("Двухфакторная аутентификация", "Two Factor"), Create = () => Table(Tfa()) },
                new() { Key = "groups", Title = T("Группы", "Groups"), Create = () => Table(Groups()) },
                new() { Key = "pools", Title = T("Пулы", "Pools"), Create = () => Table(Pools()) },
                new() { Key = "roles", Title = T("Роли", "Roles"), Create = () => Table(Roles()) },
                new() { Key = "realms", Title = T("Области (realms)", "Realms"), Create = () => Table(Realms()) },
            },
        },
        new()
        {
            Key = "ha", Title = "HA", Glyph = "",
            Children =
            {
                new() { Key = "ha-status", Title = T("Статус", "Status"), Create = () => Table(HaStatus()) },
                new() { Key = "ha-resources", Title = T("Ресурсы", "Resources"), Create = () => Table(HaResources()) },
                new() { Key = "ha-groups", Title = T("Группы", "Groups"), Create = () => Table(HaGroups()) },
                new() { Key = "ha-fencing", Title = T("Фенсинг", "Fencing"), Create = FencingInfo },
            },
        },
        new()
        {
            Key = "sdn", Title = "SDN", Glyph = "",
            Children =
            {
                new() { Key = "sdn-status", Title = T("Статус", "Status"), Create = () => Table(SdnStatus()) },
                new() { Key = "sdn-zones", Title = T("Зоны", "Zones"), Create = () => Table(SdnZones()) },
                new() { Key = "sdn-vnets", Title = "VNets", Create = () => Table(SdnVnets()) },
                new() { Key = "sdn-options", Title = T("Параметры", "Options"), Create = () => Table(SdnControllers()) },
                new() { Key = "sdn-ipam", Title = "IPAM", Create = () => Table(SdnIpam()) },
            },
        },
        new()
        {
            Key = "acme", Title = "ACME", Glyph = "",
            Children =
            {
                new() { Key = "acme-accounts", Title = T("Учётные записи", "Accounts"), Create = () => Table(AcmeAccounts()) },
                new() { Key = "acme-plugins", Title = T("Плагины проверки", "Challenge Plugins"), Create = () => Table(AcmePlugins()) },
            },
        },
        new()
        {
            Key = "fw", Title = T("Брандмауэр", "Firewall"), Glyph = "",
            Children =
            {
                new() { Key = "fw-rules", Title = T("Правила", "Rules"), Create = () => Table(FirewallRules()) },
                new() { Key = "fw-options", Title = T("Параметры", "Options"), Create = () => Table(Options(FirewallOptions())) },
                new() { Key = "fw-groups", Title = T("Группы безопасности", "Security Group"), Create = () => Table(FirewallGroups()) },
                new() { Key = "fw-aliases", Title = T("Псевдонимы", "Alias"), Create = () => Table(FirewallAliases()) },
                new() { Key = "fw-ipset", Title = "IPSet", Create = () => Table(FirewallIpsets()) },
            },
        },
        new() { Key = "metrics", Title = T("Сервер метрик", "Metric Server"), Glyph = "", Create = () => Table(Metrics()) },
        new()
        {
            Key = "mapping", Title = T("Сопоставления ресурсов", "Resource Mappings"), Glyph = "",
            Children =
            {
                new() { Key = "map-pci", Title = T("PCI-устройства", "PCI Devices"), Create = () => Table(Mapping("pci")) },
                new() { Key = "map-usb", Title = T("USB-устройства", "USB Devices"), Create = () => Table(Mapping("usb")) },
                new() { Key = "map-dir", Title = T("Каталоги", "Directories"), Create = () => Table(Mapping("dir")) },
            },
        },
        new()
        {
            Key = "notify", Title = T("Уведомления", "Notifications"), Glyph = "",
            Children =
            {
                new() { Key = "notify-targets", Title = T("Цели уведомлений", "Notification Targets"), Create = () => Table(NotificationTargets()) },
                new() { Key = "notify-matchers", Title = T("Правила уведомлений", "Notification Matchers"), Create = () => Table(NotificationMatchers()) },
            },
        },
        new() { Key = "support", Title = T("Поддержка", "Support"), Glyph = "", Create = () => Table(Support()) },
    };

    #region Common pieces

    private static string? NotAvailable(ProxmoxApiException ex, string ru, string en)
        => ex.StatusCode is System.Net.HttpStatusCode.NotImplemented or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.InternalServerError
            ? T(ru, en) + "\n" + ex.Message
            : null;

    private static Field Text(string key, string label, bool required = false, string? def = null, string? placeholder = null, bool createOnly = false)
        => new() { Key = key, Label = label, Required = required, Default = def, Placeholder = placeholder, CreateOnly = createOnly };

    private static Field Bool(string key, string label, bool def = false)
        => new() { Key = key, Label = label, Kind = FieldKind.Bool, Default = def ? "1" : "0" };

    private static Field Comment() => Text("comment", T("Комментарий", "Comment"));

    private static Field Combo(string key, string label, IReadOnlyList<(string, string)>? options = null,
        Func<ProxmoxClient, Task<IReadOnlyList<(string, string)>>>? load = null, bool required = false, string? def = null,
        bool editable = false, bool createOnly = false)
        => new()
        {
            Key = key, Label = label, Kind = FieldKind.Combo, Required = required, Default = def, Editable = editable, CreateOnly = createOnly,
            Options = options?.Select(o => (o.Item1, o.Item2)).ToList(),
            LoadOptions = load is null ? null : async c => (await load(c)).Select(o => (o.Item1, o.Item2)).ToList(),
        };

    private static Func<FormContext, Task> Post(string path, Func<FormContext, IEnumerable<KeyValuePair<string, string>>>? extra = null, params string[] except)
        => async ctx =>
        {
            var pairs = ctx.Form.Pairs(except).ToList();
            if (extra != null) pairs.AddRange(extra(ctx));
            await ctx.Client.PostAsync(path, pairs);
        };

    private static Func<FormContext, Task> Put(Func<JsonElement, string> path, params string[] except)
        => async ctx =>
        {
            var pairs = ctx.Form.UpdatePairs(except);
            if (pairs.Count > 0) await ctx.Client.PutAsync(path(ctx.Row!.Value), pairs);
        };

    private static TableAction Toggle(string key, Func<JsonElement, string> path, bool inverted, Func<JsonElement, IEnumerable<KeyValuePair<string, string>>>? extra = null)
        => new()
        {
            Glyph = "",
            Text = T("Вкл./выкл.", "Enable/Disable"),
            DynamicText = r => (J.B(r, key) ^ inverted) ? T("Выключить", "Disable") : T("Включить", "Enable"),
            Run = async ctx =>
            {
                var enabled = J.B(ctx.Row, key) ^ inverted;
                var newValue = (!enabled) ^ inverted ? "1" : "0";
                var pairs = new List<KeyValuePair<string, string>> { new(key, newValue) };
                if (extra != null) pairs.AddRange(extra(ctx.Row));
                await ctx.Client.PutAsync(path(ctx.Row), pairs);
            },
        };

    #endregion

    #region Search / Cluster / Ceph

    /// <param name="node">Only this node's resources (node menu → Search); null = the whole datacenter.</param>
    private static TableSpec Search(string? node = null) => new()
    {
        Load = _ =>
        {
            var rows = (Session.Current?.Resources ?? Array.Empty<Core.Models.ClusterResource>())
                .Where(r => r.Type is "node" or "qemu" or "lxc" or "storage")
                .Where(r => node is null || r.Node == node)
                .OrderBy(r => r.Type).ThenBy(r => r.VmId).ThenBy(r => r.Id)
                .Select(r => J.Obj(
                    ("id", r.Id),
                    ("type", r.Type switch { "node" => T("Узел", "Node"), "qemu" => r.Template ? T("Шаблон VM", "VM template") : "VM", "lxc" => T("Контейнер", "Container"), _ => T("Хранилище", "Storage") }),
                    ("desc", r.Type switch { "node" => r.Node, "storage" => $"{r.Storage} ({r.Node})", _ => $"{r.VmId} ({r.Name})" }),
                    ("disk", r.MaxDisk is > 0 ? Fmt.Percent((double)(r.Disk ?? 0) / r.MaxDisk.Value) : ""),
                    ("mem", r.MaxMem is > 0 && (r.IsRunning || r.IsOnline) ? Fmt.Percent((double)(r.Mem ?? 0) / r.MaxMem.Value) : ""),
                    ("cpu", r.Cpu is { } c && (r.IsRunning || r.IsOnline) ? $"{Fmt.Percent(c)} {T("из", "of")} {r.MaxCpu:0} CPU" : ""),
                    ("uptime", r.Uptime is > 0 ? Fmt.Uptime(r.Uptime) : ""),
                    ("node", r.Node),
                    ("pool", r.Pool),
                    ("tags", r.Tags),
                    ("status", Fmt.GuestStatus(r.Status))))
                .ToList();
            return Task.FromResult(new TableData { Rows = rows });
        },
        // Inside a node the host column would repeat the node's own name on every row.
        Columns = new[]
        {
            Col.F(T("Тип", "Type"), "type", 110), Col.F(T("Описание", "Description"), "desc", -2), Col.F(T("Состояние", "Status"), "status", 110),
            Col.F(T("Диск", "Disk usage"), "disk", 70), Col.F(T("Память", "Memory usage"), "mem", 70), Col.F("CPU", "cpu", 130),
            Col.F(T("Время работы", "Uptime"), "uptime", 110), node is null ? Col.F(T("Узел", "Host"), "node", 100) : null, Col.F(T("Пул", "Pool"), "pool", 80), Col.F(T("Теги", "Tags"), "tags"),
        }.OfType<Col>().ToList(),
        OpenResource = r => J.S(r, "id"),
        Info = T("Введите текст в поле «Фильтр». Двойной щелчок открывает ресурс.", "Type in the Filter box. Double-click opens the resource."),
    };

    private static TableSpec Cluster() => new()
    {
        Load = async client =>
        {
            var status = await client.GetAsync<List<JsonElement>>("cluster/status");
            var cluster = status.FirstOrDefault(s => J.S(s, "type") == "cluster");
            var info = cluster.ValueKind == JsonValueKind.Object
                ? T($"Кластер «{J.S(cluster, "name")}»: узлов {J.S(cluster, "nodes")}, кворум {(J.B(cluster, "quorate") ? "есть" : "НЕТ")}, версия конфигурации {J.S(cluster, "version")}.",
                    $"Cluster \"{J.S(cluster, "name")}\": {J.S(cluster, "nodes")} nodes, {(J.B(cluster, "quorate") ? "quorate" : "NOT quorate")}, config version {J.S(cluster, "version")}.")
                : T("Отдельный узел: кластер не создан. Создать кластер или присоединиться к нему можно через pvecm или веб-интерфейс.",
                    "Standalone node: no cluster configured. Create or join a cluster with pvecm or the web UI.");
            return new TableData { Rows = status.Where(s => J.S(s, "type") == "node").OrderBy(s => J.S(s, "name")).ToList(), Info = info };
        },
        Columns =
        {
            Col.F(T("Узел", "Node"), "name", -2), Col.F("ID", "nodeid", 80), Col.Bool(T("В сети", "Online"), "online", 90),
            Col.F(T("IP-адрес", "IP address"), "ip", 160), Col.Bool(T("Текущий", "Local"), "local", 90), Col.F(T("Подписка", "Support level"), "level", 120),
        },
        OpenResource = r => $"node/{J.S(r, "name")}",
    };

    private static TableSpec Ceph(string path = "cluster/ceph/status", Func<ProxmoxApiException, string?>? mapError = null) => new()
    {
        Load = async client =>
        {
            var s = await client.GetAsync<JsonElement>(path);
            JsonElement Sub(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v : default;
            var health = Sub(s, "health");
            var osd = Sub(s, "osdmap");
            if (Sub(osd, "osdmap").ValueKind == JsonValueKind.Object) osd = Sub(osd, "osdmap");
            var pg = Sub(s, "pgmap");
            var mons = Sub(Sub(s, "monmap"), "mons");
            var rows = new List<JsonElement>
            {
                J.Obj(("k", T("Состояние", "Health")), ("v", J.S(health, "status"))),
                J.Obj(("k", T("Мониторы", "Monitors")), ("v", mons.ValueKind == JsonValueKind.Array ? mons.GetArrayLength().ToString() : J.S(Sub(s, "monmap"), "num_mons"))),
                J.Obj(("k", "OSD"), ("v", T($"всего {J.S(osd, "num_osds")}, up {J.S(osd, "num_up_osds")}, in {J.S(osd, "num_in_osds")}", $"{J.S(osd, "num_osds")} total, {J.S(osd, "num_up_osds")} up, {J.S(osd, "num_in_osds")} in"))),
                J.Obj(("k", "PG"), ("v", J.S(pg, "num_pgs"))),
                J.Obj(("k", T("Использование", "Usage")), ("v", Fmt.UsedOf(J.D(pg, "bytes_used"), J.D(pg, "bytes_total")))),
                J.Obj(("k", T("Данные", "Data")), ("v", Fmt.Bytes(J.D(pg, "data_bytes")))),
            };
            if (Sub(health, "checks") is { ValueKind: JsonValueKind.Object } checks)
            {
                foreach (var c in checks.EnumerateObject())
                    rows.Add(J.Obj(("k", c.Name), ("v", J.S(Sub(c.Value, "summary"), "message"))));
            }
            return new TableData { Rows = rows };
        },
        Columns = { Col.F(T("Параметр", "Item"), "k", 220), Col.F(T("Значение", "Value"), "v") },
        MapError = mapError ?? (ex => NotAvailable(ex, "Ceph не установлен или не настроен в этом кластере.", "Ceph is not installed or not configured in this cluster.")),
    };

    #endregion

    #region Options (key/value)

    private static OptionsSpec ClusterOptions() => new()
    {
        Path = "cluster/options",
        Hidden = { "description", "digest" },
        Known = { "keyboard", "http_proxy", "console", "email_from", "mac_prefix", "migration", "ha", "crs", "bwlimit", "max_workers", "next-id", "tag-style", "language", "fencing", "u2f", "webauthn" },
        Labels =
        {
            ["keyboard"] = T("Раскладка клавиатуры", "Keyboard Layout"),
            ["http_proxy"] = T("HTTP-прокси", "HTTP proxy"),
            ["console"] = T("Консоль", "Console Viewer"),
            ["email_from"] = T("Адрес отправителя", "Email from address"),
            ["mac_prefix"] = T("Префикс MAC-адресов", "MAC address prefix"),
            ["migration"] = T("Параметры миграции", "Migration Settings"),
            ["ha"] = T("Параметры HA", "HA Settings"),
            ["crs"] = T("Планировщик ресурсов кластера", "Cluster Resource Scheduling"),
            ["bwlimit"] = T("Ограничение скорости", "Bandwidth Limits"),
            ["max_workers"] = T("Макс. параллельных задач", "Maximal Workers/bulk-action"),
            ["next-id"] = T("Диапазон ID для новых гостей", "Next Free VMID Range"),
            ["tag-style"] = T("Стиль тегов", "Tag Style Override"),
            ["language"] = T("Язык веб-интерфейса", "Language"),
            ["fencing"] = T("Режим фенсинга", "Fencing mode"),
            ["u2f"] = "U2F",
            ["webauthn"] = "WebAuthn",
            ["registered-tags"] = T("Зарегистрированные теги", "Registered Tags"),
            ["user-tag-access"] = T("Права на теги", "User Tag Access"),
            ["notify"] = T("Уведомления (устар.)", "Notify (legacy)"),
            ["replication"] = T("Репликация", "Replication"),
        },
        Choices =
        {
            ["console"] = new[] { ("html5", "noVNC (HTML5)"), ("xtermjs", "xterm.js"), ("vv", "SPICE (remote-viewer)"), ("applet", "Java applet") },
            ["fencing"] = new[] { ("watchdog", "watchdog"), ("hardware", "hardware"), ("both", "both") },
        },
        Actions =
        {
            new TableAction
            {
                Text = T("Цвета тегов…", "Tag colors…"),
                Glyph = "\uE790",
                NeedsRow = false,
                Run = ctx => Views.TagStyleDialog.ShowAsync(ctx.XamlRoot),
            },
        },
    };

    private static OptionsSpec FirewallOptions() => new()
    {
        Path = "cluster/firewall/options",
        Known = { "enable", "policy_in", "policy_out", "policy_forward", "ebtables", "log_ratelimit" },
        Labels =
        {
            ["enable"] = T("Брандмауэр включён", "Firewall"),
            ["policy_in"] = T("Политика для входящих", "Input Policy"),
            ["policy_out"] = T("Политика для исходящих", "Output Policy"),
            ["policy_forward"] = T("Политика для транзитных", "Forward Policy"),
            ["ebtables"] = "ebtables",
            ["log_ratelimit"] = T("Ограничение частоты журнала", "Log rate limit"),
        },
        Choices =
        {
            ["enable"] = new[] { ("1", T("Да", "Yes")), ("0", T("Нет", "No")) },
            ["ebtables"] = new[] { ("1", T("Да", "Yes")), ("0", T("Нет", "No")) },
            ["policy_in"] = new[] { ("ACCEPT", "ACCEPT"), ("DROP", "DROP"), ("REJECT", "REJECT") },
            ["policy_out"] = new[] { ("ACCEPT", "ACCEPT"), ("DROP", "DROP"), ("REJECT", "REJECT") },
            ["policy_forward"] = new[] { ("ACCEPT", "ACCEPT"), ("DROP", "DROP") },
        },
        Info = T("Брандмауэр датацентра по умолчанию выключен. Перед включением убедитесь, что правила разрешают доступ к порту 8006 и SSH.",
            "The datacenter firewall is disabled by default. Before enabling it make sure rules allow access to port 8006 and SSH."),
    };

    /// <summary>Key/value table: one row per option, "Edit" changes the selected value (empty = reset to default).</summary>
    private static TableSpec Options(OptionsSpec o) => new()
    {
        Load = async client =>
        {
            var data = await client.GetAsync<JsonElement>(o.Path);
            var values = new Dictionary<string, string>();
            if (data.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in data.EnumerateObject())
                    values[p.Name] = J.S(data, p.Name);
            }
            var keys = o.Known.Concat(values.Keys.Except(o.Known).OrderBy(k => k)).Where(k => !o.Hidden.Contains(k)).Distinct();
            var rows = keys.Select(k =>
            {
                var v = values.GetValueOrDefault(k, "");
                var shown = o.Choices.TryGetValue(k, out var ch) ? ch.FirstOrDefault(c => c.Value == v).Text ?? v : v;
                return J.Obj(("key", k), ("label", o.Labels.GetValueOrDefault(k, k)), ("value", v), ("shown", v.Length == 0 ? T("по умолчанию", "default") : shown));
            }).ToList();
            return new TableData { Rows = rows };
        },
        Columns = { Col.F(T("Параметр", "Option"), "label", 280), Col.F(T("Значение", "Value"), "shown"), Col.F(T("Ключ", "Key"), "key", 160) },
        Info = o.Info,
        Actions = o.Actions,
        Edit = o.ReadOnly ? null : row =>
        {
            var key = J.S(row, "key");
            var field = o.Choices.TryGetValue(key, out var ch)
                ? Combo("value", J.S(row, "label"), ch.Select(c => (c.Value, c.Text)).ToList(), editable: true)
                : Text("value", J.S(row, "label"), placeholder: T("пусто — значение по умолчанию", "empty = default"));
            return new FormSpec
            {
                Title = J.S(row, "label"),
                Fields = { field },
                Submit = async ctx =>
                {
                    var v = ctx.Form["value"];
                    await ctx.Client.PutAsync(o.Path, v.Length == 0
                        ? new[] { new KeyValuePair<string, string>("delete", key) }
                        : new[] { new KeyValuePair<string, string>(key, v) });
                },
            };
        },
    };

    #endregion

    #region Storage / Backup / Replication

    private static TableSpec Storage() => new()
    {
        Load = ListOf("storage", orderBy: r => J.S(r, "storage")),
        Columns =
        {
            Col.F("ID", "storage", 160), Col.F(T("Тип", "Type"), "type", 100), Col.F(T("Содержимое", "Content"), "content", -2),
            new(T("Путь/цель", "Path/Target"), r => new[] { "path", "export", "share", "pool", "datastore", "vgname", "thinpool", "server" }.Select(k => J.S(r, k)).FirstOrDefault(s => s.Length > 0) ?? "", -2),
            Col.Bool(T("Общее", "Shared"), "shared", 80), Col.Bool(T("Включено", "Enabled"), "disable", 90, invert: true), Col.F(T("Узлы", "Nodes"), "nodes", 120),
        },
        Create =
        {
            StorageForm("dir", T("Каталог", "Directory"), Text("path", T("Каталог", "Directory"), true, placeholder: "/mnt/data"), Text("content", T("Содержимое", "Content"), true, "iso,vztmpl,backup,images,rootdir"), Bool("shared", T("Общее", "Shared"))),
            StorageForm("nfs", "NFS", Text("server", T("Сервер", "Server"), true), Text("export", "Export", true, placeholder: "/export/pve"), Text("content", T("Содержимое", "Content"), true, "images,iso,backup")),
            StorageForm("cifs", "SMB/CIFS", Text("server", T("Сервер", "Server"), true), Text("share", "Share", true), Text("username", T("Пользователь", "Username")),
                new Field { Key = "password", Label = T("Пароль", "Password"), Kind = FieldKind.Password }, Text("domain", T("Домен", "Domain")), Text("content", T("Содержимое", "Content"), true, "images,iso,backup")),
            StorageForm("pbs", "Proxmox Backup Server", Text("server", T("Сервер", "Server"), true), Text("datastore", "Datastore", true), Text("username", T("Пользователь", "Username"), true, "root@pam"),
                new Field { Key = "password", Label = T("Пароль", "Password"), Kind = FieldKind.Password, Required = true }, Text("fingerprint", T("Отпечаток", "Fingerprint")), Text("namespace", "Namespace"), Text("content", T("Содержимое", "Content"), true, "backup")),
        },
        Edit = row => new FormSpec
        {
            Title = T($"Хранилище {J.S(row, "storage")}", $"Storage {J.S(row, "storage")}"),
            Fields = { Text("content", T("Содержимое", "Content"), true), Text("nodes", T("Узлы (пусто — все)", "Nodes (empty = all)")), Bool("disable", T("Отключено", "Disabled")) },
            Submit = Put(r => $"storage/{Seg(J.S(r, "storage"))}"),
        },
        Delete = DeleteAt(r => $"storage/{Seg(J.S(r, "storage"))}"),
        Actions = { Toggle("disable", r => $"storage/{Seg(J.S(r, "storage"))}", inverted: true) },
        Info = T("Удаление здесь убирает хранилище из конфигурации, данные на диске остаются.", "Removing a storage here only removes it from the configuration; data on disk is kept."),
    };

    private static FormSpec StorageForm(string type, string title, params Field[] fields)
    {
        var form = new FormSpec
        {
            Title = T($"Добавить: {title}", $"Add: {title}"),
            MenuText = title,
            Submit = Post("storage", _ => new[] { new KeyValuePair<string, string>("type", type) }),
        };
        form.Fields.Add(Text("storage", "ID", true));
        form.Fields.AddRange(fields);
        form.Fields.Add(Text("nodes", T("Узлы (пусто — все)", "Nodes (empty = all)")));
        return form;
    }

    private static readonly HashSet<string> BackupJobMeta = new() { "id", "type", "schedule", "enabled", "comment", "next-run", "node", "repeat-missed", "starttime", "dow", "digest" };

    private static IReadOnlyList<(string, string)> BackupModes() => new[] { ("snapshot", T("Снапшот", "Snapshot")), ("suspend", T("Приостановка", "Suspend")), ("stop", T("Остановка", "Stop")) };

    private static IReadOnlyList<(string, string)> Compressions() => new[] { ("zstd", "ZSTD"), ("lzo", "LZO"), ("gzip", "GZIP"), ("0", T("Нет", "None")) };

    private static List<Field> BackupFields() => new()
    {
        Combo("storage", T("Хранилище", "Storage"), load: Lookups.Storages("backup"), required: true),
        Text("schedule", T("Расписание", "Schedule"), true, "21:00", "sat 02:00, */6:00, mon..fri 22:30"),
        Combo("node", T("Узел (пусто — все)", "Node (empty = all)"), load: Lookups.Nodes),
        Bool("all", T("Все гостевые системы", "All guests"), true),
        Text("vmid", T("ID гостей (если не «все»)", "Guest IDs (if not all)"), placeholder: "100,101,200"),
        Combo("mode", T("Режим", "Mode"), BackupModes(), required: true, def: "snapshot"),
        Combo("compress", T("Сжатие", "Compression"), Compressions(), def: "zstd"),
        Text("notes-template", T("Шаблон заметки", "Notes template"), def: "{{guestname}}"),
        Text("prune-backups", T("Хранение", "Retention"), placeholder: "keep-last=3,keep-weekly=2"),
        Bool("enabled", T("Включено", "Enabled"), true),
        Comment(),
    };

    private static TableSpec Backup() => new()
    {
        Load = ListOf("cluster/backup", orderBy: r => J.S(r, "id")),
        Columns =
        {
            Col.Bool(T("Вкл.", "Enabled"), "enabled", 60, def: true), new(T("Узел", "Node"), r => J.Has(r, "node") ? J.S(r, "node") : T("Все", "All"), 100),
            Col.F(T("Расписание", "Schedule"), "schedule", 140), Col.Time(T("Следующий запуск", "Next Run"), "next-run"),
            Col.F(T("Хранилище", "Storage"), "storage", 120), Col.F(T("Комментарий", "Comment"), "comment"),
            Col.F(T("Хранение", "Retention"), "prune-backups"),
            new(T("Выбор", "Selection"), r => J.B(r, "all") ? T("Все", "All") + (J.Has(r, "exclude") ? T($", кроме {J.S(r, "exclude")}", $", except {J.S(r, "exclude")}") : "")
                : J.Has(r, "pool") ? T($"Пул {J.S(r, "pool")}", $"Pool {J.S(r, "pool")}") : J.S(r, "vmid")),
        },
        Create =
        {
            new FormSpec
            {
                Title = T("Новое задание резервного копирования", "Create Backup Job"),
                Fields = BackupFields(),
                Submit = Post("cluster/backup", ctx => ctx.Form["vmid"].Length > 0 ? new[] { new KeyValuePair<string, string>("all", "0") } : Array.Empty<KeyValuePair<string, string>>()),
            },
        },
        Edit = row => new FormSpec
        {
            Title = T("Задание резервного копирования", "Backup Job"),
            Fields = BackupFields(),
            Submit = Put(r => $"cluster/backup/{Seg(J.S(r, "id"))}"),
        },
        Delete = DeleteAt(r => $"cluster/backup/{Seg(J.S(r, "id"))}"),
        RowName = r => $"{J.S(r, "schedule")} → {J.S(r, "storage")}",
        Actions =
        {
            new TableAction
            {
                Text = T("Запустить сейчас", "Run now"),
                Glyph = "",
                Run = async ctx =>
                {
                    var job = ctx.Row;
                    var nodes = J.Has(job, "node")
                        ? J.S(job, "node").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList()
                        : Session.Current!.Resources.Where(r => r.Type == "node" && r.IsOnline).Select(r => r.Node!).ToList();
                    if (!await Dialogs.ConfirmAsync(ctx.XamlRoot, T("Запустить задание?", "Run job?"),
                            T($"Запустить резервное копирование на узлах: {string.Join(", ", nodes)}?", $"Start backup now on nodes: {string.Join(", ", nodes)}?"), T("Запустить", "Run")))
                        return;
                    var pairs = job.EnumerateObject().Where(p => !BackupJobMeta.Contains(p.Name))
                        .Select(p => new KeyValuePair<string, string>(p.Name, J.S(job, p.Name))).Where(p => p.Value.Length > 0).ToList();
                    foreach (var node in nodes)
                    {
                        var upid = await ctx.Client.PostAsync($"nodes/{Seg(node)}/vzdump", pairs);
                        Session.Current?.NotifyTaskStarted(upid?.ValueKind == JsonValueKind.String ? upid.Value.GetString() : null);
                    }
                },
            },
            Toggle("enabled", r => $"cluster/backup/{Seg(J.S(r, "id"))}", inverted: false),
        },
    };

    private static TableSpec Replication() => new()
    {
        Load = ListOf("cluster/replication", orderBy: r => J.S(r, "id")),
        Columns =
        {
            Col.Bool(T("Вкл.", "Enabled"), "disable", 60, invert: true), Col.F(T("Гость", "Guest"), "guest", 80), Col.F(T("Задание", "Job"), "id", 100),
            Col.F(T("Целевой узел", "Target"), "target", 120), Col.F(T("Расписание", "Schedule"), "schedule", 120),
            new(T("Ограничение", "Rate limit"), r => J.Has(r, "rate") ? J.S(r, "rate") + " MB/s" : T("нет", "none"), 110), Col.F(T("Комментарий", "Comment"), "comment"),
        },
        Create =
        {
            new FormSpec
            {
                Title = T("Новое задание репликации", "Create Replication Job"),
                Fields =
                {
                    Combo("guest", T("Гость", "Guest"), load: Lookups.Guests, required: true),
                    Combo("target", T("Целевой узел", "Target"), load: Lookups.Nodes, required: true),
                    Text("schedule", T("Расписание", "Schedule"), def: "*/15"),
                    new Field { Key = "rate", Label = T("Ограничение, МБ/с", "Rate limit (MB/s)"), Kind = FieldKind.Number },
                    Comment(),
                },
                Submit = async ctx =>
                {
                    var guest = ctx.Form["guest"];
                    var used = ctx.Rows.Where(r => J.S(r, "guest") == guest).Select(r => (int)(J.D(r, "jobnum") ?? 0)).ToList();
                    var num = used.Count == 0 ? 0 : used.Max() + 1;
                    var pairs = ctx.Form.Pairs(new[] { "guest" }).ToList();
                    pairs.Add(new("id", $"{guest}-{num}"));
                    pairs.Add(new("type", "local"));
                    await ctx.Client.PostAsync("cluster/replication", pairs);
                },
            },
        },
        Edit = row => new FormSpec
        {
            Title = T($"Репликация {J.S(row, "id")}", $"Replication {J.S(row, "id")}"),
            Fields = { Text("schedule", T("Расписание", "Schedule"), true), new Field { Key = "rate", Label = T("Ограничение, МБ/с", "Rate limit (MB/s)"), Kind = FieldKind.Number }, Comment() },
            Submit = Put(r => $"cluster/replication/{Seg(J.S(r, "id"))}"),
        },
        Delete = DeleteAt(r => $"cluster/replication/{Seg(J.S(r, "id"))}"),
        Actions = { Toggle("disable", r => $"cluster/replication/{Seg(J.S(r, "id"))}", inverted: true) },
        EmptyText = T("Заданий репликации нет. Репликация работает только с хранилищами ZFS.", "No replication jobs. Replication requires ZFS storage."),
    };

    #endregion

    #region Permissions

    private static string AclTypeText(string t) => t switch { "group" => T("Группа", "Group"), "token" => T("Токен", "Token"), _ => T("Пользователь", "User") };

    private static string AclParam(string t) => t switch { "group" => "groups", "token" => "tokens", _ => "users" };

    private static TableSpec Acl() => new()
    {
        Load = ListOf("access/acl", orderBy: r => J.S(r, "path")),
        Columns =
        {
            Col.F(T("Путь", "Path"), "path", -2), new(T("Тип", "Type"), r => AclTypeText(J.S(r, "type")), 120),
            Col.F(T("Пользователь/группа/токен", "User/Group/API Token"), "ugid", -2), Col.F(T("Роль", "Role"), "roleid", -1), Col.Bool(T("Наследование", "Propagate"), "propagate", 110),
        },
        Create =
        {
            new FormSpec
            {
                Title = T("Добавить права", "Add Permission"),
                Fields =
                {
                    Text("path", T("Путь", "Path"), true, "/", "/, /vms/100, /storage/local, /pool/name"),
                    Combo("type", T("Кому", "For"), new[] { ("user", T("Пользователю", "User")), ("group", T("Группе", "Group")), ("token", T("API-токену", "API Token")) }, required: true, def: "user"),
                    Combo("ugid", T("Пользователь, группа или токен", "User, group or token"), load: async c => (await Lookups.Users(c)).Concat(await Lookups.Groups(c)).ToList(), required: true, editable: true),
                    Combo("roles", T("Роль", "Role"), load: Lookups.Roles, required: true),
                    Bool("propagate", T("Наследовать вниз по дереву", "Propagate"), true),
                },
                Submit = async ctx =>
                {
                    var f = ctx.Form;
                    await ctx.Client.PutAsync("access/acl", new KeyValuePair<string, string>[]
                    {
                        new("path", f["path"]), new("roles", f["roles"]), new(AclParam(f["type"]), f["ugid"]), new("propagate", f["propagate"]),
                    });
                },
            },
        },
        Delete = async ctx => await ctx.Client.PutAsync("access/acl", new KeyValuePair<string, string>[]
        {
            new("path", J.S(ctx.Row, "path")), new("roles", J.S(ctx.Row, "roleid")), new(AclParam(J.S(ctx.Row, "type")), J.S(ctx.Row, "ugid")), new("delete", "1"),
        }),
        RowName = r => $"{J.S(r, "ugid")} → {J.S(r, "roleid")} @ {J.S(r, "path")}",
    };

    private static List<Field> UserFields() => new()
    {
        Text("userid", T("Пользователь (имя@realm)", "User name (name@realm)"), true, placeholder: "ivan@pve", createOnly: true),
        new Field { Key = "password", Label = T("Пароль (для realm pve)", "Password (pve realm)"), Kind = FieldKind.Password, CreateOnly = true },
        Text("firstname", T("Имя", "First Name")),
        Text("lastname", T("Фамилия", "Last Name")),
        Text("email", "E-mail"),
        Text("groups", T("Группы (через запятую)", "Groups (comma separated)")),
        Bool("enable", T("Включён", "Enabled"), true),
        Text("expire", T("Срок действия (unix-время, 0 — бессрочно)", "Expire (unix time, 0 = never)")),
        Comment(),
    };

    private static TableSpec Users() => new()
    {
        Load = ListOf("access/users?full=1", orderBy: r => J.S(r, "userid")),
        Columns =
        {
            new(T("Пользователь", "User name"), r => J.S(r, "userid").Split('@')[0], -1), new(T("Realm", "Realm"), r => J.S(r, "userid").Split('@').ElementAtOrDefault(1) ?? "", 90),
            Col.Bool(T("Включён", "Enabled"), "enable", 90, def: true), new(T("Срок", "Expire"), r => J.Long(r, "expire") is > 0 and var e ? Fmt.UnixTime(e) : T("никогда", "never"), 150),
            new(T("Имя", "Name"), r => $"{J.S(r, "firstname")} {J.S(r, "lastname")}".Trim(), -1), Col.F("E-mail", "email", -1),
            Col.F(T("Группы", "Groups"), "groups", -1), Col.F(T("Комментарий", "Comment"), "comment", -1),
        },
        Create = { new FormSpec { Title = T("Новый пользователь", "Add User"), Fields = UserFields(), Submit = Post("access/users") } },
        Edit = row => new FormSpec { Title = J.S(row, "userid"), Fields = UserFields(), Submit = Put(r => $"access/users/{Seg(J.S(r, "userid"))}") },
        Delete = DeleteAt(r => $"access/users/{Seg(J.S(r, "userid"))}"),
        RowName = r => J.S(r, "userid"),
        Actions =
        {
            new TableAction
            {
                Text = T("Сменить пароль", "Password"),
                Glyph = "",
                Run = async ctx =>
                {
                    var userid = J.S(ctx.Row, "userid");
                    var form = new FormSpec
                    {
                        Title = T($"Пароль для {userid}", $"Password for {userid}"),
                        Fields =
                        {
                            new Field { Key = "password", Label = T("Новый пароль", "New password"), Kind = FieldKind.Password, Required = true },
                            new Field { Key = "confirmation-password", Label = T("Ваш текущий пароль (PVE 8.1+)", "Your current password (PVE 8.1+)"), Kind = FieldKind.Password },
                        },
                        Submit = async f => await f.Client.PutAsync("access/password", f.Form.Pairs().Append(new("userid", userid))),
                    };
                    await FormDialog.ShowAsync(ctx.XamlRoot, ctx.Client, form, null, ctx.Rows);
                },
            },
        },
    };

    private static TableSpec Tokens() => new()
    {
        Load = ListOf("access/users?full=1", flatten: u =>
            u.TryGetProperty("tokens", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Select(tok => J.Obj(("userid", J.S(u, "userid")), ("tokenid", J.S(tok, "tokenid")), ("expire", J.S(tok, "expire")),
                    ("privsep", J.S(tok, "privsep")), ("comment", J.S(tok, "comment"))))
                : Enumerable.Empty<JsonElement>()),
        Columns =
        {
            Col.F(T("Пользователь", "User"), "userid", -1), Col.F(T("ID токена", "Token Name"), "tokenid", -1),
            new(T("Срок", "Expire"), r => J.Long(r, "expire") is > 0 and var e ? Fmt.UnixTime(e) : T("никогда", "never"), 150),
            Col.Bool(T("Разделение прав", "Privilege Separation"), "privsep", 160, def: true), Col.F(T("Комментарий", "Comment"), "comment", -2),
        },
        Create =
        {
            new FormSpec
            {
                Title = T("Новый API-токен", "Add API Token"),
                Fields =
                {
                    Combo("userid", T("Пользователь", "User"), load: Lookups.Users, required: true),
                    Text("tokenid", T("ID токена", "Token ID"), true, placeholder: "uprox"),
                    Bool("privsep", T("Разделение прав (нужно выдать права токену отдельно)", "Privilege Separation"), true),
                    Text("expire", T("Срок действия (unix-время, пусто — бессрочно)", "Expire (unix time, empty = never)")),
                    Comment(),
                },
                Submit = async ctx =>
                {
                    var f = ctx.Form;
                    var data = await ctx.Client.PostAsync($"access/users/{Seg(f["userid"])}/token/{Seg(f["tokenid"])}", f.Pairs(new[] { "userid", "tokenid" }));
                    var full = data is { } d ? J.S(d, "full-tokenid") : "";
                    var secret = data is { } d2 ? J.S(d2, "value") : "";
                    ctx.ThenShow = () => ShowTokenSecretAsync(ctx.XamlRoot, full, secret);
                },
            },
        },
        Edit = row => new FormSpec
        {
            Title = $"{J.S(row, "userid")}!{J.S(row, "tokenid")}",
            Fields = { Bool("privsep", T("Разделение прав", "Privilege Separation"), true), Text("expire", T("Срок действия (unix-время)", "Expire (unix time)")), Comment() },
            Submit = Put(r => $"access/users/{Seg(J.S(r, "userid"))}/token/{Seg(J.S(r, "tokenid"))}"),
        },
        Delete = DeleteAt(r => $"access/users/{Seg(J.S(r, "userid"))}/token/{Seg(J.S(r, "tokenid"))}"),
        RowName = r => $"{J.S(r, "userid")}!{J.S(r, "tokenid")}",
    };

    private static async Task ShowTokenSecretAsync(XamlRoot root, string id, string secret)
    {
        var panel = new StackPanel { Spacing = 10, Width = 480 };
        panel.Children.Add(new InfoBar
        {
            IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
            Message = T("Скопируйте секрет сейчас: позже его нельзя будет посмотреть.", "Copy the secret now: it will not be shown again."),
        });
        panel.Children.Add(new TextBox { Header = T("ID токена", "Token ID"), Text = id, IsReadOnly = true });
        panel.Children.Add(new TextBox { Header = T("Секрет", "Secret"), Text = secret, IsReadOnly = true, FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["MonoFontFamily"] });
        var dialog = new ContentDialog
        {
            Title = T("Токен создан", "Token created"),
            Content = panel,
            PrimaryButtonText = T("Копировать секрет", "Copy secret"),
            CloseButtonText = T("Закрыть", "Close"),
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
            pkg.SetText(secret);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
            dialog.PrimaryButtonText = T("Скопировано", "Copied");
        };
        await Dialogs.ShowAsync(dialog, root);
    }

    private static TableSpec Tfa() => new()
    {
        Load = ListOf("access/tfa", flatten: u =>
            u.TryGetProperty("entries", out var e) && e.ValueKind == JsonValueKind.Array
                ? e.EnumerateArray().Select(x => J.Obj(("userid", J.S(u, "userid")), ("id", J.S(x, "id")), ("type", J.S(x, "type")),
                    ("description", J.S(x, "description")), ("created", J.S(x, "created")), ("enable", J.S(x, "enable"))))
                : Enumerable.Empty<JsonElement>()),
        Columns =
        {
            Col.F(T("Пользователь", "User"), "userid", -1), Col.F(T("Тип", "Type"), "type", 110), Col.F(T("Описание", "Description"), "description", -2),
            Col.Time(T("Создан", "Created"), "created"), Col.Bool(T("Включён", "Enabled"), "enable", 90, def: true),
        },
        Delete = DeleteAt(r => $"access/tfa/{Seg(J.S(r, "userid"))}/{Seg(J.S(r, "id"))}"),
        RowName = r => $"{J.S(r, "userid")}: {J.S(r, "type")} {J.S(r, "description")}",
        Info = T("Добавлять TOTP и WebAuthn удобнее в веб-интерфейсе: там показывается QR-код. Здесь можно просмотреть и удалить факторы.",
            "Adding TOTP/WebAuthn needs a QR code / browser, use the web UI for that. Here you can review and remove factors."),
    };

    private static TableSpec Groups() => new()
    {
        Load = ListOf("access/groups", orderBy: r => J.S(r, "groupid")),
        Columns = { Col.F(T("Группа", "Group"), "groupid", -1), Col.F(T("Пользователи", "Users"), "users", -2), Col.F(T("Комментарий", "Comment"), "comment", -2) },
        Create = { new FormSpec { Title = T("Новая группа", "Create Group"), Fields = { Text("groupid", T("Имя", "Name"), true, createOnly: true), Comment() }, Submit = Post("access/groups") } },
        Edit = row => new FormSpec { Title = J.S(row, "groupid"), Fields = { Comment() }, Submit = Put(r => $"access/groups/{Seg(J.S(r, "groupid"))}") },
        Delete = DeleteAt(r => $"access/groups/{Seg(J.S(r, "groupid"))}"),
    };

    private static TableSpec Pools() => new()
    {
        Load = ListOf("pools", orderBy: r => J.S(r, "poolid")),
        Columns = { Col.F(T("Пул", "Name"), "poolid", -1), Col.F(T("Комментарий", "Comment"), "comment", -3) },
        Create = { new FormSpec { Title = T("Новый пул", "Create Pool"), Fields = { Text("poolid", T("Имя", "Name"), true, createOnly: true), Comment() }, Submit = Post("pools") } },
        Edit = row => new FormSpec { Title = J.S(row, "poolid"), Fields = { Comment() }, Submit = Put(r => $"pools/{Seg(J.S(r, "poolid"))}") },
        Delete = DeleteAt(r => $"pools/{Seg(J.S(r, "poolid"))}"),
    };

    private static TableSpec Roles() => new()
    {
        Load = ListOf("access/roles", orderBy: r => (J.B(r, "special") ? "0" : "1") + J.S(r, "roleid")),
        Columns = { Col.F(T("Роль", "Name"), "roleid", 200), Col.Bool(T("Встроенная", "Built-In"), "special", 100), Col.F(T("Привилегии", "Privileges"), "privs") },
        Create = { new FormSpec { Title = T("Новая роль", "Create Role"), Fields = { Text("roleid", T("Имя", "Name"), true, createOnly: true), Text("privs", T("Привилегии (через запятую)", "Privileges (comma separated)"), placeholder: "VM.PowerMgmt,VM.Console") }, Submit = Post("access/roles") } },
        Edit = row => J.B(row, "special")
            ? new FormSpec { Title = J.S(row, "roleid"), Fields = { Text("privs", T("Привилегии (встроенную роль менять нельзя)", "Privileges (built-in role is read-only)")) }, Submit = _ => Task.CompletedTask }
            : new FormSpec { Title = J.S(row, "roleid"), Fields = { Text("privs", T("Привилегии", "Privileges")) }, Submit = Put(r => $"access/roles/{Seg(J.S(r, "roleid"))}") },
        Delete = async ctx =>
        {
            if (J.B(ctx.Row, "special")) throw new InvalidOperationException(T("Встроенную роль удалить нельзя.", "Built-in roles cannot be removed."));
            await ctx.Client.DeleteAsync($"access/roles/{Seg(J.S(ctx.Row, "roleid"))}");
        },
    };

    private static TableSpec Realms() => new()
    {
        Load = ListOf("access/domains"),
        Columns = { Col.F("Realm", "realm", 140), Col.F(T("Тип", "Type"), "type", 100), Col.Bool(T("По умолчанию", "Default"), "default", 120), Col.F("TFA", "tfa", 120), Col.F(T("Комментарий", "Comment"), "comment") },
        Info = T("Настройка LDAP/AD/OpenID требует многих параметров и пока доступна в веб-интерфейсе.", "LDAP/AD/OpenID realms have many settings; configure them in the web UI for now."),
    };

    #endregion

    #region HA

    private static TableSpec HaStatus() => new()
    {
        Load = ListOf("cluster/ha/status/current"),
        Columns = { Col.F(T("Тип", "Type"), "type", 120), Col.F("ID", "id", 160), Col.F(T("Состояние", "Status"), "status") },
        EmptyText = T("HA не используется.", "HA is not in use."),
    };

    private static List<Field> HaFields() => new()
    {
        Combo("sid", T("Гостевая система", "VM/CT"), load: Lookups.HaSids, required: true, createOnly: true),
        Combo("state", T("Требуемое состояние", "Request State"), Lookups.Pairs("started", "stopped", "ignored", "disabled"), def: "started"),
        Text("group", T("Группа", "Group")),
        new Field { Key = "max_restart", Label = T("Макс. перезапусков", "Max. Restart"), Kind = FieldKind.Number, Default = "1" },
        new Field { Key = "max_relocate", Label = T("Макс. переносов", "Max. Relocate"), Kind = FieldKind.Number, Default = "1" },
        Comment(),
    };

    private static TableSpec HaResources() => new()
    {
        Load = ListOf("cluster/ha/resources", orderBy: r => J.S(r, "sid")),
        Columns =
        {
            Col.F("ID", "sid", 120), Col.F(T("Состояние", "State"), "state", 110), Col.F(T("Группа", "Group"), "group", 120),
            Col.F(T("Макс. перезапусков", "Max. Restart"), "max_restart", 140), Col.F(T("Макс. переносов", "Max. Relocate"), "max_relocate", 140), Col.F(T("Комментарий", "Comment"), "comment"),
        },
        Create = { new FormSpec { Title = T("Добавить ресурс HA", "Add HA Resource"), Fields = HaFields(), Submit = Post("cluster/ha/resources") } },
        Edit = row => new FormSpec { Title = J.S(row, "sid"), Fields = HaFields(), Submit = Put(r => $"cluster/ha/resources/{Seg(J.S(r, "sid"))}") },
        Delete = DeleteAt(r => $"cluster/ha/resources/{Seg(J.S(r, "sid"))}"),
        OpenResource = r => J.S(r, "sid") is var s && s.Length > 3 ? (s.StartsWith("vm:") ? "qemu/" : "lxc/") + s[3..] : null,
    };

    private static TableSpec HaGroups() => new()
    {
        Load = ListOf("cluster/ha/groups", orderBy: r => J.S(r, "group")),
        Columns =
        {
            Col.F(T("Группа", "Group"), "group", 150), Col.F(T("Узлы", "Nodes"), "nodes", -2), Col.Bool(T("Ограниченная", "Restricted"), "restricted", 120),
            Col.Bool(T("Без возврата", "Nofailback"), "nofailback", 120), Col.F(T("Комментарий", "Comment"), "comment", -1),
        },
        Create =
        {
            new FormSpec
            {
                Title = T("Новая группа HA", "Create HA Group"),
                Fields = { Text("group", "ID", true, createOnly: true), Text("nodes", T("Узлы с приоритетами", "Nodes with priority"), true, placeholder: "pve1:2,pve2:1"), Bool("restricted", T("Ограниченная", "Restricted")), Bool("nofailback", T("Без возврата", "Nofailback")), Comment() },
                Submit = Post("cluster/ha/groups", _ => new[] { new KeyValuePair<string, string>("type", "group") }),
            },
        },
        Edit = row => new FormSpec
        {
            Title = J.S(row, "group"),
            Fields = { Text("nodes", T("Узлы с приоритетами", "Nodes with priority"), true), Bool("restricted", T("Ограниченная", "Restricted")), Bool("nofailback", T("Без возврата", "Nofailback")), Comment() },
            Submit = Put(r => $"cluster/ha/groups/{Seg(J.S(r, "group"))}"),
        },
        Delete = DeleteAt(r => $"cluster/ha/groups/{Seg(J.S(r, "group"))}"),
        MapError = ex => NotAvailable(ex, "Группы HA недоступны: в Proxmox VE 9 они заменены правилами привязки (affinity rules).", "HA groups are not available: Proxmox VE 9 replaced them with affinity rules."),
    };

    private static UIElement FencingInfo()
    {
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T("Proxmox VE использует фенсинг на основе watchdog. По умолчанию это программный softdog; аппаратный watchdog настраивается в /etc/default/pve-ha-manager. "
                     + "Если узел теряет связь с кворумом, watchdog перезагружает его, и HA-ресурсы безопасно запускаются на других узлах.",
                "Proxmox VE uses watchdog-based fencing. By default the software softdog is used; a hardware watchdog can be set in /etc/default/pve-ha-manager. "
                + "When a node loses quorum, the watchdog resets it so HA resources can be safely recovered on other nodes."),
        };
        var card = new Border { Child = text };
        card.Style = (Style)Application.Current.Resources["CardStyle"];
        return card;
    }

    #endregion

    #region SDN

    private static TableAction SdnApply() => new()
    {
        Text = T("Применить", "Apply"),
        Glyph = "",
        NeedsRow = false,
        Run = async ctx =>
        {
            if (!await Dialogs.ConfirmAsync(ctx.XamlRoot, T("Применить SDN?", "Apply SDN?"),
                    T("Применить ожидающие изменения SDN на всех узлах? Сетевые интерфейсы будут перезагружены.", "Apply pending SDN changes on all nodes? Network interfaces will be reloaded."), T("Применить", "Apply")))
                return;
            var upid = await ctx.Client.PutAsync("cluster/sdn");
            Session.Current?.NotifyTaskStarted(upid?.ValueKind == JsonValueKind.String ? upid.Value.GetString() : null);
        },
    };

    private static TableSpec SdnStatus() => new()
    {
        Load = async client =>
        {
            var rows = await client.GetAsync<List<JsonElement>>("cluster/resources?type=sdn");
            return new TableData { Rows = rows.OrderBy(r => J.S(r, "sdn")).ThenBy(r => J.S(r, "node")).ToList() };
        },
        Columns = { Col.F("SDN", "sdn", -1), Col.F(T("Узел", "Node"), "node", -1), Col.F(T("Состояние", "Status"), "status", -1) },
        Actions = { SdnApply() },
    };

    private static TableSpec SdnZones() => new()
    {
        Load = ListOf("cluster/sdn/zones", orderBy: r => J.S(r, "zone")),
        Columns = { Col.F(T("Зона", "ID"), "zone", 140), Col.F(T("Тип", "Type"), "type", 100), Col.F("MTU", "mtu", 80), Col.F("IPAM", "ipam", 100), Col.F(T("Узлы", "Nodes"), "nodes"), Col.F(T("Ожидает", "State"), "state", 100) },
        Create =
        {
            new FormSpec
            {
                Title = T("Новая зона", "Add Zone"),
                Fields =
                {
                    Text("zone", "ID", true, placeholder: "zone1"),
                    Combo("type", T("Тип", "Type"), Lookups.Pairs("simple", "vlan", "qinq", "vxlan", "evpn"), required: true, def: "simple"),
                    Text("bridge", T("Мост (для VLAN/QinQ)", "Bridge (VLAN/QinQ)"), placeholder: "vmbr0"),
                    Text("peers", T("Пиры (для VXLAN)", "Peers (VXLAN)")),
                    Text("nodes", T("Узлы (пусто — все)", "Nodes (empty = all)")),
                    Text("ipam", "IPAM", def: "pve"),
                },
                Submit = Post("cluster/sdn/zones"),
            },
        },
        Delete = DeleteAt(r => $"cluster/sdn/zones/{Seg(J.S(r, "zone"))}"),
        Actions = { SdnApply() },
    };

    private static TableSpec SdnVnets() => new()
    {
        Load = ListOf("cluster/sdn/vnets", orderBy: r => J.S(r, "vnet")),
        Columns = { Col.F("VNet", "vnet", 140), Col.F(T("Зона", "Zone"), "zone", 140), Col.F(T("Псевдоним", "Alias"), "alias"), Col.F("Tag", "tag", 80), Col.Bool("VLAN aware", "vlanaware", 110) },
        Create =
        {
            new FormSpec
            {
                Title = T("Новый VNet", "Create VNet"),
                Fields = { Text("vnet", T("Имя", "Name"), true, createOnly: true), Combo("zone", T("Зона", "Zone"), load: Lookups.Zones, required: true), Text("alias", T("Псевдоним", "Alias")), new Field { Key = "tag", Label = "Tag", Kind = FieldKind.Number }, Bool("vlanaware", "VLAN aware") },
                Submit = Post("cluster/sdn/vnets"),
            },
        },
        Delete = DeleteAt(r => $"cluster/sdn/vnets/{Seg(J.S(r, "vnet"))}"),
        Actions = { SdnApply() },
    };

    private static TableSpec SdnControllers() => new()
    {
        Load = ListOf("cluster/sdn/controllers"),
        Columns = { Col.F(T("Контроллер", "Controller"), "controller", 160), Col.F(T("Тип", "Type"), "type", 100), Col.F("ASN", "asn", 100), Col.F(T("Пиры", "Peers"), "peers"), Col.F(T("Узел", "Node"), "node", 120) },
        Delete = DeleteAt(r => $"cluster/sdn/controllers/{Seg(J.S(r, "controller"))}"),
        EmptyText = T("Контроллеров нет (нужны для EVPN/BGP).", "No controllers (needed for EVPN/BGP)."),
    };

    private static TableSpec SdnIpam() => new()
    {
        Load = ListOf("cluster/sdn/ipams"),
        Columns = { Col.F("IPAM", "ipam", 160), Col.F(T("Тип", "Type"), "type", 120), Col.F("URL", "url") },
    };

    #endregion

    #region ACME

    private static TableSpec AcmeAccounts() => new()
    {
        Load = ListOf("cluster/acme/account"),
        Columns = { Col.F(T("Учётная запись", "Account Name"), "name") },
        Delete = DeleteAt(r => $"cluster/acme/account/{Seg(J.S(r, "name"))}"),
        EmptyText = T("Учётных записей ACME нет. Регистрация (с принятием условий ЦС) выполняется в веб-интерфейсе.", "No ACME accounts. Registration (accepting the CA terms) is done in the web UI."),
    };

    private static TableSpec AcmePlugins() => new()
    {
        Load = ListOf("cluster/acme/plugins"),
        Columns = { Col.F(T("Плагин", "Plugin"), "plugin", 160), Col.F(T("Тип", "Type"), "type", 100), Col.F("API", "api", 160), Col.Bool(T("Включён", "Enabled"), "disable", 100, invert: true) },
        Delete = DeleteAt(r => $"cluster/acme/plugins/{Seg(J.S(r, "plugin"))}"),
    };

    #endregion

    #region Firewall

    private static List<Field> RuleFields() => new()
    {
        Combo("type", T("Направление", "Direction"), new[] { ("in", T("Входящие (in)", "in")), ("out", T("Исходящие (out)", "out")) }, required: true, def: "in"),
        Combo("action", T("Действие", "Action"), Lookups.Pairs("ACCEPT", "DROP", "REJECT"), required: true, def: "ACCEPT"),
        Bool("enable", T("Включено", "Enable"), true),
        Combo("macro", T("Макрос", "Macro"), Lookups.Pairs("SSH", "HTTP", "HTTPS", "DNS", "Ping", "SMB", "NFS", "RDP"), editable: true),
        Text("iface", T("Интерфейс", "Interface")),
        Text("source", T("Источник", "Source"), placeholder: "192.168.1.0/24"),
        Text("dest", T("Назначение", "Destination")),
        Combo("proto", T("Протокол", "Protocol"), Lookups.Pairs("tcp", "udp", "icmp", "ipv6-icmp"), editable: true),
        Text("dport", T("Порт назначения", "Dest. port"), placeholder: "8006"),
        Text("sport", T("Порт источника", "Source port")),
        Comment(),
    };

    /// <param name="basePath">"cluster/firewall" or "nodes/{node}/firewall".</param>
    private static TableSpec FirewallRules(string basePath = "cluster/firewall") => new()
    {
        Load = ListOf($"{basePath}/rules", orderBy: r => J.D(r, "pos")),
        Columns =
        {
            Col.F("#", "pos", 40), Col.Bool(T("Вкл.", "On"), "enable", 60), Col.F(T("Тип", "Type"), "type", 60), Col.F(T("Действие", "Action"), "action", 90),
            Col.F(T("Макрос", "Macro"), "macro", 80), Col.F(T("Интерфейс", "Interface"), "iface", 90), Col.F(T("Источник", "Source"), "source", -1),
            Col.F(T("Назначение", "Destination"), "dest", -1), Col.F(T("Протокол", "Protocol"), "proto", 80), Col.F(T("Порт", "D.Port"), "dport", 80),
            Col.F(T("Комментарий", "Comment"), "comment", -1),
        },
        Create = { new FormSpec { Title = T("Новое правило", "Add Rule"), Fields = RuleFields(), Submit = Post($"{basePath}/rules") } },
        Edit = row => new FormSpec { Title = T($"Правило #{J.S(row, "pos")}", $"Rule #{J.S(row, "pos")}"), Fields = RuleFields(), Submit = Put(r => $"{basePath}/rules/{J.S(r, "pos")}") },
        Delete = DeleteAt(r => $"{basePath}/rules/{J.S(r, "pos")}"),
        RowName = r => $"#{J.S(r, "pos")} {J.S(r, "type")} {J.S(r, "action")} {J.S(r, "macro")}{J.S(r, "dport")}",
        Actions = { Toggle("enable", r => $"{basePath}/rules/{J.S(r, "pos")}", inverted: false) },
    };

    private static TableSpec FirewallGroups() => new()
    {
        Load = ListOf("cluster/firewall/groups"),
        Columns = { Col.F(T("Группа", "Group"), "group", 200), Col.F(T("Комментарий", "Comment"), "comment") },
        Create = { new FormSpec { Title = T("Новая группа безопасности", "Create Security Group"), Fields = { Text("group", T("Имя", "Name"), true), Comment() }, Submit = Post("cluster/firewall/groups") } },
        Delete = DeleteAt(r => $"cluster/firewall/groups/{Seg(J.S(r, "group"))}"),
        Info = T("Правила внутри группы редактируются в веб-интерфейсе.", "Rules inside a group are edited in the web UI."),
    };

    private static TableSpec FirewallAliases() => new()
    {
        Load = ListOf("cluster/firewall/aliases"),
        Columns = { Col.F(T("Имя", "Name"), "name", 200), Col.F("IP/CIDR", "cidr", 220), Col.F(T("Комментарий", "Comment"), "comment") },
        Create = { new FormSpec { Title = T("Новый псевдоним", "Add Alias"), Fields = { Text("name", T("Имя", "Name"), true, createOnly: true), Text("cidr", "IP/CIDR", true), Comment() }, Submit = Post("cluster/firewall/aliases") } },
        Edit = row => new FormSpec { Title = J.S(row, "name"), Fields = { Text("cidr", "IP/CIDR", true), Comment() }, Submit = Put(r => $"cluster/firewall/aliases/{Seg(J.S(r, "name"))}") },
        Delete = DeleteAt(r => $"cluster/firewall/aliases/{Seg(J.S(r, "name"))}"),
    };

    private static TableSpec FirewallIpsets() => new()
    {
        Load = ListOf("cluster/firewall/ipset"),
        Columns = { Col.F(T("Имя", "Name"), "name", 200), Col.F(T("Комментарий", "Comment"), "comment") },
        Create = { new FormSpec { Title = T("Новый IPSet", "Create IPSet"), Fields = { Text("name", T("Имя", "Name"), true), Comment() }, Submit = Post("cluster/firewall/ipset") } },
        Delete = DeleteAt(r => $"cluster/firewall/ipset/{Seg(J.S(r, "name"))}"),
    };

    #endregion

    #region Metrics / Mappings / Notifications / Support

    private static TableSpec Metrics() => new()
    {
        Load = ListOf("cluster/metrics/server"),
        Columns = { Col.F(T("Имя", "Name"), "id", 160), Col.F(T("Тип", "Type"), "type", 100), Col.Bool(T("Включён", "Enabled"), "disable", 100, invert: true), Col.F(T("Сервер", "Server"), "server"), Col.F(T("Порт", "Port"), "port", 80) },
        Create =
        {
            new FormSpec
            {
                Title = "InfluxDB", MenuText = "InfluxDB",
                Fields = { Text("id", T("Имя", "Name"), true), Text("server", T("Сервер", "Server"), true), new Field { Key = "port", Label = T("Порт", "Port"), Kind = FieldKind.Number, Default = "8086", Required = true },
                    Combo("influxdbproto", T("Протокол", "Protocol"), Lookups.Pairs("http", "https", "udp"), def: "http"), Text("organization", T("Организация", "Organization")), Text("bucket", "Bucket"),
                    new Field { Key = "token", Label = T("Токен", "Token"), Kind = FieldKind.Password } },
                Submit = async ctx => await ctx.Client.PostAsync($"cluster/metrics/server/{Seg(ctx.Form["id"])}", ctx.Form.Pairs(new[] { "id" }).Append(new("type", "influxdb"))),
            },
            new FormSpec
            {
                Title = "Graphite", MenuText = "Graphite",
                Fields = { Text("id", T("Имя", "Name"), true), Text("server", T("Сервер", "Server"), true), new Field { Key = "port", Label = T("Порт", "Port"), Kind = FieldKind.Number, Default = "2003", Required = true }, Text("path", T("Префикс", "Path"), def: "proxmox") },
                Submit = async ctx => await ctx.Client.PostAsync($"cluster/metrics/server/{Seg(ctx.Form["id"])}", ctx.Form.Pairs(new[] { "id" }).Append(new("type", "graphite"))),
            },
        },
        Delete = DeleteAt(r => $"cluster/metrics/server/{Seg(J.S(r, "id"))}"),
        Actions = { Toggle("disable", r => $"cluster/metrics/server/{Seg(J.S(r, "id"))}", inverted: true, extra: r => new KeyValuePair<string, string>[] { new("server", J.S(r, "server")), new("port", J.S(r, "port")) }) },
    };

    private static TableSpec Mapping(string kind) => new()
    {
        Load = ListOf($"cluster/mapping/{kind}", orderBy: r => J.S(r, "id")),
        Columns = { Col.F("ID", "id", 180), Col.F(T("Описание", "Description"), "description", -1), Col.F(T("Сопоставление", "Mapping"), "map", -3) },
        Delete = DeleteAt(r => $"cluster/mapping/{kind}/{Seg(J.S(r, "id"))}"),
        MapError = ex => NotAvailable(ex, "Этот тип сопоставлений не поддерживается версией Proxmox VE на сервере.", "This mapping type is not supported by the server's Proxmox VE version."),
        Info = T("Создание сопоставлений требует выбора устройств на каждом узле, это удобнее сделать в веб-интерфейсе.", "Creating mappings requires picking devices on each node; use the web UI for that."),
    };

    private static TableSpec NotificationTargets() => new()
    {
        Load = ListOf("cluster/notifications/targets", orderBy: r => J.S(r, "name")),
        Columns = { Col.F(T("Имя", "Target Name"), "name", 200), Col.F(T("Тип", "Type"), "type", 120), Col.Bool(T("Включено", "Enable"), "disable", 100, invert: true), Col.F(T("Комментарий", "Comment"), "comment"), Col.F(T("Источник", "Origin"), "origin", 120) },
        Actions =
        {
            new TableAction
            {
                Text = T("Тест", "Test"),
                Glyph = "",
                Run = async ctx =>
                {
                    await ctx.Client.PostAsync($"cluster/notifications/targets/{Seg(J.S(ctx.Row, "name"))}/test");
                    await Dialogs.ConfirmAsync(ctx.XamlRoot, T("Отправлено", "Sent"), T("Тестовое уведомление отправлено.", "Test notification sent."), "OK");
                },
            },
        },
    };

    private static TableSpec NotificationMatchers() => new()
    {
        Load = ListOf("cluster/notifications/matchers", orderBy: r => J.S(r, "name")),
        Columns = { Col.F(T("Имя", "Matcher Name"), "name", 200), Col.Bool(T("Включено", "Enable"), "disable", 100, invert: true), Col.F(T("Цели", "Targets"), "target"), Col.F(T("Комментарий", "Comment"), "comment"), Col.F(T("Источник", "Origin"), "origin", 120) },
        Delete = async ctx =>
        {
            if (J.S(ctx.Row, "origin") == "builtin") throw new InvalidOperationException(T("Встроенное правило удалить нельзя.", "Built-in matchers cannot be removed."));
            await ctx.Client.DeleteAsync($"cluster/notifications/matchers/{Seg(J.S(ctx.Row, "name"))}");
        },
    };

    private static TableSpec Support() => new()
    {
        Load = async client =>
        {
            var rows = new List<JsonElement>();
            foreach (var node in Session.Current!.Resources.Where(r => r.Type == "node" && r.IsOnline).Select(r => r.Node!).OrderBy(n => n))
            {
                try
                {
                    var s = await client.GetAsync<JsonElement>($"nodes/{Seg(node)}/subscription");
                    rows.Add(J.Obj(("node", node), ("status", J.S(s, "status")), ("product", J.S(s, "productname")), ("level", J.S(s, "level")),
                        ("key", J.S(s, "key")), ("due", J.S(s, "nextduedate")), ("message", J.S(s, "message"))));
                }
                catch (Exception ex)
                {
                    rows.Add(J.Obj(("node", node), ("status", Dialogs.Describe(ex))));
                }
            }
            var active = rows.Any(r => J.S(r, "status") == "active");
            return new TableData
            {
                Rows = rows,
                Info = active
                    ? T("Подписка активна: можно обращаться в поддержку Proxmox через https://my.proxmox.com.", "Subscription is active: you can open tickets at https://my.proxmox.com.")
                    : T("Нет активной подписки. Помощь сообщества: https://forum.proxmox.com, документация: https://pve.proxmox.com/pve-docs/.",
                        "No active subscription. Community help: https://forum.proxmox.com, documentation: https://pve.proxmox.com/pve-docs/."),
            };
        },
        Columns =
        {
            Col.F(T("Узел", "Node"), "node", 120), Col.F(T("Статус", "Status"), "status", 110), Col.F(T("Продукт", "Product"), "product", -2), Col.F(T("Уровень", "Level"), "level", 80),
            Col.F(T("Ключ", "Key"), "key", -1), Col.F(T("Оплачено до", "Next due date"), "due", 120), Col.F(T("Сообщение", "Message"), "message", -2),
        },
    };

    #endregion
}

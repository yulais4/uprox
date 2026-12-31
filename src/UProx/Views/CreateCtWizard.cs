using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Helpers;
using UProx.Services;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace UProx.Views;

/// <summary>
/// "Create LXC Container" wizard laid out like the one in the PVE web UI: General, Template, Disks (root disk and
/// mount points), CPU, Memory, Network, DNS and Confirm. Sends POST /nodes/{node}/lxc.
/// </summary>
internal sealed class CreateCtWizard : GuestWizard
{
    private readonly string? _preferredVolume;
    private List<Opt> _diskStorages = new();

    // General
    private ComboBox _node = null!;
    private NumberBox _ctid = null!;
    private TextBox _hostname = null!;
    private CheckBox _unprivileged = null!, _nesting = null!;
    private ComboBox _pool = null!;
    private PasswordBox _password = null!, _password2 = null!;
    private TextBox _sshKeys = null!;
    private CheckBox _onboot = null!;
    private NumberBox _order = null!, _up = null!, _down = null!;
    private TextBox _tags = null!;

    // Template
    private ComboBox _tmplStorage = null!, _template = null!;

    // Disks
    private readonly List<Volume> _volumes = new();
    private ListView _volumeList = null!;
    private Border _volumeHost = null!;
    private Button _removeVolume = null!;

    // CPU and memory
    private NumberBox _cores = null!, _cpuLimit = null!, _cpuUnits = null!, _memory = null!, _swap = null!;

    // Network
    private TextBox _ifName = null!, _mac = null!;
    private ComboBox _bridge = null!;
    private NumberBox _vlan = null!, _rate = null!, _mtu = null!;
    private CheckBox _firewall = null!, _linkDown = null!;
    private readonly CtNetFields _ip = new();

    // DNS
    private TextBox _dnsDomain = null!, _dnsServers = null!;

    private CreateCtWizard(Session s, string? preferredVolume) : base(s) => _preferredVolume = preferredVolume;

    protected override string ApiType => "lxc";

    protected override string NodeName => _node is null ? "" : FormLayout.Value(_node);

    /// <param name="preferredVolume">Template to preselect, e.g. "local:vztmpl/debian-13-standard_13.1-1_amd64.tar.zst".</param>
    public static async Task ShowAsync(XamlRoot root, string? preferredNode = null, string? preferredVolume = null)
    {
        if (Session.Current is not { } s || await PrepareAsync(root, s) is not { } start) return;
        var w = new CreateCtWizard(s, preferredVolume);
        w.AddStep("Общее", "General", w.BuildGeneral(start.Nodes, preferredNode, start.NextId));
        w.AddStep("Шаблон", "Template", w.BuildTemplate());
        w.AddStep("Диски", "Disks", w.BuildDisks());
        w.AddStep("Процессор", "CPU", w.BuildCpu());
        w.AddStep("Память", "Memory", w.BuildMemory());
        w.AddStep("Сеть", "Network", w.BuildNetwork());
        w.AddStep("DNS", "DNS", w.BuildDns());
        w.BuildShell(L.T("Создать контейнер LXC", "Create LXC Container"));
        await w.ShowDialogAsync(root);
    }

    #region Steps

    private FrameworkElement BuildGeneral(List<string> nodes, string? preferredNode, int nextId)
    {
        _node = FormLayout.Combo(L.T("Узел", "Node"), nodes.Select(n => new Opt(n, n)), preferredNode);
        _ctid = Number("CT ID", nextId, 100, 999_999_999);
        _hostname = new TextBox { Header = L.T("Имя хоста", "Hostname"), PlaceholderText = "dns" };
        _unprivileged = Check(L.T("Непривилегированный контейнер", "Unprivileged container"), true);
        _nesting = Check(L.T("Вложенность (nesting)", "Nesting"), true);
        _pool = FormLayout.Combo(L.T("Пул ресурсов", "Resource pool"), new[] { new Opt("", L.T("Нет", "None")) }, "");
        _password = new PasswordBox { Header = L.T("Пароль", "Password") };
        _password2 = new PasswordBox { Header = L.T("Подтверждение пароля", "Confirm password") };
        _sshKeys = new TextBox
        {
            // A TextBlock header keeps the normal font; only the keys are monospace.
            Header = new TextBlock { Text = L.T("Открытые SSH-ключи", "SSH public key(s)"), FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["ContentControlThemeFontFamily"] },
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 76,
            FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["MonoFontFamily"],
        };
        var loadKey = new Button { Content = L.T("Загрузить файл ключа…", "Load SSH Key File…") };
        loadKey.Click += async (_, _) => await LoadKeyFileAsync();
        _onboot = Check(L.T("Запускать при загрузке узла", "Start at boot"));
        _order = Number(L.T("Порядок запуска/остановки", "Start/Shutdown order"), double.NaN, 0, 100000, L.T("любой", "any"));
        _up = Number(L.T("Задержка запуска, с", "Startup delay, s"), double.NaN, 0, 100000, L.T("по умолчанию", "default"));
        _down = Number(L.T("Тайм-аут остановки, с", "Shutdown timeout, s"), double.NaN, 0, 100000, L.T("по умолчанию", "default"));
        _tags = new TextBox { Header = L.T("Теги через пробел", "Tags, space separated"), PlaceholderText = "infra" };
        _node.SelectionChanged += async (_, _) => await SafeLoadNodeAsync();
        // Quotas work only in privileged containers.
        _unprivileged.Checked += (_, _) => SyncQuota();
        _unprivileged.Unchecked += (_, _) => SyncQuota();
        return Page(
            FormLayout.Row(_node, _ctid),
            FormLayout.Row(_hostname, _pool),
            FormLayout.Row(_unprivileged, _nesting),
            FormLayout.Row(_password, _password2),
            _sshKeys,
            loadKey,
            Adv(FormLayout.Row(_onboot, _order)),
            Adv(FormLayout.Row(_up, _down)),
            _tags);
    }

    private async Task LoadKeyFileAsync()
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".pub");
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
            if (await picker.PickSingleFileAsync() is not { } file) return;
            var text = (await FileIO.ReadTextAsync(file)).Trim();
            if (text.Length == 0) return;
            var current = _sshKeys.Text.TrimEnd();
            _sshKeys.Text = current.Length > 0 ? current + "\r" + text : text;
        }
        catch (Exception ex)
        {
            ShowError(Dialogs.Describe(ex));
        }
    }

    private FrameworkElement BuildTemplate()
    {
        _tmplStorage = FormLayout.Combo(L.T("Хранилище", "Storage"));
        _template = FormLayout.Combo(L.T("Шаблон", "Template"));
        _tmplStorage.SelectionChanged += async (_, _) => await LoadVolumesAsync(_tmplStorage, _template, "vztmpl", _preferredVolume);
        return Page(
            FormLayout.Row(_tmplStorage, _template),
            Hint(L.T("Новый шаблон можно скачать на странице хранилища: кнопка «Шаблоны CT…» открывает каталог Proxmox.",
                "To get a new template, open the storage page: \"CT Templates…\" shows the Proxmox catalog.")));
    }

    private FrameworkElement BuildDisks()
    {
        _volumeList = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 330 };
        var add = new Button { Content = L.T("Добавить", "Add"), HorizontalAlignment = HorizontalAlignment.Stretch };
        _removeVolume = new Button { Content = L.T("Удалить", "Remove"), HorizontalAlignment = HorizontalAlignment.Stretch };
        _volumeHost = new Border();
        _volumeList.SelectionChanged += (_, _) => ShowVolume();
        add.Click += (_, _) =>
        {
            var used = _volumes.Where(v => !v.IsRoot).Select(v => v.Index).ToHashSet();
            var index = Enumerable.Range(0, 256).First(i => !used.Contains(i));
            var v = new Volume(this, index);
            v.SetStorages(_diskStorages, FormLayout.Value(_volumes[^1].Storage));
            _volumes.Add(v);
            RefreshVolumes(_volumes.Count - 1);
        };
        _removeVolume.Click += (_, _) =>
        {
            var i = _volumeList.SelectedIndex;
            if (i <= 0 || i >= _volumes.Count) return;
            _volumes.RemoveAt(i);
            RefreshVolumes(i - 1);
        };

        var left = new StackPanel { Spacing = 8, Width = 150 };
        left.Children.Add(_volumeList);
        left.Children.Add(add);
        left.Children.Add(_removeVolume);
        var g = new Grid { ColumnSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(left);
        Grid.SetColumn(_volumeHost, 1);
        g.Children.Add(_volumeHost);

        _volumes.Add(new Volume(this, null));
        RefreshVolumes(0);
        return g;
    }

    private void RefreshVolumes(int? select = null)
    {
        var index = select ?? Math.Max(0, _volumeList.SelectedIndex);
        _volumeList.ItemsSource = _volumes.Select(v => v.Key).ToList();
        _volumeList.SelectedIndex = Math.Min(index, _volumes.Count - 1);
        ShowVolume();
    }

    private void ShowVolume()
    {
        var i = _volumeList.SelectedIndex;
        _volumeHost.Child = i >= 0 && i < _volumes.Count ? _volumes[i].Panel : null;
        // The root disk is always there.
        _removeVolume.IsEnabled = i > 0;
    }

    private void SyncQuota()
    {
        foreach (var v in _volumes) v.SyncQuota(!IsOn(_unprivileged));
    }

    private FrameworkElement BuildCpu()
    {
        _cores = Number(L.T("Ядра", "Cores"), 1, 1, 8192);
        _cpuLimit = Number(L.T("Лимит CPU", "CPU limit"), double.NaN, 0, 8192, L.T("без лимита", "unlimited"));
        _cpuLimit.SmallChange = 0.5;
        _cpuUnits = Number(L.T("Вес CPU", "CPU units"), double.NaN, 0, 500000, "100");
        return Page(
            _cores,
            Adv(FormLayout.Row(_cpuLimit, _cpuUnits)));
    }

    private FrameworkElement BuildMemory()
    {
        _memory = Number(L.T("Память, МиБ", "Memory (MiB)"), 512, 16, 64 * 1024 * 1024);
        _memory.SmallChange = 256;
        _swap = Number(L.T("Подкачка, МиБ", "Swap (MiB)"), 512, 0, 64 * 1024 * 1024);
        _swap.SmallChange = 256;
        return Page(_memory, _swap);
    }

    private FrameworkElement BuildNetwork()
    {
        _ifName = new TextBox { Header = L.T("Имя", "Name"), Text = "eth0" };
        _mac = new TextBox { Header = L.T("MAC-адрес", "MAC address"), PlaceholderText = L.T("автоматически", "auto") };
        _bridge = FormLayout.Combo(L.T("Мост", "Bridge"), editable: true);
        _vlan = Number(L.T("Тег VLAN", "VLAN Tag"), double.NaN, 1, 4094, L.T("нет", "no VLAN"));
        _firewall = Check(L.T("Брандмауэр", "Firewall"), true);
        _rate = Number(L.T("Ограничение, МБ/с", "Rate limit (MB/s)"), double.NaN, 0, 100000, L.T("без ограничения", "unlimited"));
        _mtu = Number("MTU", double.NaN, 576, 65535, L.T("как у моста", "same as bridge"));
        _linkDown = Check(L.T("Отключено", "Disconnect"));
        return Page(
            FormLayout.Row(_ifName, _mac),
            FormLayout.Row(_bridge, _vlan),
            _firewall,
            FormLayout.Row(_ip.Mode4, _ip.Ip4, _ip.Gw4),
            FormLayout.Row(_ip.Mode6, _ip.Ip6, _ip.Gw6),
            Adv(FormLayout.Row(_rate, _mtu)),
            Adv(_linkDown));
    }

    private FrameworkElement BuildDns()
    {
        _dnsDomain = new TextBox { Header = L.T("DNS-домен", "DNS domain"), PlaceholderText = L.T("как на узле", "use host settings") };
        _dnsServers = new TextBox { Header = L.T("DNS-серверы", "DNS servers"), PlaceholderText = L.T("как на узле", "use host settings") };
        return Page(
            _dnsDomain,
            _dnsServers,
            Hint(L.T("Несколько серверов — через пробел, например 1.1.1.1 8.8.8.8.", "Several servers are separated by spaces, e.g. 1.1.1.1 8.8.8.8.")));
    }

    #endregion

    protected override string? Validate(int step)
    {
        switch (step)
        {
            case 0:
                if (ValidateGeneral(_ctid, _tags) is { } general) return general;
                var name = _hostname.Text.Trim();
                if (name.Length > 0 && !DnsName.IsMatch(name))
                    return L.T("Имя хоста может содержать только латинские буквы, цифры, точки и дефисы.", "The hostname may contain only letters, digits, dots and hyphens.");
                if (_password.Password.Length == 0 && _sshKeys.Text.Trim().Length == 0)
                    return L.T("Задайте пароль или SSH-ключ.", "Set a password or an SSH key.");
                if (_password.Password.Length is > 0 and < 5) return L.T("Пароль должен быть не короче 5 символов.", "The password must be at least 5 characters.");
                if (_password.Password != _password2.Password) return L.T("Пароли не совпадают.", "Passwords do not match.");
                return null;
            case 1:
                return FormLayout.Value(_template).Length == 0 ? L.T("Выберите шаблон контейнера.", "Select a container template.") : null;
            case 2:
                foreach (var v in _volumes)
                {
                    if (v.Validate() is { } fail) return $"{v.Key}: {fail}";
                }
                var paths = _volumes.Where(v => !v.IsRoot).GroupBy(v => v.Path).FirstOrDefault(g => g.Count() > 1);
                if (paths != null) return L.T($"Путь {paths.Key} указан дважды.", $"The path {paths.Key} is used twice.");
                return null;
            case 3:
                return FormLayout.Int(_cores) is null ? L.T("Укажите число ядер.", "Enter the cores.") : null;
            case 4:
                return FormLayout.Int(_memory) is null ? L.T("Укажите объём памяти.", "Enter the memory size.") : null;
            case 5:
                if (_ifName.Text.Trim().Length == 0) return L.T("Укажите имя интерфейса.", "Enter the interface name.");
                if (FormLayout.Value(_bridge).Length == 0) return L.T("Выберите мост.", "Select a bridge.");
                var mac = _mac.Text.Trim();
                if (mac.Length > 0 && !Mac.IsMatch(mac)) return L.T("MAC-адрес должен иметь вид BC:24:11:00:00:01.", "The MAC address must look like BC:24:11:00:00:01.");
                return _ip.Validate();
        }
        return null;
    }

    protected override List<KeyValuePair<string, string>> Collect()
    {
        var p = new List<KeyValuePair<string, string>>();
        void Add(string k, string? v)
        {
            if (!string.IsNullOrEmpty(v)) p.Add(new(k, v));
        }

        // General
        Add("vmid", FormLayout.Int(_ctid));
        Add("hostname", _hostname.Text.Trim());
        Add("pool", FormLayout.Value(_pool));
        Add("unprivileged", IsOn(_unprivileged) ? "1" : "0");
        if (IsOn(_nesting)) Add("features", "nesting=1");
        Add("password", _password.Password);
        Add("ssh-public-keys", _sshKeys.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim());
        if (IsOn(_onboot)) Add("onboot", "1");
        var startup = new List<string>();
        if (FormLayout.Int(_order) is { } o) startup.Add($"order={o}");
        if (FormLayout.Int(_up) is { } u) startup.Add($"up={u}");
        if (FormLayout.Int(_down) is { } d) startup.Add($"down={d}");
        Add("startup", string.Join(',', startup));
        Add("tags", string.Join(';', TagList(_tags)));

        // Template and disks
        Add("ostemplate", FormLayout.Value(_template));
        foreach (var v in _volumes) Add(v.Key, v.Value());

        // CPU and memory
        Add("cores", FormLayout.Int(_cores));
        if (Num(_cpuLimit) is { } limit && limit != "0") Add("cpulimit", limit);
        Add("cpuunits", FormLayout.Int(_cpuUnits));
        Add("memory", FormLayout.Int(_memory));
        Add("swap", FormLayout.Int(_swap) ?? "0");

        // Network
        var net = new List<string> { $"name={_ifName.Text.Trim()}", $"bridge={FormLayout.Value(_bridge)}" };
        if (_mac.Text.Trim() is { Length: > 0 } mac) net.Add($"hwaddr={mac.ToUpperInvariant()}");
        if (IsOn(_firewall)) net.Add("firewall=1");
        if (FormLayout.Int(_vlan) is { } tag) net.Add($"tag={tag}");
        net.AddRange(_ip.Parts());
        if (Num(_rate) is { } rate && rate != "0") net.Add($"rate={rate}");
        if (FormLayout.Int(_mtu) is { } mtu) net.Add($"mtu={mtu}");
        if (IsOn(_linkDown)) net.Add("link_down=1");
        Add("net0", string.Join(',', net));

        // DNS
        Add("searchdomain", _dnsDomain.Text.Trim());
        Add("nameserver", _dnsServers.Text.Trim());
        return p;
    }

    protected override async Task LoadNodeAsync()
    {
        _diskStorages = await StoragesAsync("rootdir");
        var preferred = _diskStorages.Any(d => d.Value == "local-lvm") ? "local-lvm" : null;
        foreach (var v in _volumes) v.SetStorages(_diskStorages, preferred);
        FormLayout.SetOptions(_tmplStorage, await StoragesAsync("vztmpl"), _preferredVolume?.Split(':')[0]);
        FormLayout.SetOptions(_bridge, await FormLayout.BridgesAsync(NodeName), "vmbr0");
        await LoadPoolsAsync(_pool);
    }

    /// <summary>The root disk or one mount point of the Disks step.</summary>
    private sealed class Volume
    {
        public readonly bool IsRoot;
        public readonly NumberBox? Id;
        public readonly TextBox? MountPath;
        public readonly ComboBox Storage;
        public readonly NumberBox Size;
        public readonly CheckBox? Backup, ReadOnly;
        public readonly ComboBox Acl;
        public readonly CheckBox SkipReplication, Quota;
        public readonly Dictionary<string, CheckBox> MountOptions = new();
        public readonly StackPanel Panel;
        private readonly CreateCtWizard _w;

        /// <param name="index">Mount point number, or null for the root disk.</param>
        public Volume(CreateCtWizard w, int? index)
        {
            _w = w;
            IsRoot = index is null;
            Storage = FormLayout.Combo(L.T("Хранилище", "Storage"));
            Size = Number(L.T("Размер диска, ГиБ", "Disk size (GiB)"), 8, 0.001, 1_000_000);
            Acl = FormLayout.Combo("ACL", new[] { new Opt("", L.T("По умолчанию", "Default")), new Opt("1", L.T("Вкл.", "On")), new Opt("0", L.T("Выкл.", "Off")) }, "");
            SkipReplication = Check(L.T("Пропускать репликацию", "Skip replication"));
            Quota = Check(L.T("Квоты пользователей", "Enable quota"));
            foreach (var o in new[] { "noatime", "nodev", "noexec", "nosuid", "lazytime", "discard" }) MountOptions[o] = Check(o);
            var c = MountOptions.Values.ToArray();
            var optionsBlock = Page(
                new TextBlock { Text = L.T("Параметры монтирования", "Mount options") },
                FormLayout.Row(c[0], c[1], c[2]),
                FormLayout.Row(c[3], c[4], c[5]));

            if (IsRoot)
            {
                Panel = Page(
                    new TextBlock { Text = L.T("Корневой диск (rootfs)", "Root disk (rootfs)"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                    FormLayout.Row(Storage, Size),
                    w.Adv(FormLayout.Row(Acl, new Grid())),
                    w.Adv(optionsBlock),
                    w.Adv(FormLayout.Row(SkipReplication, Quota)));
            }
            else
            {
                Id = Number(L.T("Номер точки монтирования", "Mount point ID"), index!.Value, 0, 255);
                MountPath = new TextBox { Header = L.T("Путь внутри контейнера", "Path"), PlaceholderText = "/mnt/data" };
                Backup = Check(L.T("Резервное копирование", "Backup"));
                ReadOnly = Check(L.T("Только чтение", "Read-only"));
                Id.ValueChanged += (_, _) => _w._volumeList.DispatcherQueue.TryEnqueue(() => _w.RefreshVolumes());
                Panel = Page(
                    FormLayout.Row(Id, MountPath),
                    FormLayout.Row(Storage, Size),
                    FormLayout.Row(Backup, ReadOnly),
                    w.Adv(FormLayout.Row(Acl, new Grid())),
                    w.Adv(optionsBlock),
                    w.Adv(FormLayout.Row(SkipReplication, Quota)));
            }
            SyncQuota(!IsOn(w._unprivileged));
        }

        public int Index => Id is null || double.IsNaN(Id.Value) ? -1 : (int)Id.Value;

        public string Key => IsRoot ? "rootfs" : $"mp{Math.Max(0, Index)}";

        public string Path => MountPath?.Text.Trim() ?? "/";

        public void SetStorages(List<Opt> storages, string? preferred = null)
        {
            var current = FormLayout.Value(Storage);
            FormLayout.SetOptions(Storage, storages, current.Length > 0 ? current : preferred);
        }

        public void SyncQuota(bool privileged)
        {
            Quota.IsEnabled = privileged;
            if (!privileged) Quota.IsChecked = false;
        }

        public string? Validate()
        {
            if (FormLayout.Value(Storage).Length == 0) return L.T("выберите хранилище.", "select a storage.");
            if (double.IsNaN(Size.Value) || Size.Value <= 0) return L.T("укажите размер диска.", "enter the disk size.");
            if (!IsRoot)
            {
                if (Index < 0) return L.T("укажите номер точки монтирования.", "enter the mount point ID.");
                if (_w._volumes.Count(v => !v.IsRoot && v.Index == Index) > 1) return L.T("этот номер уже занят.", "this ID is already in use.");
                if (!Path.StartsWith('/') || Path == "/") return L.T("укажите путь внутри контейнера, например /mnt/data.", "enter the path inside the container, e.g. /mnt/data.");
            }
            return null;
        }

        public string Value()
        {
            var parts = new List<string> { $"{FormLayout.Value(Storage)}:{Size.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}" };
            if (!IsRoot)
            {
                parts.Add($"mp={Path}");
                if (IsOn(Backup!)) parts.Add("backup=1");
                if (IsOn(ReadOnly!)) parts.Add("ro=1");
            }
            if (FormLayout.Value(Acl) is { Length: > 0 } acl) parts.Add($"acl={acl}");
            var opts = MountOptions.Where(o => IsOn(o.Value)).Select(o => o.Key).ToList();
            if (opts.Count > 0) parts.Add($"mountoptions={string.Join(';', opts)}");
            if (IsOn(SkipReplication)) parts.Add("replicate=0");
            if (Quota.IsEnabled && IsOn(Quota)) parts.Add("quota=1");
            return string.Join(',', parts);
        }
    }
}

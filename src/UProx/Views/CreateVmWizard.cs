using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Datacenter;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>
/// "Create Virtual Machine" wizard laid out like the one in the PVE web UI: General, OS, System, Disks (with Disk and
/// Bandwidth tabs), CPU, Memory, Network and Confirm. Sends POST /nodes/{node}/qemu.
/// </summary>
internal sealed class CreateVmWizard : GuestWizard
{
    private readonly string? _preferredVolume;
    private List<Opt> _diskStorages = new();

    // General
    private ComboBox _node = null!;
    private NumberBox _vmid = null!;
    private TextBox _name = null!;
    private ComboBox _pool = null!;
    private CheckBox _onboot = null!;
    private NumberBox _order = null!, _up = null!, _down = null!;
    private TextBox _tags = null!;

    // OS
    private RadioButtons _media = null!;
    private ComboBox _isoStorage = null!, _iso = null!;
    private ComboBox _osType = null!, _osVersion = null!;
    private CheckBox _virtio = null!;
    private ComboBox _virtioStorage = null!, _virtioIso = null!;
    private FrameworkElement _virtioRow = null!;

    // System
    private ComboBox _vga = null!, _machine = null!, _machineVersion = null!, _viommu = null!;
    private ComboBox _bios = null!, _scsihw = null!;
    private CheckBox _efi = null!, _efiKeys = null!, _agent = null!, _tpm = null!;
    private ComboBox _efiStorage = null!, _efiFormat = null!, _tpmStorage = null!, _tpmFormat = null!, _tpmVersion = null!;
    private FrameworkElement _efiPanel = null!;

    // Disks
    private readonly List<DiskForm> _disks = new();
    private ListView _diskList = null!;
    private Border _diskHost = null!;
    private SelectorBar _diskTabs = null!;
    private Button _removeDisk = null!;

    // CPU
    private NumberBox _sockets = null!, _cores = null!, _vcpus = null!, _cpuUnits = null!, _cpuLimit = null!;
    private ComboBox _cpuType = null!;
    private TextBlock _totalCores = null!;
    private TextBox _affinity = null!;
    private CheckBox _numa = null!;

    // Memory
    private NumberBox _memory = null!, _minMemory = null!, _shares = null!;
    private CheckBox _balloon = null!;

    // Network
    private CheckBox _noNet = null!, _firewall = null!, _linkDown = null!;
    private ComboBox _bridge = null!, _model = null!;
    private NumberBox _vlan = null!, _mtu = null!, _rate = null!, _queues = null!;
    private TextBox _mac = null!;

    private CreateVmWizard(Session s, string? preferredVolume) : base(s) => _preferredVolume = preferredVolume;

    protected override string ApiType => "qemu";

    protected override string NodeName => _node is null ? "" : FormLayout.Value(_node);

    /// <param name="preferredVolume">ISO image to preselect, e.g. "local:iso/debian.iso".</param>
    public static async Task ShowAsync(XamlRoot root, string? preferredNode = null, string? preferredVolume = null)
    {
        if (Session.Current is not { } s || await PrepareAsync(root, s) is not { } start) return;
        var w = new CreateVmWizard(s, preferredVolume);
        w.Build(start.Nodes, preferredNode, start.NextId);
        await w.ShowDialogAsync(root);
    }

    private void Build(List<string> nodes, string? preferredNode, int nextId)
    {
        AddStep("Общее", "General", BuildGeneral(nodes, preferredNode, nextId));
        AddStep("ОС", "OS", BuildOs());
        AddStep("Система", "System", BuildSystem());
        AddStep("Диски", "Disks", BuildDisks());
        AddStep("Процессор", "CPU", BuildCpu());
        AddStep("Память", "Memory", BuildMemory());
        AddStep("Сеть", "Network", BuildNetwork());
        BuildShell(L.T("Создать виртуальную машину", "Create Virtual Machine"));
    }

    #region Steps

    private FrameworkElement BuildGeneral(List<string> nodes, string? preferredNode, int nextId)
    {
        _node = FormLayout.Combo(L.T("Узел", "Node"), nodes.Select(n => new Opt(n, n)), preferredNode);
        _vmid = Number("VM ID", nextId, 100, 999_999_999);
        _name = new TextBox { Header = L.T("Имя", "Name"), PlaceholderText = "web01" };
        _pool = FormLayout.Combo(L.T("Пул ресурсов", "Resource pool"), new[] { new Opt("", L.T("Нет", "None")) }, "");
        _onboot = Check(L.T("Запускать при загрузке узла", "Start at boot"));
        _order = Number(L.T("Порядок запуска/остановки", "Start/Shutdown order"), double.NaN, 0, 100000, L.T("любой", "any"));
        _up = Number(L.T("Задержка запуска, с", "Startup delay, s"), double.NaN, 0, 100000, L.T("по умолчанию", "default"));
        _down = Number(L.T("Тайм-аут остановки, с", "Shutdown timeout, s"), double.NaN, 0, 100000, L.T("по умолчанию", "default"));
        _tags = new TextBox { Header = L.T("Теги через пробел", "Tags, space separated"), PlaceholderText = "web prod" };
        _node.SelectionChanged += async (_, _) => await SafeLoadNodeAsync();
        return Page(
            FormLayout.Row(_node, _vmid),
            FormLayout.Row(_name, _pool),
            Adv(FormLayout.Row(_onboot, _order)),
            Adv(FormLayout.Row(_up, _down)),
            _tags);
    }

    private static List<Opt> OsFamilies() => new()
    {
        new("linux", "Linux"), new("windows", "Microsoft Windows"), new("solaris", L.T("Ядро Solaris", "Solaris Kernel")), new("other", L.T("Другая", "Other")),
    };

    private static List<Opt> OsVersions(string family) => family switch
    {
        "linux" => new()
        {
            new("l26", L.T($"Ядро {GuestConfigEditor.LinuxKernelText()}", $"{GuestConfigEditor.LinuxKernelText()} Kernel")),
            new("l24", L.T("Ядро 2.4", "2.4 Kernel")),
        },
        "windows" => new()
        {
            new("win11", "11/2022/2025"), new("win10", "10/2016/2019"), new("win8", "8.x/2012/2012r2"), new("win7", "7/2008r2"),
            new("wvista", "Vista/2008"), new("wxp", "XP/2003"), new("w2k", "2000"),
        },
        "solaris" => new() { new("solaris", "—") },
        _ => new() { new("other", "—") },
    };

    private FrameworkElement BuildOs()
    {
        _media = new RadioButtons { Header = L.T("Носитель", "Media") };
        _media.Items.Add(L.T("Образ диска CD/DVD (ISO)", "Use CD/DVD disc image file (iso)"));
        _media.Items.Add(L.T("Физический привод CD/DVD", "Use physical CD/DVD Drive"));
        _media.Items.Add(L.T("Без носителя", "Do not use any media"));
        _media.SelectedIndex = 0;
        _isoStorage = FormLayout.Combo(L.T("Хранилище", "Storage"));
        _iso = FormLayout.Combo(L.T("Образ ISO", "ISO image"));
        _osType = FormLayout.Combo(L.T("Тип", "Type"), OsFamilies(), "linux");
        _osVersion = FormLayout.Combo(L.T("Версия", "Version"), OsVersions("linux"), "l26");
        _virtio = Check(L.T("Добавить диск с драйверами VirtIO", "Add additional drive for VirtIO drivers"));
        _virtioStorage = FormLayout.Combo(L.T("Хранилище", "Storage"));
        _virtioIso = FormLayout.Combo(L.T("Образ ISO", "ISO image"));
        _virtioRow = FormLayout.Row(_virtioStorage, _virtioIso);

        void SyncMedia() => _isoStorage.IsEnabled = _iso.IsEnabled = _media.SelectedIndex == 0;
        _media.SelectionChanged += (_, _) => SyncMedia();
        SyncMedia();
        _isoStorage.SelectionChanged += async (_, _) => await LoadVolumesAsync(_isoStorage, _iso, "iso", _preferredVolume);
        _virtioStorage.SelectionChanged += async (_, _) => await LoadVolumesAsync(_virtioStorage, _virtioIso, "iso", null, list => list.FirstOrDefault(o => o.Text.Contains("virtio", StringComparison.OrdinalIgnoreCase))?.Value);
        _osType.SelectionChanged += (_, _) =>
        {
            var family = FormLayout.Value(_osType);
            FormLayout.SetOptions(_osVersion, OsVersions(family), family == "windows" ? "win11" : null);
            _osVersion.IsEnabled = family is "linux" or "windows";
            SyncVirtio();
            ApplyOsDefaults();
        };
        _osVersion.SelectionChanged += (_, _) => ApplyOsDefaults();
        _virtio.Checked += (_, _) => { SyncVirtio(); ApplyOsDefaults(); };
        _virtio.Unchecked += (_, _) => { SyncVirtio(); ApplyOsDefaults(); };
        SyncVirtio();

        return Page(
            _media,
            FormLayout.Row(_isoStorage, _iso),
            FormLayout.Section(L.T("Гостевая ОС", "Guest OS")),
            FormLayout.Row(_osType, _osVersion),
            _virtio,
            _virtioRow);
    }

    private void SyncVirtio()
    {
        var windows = FormLayout.Value(_osType) == "windows";
        _virtio.Visibility = _virtioRow.Visibility = windows ? Visibility.Visible : Visibility.Collapsed;
        _virtioStorage.IsEnabled = _virtioIso.IsEnabled = windows && IsOn(_virtio);
    }

    /// <summary>
    /// As the PVE wizard does when the guest OS changes: Linux gets VirtIO SCSI and a VirtIO network card; other systems,
    /// which have no VirtIO drivers out of the box, get IDE and Intel E1000 unless the VirtIO driver disc is added;
    /// Windows 11 also gets q35, UEFI with an EFI disk, and a TPM.
    /// </summary>
    private void ApplyOsDefaults()
    {
        if (_disks.Count == 0 || _model is null) return;
        var family = FormLayout.Value(_osType);
        var os = FormLayout.Value(_osVersion);
        var virtio = family == "linux" || (family == "windows" && IsOn(_virtio));
        var first = _disks[0];
        first.SetBus(virtio ? "scsi" : "ide");
        FormLayout.SetOptions(_model, NetModels(), virtio ? "virtio" : "e1000");
        var win11 = os == "win11";
        FormLayout.SetOptions(_machine, Machines(), win11 ? "q35" : "");
        FormLayout.SetOptions(_bios, BiosTypes(), win11 ? "ovmf" : "");
        _efi.IsChecked = true;
        _tpm.IsChecked = win11;
        SyncSystem();
        RefreshDiskList();
    }

    private static List<Opt> Machines() => new() { new("", L.T("По умолчанию (i440fx)", "Default (i440fx)")), new("q35", "q35") };

    private static List<Opt> BiosTypes() => new() { new("", L.T("По умолчанию (SeaBIOS)", "Default (SeaBIOS)")), new("ovmf", "OVMF (UEFI)") };

    private FrameworkElement BuildSystem()
    {
        _vga = FormLayout.Combo(L.T("Видеокарта", "Graphic card"), GuestConfigEditor.VgaTypes().Prepend(new Opt("", L.T("По умолчанию", "Default"))), "");
        _machine = FormLayout.Combo(L.T("Тип машины", "Machine"), Machines(), "");
        _machineVersion = FormLayout.Combo(L.T("Версия", "Version"), new[] { new Opt("", L.T("Последняя", "Latest")) }, "");
        _viommu = FormLayout.Combo("vIOMMU", new[] { new Opt("", L.T("Нет", "None")), new Opt("intel", "Intel (AMD Compatible)"), new Opt("virtio", "VirtIO") }, "");
        _bios = FormLayout.Combo("BIOS", BiosTypes(), "");
        _efi = Check(L.T("Добавить диск EFI", "Add EFI Disk"), true);
        _efiStorage = FormLayout.Combo(L.T("Хранилище EFI", "EFI storage"));
        _efiFormat = FormLayout.Combo(L.T("Формат", "Format"), DiskFormats(), "raw");
        _efiKeys = Check(L.T("Загрузить ключи Secure Boot", "Pre-Enroll keys"), true);
        _efiPanel = Page(FormLayout.Row(_efi, _efiKeys), FormLayout.Row(_efiStorage, _efiFormat));
        _scsihw = FormLayout.Combo(L.T("SCSI-контроллер", "SCSI controller"), GuestConfigEditor.ScsiControllers(), "virtio-scsi-single");
        _agent = Check("QEMU Guest Agent");
        _tpm = Check(L.T("Добавить TPM", "Add TPM"));
        _tpmStorage = FormLayout.Combo(L.T("Хранилище TPM", "TPM storage"));
        _tpmFormat = FormLayout.Combo(L.T("Формат", "Format"), DiskFormats(), "raw");
        _tpmVersion = FormLayout.Combo(L.T("Версия", "Version"), new[] { new Opt("v2.0", "v2.0"), new Opt("v1.2", "v1.2") }, "v2.0");

        _machine.SelectionChanged += async (_, _) => await LoadMachineVersionsAsync();
        _bios.SelectionChanged += (_, _) => SyncSystem();
        _efi.Checked += (_, _) => SyncSystem();
        _efi.Unchecked += (_, _) => SyncSystem();
        _efiStorage.SelectionChanged += (_, _) => SyncSystem();
        _tpm.Checked += (_, _) => SyncSystem();
        _tpm.Unchecked += (_, _) => SyncSystem();
        _tpmStorage.SelectionChanged += (_, _) => SyncSystem();
        SyncSystem();

        _agent.VerticalAlignment = VerticalAlignment.Bottom;
        return Page(
            FormLayout.Row(_vga, _machine),
            Adv(FormLayout.Row(_machineVersion, _viommu)),
            FormLayout.Row(_bios, _scsihw),
            _efiPanel,
            FormLayout.Row(_agent, _tpm),
            FormLayout.Row(_tpmStorage, _tpmFormat, _tpmVersion));
    }

    private void SyncSystem()
    {
        if (_tpmVersion is null) return;
        var ovmf = FormLayout.Value(_bios) == "ovmf";
        _efiPanel.Visibility = ovmf ? Visibility.Visible : Visibility.Collapsed;
        _efiStorage.IsEnabled = _efiKeys.IsEnabled = IsOn(_efi);
        SyncFormat(_efiStorage, _efiFormat, IsOn(_efi));
        var tpm = IsOn(_tpm);
        _tpmStorage.IsEnabled = _tpmVersion.IsEnabled = tpm;
        // PVE 9 can keep the TPM state as qcow2; earlier versions keep it raw.
        SyncFormat(_tpmStorage, _tpmFormat, tpm, PveMajor >= 9);
    }

    private FrameworkElement BuildDisks()
    {
        _diskList = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 330 };
        var add = new Button { Content = L.T("Добавить", "Add"), HorizontalAlignment = HorizontalAlignment.Stretch };
        _removeDisk = new Button { Content = L.T("Удалить", "Remove"), HorizontalAlignment = HorizontalAlignment.Stretch };
        _diskTabs = new SelectorBar();
        _diskTabs.Items.Add(new SelectorBarItem { Text = L.T("Диск", "Disk"), IsSelected = true });
        _diskTabs.Items.Add(new SelectorBarItem { Text = L.T("Ограничения", "Bandwidth") });
        _diskHost = new Border();
        _diskTabs.SelectionChanged += (_, _) => ShowDisk();
        _diskList.SelectionChanged += (_, _) => ShowDisk();
        add.Click += (_, _) => AddDisk();
        _removeDisk.Click += (_, _) =>
        {
            if (_disks.Count <= 1 || _diskList.SelectedIndex < 0) return;
            _disks.RemoveAt(_diskList.SelectedIndex);
            RefreshDiskList(Math.Max(0, _diskList.SelectedIndex - 1));
        };

        var left = new StackPanel { Spacing = 8, Width = 150 };
        left.Children.Add(_diskList);
        left.Children.Add(add);
        left.Children.Add(_removeDisk);
        var right = new StackPanel { Spacing = 10 };
        right.Children.Add(_diskTabs);
        right.Children.Add(_diskHost);
        var g = new Grid { ColumnSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(left);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);

        _disks.Add(new DiskForm(this, "scsi", 0));
        RefreshDiskList(0);
        return g;
    }

    private void AddDisk()
    {
        var bus = _disks.Count > 0 ? _disks[^1].Bus : "scsi";
        var used = UsedSlots();
        var index = Enumerable.Range(0, MaxIndex(bus) + 1).FirstOrDefault(i => !used.Contains($"{bus}{i}"), -1);
        if (index < 0) return;
        var d = new DiskForm(this, bus, index);
        d.SetStorages(_diskStorages, _disks.Count > 0 ? FormLayout.Value(_disks[^1].Storage) : null);
        _disks.Add(d);
        RefreshDiskList(_disks.Count - 1);
    }

    /// <summary>Slots taken by the CD drive, the VirtIO driver disc and all disks.</summary>
    private HashSet<string> UsedSlots(DiskForm? except = null)
    {
        var set = new HashSet<string> { "ide2" };
        if (FormLayout.Value(_osType) == "windows" && IsOn(_virtio)) set.Add("ide0");
        foreach (var d in _disks.Where(d => d != except)) set.Add(d.Key);
        return set;
    }

    private static int MaxIndex(string bus) => bus switch { "ide" => 3, "sata" => 5, "virtio" => 15, _ => 30 };

    internal void RefreshDiskList(int? select = null)
    {
        var index = select ?? Math.Max(0, _diskList.SelectedIndex);
        _diskList.ItemsSource = _disks.Select(d => d.Key).ToList();
        _diskList.SelectedIndex = Math.Min(index, _disks.Count - 1);
        _removeDisk.IsEnabled = _disks.Count > 1;
        ShowDisk();
    }

    private void ShowDisk()
    {
        if (_diskList.SelectedIndex < 0 || _diskList.SelectedIndex >= _disks.Count)
        {
            _diskHost.Child = null;
            return;
        }
        var d = _disks[_diskList.SelectedIndex];
        _diskHost.Child = _diskTabs.SelectedItem == _diskTabs.Items[1] ? d.LimitsPanel : d.DiskPanel;
    }

    private FrameworkElement BuildCpu()
    {
        _sockets = Number(L.T("Сокеты", "Sockets"), 1, 1, 64);
        _cores = Number(L.T("Ядра", "Cores"), 1, 1, 1024);
        _cpuType = FormLayout.Combo(L.T("Тип", "Type"), CpuModels.Builtin(), CpuModels.Default, editable: true);
        _totalCores = new TextBlock { Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
        _vcpus = Number(L.T("vCPU", "VCPUs"), double.NaN, 1, 4096, L.T("все", "all"));
        _cpuUnits = Number(L.T("Вес CPU", "CPU units"), double.NaN, 1, 10000, "100");
        _cpuLimit = Number(L.T("Лимит CPU", "CPU limit"), double.NaN, 0, 128, L.T("без лимита", "unlimited"));
        _cpuLimit.SmallChange = 0.5;
        _affinity = new TextBox { Header = L.T("Привязка к ядрам узла", "CPU affinity"), PlaceholderText = "0-3,8" };
        _numa = Check(L.T("Включить NUMA", "Enable NUMA"));
        void Total()
        {
            var n = (double.IsNaN(_sockets.Value) ? 1 : _sockets.Value) * (double.IsNaN(_cores.Value) ? 1 : _cores.Value);
            _totalCores.Text = L.T($"Всего ядер: {n:0}", $"Total cores: {n:0}");
        }
        _sockets.ValueChanged += (_, _) => Total();
        _cores.ValueChanged += (_, _) => Total();
        Total();
        return Page(
            FormLayout.Row(_sockets, _cpuType),
            FormLayout.Row(_cores, new Grid()),
            _totalCores,
            Adv(FormLayout.Row(_vcpus, _cpuUnits, _cpuLimit)),
            Adv(_affinity),
            Adv(_numa));
    }

    private FrameworkElement BuildMemory()
    {
        _memory = Number(L.T("Память, МиБ", "Memory (MiB)"), 2048, 16, 64 * 1024 * 1024);
        _memory.SmallChange = 256;
        _minMemory = Number(L.T("Минимум памяти, МиБ", "Minimum memory (MiB)"), 2048, 16, 64 * 1024 * 1024);
        _minMemory.SmallChange = 256;
        _shares = Number(L.T("Доля", "Shares"), double.NaN, 0, 50000, L.T("по умолчанию (1000)", "Default (1000)"));
        _balloon = Check(L.T("Устройство ballooning", "Ballooning Device"), true);
        // Without an explicit minimum it equals the memory: keep following it until the user sets it.
        _memory.ValueChanged += (_, args) =>
        {
            if (!double.IsNaN(args.OldValue) && _minMemory.Value == args.OldValue && !double.IsNaN(args.NewValue)) _minMemory.Value = args.NewValue;
            SyncMemory();
        };
        _minMemory.ValueChanged += (_, _) => SyncMemory();
        _balloon.Checked += (_, _) => SyncMemory();
        _balloon.Unchecked += (_, _) => SyncMemory();
        SyncMemory();
        return Page(
            _memory,
            Adv(FormLayout.Row(_minMemory, _shares)),
            Adv(_balloon),
            Adv(new TextBlock
            {
                Text = L.T("Если минимум меньше памяти, узел при нехватке ОЗУ забирает у VM память вплоть до минимума (нужен драйвер balloon в гостевой ОС).",
                    "If the minimum is below the memory, the host reclaims memory down to the minimum when it runs low (needs the balloon driver in the guest)."),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["LabelTextStyle"],
            }));
    }

    private void SyncMemory()
    {
        if (_shares is null) return;
        var on = IsOn(_balloon);
        _minMemory.IsEnabled = on;
        // Shares only matter when the memory can shrink.
        _shares.IsEnabled = on && !double.IsNaN(_minMemory.Value) && _minMemory.Value < _memory.Value;
    }

    private static List<Opt> NetModels() => new()
    {
        new("virtio", L.T("VirtIO (паравиртуализированная)", "VirtIO (paravirtualized)")), new("e1000", "Intel E1000"), new("e1000e", "Intel E1000E"),
        new("rtl8139", "Realtek RTL8139"), new("vmxnet3", "VMware vmxnet3"),
    };

    private FrameworkElement BuildNetwork()
    {
        _noNet = Check(L.T("Без сетевого устройства", "No network device"));
        _bridge = FormLayout.Combo(L.T("Мост", "Bridge"), editable: true);
        _vlan = Number(L.T("Тег VLAN", "VLAN Tag"), double.NaN, 1, 4094, L.T("нет", "no VLAN"));
        _firewall = Check(L.T("Брандмауэр", "Firewall"), true);
        _model = FormLayout.Combo(L.T("Модель", "Model"), NetModels(), "virtio");
        _mac = new TextBox { Header = L.T("MAC-адрес", "MAC address"), PlaceholderText = L.T("автоматически", "auto") };
        _linkDown = Check(L.T("Отключено", "Disconnect"));
        _mtu = Number("MTU", double.NaN, 1, 65520, L.T("как у моста (1)", "same as bridge (1)"));
        _rate = Number(L.T("Ограничение, МБ/с", "Rate limit (MB/s)"), double.NaN, 0, 100000, L.T("без ограничения", "unlimited"));
        _queues = Number(L.T("Очереди (multiqueue)", "Multiqueue"), double.NaN, 0, 64, "");
        var fields = new UIElement[] { _bridge, _vlan, _firewall, _model, _mac, _linkDown, _mtu, _rate, _queues };
        void Sync()
        {
            foreach (var f in fields) ((Control)f).IsEnabled = !IsOn(_noNet);
            _mtu.IsEnabled = !IsOn(_noNet) && FormLayout.Value(_model) == "virtio";
        }
        _noNet.Checked += (_, _) => Sync();
        _noNet.Unchecked += (_, _) => Sync();
        _model.SelectionChanged += (_, _) => Sync();
        Sync();
        return Page(
            _noNet,
            FormLayout.Row(_bridge, _model),
            FormLayout.Row(_vlan, _mac),
            _firewall,
            Adv(FormLayout.Row(_mtu, _rate, _queues)),
            Adv(_linkDown));
    }

    #endregion

    #region Navigation

    protected override string? Validate(int step)
    {
        switch (step)
        {
            case 0:
                if (ValidateGeneral(_vmid, _tags) is { } general) return general;
                var name = _name.Text.Trim();
                if (name.Length > 0 && !DnsName.IsMatch(name))
                    return L.T("Имя может содержать только латинские буквы, цифры, точки и дефисы.", "The name may contain only letters, digits, dots and hyphens.");
                return null;
            case 1:
                if (_media.SelectedIndex == 0 && FormLayout.Value(_iso).Length == 0)
                    return L.T("Выберите образ ISO или другой носитель.", "Select an ISO image or other media.");
                if (FormLayout.Value(_osType) == "windows" && IsOn(_virtio) && FormLayout.Value(_virtioIso).Length == 0)
                    return L.T("Выберите образ ISO с драйверами VirtIO.", "Select the ISO image with VirtIO drivers.");
                return null;
            case 2:
                if (FormLayout.Value(_bios) == "ovmf" && IsOn(_efi) && FormLayout.Value(_efiStorage).Length == 0)
                    return L.T("Выберите хранилище для диска EFI.", "Select a storage for the EFI disk.");
                if (IsOn(_tpm) && FormLayout.Value(_tpmStorage).Length == 0)
                    return L.T("Выберите хранилище для TPM.", "Select a storage for the TPM.");
                return null;
            case 3:
                var seen = new HashSet<string>(UsedSlots(null).Except(_disks.Select(d => d.Key)));
                foreach (var d in _disks)
                {
                    if (d.Validate() is { } fail) return $"{d.Key}: {fail}";
                    if (!seen.Add(d.Key))
                        return L.T($"Слот {d.Key} уже занят: выберите другой номер устройства.", $"{d.Key} is already in use: choose another device number.");
                }
                return null;
            case 4:
                if (FormLayout.Int(_sockets) is null || FormLayout.Int(_cores) is null) return L.T("Укажите число сокетов и ядер.", "Enter the sockets and cores.");
                if (FormLayout.Value(_cpuType).Length == 0) return L.T("Выберите тип процессора.", "Select the CPU type.");
                return null;
            case 5:
                if (FormLayout.Int(_memory) is not { } mem) return L.T("Укажите объём памяти.", "Enter the memory size.");
                if (IsOn(_balloon) && FormLayout.Int(_minMemory) is { } min && long.Parse(min, CultureInfo.InvariantCulture) > long.Parse(mem, CultureInfo.InvariantCulture))
                    return L.T("Минимум не может быть больше объёма памяти.", "The minimum cannot exceed the memory.");
                return null;
            case 6:
                if (IsOn(_noNet)) return null;
                if (FormLayout.Value(_bridge).Length == 0) return L.T("Выберите мост.", "Select a bridge.");
                var mac = _mac.Text.Trim();
                if (mac.Length > 0 && !Mac.IsMatch(mac)) return L.T("MAC-адрес должен иметь вид BC:24:11:00:00:01.", "The MAC address must look like BC:24:11:00:00:01.");
                return null;
        }
        return null;
    }

    #endregion

    #region Parameters

    /// <summary>The parameters of POST /nodes/{node}/qemu, in the order the Confirm step lists them.</summary>
    protected override List<KeyValuePair<string, string>> Collect()
    {
        var p = new List<KeyValuePair<string, string>>();
        void Add(string k, string? v)
        {
            if (!string.IsNullOrEmpty(v)) p.Add(new(k, v));
        }

        // General
        Add("vmid", FormLayout.Int(_vmid));
        Add("name", _name.Text.Trim());
        Add("pool", FormLayout.Value(_pool));
        if (IsOn(_onboot)) Add("onboot", "1");
        var startup = new List<string>();
        if (FormLayout.Int(_order) is { } o) startup.Add($"order={o}");
        if (FormLayout.Int(_up) is { } u) startup.Add($"up={u}");
        if (FormLayout.Int(_down) is { } d) startup.Add($"down={d}");
        Add("startup", string.Join(',', startup));
        Add("tags", string.Join(';', TagList(_tags)));

        // OS
        Add("ostype", FormLayout.Value(_osVersion));
        var cd = _media.SelectedIndex switch { 0 => FormLayout.Value(_iso), 1 => "cdrom", _ => "none" };
        Add("ide2", $"{cd},media=cdrom");
        if (FormLayout.Value(_osType) == "windows" && IsOn(_virtio)) Add("ide0", $"{FormLayout.Value(_virtioIso)},media=cdrom");

        // System
        var vga = FormLayout.Value(_vga);
        Add("vga", vga);
        var machine = FormLayout.Value(_machineVersion) is { Length: > 0 } version ? version : FormLayout.Value(_machine);
        var viommu = FormLayout.Value(_viommu);
        Add("machine", viommu.Length > 0 ? $"{(machine.Length > 0 ? machine : "pc")},viommu={viommu}" : machine);
        if (FormLayout.Value(_bios) == "ovmf")
        {
            Add("bios", "ovmf");
            if (IsOn(_efi))
                Add("efidisk0", $"{FormLayout.Value(_efiStorage)}:1{FormatPart(_efiFormat)},efitype=4m" + (IsOn(_efiKeys) ? ",pre-enrolled-keys=1" : ""));
        }
        Add("scsihw", FormLayout.Value(_scsihw));
        if (IsOn(_agent)) Add("agent", "1");
        if (IsOn(_tpm)) Add("tpmstate0", $"{FormLayout.Value(_tpmStorage)}:1{FormatPart(_tpmFormat)},version={FormLayout.Value(_tpmVersion)}");

        // Disks
        foreach (var disk in _disks) Add(disk.Key, disk.Value());

        // CPU
        Add("sockets", FormLayout.Int(_sockets));
        Add("cores", FormLayout.Int(_cores));
        Add("cpu", FormLayout.Value(_cpuType));
        Add("vcpus", FormLayout.Int(_vcpus));
        Add("cpuunits", FormLayout.Int(_cpuUnits));
        if (Num(_cpuLimit) is { } limit && limit != "0") Add("cpulimit", limit);
        Add("affinity", _affinity.Text.Trim());
        if (IsOn(_numa)) Add("numa", "1");

        // Memory
        var mem = FormLayout.Int(_memory);
        Add("memory", mem);
        if (!IsOn(_balloon))
        {
            Add("balloon", "0");
        }
        else if (FormLayout.Int(_minMemory) is { } min && min != mem)
        {
            Add("balloon", min);
            Add("shares", FormLayout.Int(_shares));
        }

        // Network
        if (!IsOn(_noNet))
        {
            var model = FormLayout.Value(_model);
            var mac = _mac.Text.Trim().ToUpperInvariant();
            var net = new List<string> { mac.Length > 0 ? $"{model}={mac}" : model, $"bridge={FormLayout.Value(_bridge)}" };
            if (IsOn(_firewall)) net.Add("firewall=1");
            if (FormLayout.Int(_vlan) is { } tag) net.Add($"tag={tag}");
            if (IsOn(_linkDown)) net.Add("link_down=1");
            if (_mtu.IsEnabled && FormLayout.Int(_mtu) is { } mtu) net.Add($"mtu={mtu}");
            if (Num(_rate) is { } rate && rate != "0") net.Add($"rate={rate}");
            if (FormLayout.Int(_queues) is { } q && q != "0") net.Add($"queues={q}");
            Add("net0", string.Join(',', net));
        }

        // Boot from the first disk, then the CD drive, then the network, as the PVE wizard does.
        var boot = new List<string>();
        if (_disks.Count > 0) boot.Add(_disks[0].Key);
        boot.Add("ide2");
        if (!IsOn(_noNet)) boot.Add("net0");
        Add("boot", "order=" + string.Join(';', boot));
        return p;
    }

    private string FormatPart(ComboBox format) => format.IsEnabled ? $",format={FormLayout.Value(format)}" : "";

    #endregion

    #region Loading

    protected override async Task LoadNodeAsync()
    {
        _diskStorages = await StoragesAsync("images");
        var preferred = _diskStorages.Any(d => d.Value == "local-lvm") ? "local-lvm" : null;
        foreach (var d in _disks) d.SetStorages(_diskStorages, preferred);
        FormLayout.SetOptions(_efiStorage, _diskStorages, preferred);
        FormLayout.SetOptions(_tpmStorage, _diskStorages, preferred);
        var isos = await StoragesAsync("iso");
        FormLayout.SetOptions(_isoStorage, isos, _preferredVolume?.Split(':')[0]);
        FormLayout.SetOptions(_virtioStorage, isos, _preferredVolume?.Split(':')[0]);
        var current = FormLayout.Value(_cpuType);
        FormLayout.SetOptions(_cpuType, await CpuModels.LoadAsync(_s.Client, NodeName), current.Length > 0 ? current : CpuModels.Default);
        FormLayout.SetOptions(_bridge, await FormLayout.BridgesAsync(NodeName), "vmbr0");
        SyncSystem();
        await LoadPoolsAsync(_pool);
        await LoadMachineVersionsAsync();
    }

    /// <summary>Versions of the chosen machine type (GET /nodes/{node}/capabilities/qemu/machines).</summary>
    private async Task LoadMachineVersionsAsync()
    {
        var node = NodeName;
        var type = FormLayout.Value(_machine) == "q35" ? "q35" : "i440fx";
        var list = new List<Opt> { new("", L.T("Последняя", "Latest")) };
        try
        {
            if (node.Length > 0)
            {
                var rows = await _s.Client.GetAsync<List<JsonElement>>($"nodes/{Uri.EscapeDataString(node)}/capabilities/qemu/machines");
                list.AddRange(rows.Where(r => J.S(r, "type") == type).Select(r => J.S(r, "id")).Where(id => id.Length > 0)
                    .OrderByDescending(id => id, StringComparer.Ordinal).Select(id => new Opt(id, id)));
            }
        }
        catch (Exception ex)
        {
            Log.Info("capabilities/qemu/machines: " + ex.Message);
        }
        FormLayout.SetOptions(_machineVersion, list, "");
    }

    #endregion

    /// <summary>One disk of the Disks step: its "Disk" and "Bandwidth" tabs.</summary>
    private sealed class DiskForm
    {
        public readonly ComboBox BusBox;
        public readonly NumberBox Index;
        public readonly ComboBox Storage;
        public readonly NumberBox Size;
        public readonly ComboBox Format;
        public readonly ComboBox Cache;
        public readonly ComboBox Aio;
        public readonly CheckBox Discard, IoThread, Ssd, ReadOnly, Backup, SkipReplication;
        public readonly NumberBox MbRd, MbWr, MbRdMax, MbWrMax, IopsRd, IopsWr, IopsRdMax, IopsWrMax;
        public readonly StackPanel DiskPanel, LimitsPanel;
        private readonly CreateVmWizard _w;

        public DiskForm(CreateVmWizard w, string bus, int index)
        {
            _w = w;
            BusBox = FormLayout.Combo(L.T("Шина", "Bus"), new[] { new Opt("ide", "IDE"), new Opt("sata", "SATA"), new Opt("scsi", "SCSI"), new Opt("virtio", "VirtIO Block") }, bus);
            Index = Number(L.T("Устройство", "Device"), index, 0, 30);
            Storage = FormLayout.Combo(L.T("Хранилище", "Storage"));
            Size = Number(L.T("Размер диска, ГиБ", "Disk size (GiB)"), 32, 0.001, 1_000_000);
            Format = FormLayout.Combo(L.T("Формат", "Format"), DiskFormats(), "raw");
            Cache = FormLayout.Combo(L.T("Кэш", "Cache"), GuestConfigEditor.CacheModes(), "");
            Discard = Check("Discard");
            IoThread = Check("IO thread", true);
            Ssd = Check(L.T("Эмуляция SSD", "SSD emulation"));
            ReadOnly = Check(L.T("Только чтение", "Read-only"));
            Backup = Check(L.T("Резервное копирование", "Backup"), true);
            SkipReplication = Check(L.T("Пропускать репликацию", "Skip replication"));
            Aio = FormLayout.Combo(L.T("Асинхронный ввод-вывод", "Async IO"), new[]
            {
                new Opt("", L.T("По умолчанию (io_uring)", "Default (io_uring)")), new Opt("io_uring", "io_uring"), new Opt("native", "native"), new Opt("threads", "threads"),
            }, "");

            DiskPanel = Page(
                FormLayout.Row(BusBox, Index),
                FormLayout.Row(Storage, Size),
                FormLayout.Row(Format, Cache),
                FormLayout.Row(Discard, IoThread),
                w.Adv(FormLayout.Row(Ssd, ReadOnly)),
                w.Adv(FormLayout.Row(Backup, SkipReplication)),
                w.Adv(FormLayout.Row(Aio, new Grid())));

            NumberBox Limit(string ru, string en) => Number(L.T(ru, en), double.NaN, 0, 1_000_000, L.T("без ограничения", "unlimited"));
            MbRd = Limit("Чтение, МБ/с", "Read limit (MB/s)");
            MbWr = Limit("Запись, МБ/с", "Write limit (MB/s)");
            MbRdMax = Limit("Пик чтения, МБ", "Read max burst (MB)");
            MbWrMax = Limit("Пик записи, МБ", "Write max burst (MB)");
            IopsRd = Limit("Чтение, операций/с", "Read limit (ops/s)");
            IopsWr = Limit("Запись, операций/с", "Write limit (ops/s)");
            IopsRdMax = Limit("Пик чтения, операций", "Read max burst (ops)");
            IopsWrMax = Limit("Пик записи, операций", "Write max burst (ops)");
            LimitsPanel = Page(
                FormLayout.Row(MbRd, MbWr),
                FormLayout.Row(MbRdMax, MbWrMax),
                FormLayout.Row(IopsRd, IopsWr),
                FormLayout.Row(IopsRdMax, IopsWrMax));

            BusBox.SelectionChanged += (_, _) =>
            {
                var b = Bus;
                Index.Maximum = MaxIndex(b);
                var used = _w.UsedSlots(this);
                if (used.Contains(Key) || Index.Value > Index.Maximum)
                    Index.Value = Enumerable.Range(0, MaxIndex(b) + 1).FirstOrDefault(i => !used.Contains($"{b}{i}"), 0);
                Sync();
                _w.RefreshDiskList();
            };
            Index.ValueChanged += (_, _) => _w._diskList.DispatcherQueue.TryEnqueue(() => _w.RefreshDiskList());
            Storage.SelectionChanged += (_, _) => Sync();
            Sync();
        }

        public string Bus => FormLayout.Value(BusBox);

        public string Key => $"{Bus}{(double.IsNaN(Index.Value) ? 0 : (int)Index.Value)}";

        public void SetBus(string bus)
        {
            if (Bus == bus) return;
            FormLayout.SetOptions(BusBox, (List<Opt>)BusBox.ItemsSource, bus);
        }

        public void SetStorages(List<Opt> storages, string? preferred = null)
        {
            var current = FormLayout.Value(Storage);
            FormLayout.SetOptions(Storage, storages, current.Length > 0 ? current : preferred);
        }

        private void Sync()
        {
            var b = Bus;
            // As in PVE: IO thread needs a VirtIO disk or SCSI; SSD emulation is not offered for VirtIO Block.
            var ioThread = b is "scsi" or "virtio";
            // On by default where it is offered, as PVE does with VirtIO SCSI single.
            if (ioThread != IoThread.IsEnabled) IoThread.IsChecked = ioThread;
            IoThread.IsEnabled = ioThread;
            Ssd.IsEnabled = b != "virtio";
            ReadOnly.IsEnabled = b is "scsi" or "virtio";
            _w.SyncFormat(Storage, Format, true);
        }

        public string? Validate()
        {
            if (FormLayout.Value(Storage).Length == 0) return L.T("выберите хранилище.", "select a storage.");
            if (double.IsNaN(Size.Value) || Size.Value <= 0) return L.T("укажите размер диска.", "enter the disk size.");
            return null;
        }

        public string Value()
        {
            var parts = new List<string> { $"{FormLayout.Value(Storage)}:{Size.Value.ToString(CultureInfo.InvariantCulture)}" };
            if (Format.IsEnabled) parts.Add($"format={FormLayout.Value(Format)}");
            if (FormLayout.Value(Cache) is { Length: > 0 } cache) parts.Add($"cache={cache}");
            if (IsOn(Discard)) parts.Add("discard=on");
            if (IoThread.IsEnabled && IsOn(IoThread)) parts.Add("iothread=1");
            if (Ssd.IsEnabled && IsOn(Ssd)) parts.Add("ssd=1");
            if (ReadOnly.IsEnabled && IsOn(ReadOnly)) parts.Add("ro=1");
            if (!IsOn(Backup)) parts.Add("backup=0");
            if (IsOn(SkipReplication)) parts.Add("replicate=0");
            if (FormLayout.Value(Aio) is { Length: > 0 } aio) parts.Add($"aio={aio}");
            void Lim(string key, NumberBox box)
            {
                if (Num(box) is { } v && v != "0") parts.Add($"{key}={v}");
            }
            Lim("mbps_rd", MbRd);
            Lim("mbps_wr", MbWr);
            Lim("mbps_rd_max", MbRdMax);
            Lim("mbps_wr_max", MbWrMax);
            Lim("iops_rd", IopsRd);
            Lim("iops_wr", IopsWr);
            Lim("iops_rd_max", IopsRdMax);
            Lim("iops_wr_max", IopsWrMax);
            return string.Join(',', parts);
        }
    }
}

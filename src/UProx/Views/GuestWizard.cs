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
/// Frame of the "Create VM" and "Create CT" wizards, as in the PVE web UI: step tabs on top (a step opens once the
/// ones before it are filled in), Back / Next / Finish, an "Advanced" switch for the rarely used fields, and a Confirm
/// step that lists the parameters before POST /nodes/{node}/qemu|lxc.
/// </summary>
internal abstract class GuestWizard
{
    protected static readonly Regex DnsName = new(@"^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$", RegexOptions.Compiled);
    protected static readonly Regex Mac = new(@"^([0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}$", RegexOptions.Compiled);
    protected static readonly Regex Tag = new(@"^[A-Za-z0-9_+.][A-Za-z0-9_+.\-]*$", RegexOptions.Compiled);

    protected readonly Session _s;
    // Storage name → type, to know where an image format can be chosen.
    protected readonly Dictionary<string, string> _storageTypes = new(StringComparer.Ordinal);
    protected readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = false };
    private readonly List<UIElement> _advanced = new();
    private readonly List<StepInfo> _steps = new();
    private readonly SelectorBar _bar = new();
    private readonly CheckBox _advancedBox = new() { Content = L.T("Дополнительно", "Advanced") };
    private ContentDialog _dialog = null!;
    private StackPanel _summary = null!;
    private CheckBox _start = null!;
    private int _step;
    private int _reached;
    private bool _moving;

    private sealed record StepInfo(SelectorBarItem Item, FrameworkElement Page);

    protected GuestWizard(Session s) => _s = s;

    /// <summary>"qemu" or "lxc": the API collection the guest is created in.</summary>
    protected abstract string ApiType { get; }

    /// <summary>The node chosen on the General step.</summary>
    protected abstract string NodeName { get; }

    /// <summary>Checks a step (not Confirm); returns the error text or null.</summary>
    protected abstract string? Validate(int step);

    /// <summary>The create parameters, in the order the Confirm step lists them.</summary>
    protected abstract List<KeyValuePair<string, string>> Collect();

    /// <summary>Fills the node-dependent lists (storages, bridges, …) when the dialog opens and when the node changes.</summary>
    protected abstract Task LoadNodeAsync();

    /// <summary>Online nodes and the next free ID, or null (with a message) when there is no online node.</summary>
    protected static async Task<(List<string> Nodes, int NextId)?> PrepareAsync(XamlRoot root, Session s)
    {
        var nodes = s.Resources.Where(r => r.Type == "node" && r.IsOnline).Select(r => r.Node!).OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (nodes.Count == 0)
        {
            await Dialogs.ConfirmAsync(root, L.T("Нет узлов", "No nodes"), L.T("Нет ни одного узла в сети.", "There is no online node."), "OK");
            return null;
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
        return (nodes, nextId);
    }

    protected Task ShowDialogAsync(XamlRoot root) => Dialogs.ShowAsync(_dialog, root);

    #region Layout helpers

    protected T Adv<T>(T element) where T : UIElement
    {
        _advanced.Add(element);
        element.Visibility = _advancedBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        return element;
    }

    protected static StackPanel Page(params UIElement[] items)
    {
        var p = new StackPanel { Spacing = 10 };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    protected static NumberBox Number(string header, double value, double min, double max, string? placeholder = null)
    {
        var box = FormLayout.Number(header, value, min, max);
        box.PlaceholderText = placeholder ?? "";
        return box;
    }

    protected static string? Num(NumberBox box) => double.IsNaN(box.Value) ? null : box.Value.ToString(CultureInfo.InvariantCulture);

    protected static CheckBox Check(string text, bool on = false) => new() { Content = text, IsChecked = on };

    protected static bool IsOn(CheckBox box) => box.IsChecked == true;

    protected static TextBlock Hint(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources["LabelTextStyle"],
    };

    private static bool FileStorage(string? type) => type is "dir" or "nfs" or "cifs" or "glusterfs";

    protected bool IsFileStorage(ComboBox storage) => FileStorage(_storageTypes.GetValueOrDefault(FormLayout.Value(storage)));

    protected int PveMajor => int.TryParse(_s.Version?.Version?.Split('.', '-')[0], out var m) ? m : 9;

    protected static List<Opt> DiskFormats() => new()
    {
        new("raw", L.T("Образ диска raw (raw)", "Raw disk image (raw)")),
        new("qcow2", L.T("Формат образа QEMU (qcow2)", "QEMU image format (qcow2)")),
        new("vmdk", L.T("Формат образа VMware (vmdk)", "VMware image format (vmdk)")),
    };

    /// <summary>Format combo of a disk-like volume: a choice on file storages, raw elsewhere.</summary>
    protected void SyncFormat(ComboBox storage, ComboBox format, bool enabled, bool allowed = true)
    {
        var choice = allowed && IsFileStorage(storage);
        var wasChoice = format.Tag as bool?;
        format.IsEnabled = enabled && choice;
        if (wasChoice != choice) FormLayout.SetOptions(format, DiskFormats(), choice ? "qcow2" : "raw");
        format.Tag = choice;
    }

    protected static List<string> TagList(TextBox box)
        => box.Text.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();

    /// <summary>Common checks of the General step: node, free ID, tags.</summary>
    protected string? ValidateGeneral(NumberBox id, TextBox tags)
    {
        if (NodeName.Length == 0) return L.T("Выберите узел.", "Select a node.");
        if (FormLayout.Int(id) is not { } vmid) return L.T("Укажите ID.", "Enter the ID.");
        if (_s.Resources.Any(r => r.VmId?.ToString(CultureInfo.InvariantCulture) == vmid))
            return L.T($"ID {vmid} уже занят.", $"ID {vmid} is already in use.");
        if (TagList(tags).FirstOrDefault(t => !Tag.IsMatch(t)) is { } bad)
            return L.T($"Недопустимый тег «{bad}».", $"Invalid tag \"{bad}\".");
        return null;
    }

    #endregion

    #region Loading helpers

    /// <summary>Active storages of the node with this content type, labelled with the free space.</summary>
    protected async Task<List<Opt>> StoragesAsync(string content)
    {
        var list = (await _s.Client.GetNodeStoragesAsync(NodeName, content)).Where(st => st.Active && st.Enabled).ToList();
        foreach (var st in list) _storageTypes[st.Storage] = st.Type ?? "";
        return list.OrderBy(st => st.Storage, StringComparer.Ordinal)
            .Select(st => new Opt(st.Storage, st.Avail is { } a ? $"{st.Storage} ({Fmt.Bytes(a)} {L.T("свободно", "free")})" : st.Storage))
            .ToList();
    }

    protected async Task LoadPoolsAsync(ComboBox pool)
    {
        var current = FormLayout.Value(pool);
        var list = new List<Opt> { new("", L.T("Нет", "None")) };
        try
        {
            var rows = await _s.Client.GetAsync<List<JsonElement>>("pools");
            list.AddRange(rows.Select(r => J.S(r, "poolid")).Where(id => id.Length > 0).OrderBy(id => id, StringComparer.Ordinal).Select(id => new Opt(id, id)));
        }
        catch (Exception ex)
        {
            Log.Info("pools: " + ex.Message);
        }
        FormLayout.SetOptions(pool, list, current);
    }

    /// <summary>Volumes of one content type ("iso", "vztmpl") on the storage chosen in <paramref name="storageBox"/>.</summary>
    protected async Task LoadVolumesAsync(ComboBox storageBox, ComboBox target, string content, string? preferred, Func<List<Opt>, string?>? fallback = null)
    {
        var storage = FormLayout.Value(storageBox);
        var list = new List<Opt>();
        if (NodeName.Length > 0 && storage.Length > 0)
        {
            try
            {
                var items = await _s.Client.GetStorageContentAsync(NodeName, storage, content);
                list.AddRange(items.OrderBy(i => i.VolId, StringComparer.OrdinalIgnoreCase)
                    .Select(i => new Opt(i.VolId, i.VolId.Contains('/') ? i.VolId[(i.VolId.IndexOf('/') + 1)..] : i.VolId)));
            }
            catch (Exception ex)
            {
                ShowError(Dialogs.Describe(ex));
            }
        }
        FormLayout.SetOptions(target, list, preferred ?? fallback?.Invoke(list));
    }

    #endregion

    #region Frame

    protected void AddStep(string ru, string en, FrameworkElement page)
        => _steps.Add(new(new SelectorBarItem { Text = L.T(ru, en) }, page));

    /// <summary>Adds the Confirm step and builds the dialog around the steps added so far.</summary>
    protected void BuildShell(string title)
    {
        _summary = new StackPanel { Spacing = 2 };
        _start = Check(L.T("Запустить после создания", "Start after created"));
        AddStep("Подтверждение", "Confirm", Page(_summary, _start));

        var pages = new Grid();
        foreach (var st in _steps)
        {
            _bar.Items.Add(st.Item);
            st.Page.Visibility = Visibility.Collapsed;
            pages.Children.Add(st.Page);
        }
        _bar.SelectionChanged += Bar_SelectionChanged;

        var root = new Grid { Width = 760, RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(470) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(_bar);
        Grid.SetRow(_error, 1);
        root.Children.Add(_error);
        var scroll = new ScrollViewer { Content = pages, Padding = new Thickness(0, 4, 16, 0) };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);
        Grid.SetRow(_advancedBox, 3);
        root.Children.Add(_advancedBox);
        _advancedBox.Checked += (_, _) => ShowAdvanced(true);
        _advancedBox.Unchecked += (_, _) => ShowAdvanced(false);

        _dialog = new ContentDialog
        {
            Title = title,
            Content = root,
            // Back, then Next, as in the PVE wizard; Next is the default button.
            PrimaryButtonText = L.T("Назад", "Back"),
            SecondaryButtonText = L.T("Далее", "Next"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Secondary,
        };
        _dialog.Resources["ContentDialogMaxWidth"] = 900.0;
        _dialog.Resources["ContentDialogMaxHeight"] = 900.0;
        _dialog.SecondaryButtonClick += Next_Click;
        _dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            if (_step > 0) Go(_step - 1);
        };
        _dialog.Opened += async (_, _) =>
        {
            Go(0);
            await SafeLoadNodeAsync();
        };
    }

    /// <summary>Reloads the node-dependent lists, showing a failure in the dialog.</summary>
    protected async Task SafeLoadNodeAsync()
    {
        if (NodeName.Length == 0) return;
        try
        {
            await LoadNodeAsync();
            _error.IsOpen = false;
        }
        catch (Exception ex)
        {
            ShowError(Dialogs.Describe(ex));
        }
    }

    private void ShowAdvanced(bool on)
    {
        foreach (var e in _advanced) e.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FillSummary()
    {
        _summary.Children.Clear();
        var header = SummaryRow(L.T("Параметр", "Key"), L.T("Значение", "Value"));
        foreach (TextBlock t in header.Children) t.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        _summary.Children.Add(header);
        foreach (var p in Collect())
            _summary.Children.Add(SummaryRow(p.Key, p.Key == "password" ? "••••••••" : p.Value));
    }

    private static Grid SummaryRow(string key, string value)
    {
        var g = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var k = new TextBlock { Text = key, IsTextSelectionEnabled = true };
        var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        Grid.SetColumn(v, 1);
        g.Children.Add(k);
        g.Children.Add(v);
        return g;
    }

    private void Go(int index)
    {
        _moving = true;
        _step = index;
        _reached = Math.Max(_reached, index);
        for (var i = 0; i < _steps.Count; i++)
        {
            _steps[i].Page.Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
            // As in PVE: the steps already visited and the next one can be opened from the tabs; opening a step
            // ahead checks the ones on the way (Bar_SelectionChanged).
            _steps[i].Item.IsEnabled = i <= _reached + 1;
        }
        _bar.SelectedItem = _steps[index].Item;
        var last = index == _steps.Count - 1;
        _dialog.SecondaryButtonText = last ? L.T("Готово", "Finish") : L.T("Далее", "Next");
        _dialog.IsPrimaryButtonEnabled = index > 0;
        if (last) FillSummary();
        _error.IsOpen = false;
        _moving = false;
    }

    private void Bar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_moving) return;
        var target = _steps.FindIndex(st => st.Item == sender.SelectedItem);
        if (target < 0 || target == _step) return;
        // Going forward through the tabs checks the steps on the way, as Next does.
        for (var i = _step; i < target; i++)
        {
            if (Validate(i) is { } fail)
            {
                Go(i);
                ShowError(fail);
                return;
            }
        }
        Go(target);
    }

    protected void ShowError(string text)
    {
        _error.Message = text;
        _error.IsOpen = true;
    }

    private async void Next_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_step < _steps.Count - 1)
        {
            args.Cancel = true;
            if (Validate(_step) is { } fail)
            {
                ShowError(fail);
                return;
            }
            Go(_step + 1);
            return;
        }
        var deferral = args.GetDeferral();
        try
        {
            for (var i = 0; i < _steps.Count - 1; i++)
            {
                if (Validate(i) is { } fail)
                {
                    args.Cancel = true;
                    Go(i);
                    ShowError(fail);
                    return;
                }
            }
            var p = Collect();
            if (IsOn(_start)) p.Add(new("start", "1"));
            var result = await _s.Client.PostAsync($"nodes/{Uri.EscapeDataString(NodeName)}/{ApiType}", p);
            _s.NotifyTaskStarted(result is { ValueKind: JsonValueKind.String } r ? r.GetString() : null);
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
    }

    #endregion
}

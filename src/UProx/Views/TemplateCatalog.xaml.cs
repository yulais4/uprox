using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>Row of the template catalog.</summary>
public sealed class TemplateRow(ApplianceTemplate item)
{
    public ApplianceTemplate Item { get; } = item;
    public string Type => Item.Type ?? "";
    public string Name => Item.Package ?? Item.Template;
    public string Version => Item.Version ?? "";
    public string Architecture => string.IsNullOrEmpty(Item.Architecture) ? L.T("неизвестна", "unknown") : Item.Architecture;
    public string Headline => Item.Headline ?? "";
}

/// <summary>Section of the catalog: system, mail, turnkeylinux.</summary>
public sealed class TemplateGroup(string section, IEnumerable<TemplateRow> rows) : List<TemplateRow>(rows)
{
    public string Title => L.T($"Раздел: {section} ({Count})", $"Section: {section} ({Count})");
}

/// <summary>"Templates" of the PVE web UI: the Proxmox catalog of container templates; the node downloads the chosen one.</summary>
public sealed partial class TemplateCatalog : UserControl
{
    private readonly Session _s;
    private readonly string _node;
    private ContentDialog _dialog = null!;
    private List<TemplateRow> _all = new();
    private string? _nodeArch;
    private bool _loaded;

    private TemplateCatalog(Session s, string node)
    {
        InitializeComponent();
        _s = s;
        _node = node;
    }

    public static async Task<DownloadUrlDialog.Started?> ShowAsync(XamlRoot root, Session s, string node, string storage)
    {
        var view = new TemplateCatalog(s, node);
        var dialog = view._dialog = new ContentDialog
        {
            Title = L.T("Шаблоны контейнеров", "Container Templates"),
            Content = view,
            PrimaryButtonText = L.T("Скачать", "Download"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 1000.0;
        DownloadUrlDialog.Started? started = null;
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            if (view.List.SelectedItem is not TemplateRow row)
            {
                e.Cancel = true;
                return;
            }
            var deferral = e.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                view.ErrorBar.IsOpen = false;
                var upid = await s.Client.DownloadApplianceTemplateAsync(node, storage, row.Item.Template);
                s.NotifyTaskStarted(upid);
                started = new DownloadUrlDialog.Started(upid, row.Item.Template, null);
            }
            catch (Exception ex)
            {
                view.ShowError(ex);
                dialog.IsPrimaryButtonEnabled = true;
                e.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        _ = view.LoadAsync();
        await Dialogs.ShowAsync(dialog, root);
        return started;
    }

    private async Task LoadAsync()
    {
        Busy.IsActive = true;
        try
        {
            var arch = NodeArchAsync();
            var items = await _s.Client.GetApplianceTemplatesAsync(_node);
            _nodeArch = await arch;
            _all = items.Where(i => i.Template.Length > 0).Select(i => new TemplateRow(i)).ToList();
            _loaded = true;
            Apply();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            Busy.IsActive = false;
        }
    }

    /// <summary>Architecture of the node by its Debian name; null when unknown (PVE 7, no Sys.Audit): then nothing is hidden.</summary>
    private async Task<string?> NodeArchAsync()
    {
        try
        {
            return (await _s.Client.GetNodeStatusAsync(_node)).CurrentKernel?.Machine switch
            {
                "x86_64" => "amd64",
                "aarch64" => "arm64",
                _ => null,
            };
        }
        catch (Exception ex)
        {
            Log.Info("Node architecture: " + ex.Message);
            return null;
        }
    }

    private void Apply()
    {
        if (!_loaded) return;
        var selected = (List.SelectedItem as TemplateRow)?.Item.Template;
        var query = SearchBox.Text.Trim();
        // As in PVE: templates of another architecture need emulation, so they are hidden until asked for.
        var visible = _all.Where(r => AllArchCheck.IsChecked == true || _nodeArch is null
                || string.IsNullOrEmpty(r.Item.Architecture) || r.Item.Architecture == _nodeArch)
            .Where(r => r.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || r.Headline.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        var groups = visible.GroupBy(r => r.Item.Section ?? "unknown").OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new TemplateGroup(g.Key, g.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Version, StringComparer.Ordinal).ThenBy(r => r.Architecture, StringComparer.Ordinal))).ToList();
        List.ItemsSource = new CollectionViewSource { IsSourceGrouped = true, Source = groups }.View;
        // The grouped view selects its first item by itself; keep only the user's choice.
        List.SelectedItem = visible.FirstOrDefault(r => r.Item.Template == selected);
        EmptyText.Text = _all.Count == 0
            ? L.T("Каталог на узле пуст. Обновите его командой «pveam update» в консоли узла.", "The catalog on the node is empty. Run \"pveam update\" in the node shell to fetch it.")
            : L.T("Ничего не найдено.", "Nothing found.");
        EmptyText.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(Exception ex)
    {
        ErrorBar.Message = Dialogs.Describe(ex);
        ErrorBar.IsOpen = true;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Apply();

    private void AllArch_Click(object sender, RoutedEventArgs e) => Apply();

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => _dialog.IsPrimaryButtonEnabled = List.SelectedItem is TemplateRow;
}

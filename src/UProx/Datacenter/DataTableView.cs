using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using UProx.Core;
using UProx.Helpers;
using UProx.Localization;
using UProx.Pages;
using UProx.Services;

namespace UProx.Datacenter;

/// <summary>Table with toolbar (add / edit / delete / custom actions / refresh / filter) driven by a <see cref="TableSpec"/>.</summary>
public sealed class DataTableView : UserControl
{
    private readonly TableSpec _spec;
    private readonly Grid _header = new() { Padding = new Thickness(28, 0, 28, 6), ColumnSpacing = 12 };
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = false, Margin = new Thickness(12, 0, 12, 8) };
    private readonly InfoBar _info = new() { Severity = InfoBarSeverity.Informational, IsOpen = false, IsClosable = false, Margin = new Thickness(12, 0, 12, 8) };
    private readonly TextBlock _empty = new() { Margin = new Thickness(28, 8, 28, 8), Visibility = Visibility.Collapsed };
    private readonly TextBox _filter = new() { Width = 220, PlaceholderText = L.T("Фильтр", "Filter") };
    private readonly ProgressRing _busy = new() { Width = 16, Height = 16, IsActive = false };
    private readonly List<(Control Control, Func<JsonElement?, bool> Enabled, TableAction? Action)> _rowControls = new();
    private List<JsonElement> _rows = new();
    private bool _loading;

    public DataTableView(TableSpec spec)
    {
        _spec = spec;
        _empty.Style = (Style)Application.Current.Resources["LabelTextStyle"];
        _empty.Text = spec.EmptyText ?? L.T("Нет записей.", "No entries.");
        _list.ItemContainerStyle = (Style)Application.Current.Resources["TableListViewItemStyle"];
        _list.SelectionChanged += (_, _) => UpdateButtons();
        RowOpen.Attach(_list, item => item is FrameworkElement { Tag: JsonElement row } ? OpenAsync(row) : Task.CompletedTask);
        _filter.TextChanged += (_, _) => Render();

        BuildHeader();

        var toolbar = new Grid { Margin = new Thickness(12, 0, 12, 8) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        BuildButtons(buttons);
        buttons.Children.Add(_busy);
        toolbar.Children.Add(buttons);
        Grid.SetColumn(_filter, 1);
        toolbar.Children.Add(_filter);

        var grid = new Grid();
        for (var i = 0; i < 5; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions[4].Height = new GridLength(1, GridUnitType.Star);
        grid.Children.Add(toolbar);
        Grid.SetRow(_info, 1);
        grid.Children.Add(_info);
        Grid.SetRow(_error, 2);
        grid.Children.Add(_error);
        Grid.SetRow(_header, 3);
        grid.Children.Add(_header);
        Grid.SetRow(_list, 4);
        grid.Children.Add(_list);
        Grid.SetRow(_empty, 4);
        grid.Children.Add(_empty);

        var card = new Border { Child = grid, Padding = new Thickness(0, 8, 0, 4) };
        card.Style = (Style)Application.Current.Resources["CardStyle"];
        Content = card;

        if (!string.IsNullOrEmpty(spec.Info))
        {
            _info.Message = spec.Info;
            _info.IsOpen = true;
        }

        Loaded += async (_, _) => await ReloadAsync();
    }

    private static ProxmoxClient? Client => Session.Current?.Client;

    private void ApplyColumns(Grid g)
    {
        foreach (var c in _spec.Columns)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = c.Width > 0 ? new GridLength(c.Width) : new GridLength(c.Width < 0 ? -c.Width : 1, GridUnitType.Star),
            });
        }
    }

    private void BuildHeader()
    {
        ApplyColumns(_header);
        for (var i = 0; i < _spec.Columns.Count; i++)
        {
            var tb = new TextBlock { Text = _spec.Columns[i].Header, Style = (Style)Application.Current.Resources["ColumnHeaderTextStyle"], TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(tb, i);
            _header.Children.Add(tb);
        }
    }

    private static Button IconButton(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        sp.Children.Add(new TextBlock { Text = text });
        var button = new Button { Content = sp };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
        return button;
    }

    private void BuildButtons(StackPanel panel)
    {
        if (_spec.Create.Count == 1)
        {
            var add = IconButton("", L.T("Добавить", "Add"));
            add.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            add.Click += async (_, _) => await CreateAsync(_spec.Create[0]);
            panel.Children.Add(add);
        }
        else if (_spec.Create.Count > 1)
        {
            var flyout = new MenuFlyout();
            foreach (var form in _spec.Create)
            {
                var item = new MenuFlyoutItem { Text = form.MenuText ?? form.Title };
                item.Click += async (_, _) => await CreateAsync(form);
                flyout.Items.Add(item);
            }
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            sp.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
            sp.Children.Add(new TextBlock { Text = L.T("Добавить", "Add") });
            var dd = new DropDownButton { Content = sp, Flyout = flyout };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dd, L.T("Добавить", "Add"));
            panel.Children.Add(dd);
        }

        if (_spec.Edit != null)
        {
            var edit = IconButton("", L.T("Изменить", "Edit"));
            edit.Click += async (_, _) => await EditAsync();
            panel.Children.Add(edit);
            _rowControls.Add((edit, r => r.HasValue, null));
        }

        if (_spec.Delete != null)
        {
            var del = IconButton("", L.T("Удалить", "Remove"));
            del.Click += async (_, _) => await DeleteAsync();
            panel.Children.Add(del);
            _rowControls.Add((del, r => r.HasValue, null));
        }

        foreach (var action in _spec.Actions)
        {
            var b = IconButton(action.Glyph, action.Text);
            var a = action;
            b.Click += async (_, _) => await RunActionAsync(a);
            panel.Children.Add(b);
            _rowControls.Add((b, r => !a.NeedsRow || (r.HasValue && (a.IsEnabled?.Invoke(r.Value) ?? true)), a));
        }

        var refresh = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        ToolTipService.SetToolTip(refresh, L.T("Обновить", "Reload"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(refresh, L.T("Обновить", "Reload"));
        refresh.Click += async (_, _) => await ReloadAsync();
        panel.Children.Add(refresh);
        UpdateButtons();
    }

    private JsonElement? Selected => (_list.SelectedItem as FrameworkElement)?.Tag is JsonElement e ? e : null;

    private void UpdateButtons()
    {
        var row = Selected;
        foreach (var (control, enabled, action) in _rowControls)
        {
            control.IsEnabled = enabled(row);
            if (action?.DynamicText != null && row.HasValue && control is Button { Content: StackPanel sp } && sp.Children[1] is TextBlock tb)
            {
                tb.Text = action.DynamicText(row.Value);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, tb.Text);
            }
        }
    }

    public async Task ReloadAsync()
    {
        if (_loading || Client is null) return;
        _loading = true;
        _busy.IsActive = true;
        try
        {
            var data = await _spec.Load(Client);
            _rows = data.Rows;
            _error.IsOpen = false;
            var info = data.Info ?? _spec.Info;
            _info.Message = info ?? "";
            _info.IsOpen = !string.IsNullOrEmpty(info);
            Render();
        }
        catch (Exception ex)
        {
            var friendly = ex is ProxmoxApiException api ? _spec.MapError?.Invoke(api) : null;
            _rows = new List<JsonElement>();
            Render();
            if (friendly != null)
            {
                _info.Message = friendly;
                _info.IsOpen = true;
                _empty.Visibility = Visibility.Collapsed;
            }
            else
            {
                _error.Message = Dialogs.Describe(ex);
                _error.IsOpen = true;
            }
        }
        finally
        {
            _busy.IsActive = false;
            _loading = false;
        }
    }

    private void Render()
    {
        var selectedKey = Selected?.GetRawText();
        var filter = _filter.Text.Trim();
        var elements = new List<FrameworkElement>();
        foreach (var row in _rows)
        {
            var cells = _spec.Columns.Select(c => c.Get(row)).ToList();
            if (filter.Length > 0 && !cells.Any(c => c.Contains(filter, StringComparison.CurrentCultureIgnoreCase))) continue;

            var g = new Grid { ColumnSpacing = 12, Tag = row, Padding = new Thickness(0, 4, 0, 4) };
            ApplyColumns(g);
            for (var i = 0; i < cells.Count; i++)
            {
                var tb = new TextBlock
                {
                    Text = cells[i],
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                if (i == 0) tb.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                if (cells[i].Length > 30) ToolTipService.SetToolTip(tb, cells[i]);
                Grid.SetColumn(tb, i);
                g.Children.Add(tb);
            }
            elements.Add(g);
        }
        _list.ItemsSource = elements;
        _list.SelectedItem = elements.FirstOrDefault(e => e.Tag is JsonElement j && j.GetRawText() == selectedKey);
        _empty.Visibility = elements.Count == 0 && !_error.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    private async Task CreateAsync(FormSpec form)
    {
        if (Client is null) return;
        if (await FormDialog.ShowAsync(XamlRoot, Client, form, null, _rows)) await ReloadAsync();
    }

    private async Task EditAsync()
    {
        if (Client is null || _spec.Edit is null || Selected is not { } row) return;
        if (await FormDialog.ShowAsync(XamlRoot, Client, _spec.Edit(row), row, _rows)) await ReloadAsync();
    }

    private async Task DeleteAsync()
    {
        if (Client is null || _spec.Delete is null || Selected is not { } row) return;
        var name = _spec.RowName?.Invoke(row) ?? _spec.Columns.FirstOrDefault()?.Get(row) ?? "";
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.T("Удалить?", "Remove?"),
                L.T($"Удалить «{name}»? Это действие нельзя отменить.", $"Remove \"{name}\"? This cannot be undone."),
                L.T("Удалить", "Remove"), destructive: true))
            return;
        try
        {
            await _spec.Delete(new RowContext { Client = Client, Row = row, Rows = _rows, XamlRoot = XamlRoot });
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось удалить", "Remove failed"), ex);
        }
        await ReloadAsync();
    }

    private async Task RunActionAsync(TableAction action)
    {
        if (Client is null) return;
        var row = Selected;
        if (action.NeedsRow && row is null) return;
        try
        {
            await action.Run(new RowContext { Client = Client, Row = row ?? default, Rows = _rows, XamlRoot = XamlRoot });
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, action.Text, ex);
        }
        await ReloadAsync();
    }

    /// <summary>Double-click or Enter on a row: the spec's Open, else the resource, else the edit form.</summary>
    private async Task OpenAsync(JsonElement row)
    {
        if (_spec.Open != null && Client != null)
        {
            await _spec.Open(new RowContext { Client = Client, Row = row, Rows = _rows, XamlRoot = XamlRoot });
            return;
        }
        if (_spec.OpenResource?.Invoke(row) is { } id)
        {
            ShellPage.Current?.SelectResource(id);
            return;
        }
        if (_spec.Edit != null) await EditAsync();
    }
}

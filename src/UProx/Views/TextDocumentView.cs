using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using UProx.Core;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>
/// A text file or log of a node in a card: /etc/hosts (editable), the system log, the firewall log.
/// Toolbar: Save (when editable), Reload; logs scroll to the end.
/// </summary>
public sealed class TextDocumentView : UserControl
{
    private readonly Func<ProxmoxClient, Task<string>> _load;
    private readonly Func<ProxmoxClient, string, Task>? _save;
    private readonly bool _scrollToEnd;
    private readonly TextBox _text;
    private readonly Button? _saveButton;
    private readonly ProgressRing _busy = new() { Width = 16, Height = 16, IsActive = false };
    private readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = false, Margin = new Thickness(0, 0, 0, 8) };
    private readonly InfoBar _info = new() { Severity = InfoBarSeverity.Informational, IsOpen = false, IsClosable = false, Margin = new Thickness(0, 0, 0, 8) };
    private string _loaded = "";

    /// <param name="save">null = read-only.</param>
    public TextDocumentView(Func<ProxmoxClient, Task<string>> load, Func<ProxmoxClient, string, Task>? save = null, bool scrollToEnd = false, string? info = null)
    {
        _load = load;
        _save = save;
        _scrollToEnd = scrollToEnd;
        _text = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = save is null,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = (FontFamily)Application.Current.Resources["MonoFontFamily"],
            FontSize = 12,
            IsSpellCheckEnabled = false,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_text, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_text, ScrollBarVisibility.Auto);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        if (save != null)
        {
            _saveButton = Button("", L.T("Сохранить", "Save"));
            _saveButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            _saveButton.IsEnabled = false;
            _saveButton.Click += async (_, _) => await SaveAsync();
            bar.Children.Add(_saveButton);
            var revert = Button("", L.T("Отменить изменения", "Revert"));
            revert.Click += (_, _) => _text.Text = _loaded;
            bar.Children.Add(revert);
            _text.TextChanged += (_, _) => _saveButton.IsEnabled = _text.Text != _loaded;
        }
        var reload = Button("", L.T("Обновить", "Reload"));
        reload.Click += async (_, _) => await ReloadAsync();
        bar.Children.Add(reload);
        bar.Children.Add(_busy);

        if (!string.IsNullOrEmpty(info))
        {
            _info.Message = info;
            _info.IsOpen = true;
        }

        var grid = new Grid();
        for (var i = 0; i < 3; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(bar);
        Grid.SetRow(_info, 1);
        grid.Children.Add(_info);
        Grid.SetRow(_error, 2);
        grid.Children.Add(_error);
        Grid.SetRow(_text, 3);
        grid.Children.Add(_text);

        var card = new Border { Child = grid };
        card.Style = (Style)Application.Current.Resources["CardStyle"];
        Content = card;
        Loaded += async (_, _) => await ReloadAsync();
    }

    private static Button Button(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        sp.Children.Add(new TextBlock { Text = text });
        var b = new Button { Content = sp };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, text);
        return b;
    }

    public async Task ReloadAsync()
    {
        if (Session.Current?.Client is not { } client) return;
        _busy.IsActive = true;
        try
        {
            _loaded = (await _load(client)).Replace("\r\n", "\n").Replace('\n', '\r');
            _text.Text = _loaded;
            _error.IsOpen = false;
            if (_saveButton != null) _saveButton.IsEnabled = false;
            if (_scrollToEnd)
            {
                // Logs: show the newest lines. The TextBox's scroll viewer knows its height only after layout.
                _text.Select(_text.Text.Length, 0);
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (FindScrollViewer(_text) is { } sv) sv.ChangeView(null, sv.ScrollableHeight, null, true);
                });
            }
        }
        catch (Exception ex)
        {
            _error.Message = Dialogs.Describe(ex);
            _error.IsOpen = true;
        }
        finally
        {
            _busy.IsActive = false;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    private async Task SaveAsync()
    {
        if (_save is null || Session.Current?.Client is not { } client) return;
        _busy.IsActive = true;
        try
        {
            // TextBox keeps "\r" line breaks; files on the node use "\n".
            await _save(client, _text.Text.Replace("\r\n", "\n").Replace('\r', '\n'));
            _busy.IsActive = false;
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось сохранить", "Save failed"), ex);
        }
        finally
        {
            _busy.IsActive = false;
        }
    }
}

/// <summary>Read-only text in a dialog (S.M.A.R.T. values, replication log).</summary>
public static class TextDialog
{
    public static async Task ShowAsync(XamlRoot root, string title, string text)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = (FontFamily)Application.Current.Resources["MonoFontFamily"],
            FontSize = 12,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.NoWrap,
        };
        var scroll = new ScrollViewer
        {
            Content = block,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12),
            Style = (Style)Application.Current.Resources["LogScrollViewerStyle"],
            CornerRadius = new CornerRadius(6),
            Width = 920,
            Height = 520,
        };
        var dialog = new ContentDialog { Title = title, Content = scroll, CloseButtonText = L.T("Закрыть", "Close") };
        dialog.Resources["ContentDialogMaxWidth"] = 1200.0;
        dialog.Resources["ContentDialogMaxHeight"] = 900.0;
        await Dialogs.ShowAsync(dialog, root);
    }
}

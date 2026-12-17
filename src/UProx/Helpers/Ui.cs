using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using UProx.Core;

namespace UProx.Helpers;

public static class StatusBrushes
{
    private static Brush Get(string key) => (Brush)Application.Current.Resources[key];

    public static Brush Running => Get("StatusRunningBrush");
    public static Brush Stopped => Get("StatusStoppedBrush");
    public static Brush Paused => Get("StatusPausedBrush");
    public static Brush Error => Get("StatusErrorBrush");

    public static Brush ForStatus(string? status, string? qmpStatus = null) => (qmpStatus ?? status) switch
    {
        "running" or "online" or "available" => Running,
        "paused" or "suspended" or "prelaunch" => Paused,
        "offline" or "unknown" or "error" => Error,
        _ => Stopped,
    };
}

/// <summary>
/// Opening a list row: double-click, Enter and, optionally, a context menu item.
/// The double-click handler also receives events a list item has already marked as handled, and takes the row
/// under the pointer rather than the selection, which may not have caught up with the first click yet.
/// </summary>
public static class RowOpen
{
    public static void Attach(ListViewBase list, Func<object, Task> open, string? menuText = null, string menuGlyph = "\uE8A5")
    {
        var busy = false;
        async Task OpenAsync(object item)
        {
            // One double-click must not open the same thing twice.
            if (busy) return;
            busy = true;
            try
            {
                await open(item);
            }
            catch (Exception ex)
            {
                if (list.XamlRoot is { } root) await Dialogs.ErrorAsync(root, L.T("Ошибка", "Error"), ex);
            }
            finally
            {
                busy = false;
            }
        }

        list.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(async (_, e) =>
        {
            if (ItemAt(list, e.OriginalSource) is not { } item) return;
            e.Handled = true;
            if (list.SelectionMode != ListViewSelectionMode.None) list.SelectedItem = item;
            await OpenAsync(item);
        }), true);

        list.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || list.SelectedItem is not { } item) return;
            e.Handled = true;
            await OpenAsync(item);
        }), true);

        if (menuText is null) return;
        list.ContextRequested += (_, args) =>
        {
            if (ItemAt(list, args.OriginalSource) is not { } item) return;
            args.Handled = true;
            if (list.SelectionMode != ListViewSelectionMode.None) list.SelectedItem = item;
            var menuItem = new MenuFlyoutItem { Text = menuText, Icon = new FontIcon { Glyph = menuGlyph } };
            menuItem.Click += async (_, _) => await OpenAsync(item);
            var flyout = new MenuFlyout();
            flyout.Items.Add(menuItem);
            if (args.TryGetPosition(list, out var point)) flyout.ShowAt(list, new FlyoutShowOptions { Position = point });
            else if (list.ContainerFromItem(item) is FrameworkElement container) flyout.ShowAt(container);
        };
    }

    /// <summary>The list item that contains <paramref name="source"/>, or null (header, empty space).</summary>
    public static object? ItemAt(ListViewBase list, object? source)
    {
        for (var d = source as DependencyObject; d != null && !ReferenceEquals(d, list); d = VisualTreeHelper.GetParent(d))
        {
            if (d is SelectorItem container) return list.ItemFromContainer(container);
        }
        return null;
    }
}

public static class Dialogs
{
    // WinUI allows only one ContentDialog at a time per window.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, XamlRoot root)
    {
        dialog.XamlRoot = root;
        // A dialog lives in the popup layer and does not inherit the theme set on the window content.
        if (root.Content is FrameworkElement content) dialog.RequestedTheme = content.ActualTheme;
        dialog.Style ??= (Style)Application.Current.Resources["DefaultContentDialogStyle"];
        await Gate.WaitAsync();
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string message, string? primary = null, bool destructive = false)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary ?? L.T("Да", "Yes"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
        return await ShowAsync(dialog, root) == ContentDialogResult.Primary;
    }

    public static async Task ErrorAsync(XamlRoot root, string title, Exception ex)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = Describe(ex), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            CloseButtonText = L.T("Закрыть", "Close"),
        };
        await ShowAsync(dialog, root);
    }

    public static string Describe(Exception ex) => ex switch
    {
        ProxmoxApiException api => api.Message,
        OperationCanceledException => L.T("Операция отменена.", "Operation cancelled."),
        _ => ex.Message,
    };
}

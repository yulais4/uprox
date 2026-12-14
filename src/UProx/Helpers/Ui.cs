using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

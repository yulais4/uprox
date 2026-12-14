using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using UProx.Core;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>Live log of a Proxmox task (like double-clicking a task in the web UI).</summary>
public static class TaskLogDialog
{
    public static async Task ShowAsync(XamlRoot root, string upid, string? title = null)
    {
        if (Session.Current is not { } session) return;
        var client = session.Client;

        var status = new TextBlock { Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
        var ring = new ProgressRing { Width = 16, Height = 16, IsActive = true };
        var log = new TextBlock
        {
            FontFamily = (FontFamily)Application.Current.Resources["MonoFontFamily"],
            FontSize = 12,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.NoWrap,
        };
        var scroll = new ScrollViewer
        {
            Content = log,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12),
            Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorSecondaryBrush"],
            CornerRadius = new CornerRadius(6),
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(ring);
        header.Children.Add(status);

        var grid = new Grid { Width = 920, Height = 520 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(header);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        var dialog = new ContentDialog
        {
            Title = title ?? L.T("Журнал задачи", "Task log"),
            Content = grid,
            CloseButtonText = L.T("Закрыть", "Close"),
            PrimaryButtonText = L.T("Остановить", "Stop"),
            IsPrimaryButtonEnabled = false,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 1200.0;
        dialog.Resources["ContentDialogMaxHeight"] = 900.0;

        var running = true;
        var lineCount = 0;
        var closed = false;

        async Task PollAsync()
        {
            try
            {
                var st = await client.GetTaskStatusAsync(upid);
                var lines = await client.GetTaskLogAsync(upid, 0, 50000);
                if (closed) return;

                running = st.IsRunning;
                ring.IsActive = running;
                ring.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled = running;
                status.Text = running ? L.T("Выполняется…", "Running…") : Fmt.TaskStatus(st.ExitStatus, false);
                status.Foreground = running ? StatusBrushes.Paused
                    : st.ExitStatus == "OK" ? StatusBrushes.Running
                    : st.ExitStatus?.StartsWith("WARNINGS", StringComparison.Ordinal) == true ? StatusBrushes.Paused
                    : StatusBrushes.Error;

                if (lines.Count != lineCount)
                {
                    var atBottom = scroll.VerticalOffset >= scroll.ScrollableHeight - 4;
                    lineCount = lines.Count;
                    log.Text = string.Join('\n', lines.Select(l => l.T));
                    if (atBottom)
                    {
                        scroll.UpdateLayout();
                        scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                    }
                }
            }
            catch (Exception ex)
            {
                status.Text = Dialogs.Describe(ex);
                status.Foreground = StatusBrushes.Error;
            }
        }

        var timer = dialog.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1.5);
        timer.Tick += async (_, _) =>
        {
            if (running) await PollAsync();
            else timer.Stop();
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            var deferral = args.GetDeferral();
            try
            {
                await client.StopTaskAsync(upid);
            }
            catch (Exception ex)
            {
                status.Text = Dialogs.Describe(ex);
            }
            finally
            {
                deferral.Complete();
            }
        };
        dialog.Opened += async (_, _) =>
        {
            await PollAsync();
            if (running) timer.Start();
        };
        dialog.Closed += (_, _) =>
        {
            closed = true;
            timer.Stop();
        };

        await Dialogs.ShowAsync(dialog, root);
    }
}

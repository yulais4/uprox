using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Helpers;

namespace UProx.Controls;

/// <summary>
/// File transfer progress: title, bar, details (done, remaining, speed, time left) and a cancel button.
/// Hidden while idle.
/// </summary>
public sealed class TransferBar : UserControl
{
    private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly ProgressBar _bar = new() { Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _details = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _cancel = new() { Content = L.T("Отмена", "Cancel") };
    private readonly Stopwatch _clock = new();
    // Recent (seconds, bytes) samples: the speed is averaged over the last few seconds.
    private readonly Queue<(double T, long Bytes)> _samples = new();
    private CancellationTokenSource? _cts;
    private long? _total;
    private double _lastText;

    private const double SpeedWindow = 5;

    public TransferBar()
    {
        Visibility = Visibility.Collapsed;
        _details.Style = (Style)Application.Current.Resources["LabelTextStyle"];
        _cancel.Click += (_, _) =>
        {
            _cts?.Cancel();
            _cancel.IsEnabled = false;
        };
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        for (var i = 0; i < 3; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_title);
        Grid.SetRow(_bar, 1);
        grid.Children.Add(_bar);
        Grid.SetRow(_details, 2);
        grid.Children.Add(_details);
        Grid.SetColumn(_cancel, 1);
        Grid.SetRowSpan(_cancel, 3);
        _cancel.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(_cancel);
        Content = grid;
    }

    public bool IsBusy => _cts != null;

    /// <summary>Size of the transfer once known; null shows an indeterminate bar.</summary>
    public long? Total
    {
        get => _total;
        set
        {
            _total = value;
            _bar.IsIndeterminate = value is not > 0;
        }
    }

    /// <summary>Replaces the details line, e.g. "Connecting…".</summary>
    public void SetStatus(string text) => _details.Text = text;

    /// <summary>
    /// Runs a transfer. Returns true when it completed; errors are shown in a dialog, cancellation is silent.
    /// The progress reports bytes done (it posts to the UI thread).
    /// </summary>
    public async Task<bool> RunAsync(string title, Func<IProgress<long>, CancellationToken, Task> work)
    {
        if (_cts != null) return false;
        _cts = new CancellationTokenSource();
        Total = null;
        _bar.Value = 0;
        _cancel.IsEnabled = true;
        _title.Text = title;
        _details.Text = L.T("Подготовка…", "Preparing…");
        _samples.Clear();
        _lastText = -1;
        Visibility = Visibility.Visible;
        _clock.Restart();
        var progress = new Progress<long>(Report);
        try
        {
            await work(progress, _cts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (_cts.IsCancellationRequested) return false;
            await Dialogs.ErrorAsync(XamlRoot, L.T($"{title}: ошибка", $"{title}: failed"), ex);
            return false;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            Visibility = Visibility.Collapsed;
        }
    }

    private void Report(long done)
    {
        var now = _clock.Elapsed.TotalSeconds;
        _samples.Enqueue((now, done));
        while (_samples.Count > 2 && now - _samples.Peek().T > SpeedWindow) _samples.Dequeue();
        var first = _samples.Peek();
        var speed = now - first.T > 0.5 ? (done - first.Bytes) / (now - first.T) : 0;

        var total = _total is > 0 ? _total.Value : 0;
        if (total > 0) _bar.Value = Math.Clamp((double)done / total, 0, 1) * 100;
        // The text is redrawn a few times a second; the bar on every report.
        var finished = total > 0 && done >= total;
        if (!finished && now - _lastText < 0.25) return;
        _lastText = now;

        var parts = new List<string>();
        if (total > 0)
        {
            parts.Add(L.T($"{Fmt.Bytes(done)} из {Fmt.Bytes(total)} ({(double)done / total * 100:0} %)", $"{Fmt.Bytes(done)} of {Fmt.Bytes(total)} ({(double)done / total * 100:0} %)"));
            parts.Add(L.T($"осталось {Fmt.Bytes(Math.Max(0, total - done))}", $"{Fmt.Bytes(Math.Max(0, total - done))} left"));
        }
        else parts.Add(L.T($"{Fmt.Bytes(done)} передано", $"{Fmt.Bytes(done)} transferred"));
        if (speed > 0)
        {
            parts.Add($"{Fmt.Bytes(speed)}/{L.T("с", "s")}");
            if (total > done) parts.Add(L.T($"ещё {Duration((total - done) / speed)}", $"{Duration((total - done) / speed)} remaining"));
        }
        _details.Text = string.Join(" · ", parts);
    }

    private static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Ceiling(Math.Min(seconds, 359_999)));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}

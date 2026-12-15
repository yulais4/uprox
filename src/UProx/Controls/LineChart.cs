using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace UProx.Controls;

public sealed record ChartSeries(string Name, Color Color, double?[] Values, bool Fill = true);

/// <summary>
/// Small time-series chart for RRD data: area + line per series, Y grid with labels,
/// legend with the latest (or hovered) values.
/// </summary>
public sealed class LineChart : UserControl
{
    public static readonly Color Blue = Color.FromArgb(255, 0x4C, 0x8D, 0xF6);
    public static readonly Color Orange = Color.FromArgb(255, 0xF0, 0x8C, 0x00);
    public static readonly Color Green = Color.FromArgb(255, 0x2E, 0xA0, 0x43);
    public static readonly Color Purple = Color.FromArgb(255, 0xA3, 0x71, 0xF7);
    public static readonly Color Gray = Color.FromArgb(255, 0x8A, 0x8A, 0x8A);

    private const double LeftPad = 72;
    private const double BottomPad = 20;
    private const double TopPad = 6;

    private readonly TextBlock _title = new();
    private readonly StackPanel _legend = new() { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _hoverTime = new();
    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Line _cursor = new() { StrokeThickness = 1, Visibility = Visibility.Collapsed };

    private long[] _times = Array.Empty<long>();
    private IReadOnlyList<ChartSeries> _series = Array.Empty<ChartSeries>();
    private Func<double, string> _format = v => v.ToString("0.##");
    private double? _fixedMax;
    private double _yMax = 1;

    public string Title
    {
        get => _title.Text;
        set => _title.Text = value;
    }

    public LineChart()
    {
        _title.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        _hoverTime.Style = (Style)Application.Current.Resources["LabelTextStyle"];
        _hoverTime.Margin = new Thickness(12, 0, 0, 0);
        _hoverTime.VerticalAlignment = VerticalAlignment.Center;

        var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(_title);
        Grid.SetColumn(_hoverTime, 1);
        header.Children.Add(_hoverTime);
        Grid.SetColumn(_legend, 2);
        header.Children.Add(_legend);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(header);
        Grid.SetRow(_canvas, 1);
        root.Children.Add(_canvas);

        var border = new Border { Child = root, MinHeight = 200 };
        border.Style = (Style)Application.Current.Resources["CardStyle"];
        Content = border;

        _canvas.SizeChanged += (_, _) => Redraw();
        _canvas.PointerMoved += OnPointerMoved;
        _canvas.PointerExited += (_, _) => ClearHover();
        ActualThemeChanged += (_, _) => Redraw();
    }

    public void SetData(IReadOnlyList<long> times, IReadOnlyList<ChartSeries> series, Func<double, string> format, double? fixedMax = null)
    {
        _times = times.ToArray();
        _series = series;
        _format = format;
        _fixedMax = fixedMax;
        Redraw();
        UpdateLegend(null);
    }

    private static double NiceMax(double max)
    {
        if (max <= 0 || double.IsNaN(max)) return 1;
        var exp = Math.Pow(10, Math.Floor(Math.Log10(max)));
        var f = max / exp;
        var nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
        return nice * exp;
    }

    // Theme brushes come from styles (Styles/Theme.xaml) so they follow this control's theme.
    private static Style St(string key) => (Style)Application.Current.Resources[key];

    private void Redraw()
    {
        _canvas.Children.Clear();
        var w = _canvas.ActualWidth;
        var h = _canvas.ActualHeight;
        if (w < LeftPad + 20 || h < BottomPad + 20) return;

        var plotW = w - LeftPad;
        var plotH = h - BottomPad - TopPad;

        var max = _series.SelectMany(s => s.Values).Where(v => v.HasValue && !double.IsNaN(v.Value)).Select(v => v!.Value).DefaultIfEmpty(0).Max();
        _yMax = _fixedMax ?? NiceMax(max * 1.05);

        // Grid and Y labels
        for (var i = 0; i <= 4; i++)
        {
            var y = TopPad + plotH - plotH * i / 4.0;
            _canvas.Children.Add(new Line { X1 = LeftPad, X2 = w, Y1 = y, Y2 = y, Style = St("ChartGridLineStyle") });
            var label = new TextBlock { Text = _format(_yMax * i / 4.0), FontSize = 11, Style = St("SecondaryLabelStyle"), Width = LeftPad - 8, TextAlignment = TextAlignment.Right };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, y - 8);
            _canvas.Children.Add(label);
        }

        var n = _times.Length;
        if (n < 2)
        {
            var empty = new TextBlock { Text = L.T("Нет данных", "No data"), Style = St("SecondaryLabelStyle") };
            Canvas.SetLeft(empty, LeftPad + plotW / 2 - 30);
            Canvas.SetTop(empty, TopPad + plotH / 2 - 10);
            _canvas.Children.Add(empty);
            return;
        }

        // X labels
        var span = _times[^1] - _times[0];
        var fmt = span <= 86400 * 1.1 ? "HH:mm" : span <= 86400 * 40 ? "dd.MM HH:mm" : "dd.MM.yyyy";
        foreach (var idx in new[] { 0, n / 2, n - 1 })
        {
            var t = DateTimeOffset.FromUnixTimeSeconds(_times[idx]).ToLocalTime().ToString(fmt);
            var label = new TextBlock { Text = t, FontSize = 11, Style = St("SecondaryLabelStyle") };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var x = X(idx, n, plotW) - (idx == 0 ? 0 : idx == n - 1 ? label.DesiredSize.Width : label.DesiredSize.Width / 2);
            Canvas.SetLeft(label, x);
            Canvas.SetTop(label, h - BottomPad + 3);
            _canvas.Children.Add(label);
        }

        // Series
        foreach (var s in _series)
        {
            foreach (var segment in Segments(s.Values))
            {
                var line = new Polyline { Stroke = new SolidColorBrush(s.Color), StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
                var area = new Polygon { Fill = new SolidColorBrush(Color.FromArgb(46, s.Color.R, s.Color.G, s.Color.B)) };
                var baseY = TopPad + plotH;
                area.Points.Add(new Point(X(segment[0], n, plotW), baseY));
                foreach (var i in segment)
                {
                    var p = new Point(X(i, n, plotW), Y(s.Values[i]!.Value, plotH));
                    line.Points.Add(p);
                    area.Points.Add(p);
                }
                area.Points.Add(new Point(X(segment[^1], n, plotW), baseY));
                if (s.Fill) _canvas.Children.Add(area);
                _canvas.Children.Add(line);
            }
        }

        _cursor.Style ??= St("ChartCursorStyle");
        _cursor.Y1 = TopPad;
        _cursor.Y2 = TopPad + plotH;
        _canvas.Children.Add(_cursor);
    }

    private static double X(int i, int n, double plotW) => LeftPad + plotW * i / (n - 1);

    private double Y(double v, double plotH) => TopPad + plotH - plotH * Math.Clamp(v / _yMax, 0, 1.05);

    private static IEnumerable<List<int>> Segments(double?[] values)
    {
        var current = new List<int>();
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] is { } v && !double.IsNaN(v)) current.Add(i);
            else if (current.Count > 0)
            {
                yield return current;
                current = new List<int>();
            }
        }
        if (current.Count > 0) yield return current;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var n = _times.Length;
        var plotW = _canvas.ActualWidth - LeftPad;
        if (n < 2 || plotW <= 0) return;
        var x = e.GetCurrentPoint(_canvas).Position.X;
        if (x < LeftPad)
        {
            ClearHover();
            return;
        }
        var idx = (int)Math.Round((x - LeftPad) / plotW * (n - 1));
        idx = Math.Clamp(idx, 0, n - 1);
        _cursor.X1 = _cursor.X2 = X(idx, n, plotW);
        _cursor.Visibility = Visibility.Visible;
        _hoverTime.Text = DateTimeOffset.FromUnixTimeSeconds(_times[idx]).ToLocalTime().ToString("dd.MM HH:mm");
        UpdateLegend(idx);
    }

    private void ClearHover()
    {
        _cursor.Visibility = Visibility.Collapsed;
        _hoverTime.Text = "";
        UpdateLegend(null);
    }

    private void UpdateLegend(int? index)
    {
        _legend.Children.Clear();
        foreach (var s in _series)
        {
            double? value = null;
            if (index is { } i && i < s.Values.Length) value = s.Values[i];
            else
            {
                for (var j = s.Values.Length - 1; j >= 0 && value is null; j--) value = s.Values[j];
            }

            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            item.Children.Add(new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = new SolidColorBrush(s.Color), VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(new TextBlock
            {
                Text = $"{s.Name}: {(value is { } v && !double.IsNaN(v) ? _format(v) : "—")}",
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                VerticalAlignment = VerticalAlignment.Center,
            });
            _legend.Children.Add(item);
        }
    }
}

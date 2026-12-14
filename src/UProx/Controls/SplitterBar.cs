using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace UProx.Controls;

/// <summary>Thin vertical/horizontal bar that reports drag deltas, used to resize panes.</summary>
public sealed class SplitterBar : Grid
{
    public event EventHandler<double>? Dragged;
    public event EventHandler? DragCompleted;

    public Orientation Orientation { get; set; } = Orientation.Vertical;

    public SplitterBar()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        Loaded += (_, _) =>
        {
            ProtectedCursor = InputSystemCursor.Create(Orientation == Orientation.Vertical
                ? InputSystemCursorShape.SizeWestEast
                : InputSystemCursorShape.SizeNorthSouth);
        };
        ManipulationDelta += OnManipulationDelta;
        ManipulationCompleted += (_, _) => DragCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void OnManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        Dragged?.Invoke(this, Orientation == Orientation.Vertical ? e.Delta.Translation.X : e.Delta.Translation.Y);
        e.Handled = true;
    }
}

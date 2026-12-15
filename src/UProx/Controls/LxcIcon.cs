using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace UProx.Controls;

/// <summary>
/// Container icon: a plain line-drawn cube in the primary text colour of the window's theme,
/// like the Segoe Fluent glyphs next to it (LxcIconPathStyle in Styles/Theme.xaml).
/// </summary>
public sealed class LxcIcon : UserControl
{
    // 20 x 20 design grid, isometric cube around (10, 10): outline plus the three front edges.
    private const string Cube =
        "M10,1.4 L17.45,5.7 L17.45,14.3 L10,18.6 L2.55,14.3 L2.55,5.7 Z M10,10 L10,18.6 M10,10 L2.55,5.7 M10,10 L17.45,5.7";

    public LxcIcon()
    {
        IsTabStop = false;
        var path = new Path
        {
            Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), Cube),
            StrokeThickness = 1.2,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            // A UserControl's Foreground is not inherited from the tree item (it stays black), so the
            // colour comes from a ThemeResource style that follows the theme.
            Style = (Style)Application.Current.Resources["LxcIconPathStyle"],
        };
        var canvas = new Canvas { Width = 20, Height = 20 };
        canvas.Children.Add(path);
        Content = new Viewbox { Child = canvas, Stretch = Stretch.Uniform };
    }
}

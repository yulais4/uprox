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
    // 16 x 16 grid, the size of the 16 px Segoe Fluent glyphs, with a 1 px stroke like theirs.
    // Straight edges lie on pixel centres (x.5) so they stay one pixel wide at 100 % scale, and the
    // slopes are 2:1 so the diagonals are clean too. Outline plus the three front edges.
    private const string Cube =
        "M8.5,1.5 L14.5,4.5 L14.5,12.5 L8.5,15.5 L2.5,12.5 L2.5,4.5 Z M8.5,7.5 L8.5,15.5 M8.5,7.5 L2.5,4.5 M8.5,7.5 L14.5,4.5";

    public LxcIcon()
    {
        IsTabStop = false;
        var path = new Path
        {
            Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), Cube),
            StrokeThickness = 1,
            StrokeLineJoin = PenLineJoin.Miter,
            StrokeStartLineCap = PenLineCap.Flat,
            StrokeEndLineCap = PenLineCap.Flat,
            // A UserControl's Foreground is not inherited from the tree item (it stays black), so the
            // colour comes from a ThemeResource style that follows the theme.
            Style = (Style)Application.Current.Resources["LxcIconPathStyle"],
        };
        var canvas = new Canvas { Width = 16, Height = 16 };
        canvas.Children.Add(path);
        Content = new Viewbox { Child = canvas, Stretch = Stretch.Uniform };
    }
}

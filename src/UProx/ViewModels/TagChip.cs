using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using UProx.Core;
using UProx.Services;

namespace UProx.ViewModels;

/// <summary>One coloured tag as the Proxmox web UI draws it (full label, dense bar or circle).</summary>
public sealed class TagChip
{
    public string Text { get; set; } = "";
    public Brush Background { get; set; } = new SolidColorBrush();
    public Brush Foreground { get; set; } = new SolidColorBrush();
    public double Width { get; set; } = double.NaN;
    public double Height { get; set; } = double.NaN;
    public CornerRadius CornerRadius { get; set; }
    public Thickness Padding { get; set; }
    public Visibility TextVisibility { get; set; }
    public double FontSize { get; set; } = 11;

    public static SolidColorBrush Brush(Rgb c) => new(Windows.UI.Color.FromArgb(255, c.R, c.G, c.B));

    /// <summary>Size factor of the tree tags (Settings → Tags in the tree).</summary>
    public static double Scale(string? size) => size switch
    {
        "medium" => 1.3,
        "large" => 1.6,
        _ => 1.0,
    };

    /// <summary>
    /// Chips for a guest's tags; shape is the tag-style shape (tree) or "full" (page header).
    /// scale enlarges the small tree chips (1 = the web UI size).
    /// </summary>
    public static List<TagChip> Build(string? tags, string shape, bool small = true, double scale = 1)
    {
        var session = Session.Current;
        var style = session?.TagStyle ?? TagStyle.Default;
        if (shape == "none" || string.IsNullOrWhiteSpace(tags)) return new();
        var colors = session?.TagColorsSupported ?? true;
        // SubtleFillColorSecondary / TextFillColorPrimary of the window's theme (Windows may use the other one).
        var dark = Helpers.ThemeState.IsDark;
        Brush neutralBg = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(0x0F, 255, 255, 255) : Windows.UI.Color.FromArgb(0x09, 0, 0, 0));
        Brush neutralFg = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(0xFF, 255, 255, 255) : Windows.UI.Color.FromArgb(0xE4, 0, 0, 0));
        double R(double v) => Math.Round(v * scale);
        var list = new List<TagChip>();
        foreach (var tag in style.Split(tags))
        {
            var (bg, fg) = style.ColorsFor(tag);
            var bgBrush = colors ? Brush(bg) : neutralBg;
            var fgBrush = colors ? Brush(fg) : neutralFg;
            list.Add(shape switch
            {
                "circle" => new TagChip { Text = tag, Background = bgBrush, Foreground = fgBrush, Width = R(10), Height = R(10), CornerRadius = new CornerRadius(R(10) / 2), TextVisibility = Visibility.Collapsed },
                "dense" => new TagChip { Text = tag, Background = bgBrush, Foreground = fgBrush, Width = R(14), Height = R(7), CornerRadius = new CornerRadius(R(2)), TextVisibility = Visibility.Collapsed },
                _ => new TagChip
                {
                    Text = tag, Background = bgBrush, Foreground = fgBrush,
                    CornerRadius = new CornerRadius(small ? R(3) : 4),
                    Padding = small ? new Thickness(R(4), 0, R(4), R(1)) : new Thickness(8, 1, 8, 2),
                    FontSize = small ? R(11) : 11,
                    TextVisibility = Visibility.Visible,
                },
            });
        }
        return list;
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace UProx.Helpers;

/// <summary>Font glyphs shared by several places.</summary>
public static class Glyphs
{
    /// <summary>
    /// Container (LXC): the cube of Segoe MDL2 Assets, with the edges from the front corner as in the
    /// web UI. Segoe Fluent Icons has a rounded cube at the same code, so this one glyph takes the
    /// MDL2 font (see <see cref="FontFor"/>); it is a font glyph like the others, so the weight matches.
    /// </summary>
    public const string Container = "\uF158";

    private static FontFamily? _mdl2;

    /// <summary>Segoe MDL2 Assets, present on Windows 10 and 11.</summary>
    public static FontFamily Mdl2 => _mdl2 ??= new FontFamily("Segoe MDL2 Assets");

    /// <summary>The font to draw <paramref name="glyph"/> with.</summary>
    public static FontFamily FontFor(string glyph) =>
        glyph == Container ? Mdl2 : (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"];

    /// <summary>A FontIcon for <paramref name="glyph"/> in the right font.</summary>
    public static FontIcon Icon(string glyph) => new() { Glyph = glyph, FontFamily = FontFor(glyph) };
}

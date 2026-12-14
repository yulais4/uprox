using System.Globalization;
using Microsoft.UI.Xaml.Markup;

namespace UProx.Localization;

/// <summary>
/// UI language. Strings are written in place as pairs: <c>L.T("Русский", "English")</c> in code
/// and <c>{l:Tr Ru='Русский', En='English'}</c> in XAML. Pages read them when constructed,
/// so switching the language re-creates the current page.
/// </summary>
public static class L
{
    public const string System = "system";
    public const string Russian = "ru";
    public const string English = "en";

    private static readonly CultureInfo SystemUiCulture = CultureInfo.CurrentUICulture;

    public static bool IsRussian { get; private set; }

    /// <param name="setting">"system", "ru" or "en".</param>
    public static void Apply(string? setting)
    {
        IsRussian = setting switch
        {
            Russian => true,
            English => false,
            _ => SystemUiCulture.TwoLetterISOLanguageName is "ru" or "be" or "uk" or "kk",
        };
        var ui = new CultureInfo(IsRussian ? "ru-RU" : "en-US");
        CultureInfo.DefaultThreadCurrentUICulture = ui;
        CultureInfo.CurrentUICulture = ui;
        Core.CoreText.Russian = IsRussian;
    }

    public static string T(string ru, string en) => IsRussian ? ru : en;
}

/// <summary>XAML: <c>Text="{l:Tr Ru='Сохранить', En='Save'}"</c>.</summary>
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class Tr : MarkupExtension
{
    public string Ru { get; set; } = "";
    public string En { get; set; } = "";

    protected override object ProvideValue() => L.T(Ru, En);
}

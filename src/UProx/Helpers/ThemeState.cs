using Microsoft.UI.Xaml;

namespace UProx.Helpers;

/// <summary>
/// The theme the main window actually shows. Settings may override the Windows theme, so
/// Application.Current.Resources (which follows Windows) can hold the other theme's brushes:
/// code that needs a theme brush uses a style with ThemeResource setters (Styles/Theme.xaml) or this.
/// </summary>
public static class ThemeState
{
    public static bool IsDark => App.MainWindow is { } w
        ? w.AppTheme == ElementTheme.Dark
        : Application.Current.RequestedTheme == ApplicationTheme.Dark;
}

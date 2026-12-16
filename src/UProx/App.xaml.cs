using Microsoft.UI.Xaml;

namespace UProx;

public partial class App : Application
{
    public static MainWindow MainWindow { get; private set; } = null!;

    public App()
    {
        Services.InstallerChoices.Apply();
        Localization.L.Apply(Services.SettingsService.Current.Language);
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Start();
        MainWindow.Activate();
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        // Keep the app alive on unexpected UI errors and show them instead of crashing.
        e.Handled = true;
        Services.Log.Error("Unhandled", e.Exception);
        MainWindow?.ShowError(e.Exception.Message);
    }
}

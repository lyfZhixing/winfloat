using Microsoft.UI.Xaml;
using WinFloat.App.Tray;
using WinFloat.Core.Services;

namespace WinFloat.App;

/// <summary>Application entry point that runs silently in the system tray without a main window.</summary>
public partial class App : Application
{
    private TrayHost? _trayHost;

    public App()
    {
        AppLog.Info("App constructor");
        UnhandledException += (_, e) => AppLog.Error($"UnhandledException: {e.Message}", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Error("AppDomain UnhandledException", e.ExceptionObject as Exception);
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppLog.Info("OnLaunched entered");
        try
        {
            var settingsStore = new JsonSettingsStore();
            var sessionManager = new FloatingSessionManager(settingsStore);

            _trayHost = new TrayHost(sessionManager, ExitApplication);
            _trayHost.Initialize();
            AppLog.Info("TrayHost initialized");
        }
        catch (Exception ex)
        {
            AppLog.Error("OnLaunched failed", ex);
            throw;
        }
    }

    private void ExitApplication()
    {
        _trayHost?.Dispose();
        _trayHost = null;
        Exit();
    }
}

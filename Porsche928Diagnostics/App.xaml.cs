using System.Windows;
using Porsche928Diagnostics.Theme;
using Porsche928Diagnostics.ViewModels;

namespace Porsche928Diagnostics;

public partial class App : Application
{
    private MainViewModel? _mainVm;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemeService.Initialize();
        _mainVm = new MainViewModel();
        var mainWindow = new MainWindow { DataContext = _mainVm };
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // End any live ECU session and release the COM port — otherwise the
        // ECU is left waiting for a keepalive and a running actuator only
        // stops when the ECU times the session out.
        _mainVm?.Shutdown();
        base.OnExit(e);
    }
}

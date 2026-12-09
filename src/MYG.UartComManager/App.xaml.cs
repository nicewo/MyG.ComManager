using System.Windows;
using System.Windows.Threading;
using MYG.UartComManager.Services;
using MYG.UartComManager.ViewModels;

namespace MYG.UartComManager;

public partial class App : Application
{
    private AppLog? _log;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _log = new AppLog();
        DispatcherUnhandledException += OnUnhandled;
        UiHangDetector.Start(Dispatcher, _log);

        var vm = new MainViewModel(_log, new SettingsService(), new UpdateService(_log));
        var window = new MainWindow(vm);
        MainWindow = window;
        window.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.Error($"Beklenmeyen hata: {e.Exception}");
        e.Handled = true;
    }
}

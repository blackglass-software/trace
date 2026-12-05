using System.Windows;
using System.Windows.Threading;

namespace Blackglass.Trace;

public partial class App : Application
{
    private SingleInstance? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // If a window is already open, give it the files and stop here.
        _instance = SingleInstance.Claim(e.Args, out bool handedOver);
        if (handedOver)
        {
            Shutdown();
            return;
        }

        Theme.Apply();
        Theme.WatchForChanges(Dispatcher);

        var window = new MainWindow(Settings.Load(), e.Args);
        MainWindow = window;
        window.Show();

        _instance?.Listen(paths => Dispatcher.BeginInvoke(() => window.ReceiveFiles(paths)));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // A viewer should never take the user's place in a log away from them because of a
        // fault in something incidental. Report it and carry on.
        e.Handled = true;
        MessageBox.Show(
            MainWindow,
            e.Exception.Message,
            "Blackglass Trace",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }
}

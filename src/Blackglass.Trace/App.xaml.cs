using System.Windows;
using System.Windows.Threading;

namespace Blackglass.Trace;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        Theme.Apply();
        Theme.WatchForChanges(Dispatcher);

        string? path = e.Args.Length > 0 ? e.Args[0] : null;
        var window = new MainWindow(Settings.Load(), path);
        MainWindow = window;
        window.Show();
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

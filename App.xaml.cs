using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace RemoteDesktops;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    /// <summary>
    /// Last line of defence: an unexpected error in one place must not close every open remote session.
    /// </summary>
    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string logPath = string.Empty;
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteDesktops");
            Directory.CreateDirectory(dir);
            logPath = Path.Combine(dir, "error.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:u}] {e.Exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // logging must never throw
        }

        // If the main window never finished loading there is nothing to keep alive; staying open would
        // leave an invisible process running.
        bool startupFailed = Current?.MainWindow is not { IsLoaded: true };

        System.Windows.MessageBox.Show(
            (startupFailed ? "RemoteDesktops could not start:\n\n" : "An unexpected error occurred:\n\n") +
            e.Exception.Message +
            (logPath.Length > 0 ? $"\n\nDetails were written to:\n{logPath}" : string.Empty),
            "RemoteDesktops", MessageBoxButton.OK, MessageBoxImage.Error);

        e.Handled = true;
        if (startupFailed)
            Current?.Shutdown(1);
    }
}

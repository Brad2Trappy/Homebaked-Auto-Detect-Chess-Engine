using System.Windows;
using System.Windows.Threading;

namespace ChessAssistant;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}", "Chess Assistant",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}

using System.Windows;

namespace LineArt;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        window.Show();
        // Photos or folders dropped on the exe icon arrive as arguments.
        if (e.Args.Length > 0) window.Add(e.Args);
    }
}

using System.Windows;
using System.IO;
namespace Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        if (e.Args.Length > 0 && e.Args.All(p => Directory.Exists(p) || Path.GetExtension(p).Equals(".dxf", StringComparison.OrdinalIgnoreCase)))
            window.ContentRendered += async (_, _) => await window.OpenPaths(e.Args);
        window.Show();
    }
}

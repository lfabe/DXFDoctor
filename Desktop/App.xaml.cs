using System.Windows;
using System.IO;
namespace Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        if (e.Args.Length == 1 && Path.GetExtension(e.Args[0]).Equals(".dxf", StringComparison.OrdinalIgnoreCase))
            window.Loaded += async (_, _) => await window.LoadDrawing(e.Args[0]);
        window.Show();
    }
}

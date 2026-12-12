using System.Windows;
using System.IO;
namespace Desktop;

public partial class App : Application
{
    void OpenTopic(object sender, RoutedEventArgs e) => Guide.Show(Window.GetWindow((DependencyObject)sender));
    void HelpKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.F1 || sender is not Window window) return;
        e.Handled = true;
        if (window is HelpWindow help) help.Search.Focus();
        else Guide.Show(window);
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        if (e.Args.Length > 0 && e.Args.All(p => Directory.Exists(p) || Path.GetExtension(p).Equals(".dxf", StringComparison.OrdinalIgnoreCase)))
            window.ContentRendered += async (_, _) => await window.OpenPaths(e.Args);
        window.Show();
    }
}

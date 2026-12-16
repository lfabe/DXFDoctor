using System.Windows;
using System.IO;
using System.Windows.Controls;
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
        if (e.Args is ["--update-helper", var id])
        {
            Shutdown(UpdateInstaller.RunHelper(id));
            return;
        }
        if (MainWindow != null) return; // A host can provide its own window via Application.Run(window).
        var window = new MainWindow();
        if (UpdateInstaller.AfterRestart(window))
        {
            var panel = new DockPanel { Margin = new Thickness(16, 8, 16, 8) };
            var close = new Button { Content = "Закрыть" };
            close.Click += (_, _) => window.Shell.Children.Remove(panel);
            DockPanel.SetDock(close, Dock.Right);
            panel.Children.Add(close);
            panel.Children.Add(new TextBox
            {
                Text = $"Исходная папка сохранена. В следующий раз открывайте программу отсюда:\n{Environment.ProcessPath}",
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0)
            });
            DockPanel.SetDock(panel, Dock.Top);
            window.Shell.Children.Insert(1, panel);
        }
        if (e.Args.Length > 0 && e.Args.All(p => Directory.Exists(p) || Path.GetExtension(p).Equals(".dxf", StringComparison.OrdinalIgnoreCase)))
            window.ContentRendered += async (_, _) => await window.OpenPaths(e.Args);
        window.Show();
    }
}

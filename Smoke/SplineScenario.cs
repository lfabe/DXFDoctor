using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Desktop;
using Doctor;

internal static class SplineScenario
{
    internal static async Task Run(MainWindow window, string folder)
    {
        var path = Path.Combine(folder, "Сплайн.dxf");
        File.WriteAllText(path, ("0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 4 0 ENDSEC 0 SECTION 2 ENTITIES " +
            "0 SPLINE 8 0 100 AcDbSpline 70 4 71 2 72 6 73 3 74 0 40 0 40 0 40 0 40 1 40 1 40 1 " +
            "41 1 41 0.7071067811865476 41 1 10 10 20 0 10 10 20 10 10 0 20 10 " +
            "0 LINE 8 0 10 0 20 0 11 10 21 0 0 LINE 8 0 10 0 20 10 11 0 21 0 0 ENDSEC 0 EOF").Replace(' ', '\n'));
        await window.OpenPaths([path]);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (!window.SetupButton.IsVisible || window.ExportButton.IsEnabled)
            throw new Exception("SPLINE on layer 0 requires explicit role confirmation.");
        window.SetupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!window.ExportButton.IsEnabled || !window.FillButton.IsEnabled ||
            !window.CutLength.Text.Contains($"{20 + 5 * Math.PI:0.###} мм") ||
            !window.Issues.Items.Cast<Issue>().Any(i => i.Code == "GEO-013") ||
            window.View.Objects.Single(e => e.Type == "SPLINE").Edges.Length < 2)
            throw new Exception("SPLINE preview, contour or length is missing.");
    }
}

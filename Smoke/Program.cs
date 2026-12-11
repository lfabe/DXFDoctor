using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Desktop;
using Doctor;

class Program
{
    [STAThread]
    static int Main()
    {
        var app = new App();
        app.InitializeComponent();
        var w = new MainWindow { Width = 1220, Height = 760, ShowActivated = false };
        var dir = Directory.CreateDirectory("artifacts");
        void Capture(string name)
        {
            w.UpdateLayout();
            var panel = (FrameworkElement)w.Content;
            var img = new RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            img.Render(panel);
            using var file = File.Create(Path.Combine(dir.FullName, name + ".png"));
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            enc.Save(file);
        }
        void Click(Button b)
        {
            if (!b.IsEnabled)
                throw new Exception("Disabled " + b.Name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        w.ContentRendered += async (_, _) =>
        {
            try
            {
                Capture("welcome");
                var sample = Path.Combine(AppContext.BaseDirectory, "Plate.dxf");
                await w.LoadDrawing(sample);
                if (w.ExportButton.IsEnabled)
                    throw new Exception("Layer roles must be assigned first");
                var dialog = new ProfileWindow(Dxf.Open(sample), new(new())) { Owner = w, ShowActivated = false };
                dialog.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                dialog.Close();
                Capture("unassigned");
                if (w.CutLength.Text != "Длина резки   —") throw new Exception("Unexpected length without roles");
                await w.LoadDrawing(sample, true);
                if (w.Issues.Items.Count != 5)
                    throw new Exception("Expected 5 issues, got " + w.Issues.Items.Count);
                Capture("plate");
                var initialLength = w.CutLength.Text;
                if (!initialLength.Contains($"{987.971:0.###} мм")) throw new Exception("Unexpected initial cut length");
                Click(w.Ruler);
                w.UpdateLayout();
                var first = new P(18, 18);
                var second = new P(162, 18);
                var offset = new Vector(4, 3);
                var a = w.View.Screen(first) + offset;
                var b = w.View.Screen(second) + offset;
                w.View.TrackMeasure(a, false, true);
                w.View.TrackMeasure(b, false);
                if (w.View.StartMeasure != first || !w.Position.Text.Contains("144 мм"))
                    throw new Exception("Measurement preview failed");
                Capture("magnet");
                w.View.TrackMeasure(b, false, true);
                if (w.View.EndMeasure != second) throw new Exception("Second centre not captured");
                w.View.TrackMeasure(a, true, true);
                if (w.View.StartMeasure == first) throw new Exception("Shift bypass failed");
                Click(w.Magnet);
                w.View.TrackMeasure(b, false, true);
                if (w.View.EndMeasure == second) throw new Exception("Disabled magnet still snapped");
                Click(w.Magnet);
                w.View.Zoom(4, w.View.Screen(first));
                w.View.TrackMeasure(w.View.Screen(first) + offset, false, true);
                if (w.View.StartMeasure != first) throw new Exception("Zoomed centre not captured");
                Click(w.Ruler);
                w.UpdateLayout();
                w.View.Fit();
                await w.Plan(null);
                if (!w.CutLength.Text.Contains($"{924.989:0.###} мм")) throw new Exception("Incorrect cleanup length");
                Capture("cleanup");
                Click(w.Fix);
                w.Issues.SelectedIndex = 0;
                await w.Plan((Issue)w.Issues.SelectedItem);
                Capture("gap");
                Click(w.Fix);
                if (w.Issues.Items.Count != 0)
                    throw new Exception("Unresolved issues");
                Capture("final");
                if (!w.CutLength.Text.Contains($"{925.029:0.###} мм")) throw new Exception("Incorrect repaired length");
                Click(w.Undo);
                Click(w.Redo);
                Click(w.Undo);
                Click(w.Undo);
                if (w.Issues.Items.Count != 5)
                    throw new Exception("Undo failed");
                if (w.CutLength.Text != initialLength) throw new Exception("Cut length not restored");
                w.Width = 1000;
                w.Height = 610;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                w.View.Fit();
                Capture("compact");
                Console.WriteLine("DXF Doctor UI OK");
                app.Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run(w);
    }
}

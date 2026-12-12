using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Desktop;
using Doctor;

static class BatchScenario
{
    public static async Task Run(Window owner)
    {
        var source = Directory.CreateTempSubdirectory();
        try
        {
            const string header = "0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 4 0 ENDSEC 0 SECTION 2 ENTITIES ";
            void Draw(string name, string body) => File.WriteAllText(Path.Combine(source.FullName, name + ".dxf"),
                (header + body.Trim() + " 0 ENDSEC 0 EOF").Replace(' ', '\n'));
            string Circle(int x, int y, int radius) => $"0 CIRCLE 8 0 10 {x} 20 {y} 40 {radius} ";
            string plate = "0 LWPOLYLINE 8 0 90 5 70 1 10 0 20 0 10 160 20 0 10 160 20 64 10 144 20 80 10 0 20 80 ";
            Draw("01 Опора", plate + Circle(25,25,10) + Circle(110,40,22));
            Draw("02 Опора повёрнутая", "0 LWPOLYLINE 8 0 90 5 70 1 10 80 20 0 10 80 20 160 10 16 20 160 10 0 20 144 10 0 20 0 " +
                Circle(55,25,10) + Circle(40,110,22));
            Draw("03 Опора зеркальная", "0 LWPOLYLINE 8 0 90 5 70 1 10 160 20 0 10 0 20 0 10 0 20 64 10 16 20 80 10 160 20 80 " +
                Circle(135,25,10) + Circle(50,40,22));
            Draw("04 Фланец", Circle(0,0,95) + Circle(0,0,50) + Circle(70,0,9) + Circle(-70,0,9) + Circle(0,70,9) + Circle(0,-70,9));
            Draw("05 Пластина", plate + Circle(25,25,10) + Circle(25,25,10));
            Draw("06 Кольцо", Circle(0,0,100) + Circle(0,0,75));
            Draw("07 Крышка", plate + Circle(24,40,8) + Circle(136,40,8));

            var window = new BatchWindow(new Profile(new()), []) { Owner = owner, ShowActivated = false, Width = 1440, Height = 860 };
            window.Show();
            await window.Import([source.FullName]);
            var items = window.Table.Items.Cast<BatchItem>().ToArray();
            if (items.Length != 7 || window.ExportButton.IsEnabled || items.Count(i => i.Match != "") != 3)
                throw new Exception("Unexpected initial batch state. " + window.Message.Text + " " +
                    string.Join(" | ", items.Select(i => i.Name + " " + i.Match + " " + i.Notes)));
            void Click(Button button)
            {
                if (!button.IsEnabled) throw new Exception("Disabled " + button.Name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Click(window.ConfirmButton);
            window.Materials.SelectedIndex = 1;
            window.Thickness.Text = "3";
            Click(window.ApplyMaterial);
            Click(window.MatchButton);
            if (items.Count(i => i.Included) != 3 || items[0].Match != items[1].Match || items[0].Match == items[2].Match)
                throw new Exception("Wrong rotated or mirrored group");
            Click(window.AllRows);
            if (!window.CleanButton.IsEnabled || items.Count(i => i.Mass > 0) != 6)
                throw new Exception("Unexpected batch metrics");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var panel = (FrameworkElement)window.Content;
            var image = new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(panel);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create("artifacts/batch.png")) encoder.Save(file);
            window.ApplyPrice(Tariff.Example,2);
            if (!window.CostTitle.Text.Contains("6 ИЗ 7") || items.Count(i=>i.Cost!=null)!=6)
                throw new Exception("Incorrect partial cost");

            await window.Plan(false);
            if (!window.ApplyButton.IsEnabled || window.Table.Items.Count != 1) throw new Exception("Missing cleanup preview");
            await window.Accept();
            if (!window.CostTitle.Text.Contains("14 ШТ.")) throw new Exception("Stale batch total after repair");
            if (items.Any(i => !i.Ready)) throw new Exception("Batch repair failed");
            Click(window.MatchButton);
            window.ApplyPrice(Tariff.Example with { Mode = PricingMode.MachineTime }, 4);
            if (items.Count(i=>i.Quantity == 4) != 3 || items.Count(i=>i.Quantity == 2) != 4)
                throw new Exception("Incorrect pricing scope");
            await window.ApplyDfm(DfmProfile.Example with { Hole = 21 });
            if (items.Count(i => i.Review?.Profile.Dfm != null) != 3 || !window.UndoButton.IsEnabled)
                throw new Exception("DFM should apply only to selected files and preserve undo");
            Click(window.AllRows);
            Click(window.DfmProblems);
            if (items.Count(i => i.Included) != 3 || items.Where(i => i.Included).Any(i => !i.Ready))
                throw new Exception("Unexpected DFM selection");
            Click(window.AllRows);
            await window.Plan(false, marking: new("А-{n}"));
            if (window.Table.Items.Count != 7 || !window.ApplyButton.IsEnabled) throw new Exception("Batch marks preview");
            await window.Accept();
            if (items.Any(i => i.Check!.Metrics.EngravingLengthMm is not > 0)) throw new Exception("Batch marks");
            var output = Path.Combine(source.FullName,"out");
            await window.ExportTo(output);
            if (Directory.GetFiles(output,"*.dxf").Length != 7 || items.Any(i => i.Changed))
                throw new Exception("Export failed. " + window.Message.Text);
            window.Close();
        }
        finally { source.Delete(true); }
    }
}

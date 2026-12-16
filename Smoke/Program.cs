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
        AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
        var app = new App();
        app.InitializeComponent();
        var w = new MainWindow(Path.Combine("artifacts", $"display-{Guid.NewGuid():N}.json")) { Width = 1220, Height = 760, ShowActivated = false };
        var dir = Directory.CreateDirectory("artifacts");
        void Capture(string name, Window? window = null)
        {
            window ??= w;
            window.UpdateLayout();
            var panel = (FrameworkElement)window.Content;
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
        void AssertF1(Window owner, string expected)
        {
            string? actual = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var help = owner.OwnedWindows.OfType<HelpWindow>().SingleOrDefault();
                if (help == null) return;
                actual = (help.Topics.SelectedItem as Article)?.Key;
                help.Close();
            };
            timer.Start();
            var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(owner), 0, System.Windows.Input.Key.F1)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            owner.RaiseEvent(key);
            timer.Stop();
            if (!key.Handled || actual != expected) throw new Exception($"F1 expected {expected}, got {actual}");
        }
        w.ContentRendered += async (_, _) =>
        {
            try
            {
                if (w.Icon is not BitmapFrame { Decoder: IconBitmapDecoder decoder } ||
                    !decoder.Frames.Select(frame => frame.PixelWidth).Order().SequenceEqual(new[] { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 }))
                    throw new Exception("Missing window icon sizes");
                Capture("welcome");
                AssertF1(w, "start");
                var help = new HelpWindow("gap") { Owner = w, ShowActivated = false };
                help.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!help.Heading.Text.Contains("Разрыв")) throw new Exception("Help topic missing");
                help.Search.Text = "GEO-005";
                if (help.Topics.Items.Count != 1) throw new Exception("Issue search failed");
                help.Search.Text = "нет-такого-раздела";
                if (help.Topics.Items.Count != 0 || !help.Heading.Text.Contains("найдено")) throw new Exception("Empty help state");
                help.Search.Text = "стоимость";
                if (help.Topics.Items.Count == 0) throw new Exception("Text search");
                help.Search.Clear();
                help.Topics.SelectedItem = Guide.Pages.First(p => p.Key == "gap");
                Capture("guide",help);
                help.Close();
                var lesson = new MainWindow { Owner = w, ShowActivated = false, Width = 1220, Height = 800 };
                lesson.Show();
                await lesson.StartLesson();
                for (int index = 1; index <= 5; index++)
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (!lesson.StepTitle.Text.Contains($"{index} из 5")) throw new Exception(lesson.StepTitle.Text);
                    if (index == 2) Capture("training",lesson);
                    if (index == 3) AssertF1(lesson, "gap");
                    if (index == 5 && lesson.Issues.Items.Count != 0) throw new Exception("Unfinished tutorial");
                    await lesson.AdvanceLesson();
                }
                if (w.Workspace.IsVisible || lesson.IsVisible) throw new Exception("Tutorial did not close independently");
                await BatchScenario.Run(w);
                await IndicatorScenario.Run(w, Capture);
                await UpdateUiScenario.Run(w, Capture);
                var optimize = Path.Combine(dir.FullName, "Optimization.dxf");
                File.WriteAllText(optimize, ("0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 4 0 ENDSEC 0 SECTION 2 ENTITIES " +
                    "0 LWPOLYLINE 8 0 90 9 70 1 10 0 20 0 10 40 20 0 10 80 20 0 10 120 20 0 10 120 20 56 10 106 20 70 10 65 20 70 10 0 20 70 10 0 20 35 " +
                    "0 CIRCLE 8 0 10 20 20 35 40 8 0 CIRCLE 8 0 10 96 20 35 40 8 0 ENDSEC 0 EOF").Replace(' ', '\n'));
                await w.LoadDrawing(optimize);
                if (w.OptimizeButton.IsEnabled) throw new Exception("Optimization before role confirmation");
                Click(w.SetupButton);
                var options = new OptimizeWindow(1,.05) { Owner = w, ShowActivated = false };
                options.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (options.Read() != new OptimizationOptions()) throw new Exception("Unsafe optimization default");
                options.Approximate.IsChecked = options.Curves.IsChecked = true;
                options.Tolerance.Text = "0,025";
                if (options.Read() != new OptimizationOptions(.025, true, true)) throw new Exception("Invalid tolerance");
                Capture("optimize-options", options);
                options.Close();
                await w.Plan(null, optimization: new());
                if (w.OptimizationList.Items.Count != 1 || w.View.RemovedVertices.Length != 4 || !w.Detail.Text.Contains("11 → 7"))
                    throw new Exception("Missing simplification preview");
                Capture("optimize");
                w.OptimizationList.SelectedIndex = 0;
                Click(w.CancelPreview);
                if (w.Undo.IsEnabled || w.View.RemovedVertices.Length != 0) throw new Exception("Cancelled preview changed drawing");
                await w.Plan(null, optimization: new());
                Click(w.Fix);
                if (w.View.Objects[0].Edges.Length != 5 || w.View.RemovedVertices.Length != 0) throw new Exception("Wrong optimization");
                Click(w.Undo);
                if (w.View.Objects[0].Edges.Length != 9) throw new Exception("Failed to undo optimization");
                var single = Path.Combine(dir.FullName, "single-layer.dxf");
                File.WriteAllText(single, ("0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 4 0 ENDSEC " +
                    "0 SECTION 2 ENTITIES 0 CIRCLE 8 0 10 0 20 0 40 10 0 ENDSEC 0 EOF").Replace(' ', '\n'));
                await w.LoadDrawing(single);
                var length = w.CutLength.Text;
                if (!length.Contains($"{20 * Math.PI:0.###} мм") || !w.FillButton.IsEnabled ||
                    w.ExportButton.IsEnabled || w.SaveTools.IsEnabled || !w.SetupButton.IsVisible || w.Issues.Items.Count != 0)
                    throw new Exception("Expected preliminary measurements before role confirmation");
                w.MaterialList.SelectedIndex = 1;
                w.ThicknessInput.Text = "3";
                var mass = w.Mass.Text;
                Click(w.SetupButton);
                if (w.CutLength.Text != length || mass.Contains("—") || w.Mass.Text != mass ||
                    !w.ExportButton.IsEnabled || !w.SaveTools.IsEnabled || w.SetupButton.IsVisible)
                    throw new Exception("Role confirmation should retain measurements and enable export");
                await w.LoadDrawing(single);
                if (w.ExportButton.IsEnabled || !w.SetupButton.IsVisible || !w.Mass.Text.Contains("—"))
                    throw new Exception("Role confirmation and sheet must be local to each drawing");
                await SplineScenario.Run(w, dir.FullName);
                Capture("spline");
                var sample = Path.Combine(AppContext.BaseDirectory, "Plate.dxf");
                await w.LoadDrawing(sample);
                if (w.ExportButton.IsEnabled || !w.SaveTools.IsEnabled || !w.SetupButton.IsVisible)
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
                var overlap = w.Issues.Items.Cast<Issue>().Single(i => i.Code == "GEO-002");
                w.Issues.SelectedItem = overlap;
                if (overlap.OverlapSpan is not { } span || (w.View.Screen(span.From) - w.View.Screen(span.To)).Length < 80)
                    throw new Exception("Selection should zoom to the shared interval");
                Capture("overlap");
                w.Issues.SelectedItem = null;
                w.View.Fit();
                if (w.Mass.Text != "Масса   —" || w.FillButton.IsEnabled)
                    throw new Exception("Open plate should not have material fill or mass");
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
                if (w.Issues.SelectedItem is not Issue gap || gap.Code != "GEO-005")
                    throw new Exception("Expected the remaining gap after cleanup");
                await w.Plan(gap);
                Capture("gap");
                Click(w.Fix);
                if (w.Issues.Items.Count != 0)
                    throw new Exception("Unresolved issues");
                Capture("final");
                var tariffFile = Path.Combine(dir.FullName, $"test-tariffs-{Guid.NewGuid():N}.json");
                var library = new PresetLibrary<Tariff>(tariffFile);
                var pricing = w.PriceDialog(library);
                pricing.ShowActivated = false;
                pricing.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (pricing.ApplyButton.IsEnabled) throw new Exception("No implicit prices");
                var rate = Tariff.Example with { Material = MaterialBasis.Part, MarkupPercent = 10 };
                pricing.ShowTariff(rate);
                pricing.Copies.Text = "5";
                Click(pricing.SavePreset);
                var metrePrice = pricing.Amount.Text;
                if (library.Load().Single() != rate || metrePrice == "—") throw new Exception("Tariff save or calculation failed");
                Capture("price-metre",pricing);
                pricing.Hourly.IsChecked = true;
                pricing.PierceTime.Text = "0,8";
                if (pricing.Read().Mode != PricingMode.MachineTime || pricing.Amount.Text == metrePrice)
                    throw new Exception("Hourly calculation failed");
                Capture("price-time", pricing);
                var timedPrice = pricing.Amount.Text;
                pricing.CutPrice.Text = "";
                if (!pricing.ApplyButton.IsEnabled || pricing.Amount.Text != timedPrice)
                    throw new Exception("An inactive rate affected machine time");
                pricing.Copies.Text = "0";
                if (pricing.ApplyButton.IsEnabled || pricing.Amount.Text != "—") throw new Exception("Invalid run accepted");
                pricing.Close();
                var reprice = w.PriceDialog(library);
                reprice.ShowActivated = false;
                reprice.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                reprice.Presets.SelectedIndex = 0;
                if (reprice.Read() != rate || reprice.Copies.Text != "1") throw new Exception("Tariff reload failed");
                reprice.Close();
                File.Delete(tariffFile);
                w.ApplyPrice(new Pricing(rate, 5));
                if (!w.CostTotal.Text.Contains(metrePrice)) throw new Exception("Estimate and main window disagree");
                Capture("price");
                var label = new MarkWindow("Опора.dxf", 1) { Owner = w, ShowActivated = false };
                label.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                label.LabelText.Text = "∑";
                if (label.PreviewButton.IsEnabled) throw new Exception("Unsupported glyph accepted");
                label.LabelText.Text = "ОПОРА А-{n}";
                label.Start.Text = "12";
                label.LetterHeight.Text = "6";
                if (!label.PreviewButton.IsEnabled) throw new Exception(label.Hint.Text);
                Capture("mark-options", label);
                AssertF1(label, "mark");
                label.Close();
                await w.Plan(null, marking: label.Choice);
                if (!w.Detail.Text.Contains("ОПОРА А-012") || w.View.Selected.Length < 8) throw new Exception("Mark preview");
                Capture("mark-preview");
                w.OptimizationList.SelectedIndex = 0;
                Capture("mark-detail");
                Click(w.Fix);
                if (w.MarkButton.IsEnabled || w.CostTotal.Text.Contains(metrePrice)) throw new Exception("Missing mark");
                Click(w.Undo);
                if (!w.MarkButton.IsEnabled || !w.CostTotal.Text.Contains(metrePrice)) throw new Exception("Mark undo");
                var rules = DfmProfile.Example with { Name = "Учебный профиль", Hole = 16 };
                var testPath = Path.Combine(dir.FullName, $"test-profiles-{Guid.NewGuid():N}.json");
                var profiles = new DfmLibrary(testPath);
                var settings = new DfmWindow(rules, profiles)
                    { Owner = w, ShowActivated = false };
                settings.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (settings.Read() != rules) throw new Exception("Profile editor changed values");
                Click(settings.SavePreset);
                if (profiles.Load().Single() != rules || !settings.RemovePreset.IsEnabled)
                    throw new Exception("Profile was not saved");
                Capture("dfm-settings", settings);
                settings.Close();
                var reopened = new DfmWindow(null, profiles) { Owner = w, ShowActivated = false };
                reopened.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                reopened.Presets.SelectedIndex = 0;
                if (reopened.Read() != rules) throw new Exception("Profile was not restored");
                reopened.Close();
                File.Delete(testPath);
                await w.ApplyDfm(rules);
                w.Filter.SelectedIndex = 5;
                w.Issues.SelectedIndex = 0;
                if (w.Issues.SelectedItem is not Issue { Code: "DFM-001" } || w.MaterialList.IsEnabled ||
                    !w.ExportButton.IsEnabled || !w.Undo.IsEnabled || !w.Detail.Text.Contains("16 мм"))
                    throw new Exception("DFM profile did not apply to the repaired plate");
                Capture("dfm");
                await w.ApplyDfm(null);
                if (w.Issues.Items.Count != 0 || !w.MaterialList.IsEnabled || !w.Undo.IsEnabled)
                    throw new Exception("DFM disabled incorrectly");
                if (!w.Mass.Text.Contains($"{.344:0.###} кг") || !w.FillButton.IsEnabled)
                    throw new Exception("Invalid mass or missing material fill");
                Click(w.FillButton);
                Click(w.DimsButton);
                if (w.View.FillMaterial || w.View.Dimensions) throw new Exception("Display toggles failed");
                Click(w.FillButton);
                Click(w.DimsButton);
                w.MaterialList.SelectedIndex = 3;
                if (!w.Mass.Text.Contains($"{.118:0.###} кг")) throw new Exception("Aluminium mass");
                w.ThicknessInput.Text = "0";
                if (!w.CostTotal.Text.Contains("—")) throw new Exception("Stale material cost");
                if (w.Mass.Text != "Масса   —") throw new Exception("Zero thickness");
                w.ThicknessInput.Text = "1,5";
                if (!w.Mass.Text.Contains($"{.059:0.###} кг")) throw new Exception("Thickness update");
                w.MaterialList.SelectedIndex = 1;
                w.ThicknessInput.Text = "3";
                w.ApplyPrice(null);
                Click(w.Ruler);
                w.UpdateLayout();
                w.View.Fit();
                void SelectEdge(double x, double y) => w.View.TrackMeasure(w.View.Screen(new P(x,y)), false, true);
                void Expect(string value)
                {
                    if (!w.Position.Text.Contains(value)) throw new Exception($"Expected {value}, got {w.Position.Text}");
                }
                w.MeasureChoice.SelectedIndex = (int)MeasureMode.Diameter;
                SelectEdge(25, 18);
                Expect("Ø 14 мм");
                w.MeasureChoice.SelectedIndex = (int)MeasureMode.Radius;
                SelectEdge(134, 50);
                Expect("R 16 мм");
                w.MeasureChoice.SelectedIndex = (int)MeasureMode.Angle;
                SelectEdge(60, 0);
                SelectEdge(175, 5);
                Expect("45°");
                w.MeasureChoice.SelectedIndex = (int)MeasureMode.Gap;
                SelectEdge(25, 18);
                SelectEdge(155, 18);
                Expect("130 мм");
                Capture("clearance");
                Click(w.Ruler);
                if (!w.CutLength.Text.Contains($"{925.029:0.###} мм")) throw new Exception("Incorrect repaired length");
                Click(w.Undo);
                if (w.Mass.Text != "Масса   —") throw new Exception("Undo retained stale mass");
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
